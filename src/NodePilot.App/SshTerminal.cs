using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls;

namespace NodePilot.App;

internal sealed class SshTerminal : FrameworkElement
{
    private const int MarginSize = 12;
    private const double DefaultFontSize = 14;
    private static readonly Typeface Normal = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface Bold = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Brush Back = Paint(0x0A1118);
    private static readonly Brush Front = Paint(0xD9E7EF);
    private static readonly Brush CursorInk = Paint(0xF5BB89);
    private static readonly Brush Selection = Paint(0x30495A);
    private static readonly int[] Colors =
        [0x17232E, 0xF18D91, 0x8FD7AF, 0xECC38D, 0x8EB8EB, 0xC7A0EB, 0x89C9CC, 0xCDDBE5,
         0x62778B, 0xFFA4A8, 0xA4E9BE, 0xFFE2A8, 0xAFD0FF, 0xDFC2FF, 0xA8E5E7, 0xF6FAFF];
    private readonly Dictionary<int, Brush> colorCache = [];
    private double cellWidth;
    private double rowHeight;
    public double FontSize { get; private set; } = DefaultFontSize;
    private (int X, int Y)? selectionStart;
    private (int X, int Y)? selectionEnd;
    private int scrollOffset;

    public SshTerminal()
    {
        Focusable = true;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        System.Windows.Automation.AutomationProperties.SetName(this, "Terminal SSH");
        Buffer = new TerminalBuffer(90, 24);
        Buffer.Reply = text => Send?.Invoke(text);
        MeasureFont();
        SizeChanged += (_, _) => Fit();
        GotKeyboardFocus += (_, _) => InvalidateVisual();
        LostKeyboardFocus += (_, _) => InvalidateVisual();

        var menu = new ContextMenu();
        var copy = new MenuItem { Header = "Copier la sélection ou la page", InputGestureText = "Ctrl+Maj+C" };
        copy.Click += (_, _) => Copy();
        var paste = new MenuItem { Header = "Coller dans le terminal", InputGestureText = "Ctrl+Maj+V" };
        paste.Click += (_, _) => Paste();
        menu.Items.Add(copy);
        menu.Items.Add(paste);
        ContextMenu = menu;
    }

    public TerminalBuffer Buffer { get; }
    public Action<string>? Send { get; set; }
    public Action<int, int>? TerminalResized { get; set; }

    public void Zoom(int steps)
    {
        var size = steps == 0 ? DefaultFontSize : Math.Clamp(FontSize + steps, 9, 28);
        if (size == FontSize) return;
        FontSize = size;
        MeasureFont();
        Fit();
        InvalidateVisual();
    }

    private void MeasureFont()
    {
        var glyph = Format("M", Normal, Front);
        cellWidth = glyph.WidthIncludingTrailingWhitespace;
        rowHeight = Math.Ceiling(glyph.Height) + 2;
    }

    public void Append(string text)
    {
        var oldHistory = Buffer.History;
        Buffer.Append(text);
        if (scrollOffset > 0) scrollOffset = Math.Clamp(scrollOffset + Buffer.History - oldHistory, 0, Buffer.History);
        InvalidateVisual();
    }

