using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Controls;
using NodePilot.Core;

namespace NodePilot.App;

internal sealed partial class Dashboard
{
    internal void VerifyRemoteWorkspace(string path)
    {
        var (host, port, user) = RemoteAddress.Parse("ops@pve.exemple.net:2222", RemoteProtocol.Ssh);
        Check((host, port, user) == ("pve.exemple.net", 2222, "ops"), "Adresse SSH et port personnalisé");
        Check(RemoteAddress.Parse("[2001:db8::20]:3390", RemoteProtocol.Rdp) == ("2001:db8::20", 3390, ""), "Adresse RDP IPv6");
        Check(RemoteAddress.Parse("2001:db8::20", RemoteProtocol.Ssh).Port == 22, "Port standard SSH en IPv6");
        Check(RemoteAddress.Parse("desktop", RemoteProtocol.Rdp).Port == 3389, "Port standard RDP");
        foreach (var input in new[] { "-oProxyCommand=bad", "server:65536", "x /admin", "x\r\ny", "[server]:22", "server/../../" })
        {
            try
            {
                RemoteAddress.Parse(input, RemoteProtocol.Ssh);
                throw new InvalidOperationException($"Une adresse invalide a été acceptée. {input}");
            }
            catch (ArgumentException) { }
        }

        var demo = DemoInventory.Create(DateTimeOffset.Now).First();
        var site = demo with { Id = "https://pve.exemple.net:8006/", IsDemo = false };
        var vm = site.Resources.First(resource => resource.IsGuest);
        var guest = new InventoryEntry(site, vm);
        var ssh = new RemoteProfile(Guid.NewGuid(), "Cluster · Serveur Linux", RemoteProtocol.Ssh, host, port, user, "",
            "Infrastructure", true, DateTimeOffset.Now.AddMinutes(-12), LinkFor(guest));
        var rdp = new RemoteProfile(Guid.NewGuid(), "Bureau Windows", RemoteProtocol.Rdp, "2001:db8::20", 3390, "", "",
            "Bureaux", false, null, null);
        var remote = new RemoteProfile(Guid.NewGuid(), "Serveur de sauvegarde", RemoteProtocol.Ssh, "pve-backup.exemple.net",
            22, "backup", "", @"Infrastructure\Sauvegardes", false, null, null);

        var sshCommand = RemoteLaunch.Create(ssh, Environment.SystemDirectory);
        Check(Path.GetFileName(sshCommand.FileName).Equals("ssh.exe", StringComparison.OrdinalIgnoreCase) &&
            sshCommand.ArgumentList.SequenceEqual(new[] { "-p", "2222", "-l", "ops", "-o", "StrictHostKeyChecking=ask", "--", host }), "Arguments du client OpenSSH");
        var keyPath = Path.Combine(Environment.SystemDirectory, "NodePilot fixture", "une cle privee");
        var keyed = RemoteLaunch.Create(ssh with { KeyFile = keyPath }, Environment.SystemDirectory);
        Check(keyed.ArgumentList[5] == keyPath, "Le chemin de clé avec des espaces est transmis comme un seul argument");
        var rdpCommand = RemoteLaunch.Create(rdp, Environment.SystemDirectory);
        Check(Path.GetFileName(rdpCommand.FileName).Equals("mstsc.exe", StringComparison.OrdinalIgnoreCase) &&
            rdpCommand.ArgumentList.SequenceEqual(new[] { "/v:[2001:db8::20]:3390", "/prompt" }), "Arguments du client RDP");
        VerifyNativeSsh(sshCommand);

        var store = new RemoteProfileStore(path);
        try
        {
            var legacy = JsonSerializer.SerializeToNode(ssh)!.AsObject();
            legacy.Remove("Route");
            File.WriteAllText(path, new JsonArray(legacy).ToJsonString());
            Check(store.Read()?.Single().Route == "", "Compatibilité du carnet NodePilot 0.4");
            File.Delete(path);
            store.Write([], [rdp, ssh, remote]);
            var window = new Dashboard(remoteStore: store);
            Check(window.remoteProfiles.SequenceEqual(new[] { rdp, ssh, remote }), "Persistance des profils après redémarrage");
            Check(window.RemoteForGuest(guest, RemoteProtocol.Ssh) == ssh &&
                window.RemoteForGuest(guest with { Site = site with { Id = "https://autre.exemple.net/" } }, RemoteProtocol.Ssh) is null,
                "Le même VMID sur deux hôtes ne partage pas le profil");
            window.snapshots.Clear();
            window.snapshots.Add(site);
            window.UpdateSiteOptions();
            window.Find<RadioButton>("RemoteTab").IsChecked = true;
            Check(window.remoteVisible && window.RemoteTable.Items.Count == 3, "Navigation vers le carnet");
            window.RenderRemote(ssh.Id);
            window.FocusRemoteGuest();
            Check(!window.remoteVisible && window.grid.SelectedItem is ResourceRow { Entry: var entry } && SameResource(entry, guest),
                "Retour depuis le profil vers la machine Proxmox liée");
            Check((string)window.Find<Button>("GuestSsh").Content == "SSH", "La machine affiche son raccourci SSH lié");
            window.Find<RadioButton>("RemoteTab").IsChecked = true;
            window.Find<RadioButton>("RemoteFavorites").IsChecked = true;
            Check(window.SelectedRemote?.Id == ssh.Id && window.RemoteTable.Items.Count == 1, "Filtrage des favoris");
            window.Find<RadioButton>("RemoteRecent").IsChecked = true;
            Check(window.RemoteTable.Items.Count == 1, "Les profils sans lancement sont exclus des récents");
            window.Find<RadioButton>("RemoteAll").IsChecked = true;
            window.Find<ComboBox>("RemoteProtocolFilter").SelectedIndex = 2;
            Check(window.SelectedRemote?.Id == rdp.Id && window.RemoteTable.Items.Count == 1, "Filtrage RDP");
            window.Find<ComboBox>("RemoteProtocolFilter").SelectedIndex = 0;
            window.SelectRemoteFolder("Infrastructure");
            Check(window.RemoteTable.Items.Count == 2, "Le dossier parent inclut ses sous-dossiers");
            window.SelectRemoteFolder("Infrastructure / Sauvegardes");
            Check(window.RemoteTable.Items.Count == 1 && window.SelectedRemote?.Id == remote.Id,
                "Le sous-dossier affiche uniquement ses connexions");
            window.RefreshRemoteFolders();
            Check(window.RemoteFolder.SelectedItem is TreeViewItem { Tag: RemoteFolderPath { Path: "Infrastructure / Sauvegardes" } },
                "Sélection du sous-dossier conservée après actualisation");
            window.SelectRemoteFolder("Infrastructure");
            window.RemoteSearch.Text = "sauvegarde backup";
            Check(window.SelectedRemote?.Id == remote.Id && window.RemoteTable.Items.Count == 1, "Recherche de plusieurs termes");
            window.WriteRemoteItems([ssh, rdp]);
            Check(store.Read()?.Count == 2, "Suppression persistante");
            window.Close();

            remoteProfiles = [ssh, rdp, remote];
            RefreshRemoteFolders();
            SelectRemoteFolder("Infrastructure / Sauvegardes");
            SelectRemoteFolder(null);
            Find<RadioButton>("RemoteTab").IsChecked = true;
            Find<RadioButton>("RemoteAll").IsChecked = true;
            RenderRemote(ssh.Id);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".lock");
        }
    }

    private static void VerifyNativeSsh(ProcessStartInfo start)
    {
        if (!File.Exists(start.FileName)) return;
        start.ArgumentList.Insert(0, "-G");
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        // Isolate the fixture from the testing user's personal OpenSSH config.
        start.ArgumentList.Insert(1, "-F");
        start.ArgumentList.Insert(2, "NUL");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Impossible de démarrer OpenSSH.");
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Check(process.ExitCode == 0 && output.Contains("port 2222", StringComparison.Ordinal) &&
            output.Contains("user ops", StringComparison.Ordinal), "OpenSSH valide la configuration sans ouvrir de connexion");
    }

    private static void Check(bool condition, string title)
    {
        if (!condition) throw new InvalidOperationException($"Échec de la recette. {title}");
    }
}
