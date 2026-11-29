using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace NodePilot.App;

internal readonly record struct TextStyle(int Foreground, int Background, bool Bold, bool Reverse)
{
    public static TextStyle Default => new(-1, -1, false, false);
}

internal readonly record struct TerminalCell(string? Glyph, TextStyle Style);

internal sealed class TerminalBuffer
{
    private const int HistoryLimit = 2000;
    private const int PendingEscapeLimit = 120;
    private readonly List<TerminalCell[]> history = [];
    private readonly StringBuilder arguments = new();
    private Screen current;
    private Screen? primary;
    private int regionTop;
    private int regionBottom;
    private TextStyle style = TextStyle.Default;
    private State state;
    private char pendingSurrogate;
    private bool wrapPending;

    public TerminalBuffer(int columns, int rows)
    {
        Columns = columns;
        Rows = rows;
        current = new Screen(columns, rows);
        regionBottom = rows - 1;
    }

    public int Columns { get; private set; }
    public int Rows { get; private set; }
    public int X => current.X;
    public int Y => current.Y;
    public int History => primary is null ? history.Count : 0;
    public bool CursorVisible { get; private set; } = true;
    public bool ApplicationCursor { get; private set; }
    public bool BracketedPaste { get; private set; }
    public Action<string>? Reply { get; set; }

    public TerminalCell[] LineAt(int screenIndex, int scrollOffset)
    {
        if (scrollOffset == 0 || primary is not null) return current.Lines[screenIndex];
        var row = history.Count - scrollOffset + screenIndex;
        return row < history.Count ? history[row] : current.Lines[row - history.Count];
    }

    public string PageText(int scrollOffset) => string.Join(Environment.NewLine, Enumerable.Range(0, Rows)
        .Select(line => string.Concat(LineAt(line, scrollOffset).Select(cell => cell.Glyph ?? " ")).TrimEnd()));

    public void Resize(int columns, int rows)
    {
        if (columns == Columns && rows == Rows) return;
        ResizeScreen(current, columns, rows, primary is null);
        if (primary is not null) ResizeScreen(primary, columns, rows, true);
        Columns = columns;
        Rows = rows;
        regionTop = 0;
        regionBottom = rows - 1;
        wrapPending = false;
    }

    private void ResizeScreen(Screen screen, int columns, int rows, bool keepHistory)
    {
        var dropped = Math.Max(0, screen.Y - rows + 1);
        if (keepHistory)
            for (var i = 0; i < dropped; i++) Remember(screen.Lines[i]);
        var before = screen.Lines;
        screen.Lines = new TerminalCell[rows][];
        for (var i = 0; i < rows; i++)
        {
            screen.Lines[i] = NewLine(columns, TextStyle.Default);
            if (i + dropped < before.Length)
                Array.Copy(before[i + dropped], screen.Lines[i], Math.Min(columns, before[i + dropped].Length));
        }
        screen.X = Math.Min(screen.X, columns - 1);
        screen.Y = Math.Clamp(screen.Y - dropped, 0, rows - 1);
    }

