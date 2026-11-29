using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NodePilot.Core;
using NodePilot.Proxmox;

namespace NodePilot.App;

internal sealed partial class Dashboard
{
    private readonly HostProfileStore? profileStore;
    private List<HostProfile> profiles = [];
    private bool profileStoreReadable = true;

    private SiteSnapshot? SelectedSite => siteFilter.SelectedItem is SiteChoice { Id: not null } choice
        ? snapshots.Find(site => site.Id == choice.Id) : null;

    private HostProfile? SelectedHost => SelectedSite is { IsDemo: false } site
        ? profiles.Find(host => host.Address == site.Id) : null;

    private void InitializeHosts()
    {
        connect.Click += (_, _) => OpenHostDialog(null);
        Find<Button>("WelcomeConnect").Click += (_, _) => OpenHostDialog(null);
        Find<Button>("StartDemo").Click += (_, _) => StartDemo();
        Find<Button>("ExitDemo").Click += (_, _) => ExitDemo();
        Find<Button>("Reconnect").Click += (_, _) =>
        {
            if (SelectedHost is { } profile) OpenHostDialog(profile);
        };
        Find<Button>("RemoveHost").Click += (_, _) => ConfirmHostRemoval();
        var removeMenu = (MenuItem)siteFilter.ContextMenu.Items[0];
        removeMenu.Click += (_, _) => ConfirmHostRemoval();
        siteFilter.PreviewMouseRightButtonDown += (_, args) =>
        {
            if (args.OriginalSource is DependencyObject element &&
                ItemsControl.ContainerFromElement(siteFilter, element) is ListBoxItem item)
                item.IsSelected = true;
        };
        siteFilter.ContextMenuOpening += (_, args) => args.Handled = SelectedSite is null;
        siteFilter.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Delete || SelectedSite is null) return;
            ConfirmHostRemoval();
            args.Handled = true;
        };
        Find<Button>("OpenHostPortal").Click += (_, _) =>
        {
            if (SelectedHost is { } profile) OpenPortal(profile.Address);
        };
        siteFilter.SelectionChanged += (_, _) =>
        {
            if (updatingSites) return;
            Render();
            UpdateButtons();
        };

        try
        {
            profiles = profileStore?.Read() ?? [];
            foreach (var profile in profiles)
            {
                snapshots.Add(new(profile.Address, profile.Name, "Déconnecté", DateTimeOffset.MinValue, false, []));
                failedSites.Add(profile.Address);
            }
            SetStatus(profiles.Count == 0 ? "Aucun hôte configuré." : "Sélectionne un hôte pour gérer sa connexion.");
            if (profiles.Exists(CanRestoreSession))
                ContentRendered += OnHostsContentRendered;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            profileStoreReadable = false;
            SetStatus($"Impossible de lire les hôtes enregistrés. {error.Message}");
        }
    }

    private void UpdateHostActions()
    {
        var site = SelectedSite;
        var profile = SelectedHost;
        var demo = site?.IsDemo == true;
        var details = Find<TextBlock>("HostStatus");
        details.Visibility = site is null ? Visibility.Collapsed : Visibility.Visible;
        Find<StackPanel>("HostActions").Visibility = details.Visibility;
        Find<Button>("ExitDemo").Visibility = snapshots.Exists(item => item.IsDemo) ? Visibility.Visible : Visibility.Collapsed;
        var reconnect = Find<Button>("Reconnect");
        reconnect.Visibility = profile is null ? Visibility.Collapsed : Visibility.Visible;
        reconnect.IsEnabled = !busy && profile is not null;
        Find<Button>("OpenHostPortal").Visibility = reconnect.Visibility;
        var remove = Find<Button>("RemoveHost");
        remove.IsEnabled = demo || profile is not null;
        remove.Content = demo ? "Retirer ce site démo" : "Retirer l’hôte…";
        ((MenuItem)siteFilter.ContextMenu.Items[0]).Header = remove.Content;
        if (profile is not null)
        {
            var state = !clients.ContainsKey(profile.Address) ? "Déconnecté"
                : failedSites.Contains(profile.Address) ? "Actualisation en échec" : "Connecté";
            details.Text = $"{state}\n{profile.Address}";
        }
        else details.Text = demo ? "Données fictives" : "";
        details.ToolTip = details.Text;
    }

    private void StartDemo()
    {
        if (snapshots.Count != 0) return;
        snapshots.AddRange(DemoInventory.Create(DateTimeOffset.Now));
        Find<RadioButton>("OverviewNav").IsChecked = true;
        ResetSitesView("Démonstration · Données fictives");
    }

    private void ExitDemo()
    {
        if (snapshots.RemoveAll(item => item.IsDemo) == 0) return;
        ResetSitesView("Démonstration fermée.");
    }

    private void OpenHostDialog(HostProfile? original)
    {
        if (busy) return;
        SetBusy(true);
        try
        {
            var dialog = new ConnectDialog((Style)surface.FindResource("Action"), original,
                (input, cancellationToken) =>
                {
                    if (original is null && profiles.Exists(profile => profile.Address == input.Endpoint.Origin.AbsoluteUri))
                        throw new ArgumentException("Cet hôte est déjà enregistré. Sélectionne-le dans la liste et clique sur Reconnecter.");
                    return ProbeHostAsync(input, cancellationToken);
                }, profile => SaveHost(original, profile)) { Owner = this };
            if (dialog.ShowDialog() != true || dialog.Result is not { } result) return;
            AttachHost(result);
            UpdateSiteOptions(result.Snapshot.Id);
            search.Clear();
            Render();
            polling.Start();
            SetStatus($"{result.Snapshot.Name} · {result.Snapshot.Version} · {result.Snapshot.Resources.Count} ressources visibles");
        }
        finally { SetBusy(false); }
    }

    private static async Task<TestedHost> ProbeHostAsync(HostInput input, CancellationToken cancellationToken)
    {
        var candidate = input.Mode == ProxmoxAuthentication.Password
            ? ProxmoxClient.ForAccount(input.Endpoint, input.Login, input.Authority, input.CertificatePin)
            : new ProxmoxClient(input.Endpoint, input.Login, input.Secret, input.Authority, input.CertificatePin);
        try
        {
            if (input.Mode == ProxmoxAuthentication.Password)
                await candidate.SignInAsync(input.Secret, input.RequestFactor, cancellationToken);
            var snapshot = await candidate.ReadInventoryAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return new TestedHost(snapshot, candidate);
        }
        catch
        {
            candidate.Dispose();
            throw;
        }
    }

    private void SaveHost(HostProfile? original, HostProfile profile)
    {
        var updated = new List<HostProfile>(profiles);
        if (original is null) updated.Add(profile);
        else updated[updated.IndexOf(original)] = profile;
        WriteProfiles(updated);
    }

    private void WriteProfiles(List<HostProfile> updated)
    {
        if (!profileStoreReadable)
            throw new IOException("La liste des hôtes enregistrés est illisible. Vérifie hosts.json dans %LOCALAPPDATA%\\NodePilot.");
        try { profileStore?.Write(profiles, updated); }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new IOException("La liste des hôtes enregistrés est illisible.", error);
        }
        profiles = updated;
    }

    private void AttachHost(TestedHost host)
    {
        var id = host.Snapshot.Id;
        if (activeTrend?.SiteId == id)
        {
            StopTrendRequest();
            activeTrend = null;
        }
        if (clients.Remove(id, out var previous))
        {
            CloseGuestConsoles(id);
            previous.Dispose();
        }
        clients.Add(id, host.Client);
        snapshots.RemoveAll(site => site.IsDemo);
        var index = snapshots.FindIndex(site => site.Id == id);
        if (index < 0) snapshots.Add(host.Snapshot);
        else snapshots[index] = host.Snapshot;
        failedSites.Remove(id);
    }

    private void ConfirmHostRemoval()
    {
        if (SelectedSite is { IsDemo: true } demo)
        {
            snapshots.Remove(demo);
            ResetSitesView($"{demo.Name} retiré de la démonstration.");
            return;
        }
        if (SelectedHost is not { } profile) return;
        try
        {
            var decision = MessageBox.Show(this,
                $"Retirer « {profile.Name} » de NodePilot ?\n\n{profile.Address}\n\nLe profil et le secret mémorisé seront effacés de ce PC.",
                "Retirer un hôte", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (decision == MessageBoxResult.Yes) RemoveHost(profile);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Impossible de retirer l’hôte. {error.Message}", "Retrait impossible", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RemoveHost(HostProfile profile)
    {
        WriteProfiles(profiles.Where(item => item.Address != profile.Address).ToList());
        if (activeTrend?.SiteId == profile.Address)
        {
            StopTrendRequest();
            activeTrend = null;
        }
        CloseGuestConsoles(profile.Address);
        if (clients.Remove(profile.Address, out var client)) client.Dispose();
        failedSites.Remove(profile.Address);
        snapshots.RemoveAll(site => site.Id == profile.Address);
        if (clients.Count == 0) polling.Stop();
        ResetSitesView($"{profile.Name} retiré de NodePilot.");
    }

    private void ResetSitesView(string message)
    {
        UpdateSiteOptions();
        search.Clear();
        Render();
        UpdateButtons();
        SetStatus(message);
    }

    private async void OnHostsContentRendered(object? sender, EventArgs args)
    {
        ContentRendered -= OnHostsContentRendered;
        var remembered = profiles.Where(CanRestoreSession).ToArray();
        if (remembered.Length == 0) return;
        var cancellationToken = shuttingDown.Token;
        var errors = new List<string>();
        SetBusy(true);
        SetStatus("Reconnexion des hôtes mémorisés…");
        try
        {
            foreach (var profile in remembered)
            {
                if (!profiles.Contains(profile)) continue;
                try
                {
                    var endpoint = SiteEndpoint.Create(profile.Address, profile.Name);
                    var input = new HostInput(endpoint, profile.Mode, profile.Login, profile.GetSecret()!, profile.Authority,
                        CertificatePin: profile.CertificatePin);
                    var host = await ProbeHostAsync(input, cancellationToken);
                    if (cancellationToken.IsCancellationRequested)
                    {
                        host.Client.Dispose();
                        return;
                    }
                    if (!profiles.Contains(profile))
                    {
                        host.Client.Dispose();
                        continue;
                    }
                    AttachHost(host);
                }
                catch (CryptographicException)
                {
                    if (profiles.Contains(profile)) errors.Add($"{profile.Name} · Ressaisis le secret via Reconnecter.");
                }
                catch (Exception error) when (error is ArgumentException or ProxmoxException)
                {
                    if (profiles.Contains(profile)) errors.Add($"{profile.Name} · {error.Message}");
                }
            }
            UpdateSiteOptions();
            Render();
            if (clients.Count > 0) polling.Start();
            if (clients.Count > 0 || errors.Count > 0)
                SetStatus(errors.Count == 0 ? $"{clients.Count} hôte(s) reconnecté(s)." : string.Join(" | ", errors));
        }
        catch (OperationCanceledException) { }
        finally { SetBusy(false); }
    }

    private static bool CanRestoreSession(HostProfile profile) => profile.ProtectedSecret is not null && !profile.RequiresSecondFactor;
}
