using System;
using System.Linq;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace NodePilot.Proxmox;

public sealed record ServerCertificatePin(string Origin, string Sha256)
{
    public bool IsFor(SiteEndpoint endpoint) => Origin == endpoint.Origin.AbsoluteUri &&
        Sha256 is { Length: 64 } && Sha256.All(char.IsAsciiHexDigit);
}

public sealed record ServerCertificateReview(ServerCertificatePin Pin, string Subject, string Issuer,
    DateTime ExpiresAt, bool NameMismatch);

public sealed partial class ProxmoxClient
{
    private sealed class CertificateRejectedException(string message, ServerCertificateReview? certificate) : AuthenticationException(message)
    {
        public ServerCertificateReview? Certificate { get; } = certificate;
    }

    private bool ValidateServerCertificate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None && certificatePin is null) return true;
        var status = X509ChainStatusFlags.NoError;
        if (chain is not null)
            foreach (var item in chain.ChainStatus)
                status |= item.Status;

        var target = $"{endpoint.Origin.Host}:{endpoint.Origin.Port}";
        var review = ReviewCertificate(certificate, errors, status);
        if (certificatePin is not null && review is not null)
        {
            if (string.Equals(certificatePin.Sha256, review.Pin.Sha256, StringComparison.OrdinalIgnoreCase)) return true;
            throw new CertificateRejectedException(
                $"Le certificat de {target} a changé. Vérifie la nouvelle empreinte avant de continuer.", review);
        }

        var message = status.HasFlag(X509ChainStatusFlags.Revoked)
            ? $"Le certificat HTTPS de {target} a été révoqué. Remplace-le sur le serveur."
            : status.HasFlag(X509ChainStatusFlags.NotTimeValid)
            ? $"Un certificat de {target} est expiré ou sa date de validité n’a pas commencé. Vérifie la date Windows et les certificats du serveur."
            : errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch)
            ? $"Le certificat proposé par {target} ne correspond pas au nom d’hôte saisi. Reprends l’adresse HTTPS exacte du navigateur ou configure un certificat pour ce nom."
            : (status & (X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain)) != 0
            ? authority is null
                ? $"Windows ne reconnaît pas l’autorité du certificat sur {target}. Vérifie le port dans l’adresse du navigateur. Si l’autorité est privée, charge le fichier pve-root-ca.pem de ce cluster."
                : $"Le certificat de {target} ne remonte pas à la CA privée chargée. Vérifie le port, l’autorité du cluster et la chaîne présentée par le serveur."
            : errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable)
            ? $"Aucun certificat HTTPS reçu sur {target}. Vérifie ce port dans l’adresse du navigateur."
            : $"La chaîne du certificat HTTPS de {target} a été refusée. Vérifie le certificat dans le navigateur sur ce même port.";
        if (review is not null) message += " Tu peux examiner l’empreinte dans Certificat privé.";
        throw new CertificateRejectedException(message, review);
    }

    private ServerCertificateReview? ReviewCertificate(X509Certificate? certificate, SslPolicyErrors errors, X509ChainStatusFlags status)
    {
        const X509ChainStatusFlags trustErrors = X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain |
            X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation;
        if (certificate is not X509Certificate2 leaf || errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable) ||
            (status & ~trustErrors) != 0)
            return null;
        var now = clock.GetUtcNow().UtcDateTime;
        if (now < leaf.NotBefore.ToUniversalTime() || now > leaf.NotAfter.ToUniversalTime()) return null;

        var pin = new ServerCertificatePin(endpoint.Origin.AbsoluteUri, leaf.GetCertHashString(HashAlgorithmName.SHA256));
        return new ServerCertificateReview(pin, CertificateName(leaf.Subject), CertificateName(leaf.Issuer),
            leaf.NotAfter, errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch));
    }

    private static string CertificateName(string name) => new(name.Where(c => !char.IsControl(c) &&
        char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).Take(180).ToArray());

    private ProxmoxException ExplainTlsFailure(Exception error)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
            if (current is CertificateRejectedException rejected)
                return new ProxmoxException(ConnectionError.Tls, rejected.Message, rejected.Certificate);

        return new ProxmoxException(ConnectionError.Tls,
            $"Échec de la connexion TLS avec {endpoint.Origin.Host}:{endpoint.Origin.Port}. Vérifie l’adresse HTTPS utilisée dans le navigateur.");
    }
}
