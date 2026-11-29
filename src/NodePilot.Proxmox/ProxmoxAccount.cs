using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NodePilot.Proxmox;

public enum ProxmoxAuthentication { ApiToken, Password }

[Flags]
public enum ProxmoxSecondFactor { None = 0, Totp = 1, Recovery = 2 }

public sealed record ProxmoxFactorCode(ProxmoxSecondFactor Method, string Value)
{
    private static readonly Regex RecoveryPattern = new(@"\A[0-9a-fA-F]{4}(?:-[0-9a-fA-F]{4}){3}\z", RegexOptions.NonBacktracking);

    public static bool IsValid(ProxmoxSecondFactor method, string value) => method switch
    {
        ProxmoxSecondFactor.Totp => value.Length is (6 or 8) && value.All(char.IsAsciiDigit),
        ProxmoxSecondFactor.Recovery => value.Length == 19 && RecoveryPattern.IsMatch(value),
        _ => false
    };

    public override string ToString() => Method.ToString();
}

public static class ProxmoxAccount
{
    private static readonly Regex AccountPattern = new(
        @"\A[^@!:/\\;\s\p{Cc}]+@[A-Za-z0-9_.-]+\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static string Normalize(string login, string realm)
    {
        login = login.Trim();
        realm = realm.Trim();
        if (login.Length == 0) throw new ArgumentException("Saisis ton identifiant Proxmox.");
        if (!login.Contains('@'))
        {
            if (realm.Length == 0) throw new ArgumentException("Saisis le domaine indiqué sur l’écran de connexion Proxmox.");
            login += "@" + realm;
        }
        if (login.Length > 256 || !AccountPattern.IsMatch(login))
            throw new ArgumentException("Indique un compte Proxmox au format utilisateur@domaine, par exemple root@pam.");
        return login;
    }
}

public sealed partial class ProxmoxClient
{
    private const string SessionExpired = "Session Proxmox expirée ou refusée. Sélectionne l’hôte puis clique sur Reconnecter.";
    private const string ChallengePrefix = "PVE:!tfa!";
    private readonly SemaphoreSlim ticketRefresh = new(1, 1);
    private TicketSession? sessionTicket;

    public bool UsedSecondFactor { get; private set; }

    public static ProxmoxClient ForAccount(SiteEndpoint endpoint, string login, byte[]? trustedAuthority = null,
        ServerCertificatePin? certificatePin = null) =>
        new(endpoint, null, ProxmoxAccount.Normalize(login, ""), trustedAuthority, certificatePin, null, TimeProvider.System);

    internal static ProxmoxClient ForAccount(SiteEndpoint endpoint, string login, HttpMessageHandler handler, TimeProvider clock) =>
        new(endpoint, null, ProxmoxAccount.Normalize(login, ""), null, null, handler, clock);

