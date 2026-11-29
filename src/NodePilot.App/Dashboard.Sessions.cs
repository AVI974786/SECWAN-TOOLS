using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace NodePilot.App;

internal sealed partial class Dashboard
{
    private static readonly (ConsoleLayout Layout, string Label)[] ConsoleLayouts =
        [(ConsoleLayout.Windows, "Disposition Windows"), (ConsoleLayout.French, "Français · AZERTY"),
         (ConsoleLayout.Us, "Anglais US · QWERTY"), (ConsoleLayout.Uk, "Anglais UK · QWERTY")];
    private readonly ObservableCollection<SessionEntry> sessions = [];
    private bool sessionsVisible;
    private ListBox SessionStrip => Find<ListBox>("SessionStrip");
    private Grid SessionSurfaces => Find<Grid>("SessionSurfaces");
    private ComboBox SessionKeyboard => Find<ComboBox>("SessionKeyboard");

    private void InitializeSessions()
    {
        SessionStrip.ItemsSource = sessions;
        SessionStrip.SelectionChanged += (_, _) => RenderSessions();
        Find<RadioButton>("SessionsTab").Checked += (_, _) => ShowWorkspace(Workspace.Sessions);
        Find<Button>("OpenBook").Click += (_, _) => Find<RadioButton>("RemoteTab").IsChecked = true;
        Find<Button>("SessionQuick").Click += (_, _) => OpenQuickRemote();
        Find<Button>("SessionClose").Click += (_, _) =>
        {
            if (SessionStrip.SelectedItem is SessionEntry item) CloseSession(item);
        };
        Find<Button>("SessionReconnect").Click += (_, _) =>
        {
            if (SessionStrip.SelectedItem is not SessionEntry item || !item.Finished) return;
            try
            {
                if (item.Guest is { } guest) OpenConsoleSession(guest, item);
                else if (item.Profile is { } profile)
                {
                    CreateSession(profile, item, item.Transfer);
                    RecordRemoteLaunch(profile);
                }
            }
            catch (Exception error) when (IsSessionError(error)) { ReportSessionError(error); }
        };
        Find<Button>("SessionExternal").Click += (_, _) =>
        {
            if (SessionStrip.SelectedItem is not SessionEntry { Profile: { } profile } item) return;
            try
            {
                RemoteLaunch.Open(profile, item.Transfer);
                RecordRemoteLaunch(profile);
                ReportRemote($"Client Windows lancé · {profile.Target}");
            }
            catch (Exception error) when (IsSessionError(error)) { ReportSessionError(error); }
        };
        Find<Button>("SessionAttention").Click += (_, _) =>
        {
            if (SessionStrip.SelectedItem is SessionEntry { Content: VncScreen screen }) screen.SendSecureAttention();
        };
        SessionKeyboard.ItemsSource = ConsoleLayouts.Select(choice => choice.Label).ToArray();
        SessionKeyboard.SelectionChanged += (_, _) =>
        {
            if (SessionStrip.SelectedItem is SessionEntry { Content: VncScreen screen } && SessionKeyboard.SelectedIndex >= 0)
                screen.SetLayout(ConsoleLayouts[SessionKeyboard.SelectedIndex].Layout);
        };
        InitializeSessionLayout();
        RenderSessions();
    }

    private void ReportSessionError(Exception error) =>
        MessageBox.Show(this, error.Message, "Session distante", MessageBoxButton.OK, MessageBoxImage.Error);

    private static bool IsSessionError(Exception error) => error is ArgumentException or InvalidOperationException
        or IOException or UnauthorizedAccessException or Win32Exception or COMException or NodePilot.Proxmox.ProxmoxException;

    private void OpenSession(RemoteProfile profile, bool transfer = false)
    {
        var existing = sessions.FirstOrDefault(item => item.Transfer == transfer && item.Profile is { } old && old.Id == profile.Id && old.Target == profile.Target &&
            old.User == profile.User && old.Protocol == profile.Protocol && old.KeyFile == profile.KeyFile && old.Route == profile.Route);
        if (existing is null || existing.Finished) CreateSession(profile, existing, transfer);
        else SelectSession(existing);
    }

