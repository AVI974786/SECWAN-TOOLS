using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using NodePilot.Core;

namespace NodePilot.Proxmox;

public sealed record GuestConsoleConnection(ClientWebSocket Socket, string User, string Ticket, string? VncPassword) : IDisposable
{
    public void Dispose() => Socket.Dispose();
    public override string ToString() => "Console Proxmox";
}

public sealed partial class ProxmoxClient
{
    public async Task<GuestConsoleConnection> OpenGuestConsoleAsync(Resource guest, CancellationToken cancellationToken)
    {
        ValidateConsoleGuest(guest);
        var graphical = guest.Kind == ResourceKind.Qemu;
        var path = $"api2/json/nodes/{Uri.EscapeDataString(guest.Node)}/{(graphical ? "qemu" : "lxc")}/{guest.Id}";
        var session = authorization is null ? await GetSessionAsync(cancellationToken).ConfigureAwait(false) : null;
        if (session is not null && string.IsNullOrEmpty(session.CsrfToken))
            throw new ProxmoxException(ConnectionError.Unauthorized, "Reconnecte le compte à Proxmox pour ouvrir la console.");

        using var request = new HttpRequestMessage(HttpMethod.Post,
            new Uri(endpoint.Origin, path + (graphical ? "/vncproxy" : "/termproxy")));
        var credentialHeader = session is null ? "Authorization" : "Cookie";
        var credential = session is null ? authorization! : $"PVEAuthCookie={session.Value}";
        request.Headers.TryAddWithoutValidation(credentialHeader, credential);
        if (session is not null) request.Headers.TryAddWithoutValidation("CSRFPreventionToken", session.CsrfToken);
        request.Content = new FormUrlEncodedContent(graphical ? [new("websocket", "1")] : []);
        ConsoleProxy proxy;
        try
        {
            var unauthorized = session is null ? "Le jeton de connexion a été refusé par Proxmox." : SessionExpired;
            proxy = await SendAsync<ConsoleProxy>(request, unauthorized, cancellationToken).ConfigureAwait(false);
        }
        catch (ProxmoxException error) when (error.Cause == ConnectionError.Forbidden)
        {
            throw ConsoleForbidden();
        }
        catch (ProxmoxException error) when (error.Cause == ConnectionError.Api)
        {
            throw new ProxmoxException(ConnectionError.Api, $"{error.Message} Vérifie que l’invité est démarré et qu’une console est configurée.");
        }

        if (proxy.Port is < 5900 or > 5999 || !Printable(proxy.Ticket, 512) ||
            (!graphical && (!Printable(proxy.User, 256) || proxy.User!.Contains(':', StringComparison.Ordinal))) ||
            (proxy.Password is not null && !Printable(proxy.Password, 512)))
            throw InvalidResponse();

        var uri = new UriBuilder(new Uri(endpoint.Origin, path + "/vncwebsocket"))
        {
            Scheme = "wss",
            Port = endpoint.Origin.Port,
            Query = $"port={proxy.Port.ToString(CultureInfo.InvariantCulture)}&vncticket={Uri.EscapeDataString(proxy.Ticket!)}"
        }.Uri;
        var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol("binary");
        socket.Options.SetRequestHeader(credentialHeader, credential);
        socket.Options.CollectHttpResponseDetails = true;
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        handshake.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            await socket.ConnectAsync(uri, http, handshake.Token).ConfigureAwait(false);
            return new GuestConsoleConnection(socket, proxy.User ?? "", proxy.Ticket!, graphical ? proxy.Password ?? proxy.Ticket : null);
        }
        catch (Exception error)
        {
            var status = socket.HttpStatusCode;
            socket.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
            if (handshake.IsCancellationRequested)
                throw new ProxmoxException(ConnectionError.Timeout, "La console ne répond pas dans le délai prévu.");
            if (status == HttpStatusCode.Forbidden) throw ConsoleForbidden();
            if (status == HttpStatusCode.Unauthorized)
                throw new ProxmoxException(ConnectionError.Unauthorized, "Proxmox a refusé l’accès à la console. Reconnecte l’hôte.");
            for (Exception? cause = error; cause is not null; cause = cause.InnerException)
                if (cause is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError })
                    throw ExplainTlsFailure(cause);
            if (error is WebSocketException or HttpRequestException or IOException)
                throw new ProxmoxException(ConnectionError.Network, "Impossible d’ouvrir le WebSocket de console. Vérifie l’accès à Proxmox et la prise en charge de WebSocket par le proxy.");
            throw;
        }
    }

    private static bool Printable(string? value, int limit)
    {
        if (value is null || value.Length == 0 || value.Length > limit) return false;
        foreach (var c in value)
            if (c is < '!' or > '~') return false;
        return true;
    }

    private static ProxmoxException ConsoleForbidden() =>
        new(ConnectionError.Forbidden, "Accès à la console refusé. Vérifie le droit VM.Console sur cet invité pour le compte et, le cas échéant, pour le jeton.");

    private sealed record ConsoleProxy(
        [property: JsonPropertyName("port"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] int Port,
        [property: JsonPropertyName("ticket")] string? Ticket,
        [property: JsonPropertyName("user")] string? User,
        [property: JsonPropertyName("password")] string? Password);
}