    public async Task SignInAsync(string password, Func<ProxmoxSecondFactor, CancellationToken, Task<ProxmoxFactorCode?>>? requestFactor,
        CancellationToken cancellationToken = default)
    {
        if (account is null) throw new InvalidOperationException("Ce client utilise un jeton API.");
        if (password.Length == 0) throw new ArgumentException("Saisis le mot de passe Proxmox.");
        var response = await RequestTicketAsync(password, null,
            "Connexion refusée. Vérifie ton identifiant, ton domaine et ton mot de passe.", cancellationToken).ConfigureAwait(false);
        var secondFactor = IsChallenge(response);
        if (secondFactor)
        {
            if (response.Ticket is not { Length: > 0 and <= 16384 } challenge)
                throw new ProxmoxException(ConnectionError.SecondFactor, "Proxmox a demandé une double authentification avec un défi illisible.");
            var methods = ReadMethods(challenge);
            if (methods == ProxmoxSecondFactor.None)
                throw new ProxmoxException(ConnectionError.SecondFactor,
                    "Les méthodes proposées par ce compte nécessitent l’interface web. Utilise le mode Jeton API pour cet hôte.");
            if (requestFactor is null)
                throw new ProxmoxException(ConnectionError.SecondFactor, "Proxmox demande une double authentification. Clique sur Reconnecter pour saisir le code.");
            var factor = await requestFactor(methods, cancellationToken).ConfigureAwait(false);
            if (factor is null)
                throw new ProxmoxException(ConnectionError.SecondFactor, "Saisie du code d’authentification annulée.");
            var code = factor.Value.Trim();
            if ((methods & factor.Method) == 0 || !ProxmoxFactorCode.IsValid(factor.Method, code))
                throw new ProxmoxException(ConnectionError.SecondFactor, "Vérifie le format du code pour la méthode sélectionnée.");
            var answer = factor.Method == ProxmoxSecondFactor.Recovery ? $"recovery:{code.ToLowerInvariant()}" : $"totp:{code}";
            response = await RequestTicketAsync(answer, challenge,
                "Code d’authentification refusé. Relance le test avec un code récent.", cancellationToken).ConfigureAwait(false);
            if (IsChallenge(response))
                throw new ProxmoxException(ConnectionError.SecondFactor, "Proxmox demande un autre facteur d’authentification. Utilise un jeton API pour cet hôte.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        var verified = VerifyTicket(response);
        UsedSecondFactor = secondFactor;
        Volatile.Write(ref sessionTicket, verified);
    }

    private async Task<TicketSession> GetSessionAsync(CancellationToken cancellationToken)
    {
        var current = Volatile.Read(ref sessionTicket) ?? throw new ProxmoxException(ConnectionError.Unauthorized, SessionExpired);
        if (current.RenewAfter > clock.GetUtcNow()) return current;

        await ticketRefresh.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            current = Volatile.Read(ref sessionTicket) ?? throw new ProxmoxException(ConnectionError.Unauthorized, SessionExpired);
            if (current.RenewAfter > clock.GetUtcNow()) return current;
            var response = await RequestTicketAsync(current.Value, null, SessionExpired, cancellationToken).ConfigureAwait(false);
            if (IsChallenge(response)) throw new ProxmoxException(ConnectionError.SecondFactor, SessionExpired);
            var renewed = VerifyTicket(response);
            Volatile.Write(ref sessionTicket, renewed);
            return renewed;
        }
        finally { ticketRefresh.Release(); }
    }

    private async Task<PveTicket> RequestTicketAsync(string password, string? challenge, string unauthorized, CancellationToken cancellationToken)
    {
        var body = new List<KeyValuePair<string, string>>(4)
        {
            new("username", account!),
            new("password", password),
            new("new-format", "1")
        };
        if (challenge is not null) body.Add(new("tfa-challenge", challenge));
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint.Origin, "api2/json/access/ticket"))
        {
            Content = new FormUrlEncodedContent(body)
        };
        return await SendAsync<PveTicket>(request, unauthorized, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsChallenge(PveTicket response) =>
        response.Ticket?.StartsWith(ChallengePrefix, StringComparison.Ordinal) == true ||
        response.NeedTfa.ValueKind == JsonValueKind.True ||
        (response.NeedTfa.ValueKind == JsonValueKind.Number && response.NeedTfa.TryGetInt32(out var number) && number != 0) ||
        (response.NeedTfa.ValueKind == JsonValueKind.String && response.NeedTfa.GetString() == "1");

    private static ProxmoxSecondFactor ReadMethods(string ticket)
    {
        if (!ticket.StartsWith(ChallengePrefix, StringComparison.Ordinal)) return ProxmoxSecondFactor.Totp;
        var end = ticket.IndexOf(':', ChallengePrefix.Length);
        if (end < 0) throw new ProxmoxException(ConnectionError.SecondFactor, "Défi de double authentification Proxmox incomplet.");
        try
        {
            using var challenge = JsonDocument.Parse(Uri.UnescapeDataString(ticket[ChallengePrefix.Length..end]));
            var options = challenge.RootElement;
            if (options.ValueKind != JsonValueKind.Object) throw new JsonException();
            var methods = ProxmoxSecondFactor.None;
            if (options.TryGetProperty("totp", out var totp) && totp.ValueKind == JsonValueKind.True)
                methods |= ProxmoxSecondFactor.Totp;
            if (options.TryGetProperty("recovery", out var recovery) && recovery.ValueKind == JsonValueKind.Array && recovery.GetArrayLength() > 0)
                methods |= ProxmoxSecondFactor.Recovery;
            return methods;
        }
        catch (JsonException)
        {
            throw new ProxmoxException(ConnectionError.SecondFactor, "Défi de double authentification Proxmox illisible.");
        }
    }

    private TicketSession VerifyTicket(PveTicket response)
    {
        if (response.Ticket is not { Length: > 4 and <= 8192 } ticket || !ticket.StartsWith("PVE:", StringComparison.Ordinal) ||
            ticket.Any(character => character < '!' || character >= '\u007f' || character is '"' or ',' or ';' or '\\'))
            throw InvalidResponse();

        var csrf = response.CsrfToken;
        if (csrf is { Length: > 4096 } || csrf?.Any(c => c < '!' || c >= '\u007f') == true) csrf = null;
        return new TicketSession(ticket, csrf, clock.GetUtcNow().AddMinutes(90));
    }

    private sealed record PveTicket([property: JsonPropertyName("ticket")] string? Ticket,
        [property: JsonPropertyName("CSRFPreventionToken")] string? CsrfToken,
        [property: JsonPropertyName("NeedTFA")] JsonElement NeedTfa);
    private sealed record TicketSession(string Value, string? CsrfToken, DateTimeOffset RenewAfter);
}
