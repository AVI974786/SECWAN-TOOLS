using System;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using System.Windows.Forms.Integration;

namespace NodePilot.App;

internal sealed class RdpSession : IDisposable
{
    internal static readonly Guid ClientClass = new("A0C63C30-F08D-4AB4-907C-34905D770C7D");
    private readonly RdpControl control = new();
    private readonly WindowsFormsHost host = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer displayTimer = new() { Interval = TimeSpan.FromMilliseconds(420) };
    private readonly Action<string> report;
    private readonly Action<Exception> failure;
    private readonly RemoteProfile profile;
    private bool started;
    private int previous = -1;
    private int initialIdleTicks;
    private object? client;
    private bool dynamicDisplay = true;
    private (uint Width, uint Height) desktopSize;

    public RdpSession(RemoteProfile profile, Action<string> report, Action<Exception> failure)
    {
        this.profile = profile;
        this.report = report;
        this.failure = failure;
        host.Child = control;
        host.IsVisibleChanged += (_, _) =>
        {
            if (!host.IsVisible || started) return;
            started = true;
            _ = host.Dispatcher.InvokeAsync(Start, DispatcherPriority.Loaded);
        };
        timer.Tick += (_, _) => Observe();
        displayTimer.Tick += (_, _) => { displayTimer.Stop(); ResizeDesktop(); };
        host.SizeChanged += (_, _) => QueueDisplayResize();
    }

    public FrameworkElement Surface => host;

    private void Start()
    {
        if (disposed) return;
        try
        {
            _ = control.Handle;
            client = control.Client ?? throw new InvalidOperationException("Le contrôle RDP Windows est indisponible.");
            desktopSize = ViewportSize();
            Configure(client, profile, (int)desktopSize.Width, (int)desktopSize.Height);
            Invoke(client, "Connect");
            report("Connexion RDP en cours…");
            timer.Start();
            host.Focus();
        }
        catch (Exception error) when (IsComponentError(error))
        {
            failure(error is TargetInvocationException { InnerException: { } inner } ? inner : error);
        }
    }

    internal static void Configure(object client, RemoteProfile profile, int width, int height)
    {
        Set(client, "Server", profile.Host);
        var account = profile.User.Split('\\', 2);
        if (account.Length == 2) Set(client, "Domain", account[0]);
        Set(client, "UserName", account[^1]);
        Set(client, "ColorDepth", 32);
        Set(client, "DesktopWidth", Math.Clamp(width, 640, 3840));
        Set(client, "DesktopHeight", Math.Clamp(height, 480, 2160));
        var settings = Get(client, "AdvancedSettings9") ?? throw new InvalidOperationException("Paramètres de la session RDP indisponibles.");
        Set(settings, "RDPPort", profile.Port);
        Set(settings, "EnableCredSspSupport", true);
        Set(settings, "AuthenticationLevel", 2);
        Set(settings, "SmartSizing", true);
        Set(settings, "RedirectClipboard", false);
        Set(settings, "RedirectDrives", false);
        Set(settings, "RedirectPrinters", false);
        Set(settings, "RedirectSmartCards", false);
        TrySet(settings, "EnableAutoReconnect", true);
        if (profile.Route.Length > 0)
        {
            var gateway = Get(client, "TransportSettings") ?? throw new InvalidOperationException("Passerelle RDP indisponible.");
            Set(gateway, "GatewayHostname", profile.Route);
            Set(gateway, "GatewayUsageMethod", 1);
            Set(gateway, "GatewayProfileUsageMethod", 1);
        }
    }

    private void Observe()
    {
        if (client is null) return;
        try
        {
            var current = Convert.ToInt32(Get(client, "Connected"), System.Globalization.CultureInfo.InvariantCulture);
            if (current == 0 && previous < 0 && initialIdleTicks++ < 6) return;
            if (current == previous) return;
            previous = current;
            report(current switch { 1 => "Bureau distant connecté", 2 => "Connexion RDP en cours…", _ => "Session RDP terminée" });
            if (current == 0) timer.Stop();
            if (current == 1) QueueDisplayResize();
        }
        catch (Exception error) when (IsComponentError(error))
        {
            timer.Stop();
            failure(error);
        }
    }

    private (uint Width, uint Height) ViewportSize()
    {
        var dpi = VisualTreeHelper.GetDpi(host);
        return ((uint)Math.Clamp((int)(host.ActualWidth * dpi.DpiScaleX), 640, 3840),
            (uint)Math.Clamp((int)(host.ActualHeight * dpi.DpiScaleY), 480, 2160));
    }

    private void QueueDisplayResize()
    {
        if (previous != 1 || !dynamicDisplay || !host.IsVisible) return;
        displayTimer.Stop();
        displayTimer.Start();
    }

    private void ResizeDesktop()
    {
        if (client is null || previous != 1 || !host.IsVisible || !dynamicDisplay) return;
        var size = ViewportSize();
        if (size == desktopSize) return;
        try
        {
            var physicalWidth = (uint)Math.Max(10, Math.Round(host.ActualWidth * 25.4 / 96));
            var physicalHeight = (uint)Math.Max(10, Math.Round(host.ActualHeight * 25.4 / 96));
            _ = Call(client, "UpdateSessionDisplaySettings", BindingFlags.InvokeMethod,
                [size.Width, size.Height, physicalWidth, physicalHeight, 0u, 100u, 100u]);
            desktopSize = size;
        }
        catch (Exception error) when (IsComponentError(error)) { dynamicDisplay = false; }
    }

    private bool disposed;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Stop();
        displayTimer.Stop();
        if (client is not null)
        {
            try { Invoke(client, "Disconnect"); }
            catch (Exception error) when (IsComponentError(error)) { }
            client = null;
        }
        host.Dispose();
    }

    private static bool IsComponentError(Exception error) => error is COMException or InvalidOperationException or
        Win32Exception or TargetInvocationException or MissingMemberException or ArgumentException or Forms.AxHost.InvalidActiveXStateException;

    internal static object? Get(object instance, string name) => Call(instance, name, BindingFlags.GetProperty, null);
    private static void Set(object instance, string name, object value) => _ = Call(instance, name, BindingFlags.SetProperty, [value]);
    private static void Invoke(object instance, string name) => _ = Call(instance, name, BindingFlags.InvokeMethod, null);
    private static object? Call(object instance, string name, BindingFlags flags, object?[]? args) =>
        instance.GetType().InvokeMember(name, flags | BindingFlags.Public | BindingFlags.Instance, null, instance, args,
            System.Globalization.CultureInfo.InvariantCulture);

    private static void TrySet(object instance, string name, object value)
    {
        try { Set(instance, name, value); }
        catch (Exception error) when (IsComponentError(error)) { }
    }

    internal sealed class RdpControl() : Forms.AxHost(ClientClass.ToString("D"))
    {
        public object? Client => GetOcx();
    }
}
