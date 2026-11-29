using System;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using NodePilot.Core;
using NodePilot.Proxmox;

namespace NodePilot.App;

internal sealed partial class Dashboard
{
    private sealed record GuestConsoleTarget(string SiteId, string SiteName, Resource Resource);

    private void OpenConsoleSession(GuestConsoleTarget target, SessionEntry? replace = null)
    {
        if (!clients.TryGetValue(target.SiteId, out var client))
            throw new InvalidOperationException("Reconnecte l’hôte Proxmox avant d’ouvrir sa console.");
        var existing = replace ?? sessions.FirstOrDefault(session => session.Guest is { } guest &&
            guest.SiteId == target.SiteId && guest.Resource.Kind == target.Resource.Kind && guest.Resource.Id == target.Resource.Id);
        if (existing is { Finished: false })
        {
            SelectSession(existing);
            return;
        }
        var current = snapshots.FirstOrDefault(site => site.Id == target.SiteId)?.Resources.FirstOrDefault(
            resource => resource.Kind == target.Resource.Kind && resource.Id == target.Resource.Id);
        if (current is null || current.IsTemplate)
            throw new InvalidOperationException("L’invité n’est plus disponible dans l’inventaire de ce site.");
        target = target with { Resource = current };
        var graphical = current.Kind == ResourceKind.Qemu;
        var stop = new CancellationTokenSource();
        var cancellationToken = stop.Token;
        var entry = new SessionEntry(null, target)
        {
            State = "Ouverture de la console Proxmox…",
            Content = graphical ? new VncScreen() : new SshTerminal(),
            DisposeSession = () => { stop.Cancel(); stop.Dispose(); }
        };
        if (entry.Content is VncScreen currentScreen && existing?.Content is VncScreen previousScreen)
        {
            currentScreen.SetLayout(previousScreen.Layout);
            currentScreen.SetZoom(previousScreen.Zoom);
        }
        entry.Begin = () => _ = RunGuestConsoleAsync(entry, client, current, cancellationToken);
        MountSession(entry, existing);
    }

    private void CloseGuestConsoles(string siteId)
    {
        foreach (var entry in sessions.Where(session => session.Guest?.SiteId == siteId).ToArray())
            CloseSession(entry);
    }

    private async Task RunGuestConsoleAsync(SessionEntry entry, ProxmoxClient client, Resource resource, CancellationToken cancellationToken)
    {
        var terminal = entry.Content as SshTerminal;
        var screen = entry.Content as VncScreen;
        try
        {
            using var connection = await client.OpenGuestConsoleAsync(resource, cancellationToken);
            var wire = new ConsoleWire(connection.Socket);
            await Task.Run(() => wire.RunAsync(
                terminal is not null
                    ? stop => ContainerConsole.ReadAsync(wire, connection.User, connection.Ticket, () => Dispatch(() =>
                    {
                        terminal.Send = data => ContainerConsole.Input(wire, data);
                        terminal.TerminalResized = (columns, rows) => ContainerConsole.Resize(wire, columns, rows);
                        ContainerConsole.Resize(wire, terminal.Buffer.Columns, terminal.Buffer.Rows);
                        Ready("Console du conteneur");
                    }), value => Dispatch(() => terminal.Append(value)), stop)
                    : stop =>
                    {
                        var rfb = new GraphicalConsole(wire);
                        return rfb.ReadAsync(connection.VncPassword!, (width, height, pixels) => Dispatch(() =>
                        {
                            screen!.Frame(rfb, width, height, pixels);
                            if (!entry.Ready) Ready("Écran de la machine virtuelle");
                        }), stop);
                    },
                cancellationToken), cancellationToken);
            if (!entry.Closed) entry.State = "Console terminée";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || Dispatcher.HasShutdownStarted) { }
        catch (OperationCanceledException)
        {
            if (!entry.Closed) entry.State = "La console ne répond pas dans le délai prévu.";
        }
        catch (Exception error) when (IsSessionError(error) || error is WebSocketException)
        {
            if (!entry.Closed)
                entry.State = error switch
                {
                    WebSocketException => "La connexion WebSocket de console a été interrompue.",
                    EndOfStreamException => "Proxmox a fermé la console.",
                    _ => error.Message
                };
        }
        finally
        {
            if (terminal is not null)
            {
                terminal.Send = null;
                terminal.TerminalResized = null;
            }
            screen?.Disconnect();
            if (!entry.Closed)
            {
                entry.Finished = true;
                RenderSessions();
            }
        }

        Task Dispatch(Action action) => Dispatcher.InvokeAsync(() =>
        {
            if (!entry.Closed) action();
        }, System.Windows.Threading.DispatcherPriority.Background, cancellationToken).Task;

        void Ready(string state)
        {
            entry.Ready = true;
            entry.State = state;
            RenderSessions();
        }
    }
}
