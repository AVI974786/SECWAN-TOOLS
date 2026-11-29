using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using NodePilot.Proxmox;

namespace NodePilot.App;

internal sealed partial class Dashboard
{
    internal FrameworkElement VerifyHostManagement(string path)
    {
        var store = new HostProfileStore(path);
        var dashboard = new Dashboard(store);
        const string token = "reader@pve!fixture";
        const string tokenSecret = "00000000-0000-4000-8000-000000000001";
        const string account = "reader@pve";
        const string secret = " mot+de&passe ";
        try
        {
            var original = HostProfile.Create(new HostInput(SiteEndpoint.Create("old.exemple.net", "Ancien profil"),
                ProxmoxAuthentication.ApiToken, token, tokenSecret, null), remember: true, requiresSecondFactor: false);
            var legacy = JsonSerializer.SerializeToNode(original)!.AsObject();
            legacy.Remove(nameof(HostProfile.Mode));
            legacy.Remove(nameof(HostProfile.Account));
            legacy.Remove("RequiresTotp");
            legacy.Remove(nameof(HostProfile.CertificatePin));
            File.WriteAllText(path, new JsonArray(legacy).ToJsonString());
            var restored = store.Read()?.Single();
            if (restored?.Mode != ProxmoxAuthentication.ApiToken || restored.GetSecret() != tokenSecret)
                throw new InvalidOperationException("Un jeton enregistré avant cette version doit rester utilisable.");
            File.Delete(path);

            var dialog = new ConnectDialog((Style)surface.FindResource("Action"), null, (input, _) =>
            {
                if (input.Mode != ProxmoxAuthentication.Password || input.Login != account)
                    throw new ProxmoxException(ConnectionError.Unauthorized, "Connexion refusée.");
                var endpoint = input.Endpoint;
                if (endpoint.Origin.Port != 9443 || input.Secret != secret)
                    throw new InvalidOperationException("Le port doit être transmis et le mot de passe préservé à l’identique.");
                var expectedPin = new ServerCertificatePin(endpoint.Origin.AbsoluteUri, new string('A', 64));
                if (input.CertificatePin != expectedPin)
                    throw new ProxmoxException(ConnectionError.Tls, "Certificat de recette inconnu.",
                        new ServerCertificateReview(expectedPin, "pve.exemple.net", "CA de recette", DateTime.Now.AddDays(1), false));
                var snapshot = new NodePilot.Core.SiteSnapshot(endpoint.Origin.AbsoluteUri, endpoint.Name, "PVE 9.2",
                    DateTimeOffset.Now, false, []);
                return System.Threading.Tasks.Task.FromResult(new TestedHost(snapshot,
                    ProxmoxClient.ForAccount(endpoint, account, certificatePin: expectedPin)));
            }, profile => dashboard.SaveHost(null, profile));
            var host = dialog.VerifyValidation(secret);
            dashboard.AttachHost(host);
            dashboard.UpdateSiteOptions(host.Snapshot.Id);
            dashboard.UpdateButtons();
            var saved = dashboard.SelectedHost;
            if (saved?.GetSecret() != secret || saved.Mode != ProxmoxAuthentication.Password ||
                saved.Address != "https://pve.exemple.net:9443/" || File.ReadAllText(path).Contains(secret, StringComparison.Ordinal) ||
                saved.CertificatePin != new ServerCertificatePin(saved.Address, new string('A', 64)) ||
                !dashboard.Find<Button>("RemoveHost").IsEnabled)
                throw new InvalidOperationException("Le profil ou le secret mémorisé n’a pas été enregistré correctement.");

            var reopened = new Dashboard(store);
            reopened.UpdateSiteOptions(saved.Address);
            reopened.UpdateButtons();
            if (reopened.SelectedHost?.Address != saved.Address || reopened.SelectedHost.CertificatePin != saved.CertificatePin ||
                !reopened.Find<Button>("Reconnect").IsEnabled ||
                !reopened.Find<Button>("RemoveHost").IsEnabled)
                throw new InvalidOperationException("L’hôte enregistré ne peut pas être reconnecté après réouverture.");

            dashboard.SetBusy(true);
            if (!dashboard.Find<Button>("RemoveHost").IsEnabled)
                throw new InvalidOperationException("Le retrait doit rester disponible pendant l’actualisation.");
            dashboard.RemoveHost(saved);
            dashboard.ApplyInventory(saved.Address, host.Client, host.Snapshot);
            if (dashboard.snapshots.Count != 0 || dashboard.clients.Count != 0 || dashboard.Find<Button>("RemoveHost").IsEnabled ||
                store.Read()?.Count != 0 || new Dashboard(store).snapshots.Count != 0)
                throw new InvalidOperationException("Le retrait du dernier hôte n’a pas supprimé le profil et sa connexion.");
            if (new Dashboard(store).Find<Button>("ExitDemo").Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("Le retrait du dernier hôte ne doit pas réactiver la démo.");
            if (reopened.SelectedHost is not { } staleProfile) throw new InvalidOperationException("Profil de contrôle manquant.");
            try
            {
                reopened.SaveHost(staleProfile, staleProfile);
                throw new InvalidOperationException("Une fenêtre obsolète a pu restaurer l’hôte retiré.");
            }
            catch (IOException) { }
            return (FrameworkElement)dialog.Content;
        }
        finally
        {
            foreach (var client in dashboard.clients.Values) client.Dispose();
            File.Delete(path);
            File.Delete(path + ".lock");
        }
    }
}

internal sealed partial class ConnectDialog
{
    internal TestedHost VerifyValidation(string testSecret)
    {
        if (Mode != ProxmoxAuthentication.Password || remember.IsChecked == true)
            throw new InvalidOperationException("Le mot de passe doit être le mode par défaut avec une mémorisation facultative.");
        address.Text = "https://pve.exemple.net:8006";
        name.Text = "Mon cluster Proxmox";
        account.Text = "faux";
        realm.Text = "pve";
        secret.Password = testSecret;
        remember.IsChecked = true;
        port.Text = "65536";
        TestAsync().GetAwaiter().GetResult();
        if (save.IsEnabled || !status.Text.Contains("65535", StringComparison.Ordinal))
            throw new InvalidOperationException("Un port hors plage doit être refusé.");
        port.Text = "9443";
        TestAsync().GetAwaiter().GetResult();
        if (save.IsEnabled || status.Text != "Connexion refusée." || CommitVerified() || address.Text.Length == 0)
            throw new InvalidOperationException("L’échec de connexion n’a pas conservé le formulaire ouvert.");
        account.Text = "reader";
        ApproveAndRetry();
        if (!save.IsEnabled || status.Foreground != OkColor || !status.Text.Contains("Aucune ressource", StringComparison.Ordinal))
            throw new InvalidOperationException("Une connexion valide avec un inventaire vide doit pouvoir être enregistrée.");
        port.Text = "9444";
        if (save.IsEnabled || certificatePin is not null || CommitVerified())
            throw new InvalidOperationException("La modification du port doit invalider le test et l’approbation.");
        port.Text = "9443";
        ApproveAndRetry();
        if (!CommitVerified() || Result is null) throw new InvalidOperationException("La connexion testée ne s’enregistre pas.");
        return Result;

        void ApproveAndRetry()
        {
            TestAsync().GetAwaiter().GetResult();
            if (save.IsEnabled || reviewCertificate.Visibility != Visibility.Visible || pendingCertificate is null)
                throw new InvalidOperationException("Le certificat inconnu doit pouvoir être examiné avant l’ajout de l’hôte.");
            ApproveCertificate(pendingCertificate);
            TestAsync().GetAwaiter().GetResult();
        }
    }
}
