using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NodePilot.App;

internal static class BrandMark
{
    public static BitmapSource Draw(int size)
    {
        var visual = new DrawingVisual();
        using (var ctx = visual.RenderOpen())
        {
            var ink = new SolidColorBrush(Color.FromRgb(32, 26, 25));
            ctx.PushTransform(new ScaleTransform(size / 32.0, size / 32.0));
            ctx.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(245, 187, 137)), null, new Rect(0, 0, 32, 32), 7, 7);
            var stroke = new Pen(ink, 2.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            ctx.DrawGeometry(null, stroke, Geometry.Parse("M 8,24 L 8,9 L 20,23 L 20,14"));
            ctx.DrawGeometry(ink, null, Geometry.Parse("M 15,10 L 25,5 L 24,16 L 20,12 Z"));
            ctx.Pop();
        }
        var result = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        result.Render(visual);
        result.Freeze();
        return result;
    }

    public static void WriteIcon(string path)
    {
        int[] sizes = [16, 24, 32, 48, 64, 128, 256];
        var data = Array.ConvertAll(sizes, size =>
        {
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(Draw(size)));
            using var stream = new MemoryStream();
            png.Save(stream);
            return stream.ToArray();
        });
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)sizes.Length);
        var offset = 6 + 16 * sizes.Length;
        for (var i = 0; i < sizes.Length; i++)
        {
            var edge = (byte)(sizes[i] % 256);
            writer.Write(edge);
            writer.Write(edge);
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(data[i].Length);
            writer.Write(offset);
            offset += data[i].Length;
        }
        foreach (var frame in data) writer.Write(frame);
    }
}
