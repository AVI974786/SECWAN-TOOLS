using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NodePilot.Proxmox;

namespace NodePilot.Checks;

internal static partial class Program
{
    private const string FixtureLogin = "reader@pve";
    private const string FixturePassword = " mot+de&passe ";
    private const string FixtureTicket = "PVE:reader@pve:1234::signed+value==";
    private const string RenewedTicket = "PVE:reader@pve:5678::renewed==";
    private static readonly string Challenge = ChallengeTicket("""{"totp":true,"recovery":[0,4]}""");

    private static async Task VerifyAccountSignInAsync()
    {
        Check(ProxmoxAccount.Normalize("reader", "pve") == FixtureLogin, "Username and realm are combined");
        Check(ProxmoxAccount.Normalize(FixtureLogin, "pam") == FixtureLogin, "Explicit realm in the account is kept");
        Check(SiteEndpoint.Create("https://pve.example.test:8006", "", 9443).Origin.Port == 9443, "Explicit port overrides pasted URL");
        Check(SiteEndpoint.Create("pve.example.test", "", 443).Origin.Port == 443, "Explicit HTTPS 443 via reverse proxy");
        Check(SiteEndpoint.Create("::1", "", 4443).Origin.AbsoluteUri == "https://[::1]:4443/", "Explicit IPv6 port");

        var clock = new TestTime();
        var endpoint = SiteEndpoint.Create("pve.example.test", "Lab", 9443);
        var posts = 0;
        var prompted = 0;
        using var client = ProxmoxClient.ForAccount(endpoint, FixtureLogin, new StubHandler(request =>
        {
            Check(request.RequestUri?.Port == 9443, "Login, renewal and data all use the configured port");
            Check(!request.Headers.Contains("Authorization"), "Account login has no API token header");
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api2/json/access/ticket")
            {
                Check(request.Method == HttpMethod.Post && !request.Headers.Contains("Cookie"), "Ticket uses a separate form POST");
                var form = ReadForm(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                Check(form["username"] == FixtureLogin && form["new-format"] == "1", "Ticket form includes the real Proxmox account");
                switch (++posts)
                {
                    case 1:
                        Check(form["password"] == FixturePassword && !form.ContainsKey("tfa-challenge"), "Original password is preserved");
                        return TicketReply(Challenge, needTotp: true);
                    case 2:
                        Check(form["password"] == "totp:123456" && form["tfa-challenge"] == Challenge, "TOTP answers the issued challenge");
                        return TicketReply(FixtureTicket);
                    case 3:
                        Check(form["password"] == FixtureTicket && !form.ContainsKey("tfa-challenge"), "Renewal uses the current ticket");
                        return TicketReply(RenewedTicket);
                    default: throw new InvalidOperationException("Unexpected ticket request.");
                }
            }
            Check(request.Method == HttpMethod.Get && request.Headers.GetValues("Cookie").Single() ==
                $"PVEAuthCookie={(posts == 3 ? RenewedTicket : FixtureTicket)}", "Authenticated GET carries only the current ticket");
            return InventoryReply(path);
        }), clock);

        await client.SignInAsync(FixturePassword, (methods, _) =>
        {
            Check(methods == (ProxmoxSecondFactor.Totp | ProxmoxSecondFactor.Recovery), "Proxmox challenge methods are parsed");
            prompted++;
            return Task.FromResult<ProxmoxFactorCode?>(new(ProxmoxSecondFactor.Totp, "123456"));
        });
        Check(client.UsedSecondFactor && prompted == 1, "TOTP is requested after challenge");
        var first = await client.ReadInventoryAsync();
        Check(first.Id == endpoint.Origin.AbsoluteUri && first.Version == "PVE 9.2", "Inventory identity uses selected port");
        clock.UtcNow += TimeSpan.FromMinutes(95);
        await Task.WhenAll(client.ReadInventoryAsync(), client.ReadInventoryAsync());
        Check(posts == 3, "Parallel reads reuse the renewed session");

        using var refused = ProxmoxClient.ForAccount(endpoint, FixtureLogin,
            new StubHandler(_ => Reply(HttpStatusCode.Unauthorized, "invalid")), clock);
        try
        {
            await refused.SignInAsync(FixturePassword, null);
            throw new InvalidOperationException("Rejected password unexpectedly accepted.");
        }
        catch (ProxmoxException error) when (error.Cause == ConnectionError.Unauthorized)
        {
            Check(!error.Message.Contains(FixturePassword, StringComparison.Ordinal), "Login refusal never exposes password");
        }

        using var malformed = ProxmoxClient.ForAccount(endpoint, FixtureLogin,
            new StubHandler(_ => TicketReply("PVE:sample;extra=value")), clock);
        try
        {
            await malformed.SignInAsync(FixturePassword, null);
            throw new InvalidOperationException("Unsafe session cookie unexpectedly accepted.");
        }
        catch (ProxmoxException error) when (error.Cause == ConnectionError.Api) { }
        await VerifySecondFactorVariantsAsync(endpoint, clock);
    }

    private static async Task VerifySecondFactorVariantsAsync(SiteEndpoint endpoint, TimeProvider clock)
    {
        var recovery = ChallengeTicket("""{"totp":false,"recovery":[3]}""");
        var posts = 0;
        using var recoveryClient = ProxmoxClient.ForAccount(endpoint, FixtureLogin, new StubHandler(request =>
        {
            if (++posts == 1) return TicketReply(recovery);
            var form = ReadForm(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            Check(form["password"] == "recovery:aaaa-0000-bbbb-1111" && form["tfa-challenge"] == recovery, "Recovery code answers its own challenge");
            return TicketReply(FixtureTicket);
        }), clock);
        await recoveryClient.SignInAsync(FixturePassword, (methods, _) =>
        {
            Check(methods == ProxmoxSecondFactor.Recovery, "Recovery-only challenge");
            return Task.FromResult<ProxmoxFactorCode?>(new(ProxmoxSecondFactor.Recovery, "AAAA-0000-BBBB-1111"));
        });
        Check(posts == 2 && recoveryClient.UsedSecondFactor, "Recovery sign-in accepts the issued ticket");

        using var differentMethod = ProxmoxClient.ForAccount(endpoint, FixtureLogin,
            new StubHandler(_ => TicketReply(ChallengeTicket("""{"webauthn":{"publicKey":{}},"recovery":[]}"""))), clock);
        try
        {
            await differentMethod.SignInAsync(FixturePassword, (_, _) => throw new InvalidOperationException("Unexpected code prompt."));
            throw new InvalidOperationException("WebAuthn unexpectedly treated as a code.");
        }
        catch (ProxmoxException error) when (error.Cause == ConnectionError.SecondFactor) { }

        posts = 0;
        using var wrongCode = ProxmoxClient.ForAccount(endpoint, FixtureLogin, new StubHandler(_ => ++posts == 1
            ? TicketReply(ChallengeTicket("""{"totp":true}""")) : Reply(HttpStatusCode.Unauthorized, "invalid")), clock);
        try
        {
            await wrongCode.SignInAsync(FixturePassword, (_, _) => Task.FromResult<ProxmoxFactorCode?>(new(ProxmoxSecondFactor.Totp, "012345")));
            throw new InvalidOperationException("Rejected two-factor code unexpectedly accepted.");
        }
        catch (ProxmoxException error) when (error.Cause == ConnectionError.Unauthorized)
        {
            Check(posts == 2 && !wrongCode.UsedSecondFactor && error.Message.Contains("Code", StringComparison.Ordinal), "Rejected code cannot open an inventory session");
        }
    }

    private static async Task VerifyHttpsPortAsync()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var rootKey = RSA.Create(2048);
        var rootRequest = new CertificateRequest("CN=NodePilot fixture CA", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        using var root = rootRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(2));
        using var serverKey = RSA.Create(2048);
        var serverRequest = new CertificateRequest("CN=127.0.0.1", serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        serverRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        serverRequest.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        serverRequest.CertificateExtensions.Add(san.Build());
        var uses = new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") };
        serverRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(uses, false));
        using var leaf = serverRequest.Create(root, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), [4, 9]);
        using var ephemeral = leaf.CopyWithPrivateKey(serverKey);
        var container = ephemeral.Export(X509ContentType.Pkcs12);
        using var certificate = X509CertificateLoader.LoadPkcs12(container, null, X509KeyStorageFlags.UserKeySet);
        CryptographicOperations.ZeroMemory(container);

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var livePort = ((IPEndPoint)listener.LocalEndpoint).Port;
            var endpoint = SiteEndpoint.Create("https://127.0.0.1:1", "HTTPS fixture", livePort);
            var server = ServeInventoryAsync(listener, certificate, endpoint.Origin, stop.Token);
            using var client = ProxmoxClient.ForAccount(endpoint, FixtureLogin, root.RawData);
            try
            {
                await client.SignInAsync(FixturePassword, (methods, _) =>
                {
                    Check(methods.HasFlag(ProxmoxSecondFactor.Totp), "TOTP offered over HTTPS");
                    return Task.FromResult<ProxmoxFactorCode?>(new(ProxmoxSecondFactor.Totp, "123456"));
                }, stop.Token);
                var snapshot = await client.ReadInventoryAsync(stop.Token);
                Check(snapshot.Version == "PVE 9.2" && new Uri(snapshot.Id).Port == livePort, "Inventory received from the chosen TLS port");
            }
            catch
            {
                stop.Cancel();
                try { await server; }
                catch (Exception error) when (error is IOException or OperationCanceledException or System.Security.Authentication.AuthenticationException) { }
                throw;
            }
            await server;
            using var rejection = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await VerifyRejectedCertificateAsync(listener, certificate, "127.0.0.1", livePort, null, "autorité", rejection.Token);
            var wrongName = await VerifyRejectedCertificateAsync(listener, certificate, "localhost", livePort,
                root.RawData, "ne correspond pas", rejection.Token);
            Check(wrongName?.NameMismatch == true, "Review flags a certificate name mismatch");

            using var selfSigned = serverRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            var selfSignedContainer = selfSigned.Export(X509ContentType.Pkcs12);
            using var selfSignedServer = X509CertificateLoader.LoadPkcs12(selfSignedContainer, null, X509KeyStorageFlags.UserKeySet);
            CryptographicOperations.ZeroMemory(selfSignedContainer);
            using var approval = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var offered = await VerifyRejectedCertificateAsync(listener, selfSignedServer, "127.0.0.1", livePort,
                null, "autorité", approval.Token);
            var pin = offered?.Pin ?? throw new InvalidOperationException("An untrusted self-signed certificate must be reviewable.");
            Check(pin.Sha256 == selfSignedServer.GetCertHashString(HashAlgorithmName.SHA256) && pin.IsFor(endpoint),
                "Review supplies the exact server certificate fingerprint and origin");
            Check(!pin.IsFor(SiteEndpoint.Create("localhost", "", livePort)) &&
                !pin.IsFor(SiteEndpoint.Create("127.0.0.1", "", livePort - 1)), "An approval cannot cross host or port");

            using var approved = ProxmoxClient.ForAccount(endpoint, FixtureLogin, certificatePin: pin);
            var approvedServer = ServeInventoryAsync(listener, selfSignedServer, endpoint.Origin, approval.Token);
            await approved.SignInAsync(FixturePassword,
                (_, _) => Task.FromResult<ProxmoxFactorCode?>(new(ProxmoxSecondFactor.Totp, "123456")), approval.Token);
            Check((await approved.ReadInventoryAsync(approval.Token)).Version == "PVE 9.2", "A pinned certificate allows inventory");
            await approvedServer;
            var replacement = await VerifyRejectedCertificateAsync(listener, certificate, "127.0.0.1", livePort,
                null, "a changé", approval.Token, pin);
            Check(replacement?.Pin.Sha256 == certificate.GetCertHashString(HashAlgorithmName.SHA256),
                "Replacement triggers review even when the previous public key is reused");

            using var mismatch = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var mismatchEndpoint = SiteEndpoint.Create("localhost", "DNS mismatch fixture", livePort);
            var mismatchOffer = await VerifyRejectedCertificateAsync(listener, selfSignedServer, "localhost", livePort,
                null, "ne correspond pas", mismatch.Token);
            Check(mismatchOffer?.NameMismatch == true, "The interface receives a name warning for the self-signed certificate");
            using var mismatchClient = ProxmoxClient.ForAccount(mismatchEndpoint, FixtureLogin, certificatePin: mismatchOffer!.Pin);
            var mismatchServer = ServeInventoryAsync(listener, selfSignedServer, mismatchEndpoint.Origin, mismatch.Token);
            await mismatchClient.SignInAsync(FixturePassword,
                (_, _) => Task.FromResult<ProxmoxFactorCode?>(new(ProxmoxSecondFactor.Totp, "123456")), mismatch.Token);
            await mismatchClient.ReadInventoryAsync(mismatch.Token);
            await mismatchServer;
            Console.WriteLine($"PASS · CA privée, certificat autosigné approuvé par empreinte, rotation contrôlée et 2FA en HTTPS (port {livePort}).");
        }
        finally { listener.Stop(); }
    }

    private static async Task ServeInventoryAsync(TcpListener listener, X509Certificate2 certificate, Uri origin, CancellationToken cancellationToken)
    {
        var post = 0;
        foreach (var (method, path) in new[]
        {
            ("POST", "/api2/json/access/ticket"),
            ("POST", "/api2/json/access/ticket"),
            ("GET", "/api2/json/version"),
            ("GET", "/api2/json/cluster/resources")
        })
        {
            using var connection = await listener.AcceptTcpClientAsync(cancellationToken);
            await using var tls = new SslStream(connection.GetStream());
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, cancellationToken);
            using var reader = new StreamReader(tls, Encoding.ASCII, false, 1024, leaveOpen: true);
            Check(await reader.ReadLineAsync(cancellationToken) == $"{method} {path} HTTP/1.1", "Expected HTTP request on local TLS socket");
            var header = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            while (await reader.ReadLineAsync(cancellationToken) is { Length: > 0 } line)
            {
                var colon = line.IndexOf(':');
                if (colon > 0) header[line[..colon]] = line[(colon + 1)..].Trim();
            }
            Check(header["Host"] == origin.Authority, "Actual Host header contains the selected hostname and port");
            if (method == "POST")
            {
                var length = int.Parse(header["Content-Length"], CultureInfo.InvariantCulture);
                Check(length is > 0 and < 1000, "Expected bounded login form");
                var body = new char[length];
                Check(await reader.ReadBlockAsync(body.AsMemory(), cancellationToken) == length, "Entire login form reached the socket");
                var form = ReadForm(new string(body));
                Check(++post == 1 ? form["password"] == FixturePassword :
                    form["password"] == "totp:123456" && form["tfa-challenge"] == Challenge, "Password and TOTP reached the selected HTTPS port");
            }
            else Check(header["Cookie"] == $"PVEAuthCookie={FixtureTicket}", "Valid cookie sent to HTTPS listener");

            using var response = method == "POST" ? TicketReply(post == 1 ? Challenge : FixtureTicket) : InventoryReply(path);
            var payload = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            var responseHeader = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
            await tls.WriteAsync(responseHeader, cancellationToken);
            await tls.WriteAsync(payload, cancellationToken);
            await tls.FlushAsync(cancellationToken);
        }
    }

    private static async Task<ServerCertificateReview?> VerifyRejectedCertificateAsync(TcpListener listener, X509Certificate2 certificate,
        string host, int port, byte[]? root, string message, CancellationToken cancellationToken, ServerCertificatePin? pin = null)
    {
        async Task ConfirmNoHttpAsync()
        {
            using var connection = await listener.AcceptTcpClientAsync(cancellationToken);
            await using var tls = new SslStream(connection.GetStream());
            try
            {
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, cancellationToken);
                Check(await tls.ReadAsync(new byte[1], cancellationToken) == 0, "No HTTP credentials may cross a rejected certificate");
            }
            catch (Exception error) when (error is IOException or System.Security.Authentication.AuthenticationException) { }
        }

        var remote = ConfirmNoHttpAsync();
        using var client = ProxmoxClient.ForAccount(SiteEndpoint.Create(host, "Rejected TLS fixture", port), FixtureLogin, root, pin);
        ServerCertificateReview? review;
        try
        {
            await client.SignInAsync(FixturePassword, null, cancellationToken);
            throw new InvalidOperationException("Unexpected sign-in with invalid certificate.");
        }
        catch (ProxmoxException error) when (error.Cause == ConnectionError.Tls)
        {
            Check(error.Message.Contains(message, StringComparison.Ordinal), $"Precise certificate failure: {error.Message}");
            review = error.Certificate;
        }
        await remote;
        return review;
    }

    private static Dictionary<string, string> ReadForm(string raw) => raw.Split('&')
        .Select(item => item.Split('=', 2)).ToDictionary(parts => WebUtility.UrlDecode(parts[0]), parts => WebUtility.UrlDecode(parts[1]));

    private static HttpResponseMessage TicketReply(string value, bool needTotp = false) =>
        Reply(HttpStatusCode.OK, JsonSerializer.Serialize(new { data = new { ticket = value, NeedTFA = needTotp } }));

    private static string ChallengeTicket(string json) => $"PVE:!tfa!{Uri.EscapeDataString(json)}:1234::signed-challenge";

    private static HttpResponseMessage InventoryReply(string path) => path switch
    {
        "/api2/json/version" => Reply(HttpStatusCode.OK, """{"data":{"version":"9.2"}}"""),
        "/api2/json/cluster/resources" => Reply(HttpStatusCode.OK, """{"data":[]}"""),
        _ => throw new InvalidOperationException("Unexpected API path.")
    };

    private sealed class TestTime : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
