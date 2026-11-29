using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NodePilot.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application();
        if (args is ["--write-icon", var iconPath])
        {
            BrandMark.WriteIcon(iconPath);
            return 0;
        }
        if (args is ["--ui-smoke", var pngPath])
        {
            var dashboard = new Dashboard();
            dashboard.VerifyReleaseUi();
            Capture((FrameworkElement)dashboard.Content, 1320, 740, Path.ChangeExtension(pngPath, "welcome.png"));
            dashboard.VerifyDemo();
            Capture((FrameworkElement)dashboard.Content, 1320, 740, pngPath);
            dashboard.VerifyDemoRemoval();
            var form = dashboard.VerifyHostManagement(Path.GetFullPath(pngPath) + $".{Guid.NewGuid():N}.hosts-check.json");
            Capture(form, 584, 620, Path.ChangeExtension(pngPath, "hosts.png"));
            dashboard.VerifyRemoteWorkspace(Path.GetFullPath(pngPath) + $".{Guid.NewGuid():N}.remote-check.json");
            Capture((FrameworkElement)dashboard.Content, 1320, 740, Path.ChangeExtension(pngPath, "connections.png"));
            var importer = dashboard.VerifyImportSources(Path.GetFullPath(pngPath) + $".{Guid.NewGuid():N}");
            Capture(importer, 864, 565, Path.ChangeExtension(pngPath, "import.png"));
            dashboard.VerifySessions();
            System.Threading.Tasks.Task.Run(ConsoleChecks.VerifyAsync).GetAwaiter().GetResult();
            System.Threading.Tasks.Task.Run(ReleaseChecks.VerifyAsync).GetAwaiter().GetResult();
            Capture((FrameworkElement)dashboard.Content, 1320, 740, Path.ChangeExtension(pngPath, "sessions.png"));
            return 0;
        }
        return app.Run(new Dashboard(HostProfileStore.ForCurrentUser(), RemoteProfileStore.ForCurrentUser()));
    }

    private static void Capture(FrameworkElement root, int width, int height, string path)
    {
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