    public void Append(string text)
    {
        foreach (var c in text)
        {
            if (state == State.Normal)
            {
                if (pendingSurrogate != '\0')
                {
                    if (char.IsLowSurrogate(c))
                    {
                        Glyph(new Rune(pendingSurrogate, c));
                        pendingSurrogate = '\0';
                        continue;
                    }
                    Glyph(Rune.ReplacementChar);
                    pendingSurrogate = '\0';
                }
                if (char.IsHighSurrogate(c)) { pendingSurrogate = c; continue; }
                switch (c)
                {
                    case '\u001b': state = State.Escape; break;
                    case '\r': current.X = 0; wrapPending = false; break;
                    case '\n': case '\v': case '\f': Index(); break;
                    case '\t': current.X = Math.Min(Columns - 1, ((current.X / 8) + 1) * 8); wrapPending = false; break;
                    case '\b': Move(current.X - 1, current.Y); break;
                    default:
                        if (c >= ' ' && c != '\u007f')
                            Glyph(char.IsLowSurrogate(c) ? Rune.ReplacementChar : new Rune(c));
                        break;
                }
                continue;
            }

            switch (state)
            {
                case State.Escape:
                    state = State.Normal;
                    switch (c)
                    {
                        case '[': arguments.Clear(); state = State.Csi; break;
                        case ']': case 'P': case '^': case '_': state = State.String; break;
                        case '(': case ')': case '#': state = State.IgnoreNext; break;
                        case '7': SaveCursor(); break;
                        case '8': RestoreCursor(); break;
                        case 'D': Index(); break;
                        case 'E': current.X = 0; Index(); break;
                        case 'M': ReverseIndex(); break;
                        case 'c': Reset(); break;
                    }
                    break;
                case State.Csi:
                    if (c is >= '@' and <= '~')
                    {
                        Csi(c, arguments.ToString());
                        state = State.Normal;
                    }
                    else if (c == '\u001b') state = State.Escape;
                    else if (arguments.Length >= PendingEscapeLimit) state = State.IgnoreCsi;
                    else arguments.Append(c);
                    break;
                case State.IgnoreCsi:
                    if (c is >= '@' and <= '~') state = State.Normal;
                    if (c == '\u001b') state = State.Escape;
                    break;
                case State.String:
                    if (c == '\a') state = State.Normal;
                    else if (c == '\u001b') state = State.StringEscape;
                    break;
                case State.StringEscape:
                    state = c is '\\' or '\a' ? State.Normal : State.String;
                    break;
                case State.IgnoreNext: state = State.Normal; break;
            }
        }
    }

