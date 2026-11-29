using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NodePilot.App;

internal sealed partial class Dashboard
{
    private void InitializeMenus()
    {
        var bar = Find<Menu>("AppMenu");
        var file = Section("_Fichier");
        Add(file, "_Nouveau profil…", () => EditRemoteProfile(null));
        Add(file, "_Importer des connexions…", () => { Navigate("RemoteTab"); ImportRemoteProfiles(); });
        Add(file, "_Exporter le carnet…", ExportRemoteProfiles, () => remoteProfiles.Count > 0);
        file.Items.Add(new Separator());
        Add(file, "_Quitter", Close, shortcut: "Alt+F4");

        var connections = Section("_Connexions");
        Add(connections, "Connexion _rapide…", OpenQuickRemote, shortcut: "Ctrl+J");
        Add(connections, "_Accès direct…", OpenQuickAccess, shortcut: "Ctrl+Maj+K");
        connections.Items.Add(new Separator());
        Add(connections, "_Lancer le profil", () => WithProfile(LaunchSavedRemote), HasProfile, "Entrée");
        Add(connections, "Transfert _SFTP…", () => WithProfile(item => LaunchSavedRemote(item, transfer: true)),
            () => remoteVisible ? SelectedRemote?.Protocol == RemoteProtocol.Ssh :
                sessionsVisible && SessionStrip.SelectedItem is SessionEntry { Profile.Protocol: RemoteProtocol.Ssh });
        Add(connections, "_Tester le port…", () => WithProfile(OpenConnectionDiagnostic),
            () => HasProfile() || (sessionsVisible && SessionStrip.SelectedItem is SessionEntry { Profile: not null }));
        Add(connections, "_Modifier le profil…", () => WithProfile(item => EditRemoteProfile(item)), HasProfile);
        Add(connections, "_Dupliquer le profil…", () => WithProfile(DuplicateConnection), HasProfile);
        Add(connections, "_Copier l’adresse", () => WithProfile(item => CopyTarget(item.Target)),
            () => HasProfile() || (sessionsVisible && SessionStrip.SelectedItem is SessionEntry { Profile: not null }));

        var proxmox = Section("_Proxmox");
        Add(proxmox, "_Ajouter un hôte…", () => { Navigate("ProxmoxTab"); OpenHostDialog(null); }, () => !busy);
        Add(proxmox, "_Actualiser", () => _ = RefreshAsync(), () => clients.Count > 0 && !busy, "F5");
        Add(proxmox, "Ouvrir la _console", OpenGuestConsole, () => !remoteVisible && !sessionsVisible && console.IsEnabled && console.IsVisible);
        Add(proxmox, "Ouvrir le _portail web", OpenPortal, () => !remoteVisible && !sessionsVisible && portal.IsVisible);
        Add(proxmox, "_Démonstration", () => { Navigate("ProxmoxTab"); StartDemo(); }, () => snapshots.Count == 0);

        var session = Section("_Sessions");
        Add(session, "Voir les sessions", () => Navigate("SessionsTab"));
        Add(session, "Session _suivante", () => MoveSession(1), () => sessions.Count > 1);
        Add(session, "Session _précédente", () => MoveSession(-1), () => sessions.Count > 1);
        Add(session, "_Fermer l’onglet actif", () =>
        {
            if (SessionStrip.SelectedItem is SessionEntry entry) CloseSession(entry);
        }, () => sessionsVisible && SessionStrip.SelectedItem is SessionEntry);

        var viewMenu = Section("_Affichage");
        Add(viewMenu, "_Inventaire Proxmox", () => Navigate("ProxmoxTab"));
        Add(viewMenu, "_Carnet", () => Navigate("RemoteTab"));
        Add(viewMenu, "_Sessions", () => Navigate("SessionsTab"));
        Add(viewMenu, "Mode _focus des sessions", () =>
        {
            Navigate("SessionsTab");
            SetSessionFocus(!sessionFocus);
        }, () => sessions.Count > 0, "Ctrl+Maj+F11");

        var help = Section("A_ide");
        Add(help, "_Vérifier les mises à jour…", () => _ = CheckUpdatesAsync(manual: true));
        if (PublicReleases.Repository is null)
            Add(help, "Configurer le _dépôt GitHub…", ConfigureReleaseRepository);
        Add(help, "Versions sur _GitHub", OpenReleasesPage, () => ReleaseRepository is not null);
        help.Items.Add(new Separator());
        Add(help, "À _propos de NodePilot", ShowAbout);
        bar.SetValue(KeyboardNavigation.DirectionalNavigationProperty, KeyboardNavigationMode.Cycle);

        MenuItem Section(string label)
        {
            var item = new MenuItem { Header = label, Foreground = Brushes.White, Padding = new Thickness(9, 5, 9, 5) };
            bar.Items.Add(item);
            return item;
        }

        static void Add(MenuItem parent, string title, Action run, Func<bool>? enabled = null, string shortcut = "")
        {
            var item = new MenuItem
            {
                Header = title, InputGestureText = shortcut,
                Foreground = SystemColors.MenuTextBrush
            };
            parent.Items.Add(item);
            item.Click += (_, _) => run();
            if (enabled is not null)
                parent.SubmenuOpened += (sender, args) =>
                {
                    if (ReferenceEquals(sender, args.OriginalSource)) item.IsEnabled = enabled();
                };
        }
    }

    private void Navigate(string tab) => Find<RadioButton>(tab).IsChecked = true;

    private bool HasProfile() => remoteVisible && SelectedRemote is not null;

    private void WithProfile(Action<RemoteProfile> action)
    {
        var profile = remoteVisible ? SelectedRemote : sessionsVisible ? (SessionStrip.SelectedItem as SessionEntry)?.Profile : null;
        if (profile is not null) action(profile);
    }

    private void MoveSession(int step)
    {
        if (sessions.Count == 0) return;
        var index = SessionStrip.SelectedIndex;
        SelectSession(sessions[(index < 0 ? 0 : index + sessions.Count + step) % sessions.Count]);
    }

    private void CopyTarget(string address)
    {
        try { Clipboard.SetText(address); }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            MessageBox.Show(this, "Le presse-papiers est indisponible.", "NodePilot");
        }
    }

    private void DuplicateConnection(RemoteProfile original)
    {
        var name = original.Name.Length > 92 ? original.Name[..92] : original.Name;
        var copy = original with
        {
            Id = Guid.NewGuid(), Name = name + " (copie)", LastOpened = null, Guest = null
        };
        var dialog = new RemoteDialog(surface, copy, copy.Protocol, null, null, false, draft =>
        {
            SaveRemoteItem(draft);
            Find<RadioButton>("RemoteAll").IsChecked = true;
            SelectRemoteFolder(draft.Group.Length == 0 ? null : FolderPath(draft.Group));
            Find<ComboBox>("RemoteProtocolFilter").SelectedIndex = 0;
            RemoteSearch.Clear();
            RenderRemote(draft.Id);
        }, title: "Dupliquer le profil") { Owner = this };
        if (dialog.ShowDialog() == true) ReportRemote("Profil dupliqué.");
    }
}