    public void Fit()
    {
        if (ActualWidth < MarginSize * 2 || ActualHeight < MarginSize * 2) return;
        var cols = Math.Clamp((int)((ActualWidth - MarginSize * 2) / cellWidth), 16, 300);
        var rows = Math.Clamp((int)((ActualHeight - MarginSize * 2) / rowHeight), 4, 130);
        if (cols == Buffer.Columns && rows == Buffer.Rows) return;
        Buffer.Resize(cols, rows);
        scrollOffset = Math.Min(scrollOffset, Buffer.History);
        selectionStart = selectionEnd = null;
        TerminalResized?.Invoke(cols, rows);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        context.DrawRectangle(Back, null, new Rect(RenderSize));
        var (from, to) = SelectionRange();
        for (var row = 0; row < Buffer.Rows; row++)
        {
            var line = Buffer.LineAt(row, scrollOffset);
            var limit = Math.Min(line.Length, Buffer.Columns);
            var y = MarginSize + row * rowHeight;
            for (var i = 0; i < limit;)
            {
                var first = i;
                var style = line[i].Style;
                var selected = row * Buffer.Columns + i >= from && row * Buffer.Columns + i <= to;
                var span = new StringBuilder();
                var single = line[i].Glyph is { Length: not 1 };
                do
                {
                    var glyph = line[i].Glyph;
                    span.Append(glyph ?? " ");
                    i++;
                } while (i < limit && !single && (line[i].Glyph is null || line[i].Glyph?.Length == 1) &&
                    line[i].Style == style && (row * Buffer.Columns + i >= from && row * Buffer.Columns + i <= to) == selected);
                var x = MarginSize + first * cellWidth;
                var front = Resolve(style.Foreground, Front);
                var back = Resolve(style.Background, Back);
                if (style.Reverse) (front, back) = (back, front);
                if (selected || !ReferenceEquals(back, Back))
                    context.DrawRectangle(selected ? Selection : back, null, new Rect(x, y, cellWidth * (i - first), rowHeight));
                if (!string.IsNullOrWhiteSpace(span.ToString()))
                    context.DrawText(Format(span.ToString(), style.Bold ? Bold : Normal, front), new Point(x, y));
            }
        }

        if (scrollOffset == 0 && Buffer.CursorVisible && IsKeyboardFocused && Send is not null)
        {
            var x = MarginSize + Buffer.X * cellWidth;
            var y = MarginSize + Buffer.Y * rowHeight;
            context.DrawRectangle(CursorInk, null, new Rect(x, y + rowHeight - 2, cellWidth, 2));
        }
        if (scrollOffset > 0)
            context.DrawText(Format($"Historique · {scrollOffset}", Bold, CursorInk), new Point(MarginSize, Math.Max(0, ActualHeight - rowHeight)));
    }

