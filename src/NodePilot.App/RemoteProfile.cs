using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace NodePilot.App;

internal enum RemoteProtocol { Ssh, Rdp }

internal sealed record GuestLink(string Site, string Kind, string Id);

internal sealed record RemoteProfile(Guid Id, string Name, RemoteProtocol Protocol, string Host, int Port,
    string User, string KeyFile, string Group, bool Favorite, DateTimeOffset? LastOpened, GuestLink? Guest, string Route = "")
{
    [JsonIgnore] public string ProtocolLabel => Protocol == RemoteProtocol.Ssh ? "SSH" : "RDP";
    [JsonIgnore] public string Target => RemoteAddress.Format(Host, Port);
    [JsonIgnore] public string LastUse => LastOpened?.ToLocalTime().ToString("dd/MM/yyyy HH:mm") ?? "—";
    [JsonIgnore] public string Pin => Favorite ? "★" : "";
}

internal static class RemoteAddress
{
    public static int DefaultPort(RemoteProtocol protocol) => protocol == RemoteProtocol.Ssh ? 22 : 3389;

    public static (string Host, int Port, string User) Parse(string value, RemoteProtocol protocol, int? defaultPort = null)
    {
        var address = value.Trim();
        var user = "";
        var at = address.LastIndexOf('@');
        if (at >= 0 && protocol == RemoteProtocol.Ssh)
        {
            user = ValidateUser(address[..at]);
            if (user.Length == 0) throw new ArgumentException("Saisis l’utilisateur avant le caractère @.");
            address = address[(at + 1)..];
        }

        var port = defaultPort ?? DefaultPort(protocol);
        var host = address;
        if (address.StartsWith('['))
        {
            var end = address.IndexOf(']');
            if (end < 0) throw new ArgumentException("Ferme les crochets autour de l’adresse IPv6.");
            host = address[1..end];
            if (!IPAddress.TryParse(host, out var ipv6) || ipv6.AddressFamily != AddressFamily.InterNetworkV6)
                throw new ArgumentException("Les crochets doivent entourer une adresse IPv6.");
            if (end + 1 < address.Length) port = ParsePort(address[(end + 1)..]);
        }
        else if (!IPAddress.TryParse(address, out var ip) || ip.AddressFamily != AddressFamily.InterNetworkV6)
        {
            var colon = address.IndexOf(':');
            if (colon >= 0)
            {
                port = ParsePort(address[colon..]);
                host = address[..colon];
            }
        }
        return (ValidateHost(host), port, user);
    }

    private static int ParsePort(string suffix)
    {
        if (!suffix.StartsWith(':') || !int.TryParse(suffix.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
            port is < 1 or > 65535)
            throw new ArgumentException("Le port doit être compris entre 1 et 65535.");
        return port;
    }

    private static string ValidateHost(string host)
    {
        if (host.Length == 0) throw new ArgumentException("Saisis un nom d’hôte ou une adresse IP.");
        if (IPAddress.TryParse(host, out var ip) && (ip.AddressFamily == AddressFamily.InterNetworkV6 || host == ip.ToString()))
            return ip.ToString();
        try { host = new IdnMapping().GetAscii(host); }
        catch (ArgumentException) { throw new ArgumentException("Le nom DNS ou l’adresse IP est invalide."); }
        if (host.Length > 254 || !DnsPattern.IsMatch(host) || NumericPattern.IsMatch(host))
            throw new ArgumentException("Saisis un nom DNS ou une IP, suivi éventuellement de :port.");
        return host;
    }

    public static string ValidateUser(string user, RemoteProtocol protocol = RemoteProtocol.Ssh)
    {
        user = user.Trim();
        if (user.Length != 0 && (protocol == RemoteProtocol.Ssh ? !UserPattern.IsMatch(user) : user.Length > 128 || HasControl(user)))
            throw new ArgumentException("Le nom d’utilisateur contient un caractère non pris en charge.");
        return user;
    }

    public static string ValidateRoute(string value, RemoteProtocol protocol)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var (host, port, user) = Parse(value, protocol, protocol == RemoteProtocol.Rdp ? 443 : 22);
        if (user.Length > 0 && !JumpUserPattern.IsMatch(user))
            throw new ArgumentException("L’utilisateur du bastion accepte les lettres ASCII, chiffres, points, tirets et tirets bas.");
        var address = port == (protocol == RemoteProtocol.Rdp ? 443 : 22)
            ? host.Contains(':') ? $"[{host}]" : host
            : Format(host, port);
        return user.Length == 0 ? address : $"{user}@{address}";
    }

    public static bool IsValid(RemoteProfile profile)
    {
        try
        {
            return profile.Id != Guid.Empty && Enum.IsDefined(profile.Protocol) &&
                profile.Name is { Length: > 0 and <= 100 } && !HasControl(profile.Name) &&
                profile.Group is { Length: <= 80 } && !HasControl(profile.Group) &&
                profile.User is not null && profile.KeyFile is not null && profile.Host is not null &&
                profile.Route is not null && ValidateRoute(profile.Route, profile.Protocol) == profile.Route &&
                ValidateUser(profile.User, profile.Protocol) == profile.User &&
                (profile.KeyFile.Length == 0 || (Path.IsPathFullyQualified(profile.KeyFile) && !HasControl(profile.KeyFile))) &&
                Parse(profile.Target, profile.Protocol) == (profile.Host, profile.Port, "") &&
                (profile.Protocol == RemoteProtocol.Ssh || profile.KeyFile.Length == 0) &&
                (profile.Guest is null || !string.IsNullOrEmpty(profile.Guest.Site) && !string.IsNullOrEmpty(profile.Guest.Kind) &&
                    !string.IsNullOrEmpty(profile.Guest.Id));
        }
        catch (ArgumentException) { return false; }
    }

