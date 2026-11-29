using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NodePilot.Core;

namespace NodePilot.Proxmox;

public sealed record SiteEndpoint
{
    private SiteEndpoint(Uri origin, string name) => (Origin, Name) = (origin, name);
    public Uri Origin { get; }
    public string Name { get; }

    public static SiteEndpoint Create(string address, string name, int? port = null)
    {
        if (port is < 1 or > 65535) throw new ArgumentException("Le port doit être compris entre 1 et 65535.");
        var input = address.Trim();
        var explicitScheme = input.Contains("://", StringComparison.Ordinal);
        if (!explicitScheme && IPAddress.TryParse(input, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            input = $"[{input}]";
        if (input.IndexOfAny(['\\', '\r', '\n', '\t']) >= 0 ||
            !Uri.TryCreate(explicitScheme ? input : $"https://{input}", UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.HostNameType == UriHostNameType.Unknown || uri.Port <= 0 ||
            uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" ||
            uri.Query.Length != 0 || (uri.Fragment.Length != 0 && !uri.Fragment.StartsWith("#v1:", StringComparison.Ordinal)))
        {
            throw new ArgumentException("Saisis un nom d’hôte ou une adresse HTTPS Proxmox, par exemple pve.exemple.net:8006.");
        }
        var origin = new UriBuilder(uri) { Fragment = "" };
        if (!explicitScheme)
        {
            var endOfAuthority = input.IndexOfAny(['/', '#']);
            var authority = endOfAuthority < 0 ? input : input[..endOfAuthority];
            var endOfHost = authority.StartsWith('[') ? authority.IndexOf(']') + 1 : 0;
            if (authority.IndexOf(':', endOfHost) < 0) origin.Port = 8006;
        }
        if (port is { } selectedPort) origin.Port = selectedPort;
        return new SiteEndpoint(origin.Uri, string.IsNullOrWhiteSpace(name) ? uri.Host : name.Trim());
    }
}

public enum ConnectionError { Unauthorized, Forbidden, Redirect, Timeout, Dns, Tls, Network, Api, SecondFactor }

public sealed class ProxmoxException(ConnectionError cause, string message, ServerCertificateReview? certificate = null) : Exception(message)
{
    public ConnectionError Cause { get; } = cause;
    public ServerCertificateReview? Certificate { get; } = certificate;
}

public sealed partial class ProxmoxClient : IDisposable
{
    private static readonly Regex TokenPattern = new(
        @"\A[A-Za-z0-9_.+\-]+@[A-Za-z0-9_.\-]+![A-Za-z0-9_.\-]+\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex GuestIdPattern = new(@"\A[1-9][0-9]{2,8}\z", RegexOptions.CultureInvariant);
    private static readonly Regex NodePattern = new(@"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,252}\z", RegexOptions.CultureInvariant);
    private readonly HttpClient http;
    private readonly SiteEndpoint endpoint;
    private readonly string? authorization;
    private readonly string? account;
    private readonly TimeProvider clock;
    private readonly X509Certificate2? authority;
    private readonly ServerCertificatePin? certificatePin;

    public ProxmoxClient(SiteEndpoint endpoint, string tokenId, string secret, byte[]? trustedAuthority = null,
        ServerCertificatePin? certificatePin = null)
        : this(endpoint, CreateAuthorization(tokenId, secret), null, trustedAuthority, certificatePin, null, TimeProvider.System) { }

    internal ProxmoxClient(SiteEndpoint endpoint, string tokenId, string secret, HttpMessageHandler handler)
        : this(endpoint, CreateAuthorization(tokenId, secret), null, null, null, handler, TimeProvider.System) { }

    private ProxmoxClient(SiteEndpoint endpoint, string? authorization, string? account, byte[]? trustedAuthority,
        ServerCertificatePin? certificatePin, HttpMessageHandler? customHandler, TimeProvider clock)
    {
        this.endpoint = endpoint;
        this.authorization = authorization;
        this.account = account;
        this.clock = clock;
        if (certificatePin is not null && (!certificatePin.IsFor(endpoint) || trustedAuthority is not null))
            throw new ArgumentException("L’empreinte doit être associée à cette adresse et à ce port.");
        this.certificatePin = certificatePin;
        if (customHandler is not null)
        {
            http = new HttpClient(customHandler) { Timeout = TimeSpan.FromSeconds(15) };
            return;
        }
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false };
        handler.SslOptions.RemoteCertificateValidationCallback = ValidateServerCertificate;
        if (trustedAuthority is not null)
        {
            try { authority = LoadAuthority(trustedAuthority); }
            catch { handler.Dispose(); throw; }
            handler.SslOptions.CertificateChainPolicy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                CustomTrustStore = { authority },
                // A private Proxmox CA might not publish revocation information. A known revocation still fails validation.
                VerificationFlags = X509VerificationFlags.IgnoreEndRevocationUnknown |
                    X509VerificationFlags.IgnoreCertificateAuthorityRevocationUnknown,
                UrlRetrievalTimeout = TimeSpan.FromSeconds(3),
                ApplicationPolicy = { new Oid("1.3.6.1.5.5.7.3.1") }
            };
        }
        http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
    }

    private static string CreateAuthorization(string tokenId, string secret)
    {
        tokenId = tokenId.Trim();
        if (tokenId.Length > 256 || !TokenPattern.IsMatch(tokenId))
            throw new ArgumentException("L’identifiant doit avoir la forme utilisateur@realm!nom-du-jeton.");
        if (!Guid.TryParseExact(secret.Trim(), "D", out var token))
            throw new ArgumentException("Le secret doit être l’UUID donné à la création du jeton API.");
        return $"PVEAPIToken={tokenId}={token:D}";
    }

    public static byte[] ReadAuthority(byte[] input)
    {
        using var certificate = LoadAuthority(input);
        return certificate.RawData;
    }

    private static X509Certificate2 LoadAuthority(byte[] input)
    {
        X509Certificate2 certificate;
        try
        {
            const string pemStart = "-----BEGIN CERTIFICATE-----";
            var pem = Encoding.ASCII.GetString(input);
            certificate = pem.Contains(pemStart, StringComparison.Ordinal)
                ? X509Certificate2.CreateFromPem(pem)
                : X509CertificateLoader.LoadCertificate(input);
        }
        catch (CryptographicException)
        {
            throw new ArgumentException("Ce fichier ne contient pas un certificat PEM ou DER valide.");
        }
        if (certificate.Extensions["2.5.29.19"] is X509BasicConstraintsExtension { CertificateAuthority: true } &&
            certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData))
            return certificate;
        certificate.Dispose();
        throw new ArgumentException("Sélectionne le certificat racine de l’autorité Proxmox, pas le certificat du serveur.");
    }

    public async Task<SiteSnapshot> ReadInventoryAsync(CancellationToken cancellationToken = default)
    {
        var version = await ReadAsync<PveVersion>("version", cancellationToken).ConfigureAwait(false);
        var rows = await ReadAsync<PveResource[]>("cluster/resources", cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(version.Version)) throw InvalidResponse();
        var resources = new List<Resource>(rows.Length);
        foreach (var row in rows)
        {
            if (row is null) throw InvalidResponse();
            if (row.ToResource() is { } resource) resources.Add(resource);
        }
        return new SiteSnapshot(endpoint.Origin.AbsoluteUri, endpoint.Name, $"PVE {version.Version}",
            DateTimeOffset.Now, false, resources);
    }

    public Uri GuestConsoleUri(Resource resource)
    {
        ValidateConsoleGuest(resource);

        // The Proxmox desktop UI retains its v1 navigation state through sign-in.
        // KVM uses the console tab (index 8), while LXC uses the literal consolejs tab.
        var kind = resource.Kind == ResourceKind.Qemu ? "qemu" : "lxc";
        var selection = "=" + Uri.EscapeDataString($"{kind}/{resource.Id}");
        var kvmTab = resource.Kind == ResourceKind.Qemu ? "8" : "";
        var lxcTab = resource.Kind == ResourceKind.Container ? "=consolejs" : "";
        var fragment = string.Join(':', "v1", "0", selection, "4", "", "", "", "", kvmTab, lxcTab, "");
        return new UriBuilder(endpoint.Origin) { Fragment = fragment }.Uri;
    }

    private static void ValidateConsoleGuest(Resource resource)
    {
        if (!resource.IsGuest || resource.IsTemplate || !GuestIdPattern.IsMatch(resource.Id) || !NodePattern.IsMatch(resource.Node))
            throw new ArgumentException("Cette ressource ne dispose pas d’une console de machine.");
    }

    public async Task<MetricSample[]> ReadMetricsAsync(
        string node, ResourceKind kind, string id, MetricsPeriod period, CancellationToken cancellationToken = default)
    {
        if (!NodePattern.IsMatch(node))
            throw new ProxmoxException(ConnectionError.Api, "Le nom du nœud est invalide.");
        var timeframe = period switch
        {
            MetricsPeriod.Hour => "hour", MetricsPeriod.Day => "day", MetricsPeriod.Week => "week",
            _ => throw new ArgumentOutOfRangeException(nameof(period))
        };
        var target = $"nodes/{Uri.EscapeDataString(node)}";
        if (kind is ResourceKind.Qemu or ResourceKind.Container)
        {
            if (!GuestIdPattern.IsMatch(id))
                throw new ProxmoxException(ConnectionError.Api, "L’identifiant de la machine est invalide.");
            target += $"/{(kind == ResourceKind.Qemu ? "qemu" : "lxc")}/{id}";
        }
        else if (kind != ResourceKind.Node)
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }
        var response = await ReadAsync<PveSample[]>($"{target}/rrddata?timeframe={timeframe}&cf=AVERAGE",
            cancellationToken).ConfigureAwait(false);
        var samples = new SortedDictionary<long, MetricSample>();
        foreach (var sample in response)
        {
            if (sample?.Time is not (>= 0 and <= 253402300799)) continue;
            var time = sample.Time.Value;
            samples[time] = new MetricSample(DateTimeOffset.FromUnixTimeSeconds(time), sample.Cpu,
                sample.MemoryUsed ?? sample.LegacyMemoryUsed, sample.MemoryTotal ?? sample.LegacyMemoryTotal,
                sample.NetworkIn, sample.NetworkOut, sample.IoWait, sample.DiskRead, sample.DiskWrite);
        }
        var values = new MetricSample[samples.Count];
        samples.Values.CopyTo(values, 0);
        return values;
    }