    private FormattedText Format(string text, Typeface type, Brush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, type, FontSize, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private Brush Resolve(int code, Brush fallback)
    {
        if (code < 0) return fallback;
        if (colorCache.TryGetValue(code, out var brush)) return brush;
        int value;
        if (code >= 0x1000000) value = code & 0xffffff;
        else if (code < Colors.Length) value = Colors[code];
        else if (code < 232)
        {
            var index = code - 16;
            static int Level(int n) => n == 0 ? 0 : 55 + n * 40;
            value = (Level(index / 36) << 16) | (Level(index / 6 % 6) << 8) | Level(index % 6);
        }
        else value = (8 + (code - 232) * 10) * 0x010101;
        if (colorCache.Count >= 512) colorCache.Clear();
        return colorCache[code] = Paint(value);
    }

    private static Brush Paint(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        if (e.Text.Length == 0) return;
        Write(e.Text);
        e.Handled = true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key is Key.C or Key.V)
        {
            if (e.Key == Key.C) Copy();
            else Paste();
            e.Handled = true;
            return;
        }
        if (modifiers == ModifierKeys.Shift && e.Key is Key.PageUp or Key.PageDown)
        {
            Scroll(e.Key == Key.PageUp ? Buffer.Rows - 1 : -Buffer.Rows + 1);
            e.Handled = true;
            return;
        }
        var prefix = Buffer.ApplicationCursor ? "\u001bO" : "\u001b[";
        var k = e.Key == Key.System ? e.SystemKey : e.Key;
        string? sequence = k switch
        {
            Key.Return => "\r", Key.Escape => "\u001b", Key.Tab when modifiers == ModifierKeys.Shift => "\u001b[Z",
            Key.Tab => "\t", Key.Back => "\u007f",
            Key.Up => prefix + "A", Key.Down => prefix + "B", Key.Right => prefix + "C", Key.Left => prefix + "D",
            Key.Home => "\u001b[H", Key.End => "\u001b[F", Key.PageUp => "\u001b[5~", Key.PageDown => "\u001b[6~",
            Key.Insert => "\u001b[2~", Key.Delete => "\u001b[3~",
            >= Key.F1 and <= Key.F4 => "\u001bO" + (char)('P' + k - Key.F1),
            >= Key.F5 and <= Key.F12 => "\u001b[" + new[] { 15, 17, 18, 19, 20, 21, 23, 24 }[k - Key.F5] + "~",
            >= Key.A and <= Key.Z when modifiers == ModifierKeys.Control => ((char)(1 + k - Key.A)).ToString(),
            >= Key.A and <= Key.Z when modifiers == ModifierKeys.Alt => "\u001b" + (char)('a' + k - Key.A),
            _ => null
        };
        if (sequence is null) return;
        Write(sequence);
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control) Zoom(Math.Sign(e.Delta));
        else Scroll(Math.Sign(e.Delta) * 3);
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        selectionStart = selectionEnd = Position(e.GetPosition(this));
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured) return;
        selectionEnd = Position(e.GetPosition(this));
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (selectionStart == selectionEnd) selectionStart = selectionEnd = null;
        ReleaseMouseCapture();
        InvalidateVisual();
    }

    private (int, int) Position(Point point) => (Math.Clamp((int)((point.X - MarginSize) / cellWidth), 0, Buffer.Columns - 1),
        Math.Clamp((int)((point.Y - MarginSize) / rowHeight), 0, Buffer.Rows - 1));

    private (int, int) SelectionRange()
    {
        if (selectionStart is not { } start || selectionEnd is not { } end) return (-2, -1);
        var a = start.Y * Buffer.Columns + start.X;
        var b = end.Y * Buffer.Columns + end.X;
        return (Math.Min(a, b), Math.Max(a, b));
    }

    private void Scroll(int delta)
    {
        scrollOffset = Math.Clamp(scrollOffset + delta, 0, Buffer.History);
        selectionStart = selectionEnd = null;
        InvalidateVisual();
    }

    private void Write(string sequence)
    {
        if (scrollOffset != 0) Scroll(-scrollOffset);
        Send?.Invoke(sequence);
    }

    public void Copy()
    {
        try
        {
            if (selectionStart is null)
            {
                var page = Buffer.PageText(scrollOffset).TrimEnd();
                if (page.Length != 0) Clipboard.SetText(page);
                return;
            }
            var (from, to) = SelectionRange();
            var lines = new List<string>();
            for (var row = from / Buffer.Columns; row <= to / Buffer.Columns; row++)
            {
                var start = Math.Max(0, from - row * Buffer.Columns);
                var end = Math.Min(Buffer.Columns - 1, to - row * Buffer.Columns);
                var line = Buffer.LineAt(row, scrollOffset);
                lines.Add(string.Concat(line.Skip(start).Take(end - start + 1).Select(cell => cell.Glyph ?? " ")).TrimEnd());
            }
            if (lines.Count != 0) Clipboard.SetText(string.Join(Environment.NewLine, lines));
        }
        catch (System.Runtime.InteropServices.ExternalException) { }
    }

    public void Paste()
    {
        try
        {
            if (Send is null || !Clipboard.ContainsText()) return;
            var raw = Clipboard.GetText();
            if (raw.Length > 32768)
            {
                MessageBox.Show(Window.GetWindow(this), "Le texte à coller dépasse 32 768 caractères.", "Terminal SSH");
                return;
            }
            var text = new string(raw.Where(c => !char.IsControl(c) || c is '\r' or '\n' or '\t').ToArray());
            if (text.Contains('\r') || text.Contains('\n'))
                if (MessageBox.Show(Window.GetWindow(this), "Coller plusieurs lignes dans la session SSH ?", "Terminal SSH",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            text = text.Replace("\r\n", "\r").Replace('\n', '\r');
            if (Buffer.BracketedPaste) text = "\u001b[200~" + text + "\u001b[201~";
            Write(text);
        }
        catch (System.Runtime.InteropServices.ExternalException) { }
    }
}
