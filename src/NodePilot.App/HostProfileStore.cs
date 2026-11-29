using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using NodePilot.Proxmox;

namespace NodePilot.App;

internal sealed record HostProfile(string Address, string Name, string TokenId, byte[]? Authority, byte[]? ProtectedSecret,
    ProxmoxAuthentication Mode = ProxmoxAuthentication.ApiToken, string? Account = null,
    [property: JsonPropertyName("RequiresTotp")] bool RequiresSecondFactor = false,
    ServerCertificatePin? CertificatePin = null)
{
    [JsonIgnore]
    public string Login => Mode == ProxmoxAuthentication.Password ? Account ?? "" : TokenId;

    public static HostProfile Create(HostInput input, bool remember, bool requiresSecondFactor)
    {
        var profile = new HostProfile(input.Endpoint.Origin.AbsoluteUri, input.Endpoint.Name,
            input.Mode == ProxmoxAuthentication.ApiToken ? input.Login : "", input.Authority, null, input.Mode,
            input.Mode == ProxmoxAuthentication.Password ? input.Login : null, requiresSecondFactor, input.CertificatePin);
        if (!remember) return profile;
        var bytes = Encoding.UTF8.GetBytes(input.Secret);
        try { return profile with { ProtectedSecret = ProtectedData.Protect(bytes, profile.Entropy(), DataProtectionScope.CurrentUser) }; }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public string? GetSecret()
    {
        if (ProtectedSecret is null) return null;
        var bytes = ProtectedData.Unprotect(ProtectedSecret, Entropy(), DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private byte[] Entropy() => SHA256.HashData(Encoding.UTF8.GetBytes(Mode == ProxmoxAuthentication.Password
        ? $"{Address}\npassword\n{Account}" : $"{Address}\n{TokenId}"));
}

internal sealed class HostProfileStore(string path) : LocalListStore<HostProfile, string>(path, IsValid, profile => profile.Address)
{
    public static HostProfileStore ForCurrentUser() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NodePilot", "hosts.json"));

    private static bool IsValid(HostProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.Name) || string.IsNullOrEmpty(profile.Address) ||
            !Enum.IsDefined(profile.Mode) || string.IsNullOrWhiteSpace(profile.Login))
            return false;
        var endpoint = SiteEndpoint.Create(profile.Address, profile.Name);
        return endpoint.Origin.AbsoluteUri == profile.Address &&
            (profile.CertificatePin is null || (profile.Authority is null && profile.CertificatePin.IsFor(endpoint)));
    }
}