    private async Task<T> ReadAsync<T>(string path, CancellationToken cancellationToken) where T : class
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint.Origin, $"api2/json/{path}"));
        string unauthorized;
        if (authorization is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
            unauthorized = "Jeton refusé ou expiré. Vérifie son identifiant et son secret.";
        }
        else
        {
            var session = await GetSessionAsync(cancellationToken).ConfigureAwait(false);
            request.Headers.TryAddWithoutValidation("Cookie", $"PVEAuthCookie={session.Value}");
            unauthorized = SessionExpired;
        }
        return await SendAsync<T>(request, unauthorized, cancellationToken).ConfigureAwait(false);
    }

    private async Task<T> SendAsync<T>(HttpRequestMessage request, string unauthorized, CancellationToken cancellationToken) where T : class
    {
        try
        {
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new ProxmoxException(ConnectionError.Unauthorized, unauthorized);
            if (response.StatusCode == HttpStatusCode.Forbidden)
                throw new ProxmoxException(ConnectionError.Forbidden, authorization is null
                    ? "Accès refusé. Vérifie les droits de lecture de ton compte Proxmox."
                    : "Accès refusé. Vérifie les droits de lecture du compte et du jeton.");
            if ((int)response.StatusCode is >= 300 and < 400)
                throw new ProxmoxException(ConnectionError.Redirect, "Redirection refusée. Saisis l’adresse HTTPS finale de Proxmox.");
            if (!response.IsSuccessStatusCode)
                throw new ProxmoxException(ConnectionError.Api, $"Proxmox a répondu HTTP {(int)response.StatusCode}.");
            using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var envelope = await JsonSerializer.DeserializeAsync<PveResponse<T>>(body, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return envelope?.Data ?? throw InvalidResponse();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ProxmoxException(ConnectionError.Timeout, "Proxmox ne répond pas dans le délai prévu.");
        }
        catch (HttpRequestException ex)
        {
            throw ex.HttpRequestError switch
            {
                HttpRequestError.SecureConnectionError => ExplainTlsFailure(ex),
                HttpRequestError.NameResolutionError => new ProxmoxException(ConnectionError.Dns,
                    "Le nom de l’hôte ne se résout pas. Vérifie le nom DNS et l’accès au réseau ou VPN."),
                _ => new ProxmoxException(ConnectionError.Network,
                    $"Hôte injoignable sur le port {endpoint.Origin.Port}. Vérifie l’adresse, le port et le VPN.")
            };
        }
        catch (JsonException)
        {
            throw InvalidResponse();
        }
    }

    private static ProxmoxException InvalidResponse() =>
        new(ConnectionError.Api, "Le serveur n’a pas renvoyé une réponse Proxmox reconnue.");

    public void Dispose()
    {
        http.Dispose();
        Volatile.Write(ref sessionTicket, null);
        authority?.Dispose();
    }

    private sealed record PveResponse<T>([property: JsonPropertyName("data")] T? Data);
    private sealed record PveVersion([property: JsonPropertyName("version")] string? Version);

    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    private sealed record PveSample(
        [property: JsonPropertyName("time")] long? Time,
        [property: JsonPropertyName("cpu")] double? Cpu,
        [property: JsonPropertyName("memused")] double? MemoryUsed,
        [property: JsonPropertyName("memtotal")] double? MemoryTotal,
        [property: JsonPropertyName("mem")] double? LegacyMemoryUsed,
        [property: JsonPropertyName("maxmem")] double? LegacyMemoryTotal,
        [property: JsonPropertyName("netin")] double? NetworkIn,
        [property: JsonPropertyName("netout")] double? NetworkOut,
        [property: JsonPropertyName("iowait")] double? IoWait,
        [property: JsonPropertyName("diskread")] double? DiskRead,
        [property: JsonPropertyName("diskwrite")] double? DiskWrite);

    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    private sealed record PveResource(
        [property: JsonPropertyName("type")] string? Type,
        [property: JsonPropertyName("node")] string? Node,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("vmid")] long? Vmid,
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("storage")] string? Storage,
        [property: JsonPropertyName("plugintype")] string? StorageType,
        [property: JsonPropertyName("template")] JsonElement Template,
        [property: JsonPropertyName("cpu")] double? Cpu,
        [property: JsonPropertyName("maxcpu")] double? CpuCapacity,
        [property: JsonPropertyName("mem")] long? Memory,
        [property: JsonPropertyName("maxmem")] long? MaxMemory,
        [property: JsonPropertyName("disk")] long? Disk,
        [property: JsonPropertyName("maxdisk")] long? MaxDisk,
        [property: JsonPropertyName("uptime")] long? Uptime)
    {
        public Resource? ToResource()
        {
            if (string.IsNullOrWhiteSpace(Node)) return null;
            return Type switch
            {
                "qemu" or "lxc" when Vmid is { } id =>
                    new Resource(id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        string.IsNullOrWhiteSpace(Name) ? $"Invité {id}" : Name, Node,
                        Type == "qemu" ? ResourceKind.Qemu : ResourceKind.Container,
                        Status ?? "unknown", Cpu, Memory, MaxMemory, Disk, MaxDisk, Uptime,
                        IsTemplate: Template.ValueKind is JsonValueKind.True ||
                            (Template.ValueKind is JsonValueKind.Number && Template.TryGetInt32(out var flag) && flag == 1) ||
                            (Template.ValueKind is JsonValueKind.String && Template.GetString() is "1" or "true")),
                "node" => new Resource(Node, Node, Node, ResourceKind.Node,
                    Status ?? "unknown", Cpu, Memory, MaxMemory, Disk, MaxDisk, Uptime, CpuCapacity: CpuCapacity),
                "storage" when !string.IsNullOrWhiteSpace(Storage) =>
                    new Resource($"{Node}/{Storage}", Storage, Node, ResourceKind.Storage,
                        Status ?? "unknown", Disk: Disk, MaxDisk: MaxDisk, StorageType: StorageType),
                _ => null
            };
        }
    }
}
