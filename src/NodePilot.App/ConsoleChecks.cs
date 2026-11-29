using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NodePilot.Core;
using NodePilot.Proxmox;

namespace NodePilot.App;

internal static class ConsoleChecks
{
    private const string User = "fixture@pve";
    private const string Secret = "00000000-0000-4000-8000-000000000001";
    private const string Token = User + "!console";
    private const string Ticket = "PVEVNC:fixture-console+/=";
    private const string VncPassword = "Ab3dEf7!";

    internal static async Task VerifyAsync()
    {
        Check(ConsoleKeyboard.MapTarget(ConsoleLayout.French, 'a', 0x1e) == new ConsoleKey('a', 0x10, false, false) &&
            ConsoleKeyboard.MapTarget(ConsoleLayout.Us, 'a', 0x10) == new ConsoleKey('a', 0x1e, false, false),
            "AZERTY and QWERTY map the letter to different physical keys");
        Check(ConsoleKeyboard.MapTarget(ConsoleLayout.French, '1', 0) == new ConsoleKey('1', 0x02, true, false) &&
            ConsoleKeyboard.MapTarget(ConsoleLayout.French, '@', 0) == new ConsoleKey('@', 0x0b, false, true) &&
            ConsoleKeyboard.MapTarget(ConsoleLayout.Uk, '@', 0) == new ConsoleKey('@', 0x28, true, false),
            "Digits, AltGr symbols and UK punctuation");
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        using var signed = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        var pfx = signed.Export(X509ContentType.Pkcs12);
        using var certificate = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet);
        CryptographicOperations.ZeroMemory(pfx);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        listener.Start();
        try
        {
            var endpoint = SiteEndpoint.Create("127.0.0.1", "Console test", ((IPEndPoint)listener.LocalEndpoint).Port);
            var pin = new ServerCertificatePin(endpoint.Origin.AbsoluteUri, certificate.GetCertHashString(HashAlgorithmName.SHA256));
            using var account = ProxmoxClient.ForAccount(endpoint, User, certificatePin: pin);
            var containerServer = ServeAsync(listener, certificate, endpoint, graphical: false, ct);
            await account.SignInAsync("fixture", null, ct);
            using (var console = await account.OpenGuestConsoleAsync(Guest(ResourceKind.Container), ct))
            {
                var wire = new ConsoleWire(console.Socket);
                var terminal = new StringBuilder();
                await wire.RunAsync(stop => ContainerConsole.ReadAsync(wire, console.User, console.Ticket, () =>
                {
                    ContainerConsole.Resize(wire, 90, 30);
                    ContainerConsole.Input(wire, "é\r");
                    return Task.CompletedTask;
                }, output =>
                {
                    terminal.Append(output);
                    return Task.CompletedTask;
                }, stop), ct);
                Check(terminal.ToString() == "Prêt\r\n", "LXC fragmented protocol acknowledgement and Unicode");
            }
            await containerServer;

            using var token = new ProxmoxClient(endpoint, Token, Secret, certificatePin: pin);
            var vmServer = ServeAsync(listener, certificate, endpoint, graphical: true, ct);
            using (var console = await token.OpenGuestConsoleAsync(Guest(ResourceKind.Qemu), ct))
            {
                var wire = new ConsoleWire(console.Socket);
                var vnc = new GraphicalConsole(wire);
                var frames = 0;
                await wire.RunAsync(stop => vnc.ReadAsync(console.VncPassword!, (width, height, pixels) =>
                {
                    Check(width == 2 && height == 1, "Framebuffer size announced by the RFB server");
                    Check(pixels.SequenceEqual(new byte[] { 0, 0, 255, 0, 0, 255, 0, 0 }), "VNC hextile renders pixels");
                    frames++;
                    Check(vnc.SupportsScanCodes, "QEMU negotiated extended keyboard events");
                    var key = ConsoleKeyboard.MapTarget(ConsoleLayout.French, 'a', 0x1e);
                    vnc.Key(key.Symbol, true, key.Scan);
                    vnc.Key(key.Symbol, false, key.Scan);
                    vnc.Pointer(1, 1, 0);
                    return Task.CompletedTask;
                }, stop), ct);
                Check(frames == 1, "One complete VNC display update");
            }
            await vmServer;
        }
        finally { listener.Stop(); }
    }

    private static Resource Guest(ResourceKind kind) =>
        new("103", "Console de recette", "pve-test", kind, "running", null, null, null, null, null, null);

    private static async Task ServeAsync(TcpListener listener, X509Certificate2 certificate, SiteEndpoint endpoint, bool graphical, CancellationToken ct)
    {
        if (!graphical)
        {
            using var login = await listener.AcceptTcpClientAsync(ct);
            await using var tls = await OpenTlsAsync(login, certificate, ct);
            var header = await ReadHeadersAsync(tls, ct);
            Check(header.StartsWith("POST /api2/json/access/ticket HTTP/1.1\r\n", StringComparison.Ordinal), "Account ticket request");
            await ReplyAsync(tls, """{"data":{"ticket":"PVE:fixture:ticket","CSRFPreventionToken":"fixture-csrf"}}""", ct);
        }
        var path = $"/api2/json/nodes/pve-test/{(graphical ? "qemu" : "lxc")}/103";
        var authentication = graphical ? $"Authorization: PVEAPIToken={Token}={Secret}" : "Cookie: PVEAuthCookie=PVE:fixture:ticket";
        using (var connection = await listener.AcceptTcpClientAsync(ct))
        await using (var tls = await OpenTlsAsync(connection, certificate, ct))
        {
            var header = await ReadHeadersAsync(tls, ct);
            Check(header.StartsWith($"POST {path}/{(graphical ? "vncproxy" : "termproxy")} HTTP/1.1\r\n", StringComparison.Ordinal) &&
                Header(header, authentication) && Header(header, $"Host: {endpoint.Origin.Authority}"), "Console proxy uses configured origin and credentials");
            Check(Header(header, "CSRFPreventionToken: fixture-csrf") == !graphical, "CSRF token is sent for account authentication only");
            if (graphical)
            {
                var form = new byte["websocket=1".Length];
                await tls.ReadExactlyAsync(form, ct);
                Check(Encoding.ASCII.GetString(form) == "websocket=1", "QEMU requests the WebSocket proxy variant");
            }
            var data = System.Text.Json.JsonSerializer.Serialize(new
            {
                data = new { port = "5901", user = User, ticket = Ticket, password = graphical ? VncPassword : null }
            });
            await ReplyAsync(tls, data, ct);
        }

        using var upgrade = await listener.AcceptTcpClientAsync(ct);
        await using var remote = await OpenTlsAsync(upgrade, certificate, ct);
        var handshake = await ReadHeadersAsync(remote, ct);
        Check(handshake.StartsWith($"GET {path}/vncwebsocket?port=5901&vncticket={Uri.EscapeDataString(Ticket)} HTTP/1.1\r\n", StringComparison.Ordinal) &&
            Header(handshake, authentication) && Header(handshake, "Sec-WebSocket-Protocol: binary") &&
            Header(handshake, $"Host: {endpoint.Origin.Authority}"), "WebSocket uses the same TLS origin and a correctly encoded console ticket");
        var key = handshake.Split("\r\n", StringSplitOptions.None).Single(s => s.StartsWith("Sec-WebSocket-Key: ", StringComparison.OrdinalIgnoreCase))[19..];
        var accepted = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        await remote.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nConnection: Upgrade\r\nUpgrade: websocket\r\n" +
            $"Sec-WebSocket-Accept: {accepted}\r\nSec-WebSocket-Protocol: binary\r\n\r\n"), ct);
        using var socket = WebSocket.CreateFromStream(remote, isServer: true, "binary", TimeSpan.FromSeconds(30));
        if (graphical) await ServeVncAsync(socket, ct);
        else await ServeLxcAsync(socket, ct);
        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, ct);
    }

    private static async Task ServeLxcAsync(WebSocket socket, CancellationToken ct)
    {
        Check(Encoding.UTF8.GetString(await ReceiveAsync(socket, ct)) == $"{User}:{Ticket}\n", "LXC console authentication packet");
        await SendAsync(socket, [(byte)'O'], ct);
        var text = Encoding.UTF8.GetBytes("KPrêt\r\n");
        await SendAsync(socket, text[..4], ct);
        await SendAsync(socket, text[4..], ct);
        Check(Encoding.UTF8.GetString(await ReceiveAsync(socket, ct)) == "1:90:30:", "LXC terminal resize");
        Check(Encoding.UTF8.GetString(await ReceiveAsync(socket, ct)) == "0:3:é\r", "LXC input length is measured in UTF-8 bytes");
    }

    private static async Task ServeVncAsync(WebSocket socket, CancellationToken ct)
    {
        var banner = Encoding.ASCII.GetBytes("RFB 003.008\n");
        await SendAsync(socket, banner, ct);
        Check((await ReceiveAsync(socket, ct)).SequenceEqual(banner), "VNC client protocol version");
        await SendAsync(socket, [1, 2], ct);
        Check((await ReceiveAsync(socket, ct)).SequenceEqual(new byte[] { 2 }), "VNC challenge mode selected");
        var challenge = Convert.FromHexString("000102030405060708090A0B0C0D0E0F");
        await SendAsync(socket, challenge, ct);
        using var des = DES.Create();
        des.Key = Convert.FromHexString("8246CC26A266EC84");
        Check((await ReceiveAsync(socket, ct)).SequenceEqual(des.EncryptEcb(challenge, PaddingMode.None)), "VNC authenticates with the temporary password");
        await SendAsync(socket, [0, 0, 0, 0], ct);
        Check((await ReceiveAsync(socket, ct)).SequenceEqual(new byte[] { 1 }), "VNC sharing");
        await SendAsync(socket, [0, 2, 0, 1, 32, 24, 0, 1, 0, 255, 0, 255, 0, 255, 16, 8, 0, 0, 0, 0, 0, 0, 0, 0], ct);
        Check((await ReceiveAsync(socket, ct))[0] == 0 && (await ReceiveAsync(socket, ct))[0] == 2 &&
            (await ReceiveAsync(socket, ct))[0] == 3, "VNC pixel format and initial refresh requested");
        await SendAsync(socket, [0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 255, 255, 254, 254], ct);
        await SendAsync(socket, [0, 0, 0, 1, 0, 0, 0, 0, 0, 2, 0, 1, 0, 0, 0, 5,
            14, 0, 0, 255, 0, 0, 255, 0, 0, 1, 16, 0], ct);
        Check((await ReceiveAsync(socket, ct)).SequenceEqual(new byte[] { 255, 0, 0, 1, 0, 0, 0, (byte)'a', 0, 0, 0, 0x10 }) &&
            (await ReceiveAsync(socket, ct)).SequenceEqual(new byte[] { 255, 0, 0, 0, 0, 0, 0, (byte)'a', 0, 0, 0, 0x10 }) &&
            (await ReceiveAsync(socket, ct)).SequenceEqual(new byte[] { 5, 1, 0, 1, 0, 0 }),
            "VNC keyboard and pointer reach the remote display");
        Check((await ReceiveAsync(socket, ct))[1] == 1, "VNC requests incremental display updates");
    }

    private static Task SendAsync(WebSocket socket, byte[] data, CancellationToken ct) =>
        socket.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Binary, true, ct);

    private static async Task<byte[]> ReceiveAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[4096];
        var reply = await socket.ReceiveAsync(buffer.AsMemory(), ct);
        Check(reply.EndOfMessage && reply.MessageType != WebSocketMessageType.Close, "Expected console data frame");
        return buffer[..reply.Count];
    }

    private static async Task<SslStream> OpenTlsAsync(TcpClient connection, X509Certificate2 certificate, CancellationToken ct)
    {
        var tls = new SslStream(connection.GetStream());
        try
        {
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, ct);
            return tls;
        }
        catch { await tls.DisposeAsync(); throw; }
    }

    private static async Task<string> ReadHeadersAsync(SslStream tls, CancellationToken ct)
    {
        var header = new StringBuilder();
        var one = new byte[1];
        while (header.Length < 16384 && await tls.ReadAsync(one, ct) == 1)
        {
            header.Append((char)one[0]);
            if (header.Length >= 4 && header[^4] == '\r' && header[^3] == '\n' && header[^2] == '\r' && header[^1] == '\n')
                return header.ToString();
        }
        throw new IOException("Invalid fixture HTTP headers");
    }

    private static bool Header(string headers, string expected) =>
        headers.Split("\r\n", StringSplitOptions.None).Contains(expected, StringComparer.OrdinalIgnoreCase);

    private static async Task ReplyAsync(SslStream tls, string json, CancellationToken ct)
    {
        var response = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(json)}\r\nConnection: close\r\n\r\n{json}";
        await tls.WriteAsync(Encoding.UTF8.GetBytes(response), ct);
    }

    private static void Check(bool value, string detail)
    {
        if (!value) throw new InvalidOperationException(detail);
    }
}
