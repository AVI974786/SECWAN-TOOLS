using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace NodePilot.App;

internal sealed record DiagnosticEndpoint(string Host, int Port, string Label)
{
    public string Address => RemoteAddress.Format(Host, Port);

    public static DiagnosticEndpoint FromProfile(RemoteProfile profile)
    {
        if (profile.Route.Length == 0) return new(profile.Host, profile.Port, profile.ProtocolLabel);
        var ssh = profile.Protocol == RemoteProtocol.Ssh;
        var (host, port, _) = RemoteAddress.Parse(profile.Route, profile.Protocol, ssh ? 22 : 443);
        return new(host, port, ssh ? "Bastion SSH" : "Passerelle RDP");
    }
}

internal sealed record DiagnosticResult(string Detail, bool Reachable);

internal static class ConnectionDiagnostic
{
    public static async Task<DiagnosticResult> ProbeAsync(DiagnosticEndpoint endpoint, CancellationToken external)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(external);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        var cancellation = deadline.Token;
        var clock = Stopwatch.StartNew();
        string? dns = null;
        try
        {
            var addresses = IPAddress.TryParse(endpoint.Host, out var address)
                ? [address] : await Dns.GetHostAddressesAsync(endpoint.Host, cancellation).ConfigureAwait(false);
            if (addresses.Length == 0) return new("DNS · Aucune adresse trouvée.", false);
            dns = IPAddress.TryParse(endpoint.Host, out _) ? "Adresse IP directe" :
                $"DNS résolu en {clock.ElapsedMilliseconds} ms · {addresses.Length} adresse(s)";
            clock.Restart();
            using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(addresses, endpoint.Port, cancellation).ConfigureAwait(false);
            return new($"{dns}\nTCP accessible en {clock.ElapsedMilliseconds} ms · {socket.RemoteEndPoint}", true);
        }
        catch (OperationCanceledException) when (!external.IsCancellationRequested)
        {
            return new(dns is null ? "DNS · Délai dépassé." : $"{dns}\nTCP · Délai dépassé.", false);
        }
        catch (SocketException error) when (!external.IsCancellationRequested)
        {
            if (dns is null) return new($"DNS · Résolution impossible ({error.SocketErrorCode}).", false);
            var detail = error.SocketErrorCode switch
            {
                SocketError.ConnectionRefused => "Connexion refusée",
                SocketError.HostUnreachable or SocketError.NetworkUnreachable => "Destination inaccessible",
                SocketError.TimedOut => "Délai dépassé",
                _ => error.SocketErrorCode.ToString()
            };
            return new($"{dns}\nTCP · {detail}.", false);
        }
    }
}