    private void CreateSession(RemoteProfile profile, SessionEntry? replace = null, bool transfer = false)
    {
        var entry = new SessionEntry(profile)
        {
            Transfer = transfer,
            State = transfer ? "Ouverture de SFTP…" :
                profile.Protocol == RemoteProtocol.Ssh ? "Ouverture du terminal SSH…" : "Initialisation du bureau distant…"
        };
        if (profile.Protocol == RemoteProtocol.Ssh)
        {
            var command = RemoteLaunch.Create(profile, Environment.SystemDirectory, transfer);
            RemoteLaunch.ValidateDependencies(profile, command);
            if (!transfer) command.ArgumentList.Insert(0, "-tt");
            var terminal = new SshTerminal();
            if (transfer) terminal.Append("SFTP · ls pour lister, get pour télécharger, put pour envoyer, help pour les commandes.\r\n\r\n");
            var pty = PseudoConsole.Start(command, terminal.Buffer.Columns, terminal.Buffer.Rows);
            terminal.Send = text => { _ = pty.Send(text); };
            terminal.TerminalResized = (columns, rows) => pty.Resize(columns, rows);
            entry.Content = terminal;
            entry.DisposeSession = () => { terminal.Send = null; terminal.TerminalResized = null; pty.Dispose(); };
            entry.Begin = () => _ = WatchSshAsync(entry, terminal, pty);
        }
        else
        {
            var rdp = new RdpSession(profile,
                state =>
                {
                    if (entry.Closed) return;
                    entry.State = state;
                    entry.Finished = state == "Session RDP terminée";
                    RenderSessions();
                },
                error =>
                {
                    if (entry.Closed) return;
                    entry.Finished = true;
                    entry.State = "Le bureau distant n’a pas pu démarrer.";
                    var detail = new TextBlock
                    {
                        Text = "Utilise « Ouvrir dans Windows » pour poursuivre dans le client RDP.\n\n" + error.Message,
                        Foreground = NeutralState, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(25),
                        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
                    };
                    if (entry.Content is { } old) SessionSurfaces.Children.Remove(old);
                    rdpDispose(entry);
                    entry.Content = detail;
                    SessionSurfaces.Children.Add(detail);
                    RenderSessions();
                });
            entry.Content = rdp.Surface;
            entry.DisposeSession = rdp.Dispose;
        }

        MountSession(entry, replace);

        static void rdpDispose(SessionEntry item)
        {
            var release = item.DisposeSession;
            item.DisposeSession = null;
            release?.Invoke();
        }
    }

    private void MountSession(SessionEntry entry, SessionEntry? replace)
    {
        var index = replace is null ? sessions.Count : sessions.IndexOf(replace);
        if (replace is not null) CloseSession(replace);
        entry.Content.Visibility = Visibility.Hidden;
        SessionSurfaces.Children.Add(entry.Content);
        sessions.Insert(Math.Clamp(index, 0, sessions.Count), entry);
        SelectSession(entry);
        entry.Begin?.Invoke();
    }

    private async Task WatchSshAsync(SessionEntry entry, SshTerminal terminal, PseudoConsole pty)
    {
        entry.State = entry.Transfer ? "SFTP · Transfert dans le terminal" : "Terminal SSH · authentification et messages dans le terminal";
        RenderSessions();
        try
        {
            await pty.RunAsync(text => Dispatcher.InvokeAsync(() =>
            {
                if (!entry.Closed) terminal.Append(text);
            }, DispatcherPriority.Background).Task);
            if (!entry.Closed) entry.State = entry.Transfer ? "Session SFTP terminée" : "Session SSH terminée";
        }
        catch (Exception error) when (IsSessionError(error))
        {
            if (!entry.Closed) entry.State = $"Terminal interrompu · {error.Message}";
        }
        catch (OperationCanceledException) when (Dispatcher.HasShutdownStarted) { }
        finally
        {
            terminal.Send = null;
            terminal.TerminalResized = null;
            if (!entry.Closed)
            {
                entry.Finished = true;
                RenderSessions();
            }
        }
    }

