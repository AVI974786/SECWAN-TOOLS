using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Input;

namespace NodePilot.App;

internal enum ConsoleLayout { Windows, French, Us, Uk }

internal readonly record struct ConsoleKey(uint Symbol, uint Scan, bool? Shift = null, bool? AltGr = null);

internal static class ConsoleKeyboard
{
    private static readonly Dictionary<uint, ConsoleKey> French = Create(
        (0x02, "&é\"'(-è_çà)=", "1234567890°+", " ~#{[|\u0060\\^@]}"),
        (0x10, "azertyuiop^$", "AZERTYUIOP¨£", "  €       \u0000¤"),
        (0x1e, "qsdfghjklmù²", "QSDFGHJKLM%\u0000", "            "),
        (0x2b, "*", "µ", ""),
        (0x2c, "wxcvbn,;:!", "WXCVBN?./§", ""),
        (0x56, "<", ">", ""));

    private static readonly Dictionary<uint, ConsoleKey> Us = Create(
        (0x02, "1234567890-=", "!@#$%^&*()_+", ""),
        (0x10, "qwertyuiop[]", "QWERTYUIOP{}", ""),
        (0x1e, "asdfghjkl;'\u0060", "ASDFGHJKL:\"~", ""),
        (0x2b, "\\", "|", ""),
        (0x2c, "zxcvbnm,./", "ZXCVBNM<>?", ""));

    private static readonly Dictionary<uint, ConsoleKey> Uk = Create(
        (0x02, "1234567890-=", "!\"£$%^&*()_+", "   €"),
        (0x10, "qwertyuiop[]", "QWERTYUIOP{}", ""),
        (0x1e, "asdfghjkl;'\u0060", "ASDFGHJKL:@¬", ""),
        (0x2b, "#", "~", ""),
        (0x2c, "zxcvbnm,./", "ZXCVBNM<>?", ""),
        (0x56, "\\", "|", ""));

    public static ConsoleKey Translate(Key key, ConsoleLayout layout, bool scanCodes)
    {
        var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        var keyboard = GetKeyboardLayout(0);
        var windowsScan = MapVirtualKeyEx(vk, 4, keyboard);
        var scan = (windowsScan >> 8) switch { 0 => windowsScan, 0xe0 => 0x80U | (windowsScan & 0x7fU), _ => 0U };
        var special = Special(key);
        if (special != 0) return new(special, scan);
        var keys = new byte[256];
        if (vk == 0 || !GetKeyboardState(keys)) return default;
        var altGr = (keys[0xa5] & 0x80) != 0;
        var shortcut = !altGr && ((keys[0x11] | keys[0x12]) & 0x80) != 0;
        if (!altGr)
            foreach (var modifier in new[] { 0x11, 0x12, 0xa2, 0xa3, 0xa4 }) keys[modifier] = 0;
        var chars = new StringBuilder(8);
        var count = ToUnicodeEx(vk, windowsScan & 0xff, keys, chars, chars.Capacity, 4, keyboard);
        if (count == 0 || chars.Length == 0 || !Rune.TryGetRuneAt(chars.ToString(), 0, out var rune))
            return scanCodes ? new(0, scan) : default;
        var symbol = count < 0 ? DeadSymbol(rune.Value) : Symbol(rune.Value);
        return scanCodes ? MapTarget(layout, symbol, scan, (keys[0x14] & 1) != 0, shortcut) : new(symbol, 0);
    }

    internal static ConsoleKey MapTarget(ConsoleLayout layout, uint symbol, uint scan, bool capsLock = false, bool shortcut = false)
    {
        var table = layout switch
        {
            ConsoleLayout.French => French, ConsoleLayout.Us => Us, ConsoleLayout.Uk => Uk, _ => null
        };
        if (layout == ConsoleLayout.French && symbol is 0xfe52 or 0xfe57)
            return new(symbol, 0x1a, symbol == 0xfe57, false);
        if (table is null || !table.TryGetValue(symbol, out var key)) return new(symbol, scan);
        if (shortcut && symbol is >= 'a' and <= 'z' or >= 'A' and <= 'Z')
            return key with { Shift = null, AltGr = null };
        if (capsLock && symbol is >= 'a' and <= 'z' or >= 'A' and <= 'Z')
            return key with { Shift = key.Shift != true };
        return key;
    }

    private static Dictionary<uint, ConsoleKey> Create(params (int Start, string Plain, string Shift, string Alt)[] rows)
    {
        var map = new Dictionary<uint, ConsoleKey>();
        foreach (var (start, plain, shift, alt) in rows)
        {
            Add(plain, false, false);
            Add(shift, true, false);
            Add(alt, false, true);
            void Add(string text, bool shifted, bool altGr)
            {
                for (var i = 0; i < text.Length; i++)
                {
                    var value = text[i];
                    if (value is ' ' or '\0') continue;
                    var symbol = Symbol(value);
                    map.TryAdd(symbol, new(symbol, (uint)(start + i), shifted, altGr));
                }
            }
        }
        return map;
    }

    private static uint Symbol(int value) => value <= 0xff ? (uint)value
        : value == '€' ? 0x20acU : 0x01000000U | (uint)value;

    private static uint DeadSymbol(int value) => value switch
    {
        0x0060 => 0xfe50, 0x00b4 => 0xfe51, 0x005e => 0xfe52, 0x007e => 0xfe53,
        0x00a8 => 0xfe57, 0x00b8 => 0xfe5b, _ => Symbol(value)
    };

    private static uint Special(Key key) => key switch
    {
        >= Key.F1 and <= Key.F24 => 0xffbeU + (uint)(key - Key.F1),
        >= Key.NumPad0 and <= Key.NumPad9 => 0xffb0U + (uint)(key - Key.NumPad0),
        Key.Back => 0xff08, Key.Tab => 0xff09, Key.Return => 0xff0d, Key.Pause => 0xff13, Key.Scroll => 0xff14,
        Key.Escape => 0xff1b, Key.Home => 0xff50, Key.Left => 0xff51, Key.Up => 0xff52, Key.Right => 0xff53,
        Key.Down => 0xff54, Key.PageUp => 0xff55, Key.PageDown => 0xff56, Key.End => 0xff57, Key.PrintScreen => 0xff61,
        Key.Insert => 0xff63, Key.Apps => 0xff67, Key.NumLock => 0xff7f, Key.Multiply => 0xffaa, Key.Add => 0xffab,
        Key.Subtract => 0xffad, Key.Decimal => 0xffae, Key.Divide => 0xffaf, Key.LeftShift => 0xffe1,
        Key.RightShift => 0xffe2, Key.LeftCtrl => 0xffe3, Key.RightCtrl => 0xffe4, Key.CapsLock => 0xffe5,
        Key.LeftAlt => 0xffe9, Key.RightAlt => 0xffea, Key.LWin => 0xffeb, Key.RWin => 0xffec,
        Key.Delete => 0xffff, _ => 0
    };

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetKeyboardState([Out] byte[] keys);
    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyExW")]
    private static extern uint MapVirtualKeyEx(uint key, uint mapType, IntPtr layout);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ToUnicodeEx(uint key, uint scan, byte[] state, StringBuilder buffer, int count, uint flags, IntPtr layout);
}
