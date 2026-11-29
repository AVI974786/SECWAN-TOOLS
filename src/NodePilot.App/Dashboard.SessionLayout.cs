using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace NodePilot.App;

internal sealed partial class Dashboard
{
    private static readonly int[] ConsoleZoom = [0, 100, 125, 150, 200];
    private SessionEntry? peerSession;
    private SessionEntry? lastSession;
    private bool updatingSessionLayout;
    private bool sessionFocus;
    private WindowState previousWindowState;

    private void InitializeSessionLayout()
    {
        Find<Button>("SessionFocus").Click += (_, _) => SetSessionFocus(!sessionFocus);
        var zoom = Find<ComboBox>("SessionZoom");
        zoom.ItemsSource = ConsoleZoom.Select(value => value == 0 ? "Ajuster" : $"{value} %").ToArray();
        zoom.SelectionChanged += (_, _) =>
        {
            if (!updatingSessionLayout && zoom.SelectedIndex >= 0 && SessionStrip.SelectedItem is SessionEntry { Content: VncScreen screen })
                screen.SetZoom(ConsoleZoom[zoom.SelectedIndex]);
        };
        var compare = Find<ComboBox>("SessionPeer");
        compare.SelectionChanged += (_, _) =>
        {
            if (updatingSessionLayout || compare.SelectedItem is not PeerChoice choice) return;
            peerSession = choice.Entry;
            RenderSessions();
        };
        Find<Button>("ActivatePeer").Click += (_, _) =>
        {
            if (peerSession is { } peer) SelectSession(peer);
        };
        Find<Button>("TerminalSmaller").Click += (_, _) => TerminalAction(terminal => terminal.Zoom(-1));
        Find<Button>("TerminalLarger").Click += (_, _) => TerminalAction(terminal => terminal.Zoom(1));
        Find<Button>("TerminalReset").Click += (_, _) => TerminalAction(terminal => terminal.Zoom(0));
        Find<Button>("TerminalCopy").Click += (_, _) => TerminalAction(terminal => terminal.Copy());
        Find<Button>("TerminalPaste").Click += (_, _) => TerminalAction(terminal => terminal.Paste());
    }

    private void TerminalAction(Action<SshTerminal> action)
    {
        if (SessionStrip.SelectedItem is not SessionEntry { Content: SshTerminal terminal }) return;
        action(terminal);
        Find<Button>("TerminalReset").Content = $"{terminal.FontSize:0}";
        terminal.Focus();
    }

    private void SetSessionFocus(bool focused)
    {
        if (sessionFocus == focused) return;
        sessionFocus = focused;
        var root = (Grid)surface;
        root.RowDefinitions[0].Height = focused ? new GridLength(0) : GridLength.Auto;
        root.RowDefinitions[2].Height = new GridLength(focused ? 0 : 35);
        Find<Border>("AppHeader").Visibility = focused ? Visibility.Collapsed : Visibility.Visible;
        Find<Border>("AppStatus").Visibility = focused ? Visibility.Collapsed : Visibility.Visible;
        Find<Grid>("SessionWorkspace").Margin = focused ? new Thickness(7) : new Thickness(17, 12, 17, 12);
        Find<Button>("SessionFocus").Content = focused ? "Quitter le focus" : "Mode focus";
        if (focused)
        {
            previousWindowState = WindowState;
            WindowState = WindowState.Maximized;
        }
        else WindowState = previousWindowState;
        if (SessionStrip.SelectedItem is SessionEntry entry && entry.Content is SshTerminal or VncScreen)
            entry.Content.Focus();
    }

    private void RenderSessionLayout(SessionEntry? current)
    {
        if (peerSession is not null && !sessions.Contains(peerSession)) peerSession = null;
        if (current is not null && ReferenceEquals(peerSession, current))
            peerSession = lastSession is { } previous && sessions.Contains(previous) && !ReferenceEquals(previous, current) ? previous : null;
        lastSession = current;
        var split = current is not null && peerSession is not null;
        var cols = SessionSurfaces.ColumnDefinitions;
        if (split && cols[1].Width.Value == 0)
        {
            cols[0].Width = cols[2].Width = new GridLength(1, GridUnitType.Star);
            cols[1].Width = new GridLength(7);
            cols[0].MinWidth = cols[2].MinWidth = 215;
        }
        else if (!split)
        {
            cols[0].MinWidth = cols[2].MinWidth = 0;
            cols[0].Width = new GridLength(1, GridUnitType.Star);
            cols[1].Width = cols[2].Width = new GridLength(0);
        }

        Find<GridSplitter>("SessionSplitter").Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        var peerTitle = Find<Button>("ActivatePeer");
        peerTitle.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        peerTitle.Content = split ? $"{peerSession!.Protocol} · {peerSession.Name}   ↔" : "";
        peerTitle.ToolTip = split ? $"{peerSession!.State} · Activer cet onglet" : null;

        foreach (var session in sessions)
        {
            var peer = split && ReferenceEquals(session, peerSession);
            var active = ReferenceEquals(session, current);
            if (session.Content is not { } content) continue;
            Grid.SetColumn(content, peer ? 2 : 0);
            Grid.SetRow(content, 1);
            Grid.SetRowSpan(content, 1);
            content.Visibility = active || peer ? Visibility.Visible : Visibility.Hidden;
        }

        var compare = Find<ComboBox>("SessionPeer");
        var choices = new[] { new PeerChoice(null, "Vue simple") }
            .Concat(sessions.Where(entry => !ReferenceEquals(entry, current)).Select(entry => new PeerChoice(entry, $"{entry.Protocol} · {entry.Name}"))).ToArray();
        updatingSessionLayout = true;
        if (compare.ItemsSource is not PeerChoice[] existing || !existing.SequenceEqual(choices))
            compare.ItemsSource = choices;
        compare.SelectedIndex = Array.FindIndex(choices, item => ReferenceEquals(item.Entry, peerSession));
        compare.IsEnabled = choices.Length > 1;
        var zoom = Find<ComboBox>("SessionZoom");
        zoom.Visibility = current?.Content is VncScreen ? Visibility.Visible : Visibility.Collapsed;
        if (current?.Content is VncScreen screen) zoom.SelectedIndex = Array.IndexOf(ConsoleZoom, screen.Zoom);
        Find<StackPanel>("TerminalTools").Visibility = current?.Content is SshTerminal ? Visibility.Visible : Visibility.Collapsed;
        if (current?.Content is SshTerminal terminal) Find<Button>("TerminalReset").Content = $"{terminal.FontSize:0}";
        updatingSessionLayout = false;
    }

    private sealed record PeerChoice(SessionEntry? Entry, string Label);
}