    private void SelectSession(SessionEntry entry)
    {
        Find<RadioButton>("SessionsTab").IsChecked = true;
        SessionStrip.SelectedItem = entry;
        SessionStrip.ScrollIntoView(entry);
        RenderSessions();
        if (entry.Content is SshTerminal or VncScreen)
        {
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (sessionsVisible && ReferenceEquals(SessionStrip.SelectedItem, entry)) entry.Content.Focus();
            }, DispatcherPriority.Input);
        }
    }

    private void CloseSession(SessionEntry entry)
    {
        var index = sessions.IndexOf(entry);
        if (index < 0) return;
        entry.Closed = true;
        entry.DisposeSession?.Invoke();
        if (entry.Content is { } content) SessionSurfaces.Children.Remove(content);
        sessions.RemoveAt(index);
        if (sessionShutdown) return;
        if (sessions.Count > 0 && SessionStrip.SelectedItem is null)
            SessionStrip.SelectedIndex = Math.Min(index, sessions.Count - 1);
        RenderSessions();
    }

    private bool sessionShutdown;

    private void CloseAllSessions()
    {
        sessionShutdown = true;
        foreach (var entry in sessions.ToArray()) CloseSession(entry);
    }

    private void RenderSessions()
    {
        var current = SessionStrip.SelectedItem as SessionEntry;
        var consoleNotice = Find<Border>("ConsoleNotice");
        consoleNotice.Visibility = current is { Guest: not null, Ready: false } ? Visibility.Visible : Visibility.Collapsed;
        if (consoleNotice.Visibility == Visibility.Visible) Find<TextBlock>("ConsoleNoticeText").Text = current!.State;
        Find<RadioButton>("SessionsTab").Content = sessions.Count == 0 ? "Sessions" : $"Sessions ({sessions.Count})";
        Find<StackPanel>("SessionEmpty").Visibility = current is null ? Visibility.Visible : Visibility.Collapsed;
        Find<Grid>("SessionHeader").Visibility = current is null ? Visibility.Collapsed : Visibility.Visible;
        if (current is not null)
        {
            Find<TextBlock>("SessionTitle").Text = current.Name;
            Find<TextBlock>("SessionState").Text = $"{current.Target} · {current.State}";
            Find<TextBlock>("SessionState").ToolTip = Find<TextBlock>("SessionState").Text;
            Find<Button>("SessionReconnect").IsEnabled = current.Finished;
            Find<Button>("SessionExternal").Visibility = current.Profile is not null ? Visibility.Visible : Visibility.Collapsed;
            var attention = Find<Button>("SessionAttention");
            var graphical = current.Content as VncScreen;
            attention.Visibility = graphical is not null ? Visibility.Visible : Visibility.Collapsed;
            attention.IsEnabled = current.Ready && !current.Finished;
            Find<StackPanel>("ConsoleKeyboardControls").Visibility = attention.Visibility;
            if (graphical is not null) SessionKeyboard.SelectedIndex = Array.FindIndex(ConsoleLayouts, choice => choice.Layout == graphical.Layout);
        }
        RenderSessionLayout(current);
        if (sessionsVisible) RenderWorkspaceStatus();
    }

    private sealed class SessionEntry(RemoteProfile? profile, GuestConsoleTarget? guest = null)
    {
        public RemoteProfile? Profile { get; } = profile;
        public GuestConsoleTarget? Guest { get; } = guest;
        public string Name => Profile?.Name ?? Guest!.Resource.Name;
        public string Protocol => Transfer ? "SFTP" :
            Profile?.ProtocolLabel ?? (Guest!.Resource.Kind == NodePilot.Core.ResourceKind.Qemu ? "Proxmox · VM" : "Proxmox · LXC");
        public string Target => Profile?.Target ?? $"{Guest!.SiteName} / {Guest.Resource.Node} / {Guest.Resource.Id}";
        public string State { get; set; } = "";
        public FrameworkElement Content { get; set; } = null!;
        public Action? DisposeSession { get; set; }
        public Action? Begin { get; set; }
        public bool Finished { get; set; }
        public bool Ready { get; set; }
        public bool Closed { get; set; }
        public bool Transfer { get; init; }
    }

    private enum Workspace { Proxmox, Book, Sessions }
}