    public static bool HasControl(string text) => Array.Exists(text.ToCharArray(), char.IsControl);

    public static string Format(string host, int port) =>
        host.Contains(':') ? $"[{host}]:{port}" : $"{host}:{port}";

    // Regexes are constructed directly so the no-SDK build can use the same code.
    private static readonly Regex DnsPattern = new(@"\A(?:[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?\.)*[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?\.?\z", RegexOptions.NonBacktracking);
    private static readonly Regex NumericPattern = new(@"\A[0-9.]+\z", RegexOptions.NonBacktracking);
    private static readonly Regex UserPattern = new(@"\A[\p{L}\p{N}_][\p{L}\p{N}_.+\\@\-$]{0,127}\z", RegexOptions.NonBacktracking);
    private static readonly Regex JumpUserPattern = new(@"\A[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,127}\z", RegexOptions.NonBacktracking);
}

internal static class RemoteLaunch
{
    public static ProcessStartInfo Create(RemoteProfile profile, string systemDirectory, bool transfer = false)
    {
        if (!RemoteAddress.IsValid(profile)) throw new ArgumentException("Ce profil de connexion est invalide.");
        if (transfer && profile.Protocol != RemoteProtocol.Ssh) throw new ArgumentException("Le transfert SFTP nécessite un profil SSH.");
        var path = profile.Protocol == RemoteProtocol.Ssh
            ? Path.Combine(systemDirectory, "OpenSSH", transfer ? "sftp.exe" : "ssh.exe")
            : Path.Combine(systemDirectory, "mstsc.exe");
        var start = new ProcessStartInfo(path) { UseShellExecute = false };
        if (profile.Protocol == RemoteProtocol.Rdp)
        {
            start.ArgumentList.Add("/v:" + profile.Target);
            start.ArgumentList.Add("/prompt");
            return start;
        }
        if (transfer)
        {
            var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (Directory.Exists(documents)) start.WorkingDirectory = documents;
        }
        start.ArgumentList.Add(transfer ? "-P" : "-p");
        start.ArgumentList.Add(profile.Port.ToString(CultureInfo.InvariantCulture));
        if (profile.User.Length != 0)
        {
            start.ArgumentList.Add(transfer ? "-o" : "-l");
            start.ArgumentList.Add(transfer ? "User=" + profile.User : profile.User);
        }
        if (profile.KeyFile.Length != 0)
        {
            start.ArgumentList.Add("-i");
            start.ArgumentList.Add(profile.KeyFile);
            start.ArgumentList.Add("-o");
            start.ArgumentList.Add("IdentitiesOnly=yes");
        }
        start.ArgumentList.Add("-o");
        start.ArgumentList.Add("StrictHostKeyChecking=ask");
        if (profile.Route.Length != 0)
        {
            start.ArgumentList.Add("-J");
            start.ArgumentList.Add(profile.Route);
        }
        start.ArgumentList.Add("--");
        start.ArgumentList.Add(transfer && profile.Host.Contains(':') ? $"[{profile.Host}]" : profile.Host);
        return start;
    }

    public static void Open(RemoteProfile profile, bool transfer = false)
    {
        var start = Create(profile, Environment.SystemDirectory, transfer);
        ValidateDependencies(profile, start);
        if (profile.Protocol == RemoteProtocol.Rdp && (profile.User.Length != 0 || profile.Route.Length != 0))
        {
            var path = Path.Combine(Path.GetTempPath(), $"nodepilot-{Guid.NewGuid():N}.rdp");
            var document = $"full address:s:{profile.Target}\r\nusername:s:{profile.User}\r\nprompt for credentials:i:1\r\nenablecredsspsupport:i:1\r\nauthentication level:i:2\r\n";
            if (profile.Route.Length > 0)
                document += $"gatewayhostname:s:{profile.Route}\r\ngatewayusagemethod:i:1\r\ngatewayprofileusagemethod:i:1\r\n";
            File.WriteAllText(path, document, System.Text.Encoding.Unicode);
            start.ArgumentList.Insert(0, path);
            try
            {
                var remote = Process.Start(start) ?? throw new InvalidOperationException("Le client Windows n’a pas démarré.");
                _ = CleanProfileAsync(remote, path);
            }
            catch
            {
                File.Delete(path);
                throw;
            }
            return;
        }
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Le client Windows n’a pas démarré.");
    }

    public static void ValidateDependencies(RemoteProfile profile, ProcessStartInfo start)
    {
        if (!File.Exists(start.FileName))
            throw new InvalidOperationException(profile.Protocol == RemoteProtocol.Ssh
                ? "OpenSSH Client est absent. Active-le dans les fonctionnalités facultatives de Windows."
                : "Connexion Bureau à distance (mstsc.exe) est indisponible sur ce poste.");
        if (profile.KeyFile.Length != 0 && !File.Exists(profile.KeyFile))
            throw new InvalidOperationException("La clé privée de ce profil est introuvable. Modifie le profil pour choisir son nouvel emplacement.");
    }

    private static async Task CleanProfileAsync(Process process, string path)
    {
        using (process)
        {
            try { await process.WaitForExitAsync().ConfigureAwait(false); }
            finally
            {
                try { File.Delete(path); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