    private void Glyph(Rune rune)
    {
        var category = Rune.GetUnicodeCategory(rune);
        if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark)
        {
            var col = wrapPending ? current.X : current.X - 1;
            if (col >= 0)
            {
                var line = current.Lines[current.Y];
                if (col > 0 && line[col].Glyph == "") col--;
                line[col] = line[col] with { Glyph = (line[col].Glyph ?? "") + rune };
            }
            return;
        }
        var width = IsWide(rune.Value) ? 2 : 1;
        if (wrapPending || (width == 2 && current.X == Columns - 1))
        {
            current.X = 0;
            Index();
        }
        var row = current.Lines[current.Y];
        if (row[current.X].Glyph == "" && current.X > 0) row[current.X - 1] = new(null, style);
        if (current.X + 1 < Columns && row[current.X + 1].Glyph == "") row[current.X + 1] = new(null, style);
        row[current.X] = new(rune.ToString(), style);
        if (width == 2) row[current.X + 1] = new("", style);
        if (current.X + width >= Columns)
        {
            current.X = Columns - 1;
            wrapPending = true;
        }
        else current.X += width;
    }

    private static bool IsWide(int value) => value is >= 0x1100 and <= 0x115f or >= 0x2e80 and <= 0xa4cf or >= 0xac00 and <= 0xd7a3
        or >= 0xf900 and <= 0xfaff or >= 0xff01 and <= 0xff60 or >= 0x1f300 and <= 0x1faff or >= 0x20000 and <= 0x3fffd;

    private void Csi(char command, string text)
    {
        var extended = text.StartsWith('?');
        var parts = (extended ? text[1..] : text).Split(';');
        var p = Array.ConvertAll(parts, part => int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? Math.Min(n, 32767) : 0);
        int Arg(int i, int defaultValue = 1) => i < p.Length && p[i] > 0 ? p[i] : defaultValue;
        var count = Arg(0);
        if (extended)
        {
            if (command is 'h' or 'l')
            {
                var on = command == 'h';
                foreach (var mode in p)
                {
                    switch (mode)
                    {
                        case 1: ApplicationCursor = on; break;
                        case 25: CursorVisible = on; break;
                        case 47: case 1047: case 1049: Alternate(on); break;
                        case 2004: BracketedPaste = on; break;
                    }
                }
            }
            return;
        }
        switch (command)
        {
            case 'A': Move(X, Y - count); break;
            case 'B': case 'e': Move(X, Y + count); break;
            case 'C': case 'a': Move(X + count, Y); break;
            case 'D': Move(X - count, Y); break;
            case 'E': Move(0, Y + count); break;
            case 'F': Move(0, Y - count); break;
            case 'G': case '\u0060': Move(count - 1, Y); break;
            case 'd': Move(X, count - 1); break;
            case 'H': case 'f': Move(Arg(1) - 1, count - 1); break;
            case 'm': SetStyle(p); break;
            case 'J': EraseDisplay(p[0]); break;
            case 'K':
                if (p[0] == 2) Clear(Y, 0, Columns);
                else if (p[0] == 1) Clear(Y, 0, X + 1);
                else Clear(Y, X, Columns - X);
                break;
            case 'X': Clear(Y, X, Math.Min(count, Columns - X)); break;
            case 'L': if (Y >= regionTop && Y <= regionBottom) Scroll(Y, regionBottom, -count, false); break;
            case 'M': if (Y >= regionTop && Y <= regionBottom) Scroll(Y, regionBottom, count, false); break;
            case 'S': Scroll(regionTop, regionBottom, count, false); break;
            case 'T': Scroll(regionTop, regionBottom, -count, false); break;
            case 'P': Shift(count, false); break;
            case '@': Shift(count, true); break;
            case 'r':
                var bottom = Math.Min(Rows, Arg(1, Rows)) - 1;
                if (count - 1 < bottom)
                {
                    regionTop = count - 1;
                    regionBottom = bottom;
                    Move(0, 0);
                }
                break;
            case 's': SaveCursor(); break;
            case 'u': RestoreCursor(); break;
            case 'n':
                if (p[0] == 6) Reply?.Invoke($"\u001b[{Y + 1};{X + 1}R");
                else if (p[0] == 5) Reply?.Invoke("\u001b[0n");
                break;
            case 'c': if (!text.StartsWith('>')) Reply?.Invoke("\u001b[?1;2c"); break;
        }
    }

    private void Index()
    {
        wrapPending = false;
        if (Y == regionBottom) Scroll(regionTop, regionBottom, 1, true);
        else current.Y = Math.Min(Y + 1, Rows - 1);
    }

    private void ReverseIndex()
    {
        wrapPending = false;
        if (Y == regionTop) Scroll(regionTop, regionBottom, -1, false);
        else current.Y = Math.Max(Y - 1, 0);
    }

    private void Scroll(int top, int bottom, int delta, bool record)
    {
        var span = bottom - top + 1;
        var step = Math.Min(Math.Abs(delta), span);
        var lines = current.Lines;
        if (delta > 0)
        {
            if (record && top == 0 && bottom == Rows - 1 && primary is null)
                for (var line = 0; line < step; line++) Remember(lines[line]);
            Array.Copy(lines, top + step, lines, top, span - step);
            for (var line = bottom - step + 1; line <= bottom; line++) lines[line] = NewLine(Columns, style);
        }
        else
        {
            Array.Copy(lines, top, lines, top + step, span - step);
            for (var line = top; line < top + step; line++) lines[line] = NewLine(Columns, style);
        }
    }

    private void Remember(TerminalCell[] line)
    {
        history.Add(line);
        if (history.Count > HistoryLimit + 250) history.RemoveRange(0, 250);
    }

    private void Move(int x, int y)
    {
        current.X = Math.Clamp(x, 0, Columns - 1);
        current.Y = Math.Clamp(y, 0, Rows - 1);
        wrapPending = false;
    }

    private void SaveCursor() => (current.SavedX, current.SavedY, current.SavedStyle) = (X, Y, style);

    private void RestoreCursor()
    {
        Move(current.SavedX, current.SavedY);
        style = current.SavedStyle;
    }

    private void Alternate(bool enable)
    {
        if (enable && primary is null)
        {
            SaveCursor();
            primary = current;
            current = new Screen(Columns, Rows);
        }
        else if (!enable && primary is not null)
        {
            current = primary;
            primary = null;
            RestoreCursor();
        }
        regionTop = 0;
        regionBottom = Rows - 1;
        wrapPending = false;
    }

    private void Reset()
    {
        style = TextStyle.Default;
        primary = null;
        current = new Screen(Columns, Rows);
        regionTop = 0;
        regionBottom = Rows - 1;
        ApplicationCursor = BracketedPaste = wrapPending = false;
        CursorVisible = true;
    }

    private void EraseDisplay(int mode)
    {
        if (mode == 3) { history.Clear(); return; }
        if (mode == 2)
            for (var row = 0; row < Rows; row++) Clear(row, 0, Columns);
        else if (mode == 1)
        {
            for (var row = 0; row < Y; row++) Clear(row, 0, Columns);
            Clear(Y, 0, X + 1);
        }
        else
        {
            Clear(Y, X, Columns - X);
            for (var row = Y + 1; row < Rows; row++) Clear(row, 0, Columns);
        }
    }

    private void Shift(int count, bool insert)
    {
        var line = current.Lines[Y];
        count = Math.Min(count, Columns - X);
        if (insert)
        {
            Array.Copy(line, X, line, X + count, Columns - X - count);
            Clear(Y, X, count);
        }
        else
        {
            Array.Copy(line, X + count, line, X, Columns - X - count);
            Clear(Y, Columns - count, count);
        }
    }

    private void Clear(int row, int column, int length) => Array.Fill(current.Lines[row], new TerminalCell(null, style), column, length);
    private static TerminalCell[] NewLine(int columns, TextStyle style)
    {
        var line = new TerminalCell[columns];
        Array.Fill(line, new TerminalCell(null, style));
        return line;
    }

    private void SetStyle(int[] values)
    {
        for (var i = 0; i < values.Length; i++)
        {
            var n = values[i];
            switch (n)
            {
                case 0: style = TextStyle.Default; break;
                case 1: style = style with { Bold = true }; break;
                case 22: style = style with { Bold = false }; break;
                case 7: case 27: style = style with { Reverse = n == 7 }; break;
                case >= 30 and <= 37: style = style with { Foreground = n - 30 }; break;
                case >= 40 and <= 47: style = style with { Background = n - 40 }; break;
                case >= 90 and <= 97: style = style with { Foreground = n - 82 }; break;
                case >= 100 and <= 107: style = style with { Background = n - 92 }; break;
                case 39: style = style with { Foreground = -1 }; break;
                case 49: style = style with { Background = -1 }; break;
                case 38: case 48:
                    if (i + 2 >= values.Length) break;
                    var mode = values[++i];
                    var color = -1;
                    if (mode == 5) color = Math.Min(values[++i], 255);
                    else if (mode == 2 && i + 3 < values.Length)
                    {
                        color = 0x1000000 | (Math.Min(values[i + 1], 255) << 16) | (Math.Min(values[i + 2], 255) << 8) | Math.Min(values[i + 3], 255);
                        i += 3;
                    }
                    if (color >= 0) style = n == 38 ? style with { Foreground = color } : style with { Background = color };
                    break;
            }
        }
    }

    private sealed class Screen(int columns, int rows)
    {
        public int X, Y, SavedX, SavedY;
        public TextStyle SavedStyle = TextStyle.Default;
        public TerminalCell[][] Lines = Enumerable.Range(0, rows).Select(_ => NewLine(columns, TextStyle.Default)).ToArray();
    }

    private enum State { Normal, Escape, Csi, IgnoreCsi, String, StringEscape, IgnoreNext }
}
