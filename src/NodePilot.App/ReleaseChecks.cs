using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace NodePilot.App;

internal sealed partial class Dashboard
{
    internal void VerifyReleaseUi()
    {
        var menu = Find<Menu>("AppMenu");
        var notice = Find<Button>("ReleaseNotice");
        Check(menu.Items.Count == 6 && notice.Visibility == Visibility.Collapsed, "Menus principaux et annonce masquée au démarrage");
        availableRelease = new(new Version(49, 0, 0), new Uri("https://github.com/test/NodePilot/releases/tag/v49.0.0"));
        RenderReleaseNotice();
        Check(notice.Visibility == Visibility.Visible && Equals(notice.Content, "Mise à jour · 49.0.0"),
            "Une version disponible apparaît dans la barre de menus");
        availableRelease = null;
        RenderReleaseNotice();
    }
}

internal static class ReleaseChecks
{
    internal static async Task VerifyAsync()
    {
        const string repository = "test/NodePilot";
        const string release = """
            {
              "draft": false, "prerelease": false, "tag_name": "v0.10.0",
              "html_url": "https://example.net/untrusted",
              "assets": [{"name": "NodePilot-0.10.0-x64.msi", "state": "uploaded"}]
            }
            """;
        Check(PublicReleases.IsRepository(repository) && !PublicReleases.IsRepository("test/..") &&
            !PublicReleases.IsRepository("https://github.com/test/NodePilot"), "Validation stricte du dépôt public");
        using var client = new HttpClient(new Feed(HttpStatusCode.OK, release));
        var latest = await PublicReleases.LatestAsync(repository, CancellationToken.None, client);
        Check(latest is not null && latest == new PublicRelease(new Version(0, 10, 0), new Uri("https://github.com/test/NodePilot/releases/tag/v0.10.0")) &&
            latest.Version > new Version(0, 8, 0), "Lien GitHub reconstruit et comparaison numérique des versions");
        foreach (var body in new[]
        {
            release.Replace("\"draft\": false", "\"draft\": true", StringComparison.Ordinal),
            release.Replace("\"prerelease\": false", "\"prerelease\": true", StringComparison.Ordinal),
            release.Replace("\"uploaded\"", "\"starter\"", StringComparison.Ordinal),
            release.Replace("v0.10.0", "v0.10.0-rc.1", StringComparison.Ordinal)
        })
        {
            using var excluded = new HttpClient(new Feed(HttpStatusCode.OK, body));
            Check(await PublicReleases.LatestAsync(repository, CancellationToken.None, excluded) is null,
                "Brouillons, préversions et fichiers incomplets sont ignorés");
        }
        using var empty = new HttpClient(new Feed(HttpStatusCode.NotFound, "{}"));
        Check(await PublicReleases.LatestAsync(repository, CancellationToken.None, empty) is null, "Absence de version traitée");

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var profile = new RemoteProfile(Guid.NewGuid(), "SSH", RemoteProtocol.Ssh, "internal.example", 2290,
            "ops", "", "", false, null, null, $"ops@127.0.0.1:{port}");
        var endpoint = DiagnosticEndpoint.FromProfile(profile);
        Check(endpoint == new DiagnosticEndpoint("127.0.0.1", port, "Bastion SSH"), "Diagnostic vers le bastion sur son port personnalisé");
        Check((await ConnectionDiagnostic.ProbeAsync(endpoint, CancellationToken.None)).Reachable, "Port TCP local joignable");
        listener.Stop();
        Check(!(await ConnectionDiagnostic.ProbeAsync(endpoint, CancellationToken.None)).Reachable, "Port TCP fermé détecté");

        var sftp = RemoteLaunch.Create(profile with { Host = "2001:db8::1" }, Environment.SystemDirectory, transfer: true);
        Check(Path.GetFileName(sftp.FileName) == "sftp.exe" && sftp.ArgumentList[0] == "-P" &&
            sftp.ArgumentList[1] == "2290" && sftp.ArgumentList[3] == "User=ops" &&
            sftp.ArgumentList[^3] == profile.Route && sftp.ArgumentList[^1] == "[2001:db8::1]",
            "SFTP conserve le port, l’utilisateur, le bastion et l’IPv6 du profil SSH");
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidDataException(label);
    }

    private sealed class Feed(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Check(request.RequestUri?.AbsoluteUri == "https://api.github.com/repos/test/NodePilot/releases/latest" &&
                request.Method == HttpMethod.Get && request.Headers.Authorization is null && request.Headers.UserAgent.Count == 1,
                "Requête GitHub publique et limitée aux métadonnées");
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}
