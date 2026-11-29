using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NodePilot.App;

internal sealed class VncScreen : Border
{
    private readonly Image image = new() { Stretch = Stretch.Uniform };
    private readonly ScrollViewer viewport;
    private readonly Dictionary<Key, ConsoleKey> down = [];
    public ConsoleLayout Layout { get; private set; }
    public int Zoom { get; private set; }
    private WriteableBitmap? bitmap;
    private GraphicalConsole? console;
    private byte buttons;
    private ushort x;
    private ushort y;
    private long lastMotion;
    private int wheel;

    public VncScreen()
    {
        Focusable = true;
        ClipToBounds = true;
        Background = Brushes.Black;
        viewport = new ScrollViewer
        {
            Content = image,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        Child = viewport;
        ApplyZoom();
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.Linear);
        System.Windows.Automation.AutomationProperties.SetName(this, "Écran de la machine virtuelle");
    }

    public void Frame(GraphicalConsole connection, int width, int height, byte[] pixels)
    {
        console = connection;
        if (bitmap is null || bitmap.PixelWidth != width || bitmap.PixelHeight != height)
        {
            bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
            image.Source = bitmap;
            ApplyZoom();
        }
        bitmap.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
    }

    public void SetZoom(int percent)
    {
        if (Zoom == percent) return;
        Zoom = percent;
        ApplyZoom();
        viewport.ScrollToHome();
    }

    private void ApplyZoom()
    {
        viewport.HorizontalScrollBarVisibility = viewport.VerticalScrollBarVisibility =
            Zoom == 0 ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        viewport.HorizontalContentAlignment = Zoom == 0 ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        viewport.VerticalContentAlignment = Zoom == 0 ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        if (Zoom == 0 || bitmap is null)
        {
            image.Width = image.Height = double.NaN;
            image.HorizontalAlignment = HorizontalAlignment.Stretch;
            image.VerticalAlignment = VerticalAlignment.Stretch;
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.Linear);
            return;
        }
        var dpi = VisualTreeHelper.GetDpi(this);
        image.Width = bitmap.PixelWidth * Zoom / 100d / dpi.DpiScaleX;
        image.Height = bitmap.PixelHeight * Zoom / 100d / dpi.DpiScaleY;
        image.HorizontalAlignment = HorizontalAlignment.Center;
        image.VerticalAlignment = VerticalAlignment.Center;
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        ApplyZoom();
    }

    public void Disconnect()
    {
        console = null;
        ReleaseInput();
    }

    public void SetLayout(ConsoleLayout layout)
    {
        if (Layout == layout) return;
        ReleaseInput();
        Layout = layout;
    }

    public void SendSecureAttention()
    {
        if (console is not { } connection) return;
        ConsoleKey[] keys = [new(0xffe3, 0x1d), new(0xffe9, 0x38), new(0xffff, 0xd3)];
        foreach (var key in keys) connection.Key(key.Symbol, true, key.Scan);
        for (var i = keys.Length - 1; i >= 0; i--) connection.Key(keys[i].Symbol, false, keys[i].Scan);
        Focus();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (console is not { } client) return;
        var key = InputKey(e);
        if (!down.TryGetValue(key, out var translated))
        {
            translated = ConsoleKeyboard.Translate(key, Layout, client.SupportsScanCodes);
            if (translated.Symbol == 0 && translated.Scan == 0) return;
            down[key] = translated;
        }
        Press(client, translated);
        e.Handled = true;
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        if (!down.Remove(InputKey(e), out var translated)) return;
        console?.Key(translated.Symbol, false, translated.Scan);
        e.Handled = true;
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        ReleaseInput();
        base.OnLostKeyboardFocus(e);
    }

    private void ReleaseInput()
    {
        foreach (var key in down.Values) console?.Key(key.Symbol, false, key.Scan);
        down.Clear();
        if (buttons != 0) console?.Pointer(0, x, y);
        buttons = 0;
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    private static Key InputKey(KeyEventArgs e) => e.Key switch
    {
        Key.System => e.SystemKey,
        Key.DeadCharProcessed => e.DeadCharProcessedKey,
        _ => e.Key
    };

    private void Press(GraphicalConsole client, ConsoleKey key)
    {
        var left = down.ContainsKey(Key.LeftShift);
        var right = down.ContainsKey(Key.RightShift);
        var altGr = down.ContainsKey(Key.RightAlt);
        var injectShift = key.Shift == true && !left && !right;
        var releaseShift = key.Shift == false && (left || right);
        var altChange = key.AltGr is { } alt && alt != altGr;
        if (injectShift || (releaseShift && left)) client.Key(0xffe1, injectShift, 0x2a);
        if (releaseShift && right) client.Key(0xffe2, false, 0x36);
        if (altChange) client.Key(0xffea, !altGr, 0xb8);
        client.Key(key.Symbol, true, key.Scan);
        if (altChange) client.Key(0xffea, altGr, 0xb8);
        if (releaseShift && right) client.Key(0xffe2, true, 0x36);
        if (injectShift || (releaseShift && left)) client.Key(0xffe1, !injectShift, 0x2a);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (!Position(e, false) || Button(e.ChangedButton) is not { } button) return;
        Focus();
        CaptureMouse();
        buttons |= button;
        console?.Pointer(buttons, x, y);
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (Button(e.ChangedButton) is not { } button || (buttons & button) == 0) return;
        Position(e, true);
        buttons &= (byte)~button;
        console?.Pointer(buttons, x, y);
        if (buttons == 0) ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (buttons != 0) console?.Pointer(0, x, y);
        buttons = 0;
        base.OnLostMouseCapture(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var now = Environment.TickCount64;
        if (now - lastMotion < 16 || !Position(e, IsMouseCaptured)) return;
        lastMotion = now;
        console?.Pointer(buttons, x, y);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (!Position(e, false)) return;
        wheel = Math.Clamp(wheel + e.Delta, -1200, 1200);
        while (Math.Abs(wheel) >= 120)
        {
            console?.Pointer((byte)(buttons | (wheel > 0 ? 8 : 16)), x, y);
            console?.Pointer(buttons, x, y);
            wheel -= Math.Sign(wheel) * 120;
        }
        e.Handled = true;
    }

    private bool Position(MouseEventArgs e, bool clamp)
    {
        if (console is null || bitmap is null || image.ActualWidth <= 0 || image.ActualHeight <= 0) return false;
        var position = e.GetPosition(image);
        var scale = Math.Min(image.ActualWidth / bitmap.PixelWidth, image.ActualHeight / bitmap.PixelHeight);
        var left = (image.ActualWidth - scale * bitmap.PixelWidth) / 2;
        var top = (image.ActualHeight - scale * bitmap.PixelHeight) / 2;
        var column = (position.X - left) / scale;
        var row = (position.Y - top) / scale;
        if (!clamp && (column < 0 || row < 0 || column >= bitmap.PixelWidth || row >= bitmap.PixelHeight)) return false;
        x = (ushort)Math.Clamp((int)column, 0, bitmap.PixelWidth - 1);
        y = (ushort)Math.Clamp((int)row, 0, bitmap.PixelHeight - 1);
        return true;
    }

    private static byte? Button(MouseButton button) => button switch
    {
        MouseButton.Left => 1, MouseButton.Middle => 2, MouseButton.Right => 4, _ => null
    };

}
