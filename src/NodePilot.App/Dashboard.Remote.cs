using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NodePilot.Core;

namespace NodePilot.App;

internal sealed partial class Dashboard
{
    private readonly RemoteProfileStore? remoteStore;
    private List<RemoteProfile> remoteProfiles = [];
    private bool remoteStoreReadable = true;
    private bool remoteVisible;
    private bool updatingRemoteFilters;
    private string proxmoxStatus = "";
    private string remoteStatus = "Ctrl+J · Connexion rapide";

    private DataGrid RemoteTable => Find<DataGrid>("RemoteTable");
    private TreeView RemoteFolder => Find<TreeView>("RemoteFolder");
    private TextBox RemoteSearch => Find<TextBox>("RemoteSearch");
    private RemoteProfile? SelectedRemote => RemoteTable.SelectedItem as RemoteProfile;

    private void InitializeRemoteWorkspace()
    {
        var mark = BrandMark.Draw(64);
        Icon = mark;
        Find<Image>("Brand").Source = mark;
        Find<RadioButton>("ProxmoxTab").Checked += (_, _) => ShowWorkspace(Workspace.Proxmox);
        Find<RadioButton>("RemoteTab").Checked += (_, _) => ShowWorkspace(Workspace.Book);
        Find<Button>("QuickRemote").Click += (_, _) => OpenQuickRemote();
        Find<Button>("QuickAccess").Click += (_, _) => OpenQuickAccess();
        Find<Button>("NewRemote").Click += (_, _) => EditRemoteProfile(null);
        Find<Button>("ImportRemote").Click += (_, _) => ImportRemoteProfiles();
        Find<Button>("ExportRemote").Click += (_, _) => ExportRemoteProfiles();
        Find<Button>("EditRemote").Click += (_, _) => { if (SelectedRemote is { } item) EditRemoteProfile(item); };
        Find<Button>("OpenRemote").Click += (_, _) => { if (SelectedRemote is { } item) LaunchSavedRemote(item); };
        Find<Button>("TestRemote").Click += (_, _) => { if (SelectedRemote is { } item) OpenConnectionDiagnostic(item); };
        Find<Button>("FindRemoteGuest").Click += (_, _) => FocusRemoteGuest();
        Find<Button>("DeleteRemote").Click += (_, _) => DeleteRemoteProfile();
        Find<Button>("PinRemote").Click += (_, _) => ToggleRemoteFavorite();
        Find<Button>("GuestSsh").Click += (_, _) => OpenGuestRemote(RemoteProtocol.Ssh);
        Find<Button>("GuestRdp").Click += (_, _) => OpenGuestRemote(RemoteProtocol.Rdp);

        Find<RadioButton>("RemoteAll").Checked += (_, _) => RenderRemote();
        Find<RadioButton>("RemoteFavorites").Checked += (_, _) => RenderRemote();
        Find<RadioButton>("RemoteRecent").Checked += (_, _) => RenderRemote();
        RemoteSearch.TextChanged += (_, _) => RenderRemote();
        RemoteFolder.SelectedItemChanged += (_, _) => { if (!updatingRemoteFilters) RenderRemote(); };
        var protocol = Find<ComboBox>("RemoteProtocolFilter");
        protocol.ItemsSource = new[] { "Tous les types", "SSH", "RDP" };
        protocol.SelectedIndex = 0;
        protocol.SelectionChanged += (_, _) => RenderRemote();
        RemoteTable.SelectionChanged += (_, _) => RenderRemoteInspector();
        RemoteTable.SizeChanged += (_, args) => ResizeRemoteColumns(args.NewSize.Width);
        RemoteTable.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter || SelectedRemote is not { } item) return;
            args.Handled = true;
            LaunchSavedRemote(item);
        };
        RemoteTable.MouseDoubleClick += (_, args) =>
        {
            if (!InsideRemoteRow(args.OriginalSource as DependencyObject) || SelectedRemote is not { } item) return;
            args.Handled = true;
            LaunchSavedRemote(item);
        };
        try { remoteProfiles = remoteStore?.Read() ?? []; }
        catch (Exception error) when (error is IOException or JsonException or ArgumentException or UnauthorizedAccessException)
        {
            remoteStoreReadable = false;
            remoteStatus = $"Impossible de lire les profils. {error.Message}";
        }
        RefreshRemoteFolders();
        RenderRemote();
    }

    private void ResizeRemoteColumns(double width)
    {
        if (width <= 0) return;
        var columns = RemoteTable.Columns;
        var available = width - columns[0].Width.Value - columns[2].Width.Value - SystemParameters.VerticalScrollBarWidth;
        columns[1].Width = Math.Max(columns[1].MinWidth, Math.Floor(available * .34));
        columns[3].Width = Math.Max(columns[3].MinWidth, Math.Floor(available * .40));
        columns[4].Width = Math.Max(columns[4].MinWidth, Math.Floor(available * .26));
    }

    private static bool InsideRemoteRow(DependencyObject? element)
    {
        for (; element is Visual; element = VisualTreeHelper.GetParent(element))
            if (element is DataGridRow) return true;
        return false;
    }

    private void ShowWorkspace(Workspace workspace)
    {
        if (workspace != Workspace.Sessions) SetSessionFocus(false);
        remoteVisible = workspace == Workspace.Book;
        sessionsVisible = workspace == Workspace.Sessions;
        Find<Grid>("RemoteWorkspace").Visibility = remoteVisible ? Visibility.Visible : Visibility.Collapsed;
        Find<Grid>("SessionWorkspace").Visibility = sessionsVisible ? Visibility.Visible : Visibility.Collapsed;
        Find<Grid>("ProxmoxWorkspace").Visibility = workspace == Workspace.Proxmox ? Visibility.Visible : Visibility.Collapsed;
        UpdateProxmoxToolbar();
        Find<StackPanel>("RemoteTools").Visibility = remoteVisible ? Visibility.Visible : Visibility.Collapsed;
        Find<Button>("SessionQuick").Visibility = sessionsVisible ? Visibility.Visible : Visibility.Collapsed;
        Find<TextBlock>("StatusMode").Text = workspace switch
        {
            Workspace.Book => "Connexions", Workspace.Sessions => "Sessions", _ => "Proxmox · Inventaire et consoles"
        };
        RenderWorkspaceStatus();
    }

    private void RenderWorkspaceStatus()
    {
        var status = Find<TextBlock>("StatusLine");
        status.Text = remoteVisible ? remoteStatus
            : sessionsVisible ? (SessionStrip.SelectedItem is SessionEntry entry ? entry.State : "Ctrl+J · Connexion rapide")
            : proxmoxStatus;
        status.ToolTip = status.Text;
    }

    private void ReportRemote(string message)
    {
        remoteStatus = message;
        if (!remoteVisible && !sessionsVisible) proxmoxStatus = message;
        RenderWorkspaceStatus();
    }

    private void RefreshRemoteFolders()
    {
        var previous = (RemoteFolder.SelectedItem as TreeViewItem)?.Tag as RemoteFolderPath;
        var expanded = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var item in RemoteFolder.Items.OfType<TreeViewItem>()) ReadExpanded(item);
        var folders = new RemoteFolderBranch("");
        foreach (var profile in remoteProfiles)
        {
            var parts = FolderParts(profile.Group);
            var parent = folders;
            parent.Count++;
            foreach (var part in parts)
            {
                if (!parent.Children.TryGetValue(part, out var child))
                    parent.Children.Add(part, child = new RemoteFolderBranch(part));
                child.Count++;
                parent = child;
            }
        }
        updatingRemoteFilters = true;
        RemoteFolder.Items.Clear();
        AddFolder(RemoteFolder.Items, new(null, "Tous les dossiers"), folders.Count, isRoot: true);
        foreach (var folder in folders.Children.Values) AddBranch(RemoteFolder.Items, folder, "");
        var unfiled = remoteProfiles.Count(item => FolderParts(item.Group).Length == 0);
        if (unfiled != 0) AddFolder(RemoteFolder.Items, new("", "Sans dossier"), unfiled, isRoot: true);
        SelectRemoteFolder(previous?.Path);
        updatingRemoteFilters = false;

        void ReadExpanded(TreeViewItem item)
        {
            if (item.IsExpanded && item.Tag is RemoteFolderPath { Path: { } path }) expanded.Add(path);
            foreach (var child in item.Items.OfType<TreeViewItem>()) ReadExpanded(child);
        }

        void AddBranch(ItemCollection items, RemoteFolderBranch branch, string parent)
        {
            var path = parent.Length == 0 ? branch.Name : $"{parent} / {branch.Name}";
            var item = AddFolder(items, new(path, branch.Name), branch.Count, isRoot: false);
            item.IsExpanded = expanded.Contains(path);
            foreach (var child in branch.Children.Values) AddBranch(item.Items, child, path);
        }
    }

    private static string[] FolderParts(string group) => group.Split(['/', '\\'],
        StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static string FolderPath(string group) => string.Join(" / ", FolderParts(group));

    private TreeViewItem AddFolder(ItemCollection items, RemoteFolderPath folder, int count, bool isRoot)
    {
        var item = new TreeViewItem
        {
            Tag = folder, Header = new { folder.Name, Count = count, Icon = isRoot ? "▤" : "▰" },
            ToolTip = folder.Path is { Length: > 0 } path ? path : folder.Name,
            HeaderTemplate = (DataTemplate)surface.FindResource("RemoteFolderHeader"),
            Style = (Style)surface.FindResource("RemoteTreeItem")
        };
        System.Windows.Automation.AutomationProperties.SetName(item, $"{folder.Name} · {count}");
        items.Add(item);
        return item;
    }

    private void SelectRemoteFolder(string? folder)
    {
        var chosen = FindFolder(RemoteFolder.Items) ?? (TreeViewItem)RemoteFolder.Items[0];
        chosen.IsSelected = true;

        TreeViewItem? FindFolder(ItemCollection items)
        {
            foreach (var item in items.OfType<TreeViewItem>())
            {
                if (item.Tag is RemoteFolderPath path && string.Equals(path.Path, folder, StringComparison.CurrentCultureIgnoreCase))
                    return item;
                if (FindFolder(item.Items) is { } child)
                {
                    item.IsExpanded = true;
                    return child;
                }
            }
            return null;
        }
    }

    private static bool InFolder(RemoteProfile profile, string? folder)
    {
        if (folder is null) return true;
        var path = FolderPath(profile.Group);
        return path.Equals(folder, StringComparison.CurrentCultureIgnoreCase) ||
            (folder.Length != 0 && path.StartsWith(folder + " / ", StringComparison.CurrentCultureIgnoreCase));
    }

    private IEnumerable<RemoteProfile> FilterRemote(string? folder, int protocol, bool favorites, bool recent, string query)
    {
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var filtered = remoteProfiles.Where(item =>
            InFolder(item, folder) &&
            (protocol == 0 || (int)item.Protocol == protocol - 1) &&
            (!favorites || item.Favorite) && (!recent || item.LastOpened is not null) &&
            terms.All(term => ContainsRemote(item, term)));
        return recent ? filtered.OrderByDescending(item => item.LastOpened)
            : filtered.OrderBy(item => FolderPath(item.Group).Length == 0)
                .ThenBy(item => FolderPath(item.Group), StringComparer.CurrentCultureIgnoreCase)
                .ThenByDescending(item => item.Favorite).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase);
    }

    private static bool ContainsRemote(RemoteProfile item, string term) =>
        new[] { item.Name, item.Group, item.Target, item.User, item.ProtocolLabel }.Any(value =>
            value.Contains(term, StringComparison.CurrentCultureIgnoreCase));

    private void RenderRemote(Guid? preferred = null)
    {
        var id = preferred ?? SelectedRemote?.Id;
        var folder = (RemoteFolder.SelectedItem as TreeViewItem)?.Tag as RemoteFolderPath;
        var profiles = FilterRemote(folder?.Path,
            Find<ComboBox>("RemoteProtocolFilter").SelectedIndex, Find<RadioButton>("RemoteFavorites").IsChecked == true,
            Find<RadioButton>("RemoteRecent").IsChecked == true, RemoteSearch.Text).ToArray();
        RemoteTable.ItemsSource = profiles;
        RemoteTable.SelectedItem = profiles.FirstOrDefault(item => item.Id == id) ?? profiles.FirstOrDefault();
        var currentFolder = folder?.Path is { Length: > 0 } path ? path : folder?.Name ?? "Tous les dossiers";
        Find<TextBlock>("RemoteOverview").Text = $"{currentFolder}  ·  {profiles.Length} {(profiles.Length == 1 ? "profil" : "profils")}";
        var empty = Find<TextBlock>("RemoteEmpty");
        empty.Text = !remoteStoreReadable ? "Impossible de lire le carnet local."
            : remoteProfiles.Count == 0 ? "Ajoute un profil SSH ou RDP pour retrouver tes serveurs ici."
            : "Aucun profil dans cette vue.";
        empty.Visibility = profiles.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RenderRemoteInspector();
    }

    private void RenderRemoteInspector()
    {
        var item = SelectedRemote;
        Find<TextBlock>("RemoteDetailType").Text = item?.ProtocolLabel ?? "";
        Find<TextBlock>("RemoteDetailName").Text = item?.Name ?? "Aucun profil";
        Find<TextBlock>("RemoteDetailTarget").Text = item?.Target ?? "Utilise Connexion rapide pour ouvrir un serveur sans créer de profil.";
        Find<StackPanel>("RemoteDetailActions").Visibility = item is null ? Visibility.Collapsed : Visibility.Visible;
        var facts = Find<StackPanel>("RemoteFacts");
        facts.Children.Clear();
        if (item is null) return;
        Find<Button>("PinRemote").Content = item.Favorite ? "Retirer des favoris" : "Ajouter aux favoris";
        Find<Button>("FindRemoteGuest").Visibility = item.Guest is null ? Visibility.Collapsed : Visibility.Visible;
        AddFact(facts, "Authentification", item.Protocol == RemoteProtocol.Rdp ? "Client Bureau à distance Windows"
            : item.KeyFile.Length != 0 ? $"Clé OpenSSH · {Path.GetFileName(item.KeyFile)}"
            : "Configuration OpenSSH, agent ou saisie interactive");
        if (item.User.Length != 0) AddFact(facts, "Utilisateur", item.User);
        if (item.Group.Length != 0) AddFact(facts, "Dossier", FolderPath(item.Group));
        if (item.Route.Length != 0) AddFact(facts, item.Protocol == RemoteProtocol.Ssh ? "Bastion" : "Passerelle RDP", item.Route);
        if (item.Guest is { } guest)
        {
            var type = guest.Kind == nameof(ResourceKind.Qemu) ? "VM" : "LXC";
            var site = snapshots.Find(snapshot => snapshot.Id == guest.Site)?.Name ?? guest.Site;
            AddFact(facts, "Machine Proxmox liée", $"{type} {guest.Id}\n{site}");
        }
        AddFact(facts, "Dernier lancement", item.LastUse);
    }

    private void EditRemoteProfile(RemoteProfile? original, RemoteProtocol preferred = RemoteProtocol.Ssh, InventoryEntry? guest = null)
    {
        var selectedFolder = ((RemoteFolder.SelectedItem as TreeViewItem)?.Tag as RemoteFolderPath)?.Path;
        var dialog = new RemoteDialog(surface, original, preferred, guest?.Resource.Name, guest?.Site.Name, false, draft =>
        {
            if (guest is not null) draft = draft with { Guest = LinkFor(guest) };
            SaveRemoteItem(draft);
            if (original is null)
            {
                Find<RadioButton>("RemoteAll").IsChecked = true;
                SelectRemoteFolder(draft.Group.Length == 0 ? null : FolderPath(draft.Group));
                Find<ComboBox>("RemoteProtocolFilter").SelectedIndex = 0;
                RemoteSearch.Clear();
            }
            RenderRemote(draft.Id);
            SetGuestRemoteActions();
        }, selectedFolder) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            Find<RadioButton>("RemoteTab").IsChecked = true;
            ReportRemote(original is null ? "Profil enregistré." : "Profil mis à jour.");
        }
    }

    private void OpenQuickRemote()
    {
        new RemoteDialog(surface, null, RemoteProtocol.Ssh, null, null, true, profile =>
        {
            OpenSession(profile);
        }) { Owner = this }.ShowDialog();
    }

    private void ImportRemoteProfiles()
    {
        var count = 0;
        var corrected = 0;
        var dialog = new ImportDialog(surface, remoteProfiles, chosen =>
        {
            var changes = chosen.ToDictionary(item => item.Id);
            var merged = remoteProfiles.Select(item => changes.Remove(item.Id, out var update) ? update : item).ToList();
            count = changes.Count;
            corrected = chosen.Count - count;
            merged.AddRange(chosen.Where(item => changes.ContainsKey(item.Id)));
            WriteRemoteItems(merged);
            Find<RadioButton>("RemoteAll").IsChecked = true;
            SelectRemoteFolder(null);
            Find<ComboBox>("RemoteProtocolFilter").SelectedIndex = 0;
            RemoteSearch.Clear();
            RenderRemote(chosen[0].Id);
            SetGuestRemoteActions();
        }) { Owner = this };
        if (dialog.ShowDialog() == true) ReportRemote($"{count} profil(s) importé(s) · {corrected} port(s) corrigé(s).");
    }

    private void ExportRemoteProfiles()
    {
        if (remoteProfiles.Count == 0)
        {
            ReportRemote("Le carnet est vide.");
            return;
        }
        var dialog = new SaveFileDialog
        {
            Filter = "Archive NodePilot (*.json)|*.json", FileName = "NodePilot-Connexions.json",
            Title = "Exporter le carnet de connexions", AddExtension = true
        };
        if (dialog.ShowDialog(this) != true) return;
        UpdateRemoteProfile(() =>
        {
            File.WriteAllBytes(dialog.FileName, RemoteImport.Export(remoteProfiles));
            ReportRemote($"{remoteProfiles.Count} profil(s) exporté(s).");
        });
    }

    private void LaunchSavedRemote(RemoteProfile profile) => LaunchSavedRemote(profile, transfer: false);

    private void LaunchSavedRemote(RemoteProfile profile, bool transfer)
    {
        try { OpenSession(profile, transfer); }
        catch (Exception error) when (IsSessionError(error))
        {
            MessageBox.Show(this, error.Message, $"Connexion {profile.ProtocolLabel}", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        RecordRemoteLaunch(profile);
    }

    private void RecordRemoteLaunch(RemoteProfile profile)
    {
        if (remoteProfiles.Find(item => item.Id == profile.Id) is not { } saved) return;
        try { SaveRemoteItem(saved with { LastOpened = DateTimeOffset.Now }); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ReportRemote($"Historique indisponible. {error.Message}");
        }
    }

    private void SaveRemoteItem(RemoteProfile item)
    {
        var change = new List<RemoteProfile>(remoteProfiles);
        var at = change.FindIndex(current => current.Id == item.Id);
        if (at < 0) change.Add(item);
        else change[at] = item;
        WriteRemoteItems(change);
        RenderRemote(item.Id);
    }

    private void WriteRemoteItems(List<RemoteProfile> items)
    {
        if (!remoteStoreReadable) throw new IOException("Vérifie le fichier connections.json dans %LOCALAPPDATA%\\NodePilot, puis redémarre.");
        try { remoteStore?.Write(remoteProfiles, items); }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new IOException("Le carnet local a changé ou est devenu illisible.", error);
        }
        remoteProfiles = items;
        RefreshRemoteFolders();
    }

    private void DeleteRemoteProfile()
    {
        if (SelectedRemote is not { } item ||
            MessageBox.Show(this, $"Supprimer « {item.Name} » du carnet local ?", "Supprimer un profil",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        UpdateRemoteProfile(() =>
        {
            WriteRemoteItems(remoteProfiles.Where(current => current.Id != item.Id).ToList());
            RenderRemote();
            SetGuestRemoteActions();
            ReportRemote("Profil supprimé.");
        });
    }

    private void ToggleRemoteFavorite()
    {
        if (SelectedRemote is not { } item) return;
        UpdateRemoteProfile(() => SaveRemoteItem(item with { Favorite = !item.Favorite }));
    }

    private void UpdateRemoteProfile(Action update)
    {
        try { update(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, error.Message, "Carnet de connexions", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static GuestLink LinkFor(InventoryEntry entry) => new(entry.Site.Id, entry.Resource.Kind.ToString(), entry.Resource.Id);

    private RemoteProfile? RemoteForGuest(InventoryEntry guest, RemoteProtocol protocol) =>
        remoteProfiles.FirstOrDefault(item => item.Guest == LinkFor(guest) && item.Protocol == protocol);

    private void FocusRemoteGuest()
    {
        if (SelectedRemote?.Guest is not { } link) return;
        var site = snapshots.Find(item => item.Id == link.Site);
        var vm = site?.Resources.FirstOrDefault(item => item.Id == link.Id && item.Kind.ToString() == link.Kind);
        if (site is null || vm is null)
        {
            ReportRemote("Machine liée absente de l’inventaire. Vérifie la connexion à l’hôte Proxmox et les droits du jeton.");
            return;
        }
        Find<RadioButton>("ProxmoxTab").IsChecked = true;
        SelectInventoryEntry(new InventoryEntry(site, vm));
    }

    private void OpenGuestRemote(RemoteProtocol protocol)
    {
        if (grid.SelectedItem is not ResourceRow { Entry.Site.IsDemo: false, Entry.Resource.IsGuest: true, Entry.Resource.IsTemplate: false } row) return;
        if (RemoteForGuest(row.Entry, protocol) is { } item) LaunchSavedRemote(item);
        else EditRemoteProfile(null, protocol, row.Entry);
    }

    private void SetGuestRemoteActions()
    {
        var row = grid.SelectedItem as ResourceRow;
        var available = row is { Entry.Site.IsDemo: false, Entry.Resource.IsGuest: true, Entry.Resource.IsTemplate: false };
        Find<UniformGrid>("GuestConnections").Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        if (!available || row is null) return;
        foreach (var (button, protocol) in new[] { ("GuestSsh", RemoteProtocol.Ssh), ("GuestRdp", RemoteProtocol.Rdp) })
        {
            var item = RemoteForGuest(row.Entry, protocol);
            var control = Find<Button>(button);
            control.Content = item is null ? (protocol == RemoteProtocol.Ssh ? "SSH…" : "RDP…") : item.ProtocolLabel;
            control.ToolTip = item is null ? "Associer un profil de connexion à cette machine" : $"Lancer vers {item.Target}";
        }
    }

    private sealed record RemoteFolderPath(string? Path, string Name);

    private sealed class RemoteFolderBranch(string name)
    {
        public string Name { get; } = name;
        public int Count { get; set; }
        public SortedDictionary<string, RemoteFolderBranch> Children { get; } = new(StringComparer.CurrentCultureIgnoreCase);
    }
}
