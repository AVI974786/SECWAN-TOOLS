using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace NodePilot.App;

internal sealed partial class Dashboard
{
    internal FrameworkElement VerifyImportSources(string stem)
    {
        var paths = new List<string>();
        var directory = Directory.CreateDirectory(stem + "-imports");
        string Fixture(string suffix, string text, Encoding? encoding = null)
        {
            var path = Path.Combine(directory.FullName, suffix.TrimStart('-'));
            File.WriteAllText(path, text, encoding ?? new UTF8Encoding(false));
            paths.Add(path);
            return path;
        }
        try
        {
            Fixture("-mRemoteNG.xml", """
                <Connections xmlns="http://mremoteng.org" FullFileEncryption="False">
                  <Node Name="Production" Type="Container" Protocol="SSH2" Username="ops" Port="2222">
                    <Node Name="Linux · API" Type="Connection" Hostname="api.example.test" InheritProtocol="True"
                          InheritPort="True" InheritUsername="True" Password="SECRET-FIXTURE"/>
                    <Node Name="Bureaux" Type="Container">
                      <Node Name="Windows · Support" Type="Connection" Hostname="support.example.test" Protocol="RDP" Username="alice" Domain="AVI"/>
                    </Node>
                    <Node Name="À ignorer" Type="Connection" Protocol="VNC" Hostname="vnc.example.test"/>
                  </Node>
                </Connections>
                """);
            Fixture("-mRemoteNG-chiffre.xml", "<Connections FullFileEncryption=\"True\">opaque</Connections>");
            Fixture("-invalid-xml.xml", """<!DOCTYPE Connections [<!ENTITY local SYSTEM "file:///C:/Windows/win.ini">]><Connections>&local;</Connections>""");
            Fixture("-MobaXterm.mxtsessions", """
                [Bookmarks]
                SubRep=Atelier\Accès directs
                Bord bureautique=#91#4%desk.example.test%3392%LAB\alice%0#extras
                Sauvegarde=#109#0%storage.example.test%22%backup%%0%0%%jump.example.test#extras
                """);
            Fixture("-PuTTY.reg", """
                Windows Registry Editor Version 5.00

                [HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions\Atelier%20Linux]
                "HostName"="ssh.example.test"
                "Protocol"="ssh"
                "PortNumber"=dword:000008ae
                "UserName"="admin"
                "PublicKeyFile"="C:\\Fixture\\cle.ppk"
                """, Encoding.Unicode);
            Fixture("-OpenSSH.config", """
                Host lab
                    HostName lab.example.test
                    User labuser # Local account
                    ProxyJump ops@jump.example.test:2230
                Host jump
                    HostName jump.example.test
                Host *
                    Port 2220
                    IdentityFile ~/.ssh/id_fixture
                Match exec "echo ignored"
                    User ignored
                """);
            Fixture("-Bureau.rdp", """
                full address:s:[2001:db8::8]:3394
                username:s:DOMAIN\bob
                gatewayhostname:s:rdg.example.test
                gatewayusagemethod:i:1
                password 51:b:SECRET-FIXTURE
                """, Encoding.Unicode);
            Fixture("-Annuaire.csv", """"
                Name;Hostname;Protocol;Port;Username;Folder;Favorite;Password
                "Bureau ""QA""";qa.example.test;RDP;3388;qauser;Recette;true;SECRET-FIXTURE
                Linux dupliqué;API.example.test;SSH;2222;ops;Doublons;false;
                Entrée invalide;foo /bar;SSH;22;ops;Recette;false;
                """");
            Fixture("-Remmina.remmina", """
                [remmina]
                name=Poste Linux
                protocol=SSH
                server=linux.example.test:2227
                username=remmina-op
                group=Laboratoire
                password=SECRET-FIXTURE
                """);
            Fixture("-Devolutions.rdm", """
                <RDMExport>
                  <Version>2</Version>
                  <Connections>
                    <Connection>
                      <Name>RDM SSH</Name><ConnectionType>SSHShell</ConnectionType><Group>Parc\Linux</Group><Port>22</Port>
                      <Terminal><Host>rdm-linux.example.test</Host><HostPort>2224</HostPort><UserName>rdmops</UserName></Terminal>
                      <SafePassword>SECRET-FIXTURE</SafePassword>
                    </Connection>
                    <Connection>
                      <Name>RDM Bureau</Name><ConnectionType>RDPConfigured</ConnectionType><Url>rdm-win.example.test:3399</Url>
                      <RDP><Host>rdm-win.example.test</Host><RDPPort>3389</RDPPort><UserName>lea</UserName><Domain>LAB</Domain><GatewayHostName>rdg.example.test</GatewayHostName></RDP>
                    </Connection>
                    <Connection><Name>Coffre</Name><ConnectionType>Group</ConnectionType></Connection>
                  </Connections>
                </RDMExport>
                """);
            Fixture("-coffre-protege.rdm", "UkRNQ2lwaGVyVGV4dA==");
            Fixture("-Devolutions.json", """
                {"Version":2,"Connections":[
                  {"Name":"RDM JSON","ConnectionType":77,"Port":22,"Terminal":{"Host":"json-linux.example.test","HostPort":2230},
                   "Username":"jsonops","Group":"Réunion\\Atelier","Password":"SECRET-FIXTURE"},
                  {"Name":"Non pris en charge","ConnectionType":"WebBrowser","Url":"https://ignore.example.test"}
                ]}
                """);
            Fixture("-inconnu.json", """{"version":2,"key":"not-a-connection-export"}""");
            var batch = RemoteImport.Read(paths);
            Check(batch.Profiles.Count == 14, $"Import des formats et exclusions ({batch.Profiles.Count})");
            var main = batch.Profiles.First().Profile;
            Check(main.Protocol == RemoteProtocol.Ssh && main.Port == 2222 && main.User == "ops" && main.Group == "Production",
                "Héritage XML mRemoteNG");
            var win = batch.Profiles[1].Profile;
            Check(win.Port == 3389 && win.User == @"AVI\alice" && win.Group == "Production / Bureaux", "Domaine RDP et sous-dossiers");
            Check(batch.Profiles.Any(row => row.Profile.Name == "Atelier Linux" && row.Profile.Port == 2222 && row.Profile.KeyFile.Length == 0),
                "PuTTY UTF-16, nom encodé et port hexadécimal");
            Check(batch.Profiles.Any(row => row.Profile.Name == "lab" && row.Profile.Port == 2220 && row.Profile.User == "labuser" &&
                row.Profile.Route == "ops@jump.example.test:2230"),
                "OpenSSH Host et valeurs communes");
            Check(batch.Profiles.Any(row => row.Profile.Host == "2001:db8::8" && row.Profile.User == @"DOMAIN\bob" &&
                row.Profile.Route == "rdg.example.test"),
                "Fichier RDP UTF-16 et IPv6");
            Check(batch.Profiles.Any(row => row.Profile.Name == "Bureau \"QA\"" && row.Profile.Favorite),
                "CSV point-virgule et échappement");
            Check(batch.Notes.Any(note => note.Source.EndsWith("chiffre.xml", StringComparison.Ordinal)) &&
                batch.Notes.Any(note => note.Source.EndsWith("invalid-xml.xml", StringComparison.Ordinal)), "Refus du carnet chiffré et des entités XML");
            Check(batch.Profiles.Any(row => row.Profile.Name == "Poste Linux" && row.Profile.Port == 2227), "Import Remmina");
            Check(batch.Profiles.Any(row => row.Profile.Name == "RDM SSH" && row.Profile.User == "rdmops" &&
                row.Profile.Group == "Parc / Linux" && row.Profile.Port == 2224), "SSH Devolutions RDM");
            Check(batch.Profiles.Any(row => row.Profile.Name == "RDM Bureau" && row.Profile.User == @"LAB\lea" &&
                row.Profile.Route == "rdg.example.test" && row.Profile.Port == 3399), "RDP Devolutions RDM");
            Check(batch.Profiles.Any(row => row.Profile.Name == "RDM JSON" && row.Profile.Port == 2230 &&
                row.Profile.Group == "Réunion / Atelier"), "Détection et import JSON Devolutions");
            Check(batch.Notes.Any(note => note.Source == "coffre-protege.rdm" && note.Message.Contains("Devolutions", StringComparison.Ordinal)) &&
                batch.Notes.Any(note => note.Source == "inconnu.json" && note.Message.Contains("Structure JSON", StringComparison.Ordinal)),
                "Messages adaptés aux coffres protégés et aux formats inconnus");
            Check(ImportDialog.DuplicateKey(main) == ImportDialog.DuplicateKey(batch.Profiles.First(row => row.Profile.Name == "Linux dupliqué").Profile),
                "Déduplication des adresses DNS");
            var export = Encoding.UTF8.GetString(RemoteImport.Export(batch.Profiles.Select(row => row.Profile)));
            Check(!export.Contains("SECRET-FIXTURE", StringComparison.Ordinal) && !export.Contains(".ppk", StringComparison.Ordinal),
                "Export sans secret ni clé privée");
            var restored = RemoteImport.Read([Fixture("-restore.json", export)]);
            Check(restored.Profiles.Count == batch.Profiles.Count && restored.Profiles[1].Profile.User == win.User, "Restauration de l’archive");
            Check(restored.Profiles.Select(item => item.Profile.Port).SequenceEqual(batch.Profiles.Select(item => item.Profile.Port)),
                "Les ports de l’archive sont préservés après réimport");
            var customPorts = RemoteImport.Read([Fixture("-p.csv", """
                Name,Address,Protocol,Port,RDPPort,SSHPort
                RDP par URL,[2001:db8::7]:3361,RDP,3389,,
                RDP champ,bureau.example.test,RDP,3389,3396,
                SSH champ,linux.example.test,SSH,22,,2226
                Entrée invalide,err.example.test,RDP,80000,,
                """)]);
            Check(customPorts.Profiles.Select(item => item.Profile.Port).SequenceEqual(new[] { 3361, 3396, 2226 }) &&
                customPorts.Notes.Count == 1, "Ports CSV personnalisés et rejet d’un port invalide");
            var importedRdp = RemoteLaunch.Create(customPorts.Profiles[1].Profile, Environment.SystemDirectory);
            var importedSsh = RemoteLaunch.Create(customPorts.Profiles[2].Profile, Environment.SystemDirectory);
            Check(importedRdp.ArgumentList[0] == "/v:bureau.example.test:3396" && importedSsh.ArgumentList[1] == "2226",
                "Le lancement reprend les ports récupérés dans l’import");
            var rdmEntry = batch.Profiles.Single(row => row.Profile.Name == "RDM SSH");
            var old = rdmEntry.Profile with { Id = Guid.NewGuid(), Port = 22, Favorite = true, LastOpened = DateTimeOffset.Now, KeyFile = @"C:\Keys\old" };
            var repair = ImportDialog.PlanChanges([old], [rdmEntry]).Single();
            Check(rdmEntry.PortProvided && repair.OldPort == 22 && repair.Profile == old with { Port = 2224 },
                "Le réimport répare l’ancien port et conserve le profil");
            var ambiguous = rdmEntry with { Profile = rdmEntry.Profile with { Id = Guid.NewGuid(), Port = 2324 } };
            Check(ImportDialog.PlanChanges([old], [rdmEntry, ambiguous]).All(row => row.OldPort is null),
                "Le réimport laisse intacts les profils aux ports ambigus");
            var dialog = new ImportDialog(surface, [main], _ => { });
            dialog.AddBatch(batch);
            return (FrameworkElement)dialog.Content;
        }
        finally
        {
            foreach (var path in paths) File.Delete(path);
            Directory.Delete(directory.FullName);
        }
    }

    internal void VerifySessions()
    {
        var buffer = new TerminalBuffer(12, 4);
        var reply = "";
        buffer.Reply = value => reply = value;
        buffer.Append("node \u001b[");
        buffer.Append("31mred\u001b[0m");
        Check(buffer.LineAt(0, 0)[5].Style.Foreground == 1, "ANSI fragmenté et couleur");
        buffer.Append("\u001b[?1049hremote\u001b[?1049l\u001b[6n");
        Check(buffer.PageText(0).StartsWith("node red", StringComparison.Ordinal) && reply == "\u001b[1;9R", "Écran alternatif et position du curseur");
        buffer.Resize(18, 5);
        buffer.Append("\u001b[2;2H界");
        Check(buffer.LineAt(1, 0)[1].Glyph == "界" && buffer.LineAt(1, 0)[2].Glyph == "", "Cellule Unicode large");

        var shell = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe")) { UseShellExecute = false };
        shell.ArgumentList.Add("/d");
        shell.ArgumentList.Add("/q");
        using (var pty = PseudoConsole.Start(shell, 90, 25))
        {
            var log = new StringBuilder();
            var run = pty.RunAsync(text => { log.Append(text); return Task.CompletedTask; });
            pty.Resize(95, 28);
            Check(pty.Send("@echo NODEPILOT_PTY_OK\rexit\r"), "Saisie native ConPTY");
            run.WaitAsync(TimeSpan.FromSeconds(12)).GetAwaiter().GetResult();
            Check(log.ToString().Contains("NODEPILOT_PTY_OK", StringComparison.Ordinal),
                $"Sortie native ConPTY ({log.Length} caractères reçus)");
        }

        var profile = new RemoteProfile(Guid.NewGuid(), "Bastion · Linux", RemoteProtocol.Ssh, "bastion.example.test",
            22, "ops", "", "Infrastructure", true, null, null);
        var remote = profile with { Id = Guid.NewGuid(), Name = "Bureau · Support", Protocol = RemoteProtocol.Rdp, Host = "support.example.test",
            Port = 3394, User = @"LAB\ops", Route = "rdg.example.test" };
        var hop = RemoteLaunch.Create(profile with { Route = "ops@relay.example.test:2220" }, Environment.SystemDirectory).ArgumentList;
        Check(hop.Contains("-J") && hop.Contains("ops@relay.example.test:2220"), "Bastion transmis au client OpenSSH");
        VerifyNativeRdp(remote);
        var terminal = new SshTerminal();
        terminal.Append("\u001b[38;5;114mops@bastion\u001b[0m:~$ uptime\r\n" +
            " 18:40:17 up 12 days, 2 users, load average: 0.08, 0.11, 0.15\r\n\r\n" +
            "\u001b[38;5;114mops@bastion\u001b[0m:~$ ls /srv\r\n\u001b[38;5;110mbackups  monitoring  services\u001b[0m\r\n\r\n" +
            "\u001b[38;5;114mops@bastion\u001b[0m:~$ ");
        var ssh = new SessionEntry(profile) { Content = terminal, State = "Terminal SSH · Démonstration" };
        var rdp = new SessionEntry(remote) { Content = new Border(), State = "Session RDP · Démonstration" };
        SessionSurfaces.Children.Add(ssh.Content);
        SessionSurfaces.Children.Add(rdp.Content);
        sessions.Add(ssh);
        sessions.Add(rdp);
        SelectSession(ssh);
        Find<RadioButton>("ProxmoxTab").IsChecked = true;
        Check(sessions.Count == 2 && SessionSurfaces.Children.Contains(ssh.Content) && SessionSurfaces.Children.Contains(rdp.Content),
            "Les onglets restent ouverts pendant la navigation");
        SelectSession(rdp);
        Check(rdp.Content.Visibility == Visibility.Visible && ssh.Content.Visibility == Visibility.Hidden, "Une seule surface active");
        var guest = new NodePilot.Core.Resource("103", "Invité de recette", "pve-test", NodePilot.Core.ResourceKind.Qemu,
            "running", null, null, null, null, null, null);
        var vm = new SessionEntry(null, new GuestConsoleTarget("test", "Site de recette", guest))
        {
            Content = new VncScreen(), State = "Ouverture de la console Proxmox…"
        };
        MountSession(vm, null);
        Check(ReferenceEquals(SessionStrip.SelectedItem, vm) && Find<Button>("SessionExternal").Visibility == Visibility.Collapsed &&
              Find<Button>("SessionAttention").Visibility == Visibility.Visible && Find<Border>("ConsoleNotice").Visibility == Visibility.Visible,
              "Une console Proxmox apparaît dans les onglets et affiche son état de connexion");
        SessionKeyboard.SelectedIndex = 1;
        Check(((VncScreen)vm.Content).Layout == ConsoleLayout.French, "Choix AZERTY dans l’onglet de la VM");
        SelectSession(ssh);
        Check(Find<StackPanel>("ConsoleKeyboardControls").Visibility == Visibility.Collapsed, "Le terminal SSH utilise le clavier Windows");
        SelectSession(vm);
        Check(SessionKeyboard.SelectedIndex == 1, "La disposition est conservée en changeant de session");
        Find<ComboBox>("SessionZoom").SelectedIndex = 3;
        Check(((VncScreen)vm.Content).Zoom == 150, "Zoom VM sélectionnable");
        peerSession = ssh;
        RenderSessions();
        Check(Grid.GetColumn(ssh.Content) == 2 && ssh.Content.Visibility == Visibility.Visible &&
            vm.Content.Visibility == Visibility.Visible && rdp.Content.Visibility == Visibility.Hidden,
            "Deux sessions indépendantes sont visibles côte à côte");
        SelectSession(ssh);
        Check(ReferenceEquals(peerSession, vm) && Grid.GetColumn(vm.Content) == 2, "Activer la deuxième session inverse les volets");
        terminal.Zoom(2);
        Check(terminal.FontSize == 16 && terminal.Buffer.PageText(0).Contains("uptime", StringComparison.Ordinal),
            "Agrandir le terminal conserve le texte courant");
        terminal.Zoom(0);
        Check(FindQuickDestinations(QuickDestinations(), "bastion support").Count() == 0 &&
            FindQuickDestinations(QuickDestinations(), "invité 103").Single().Name == "Invité de recette",
            "La recherche accède aux sessions par nom et VMID");
        vm.Ready = true;
        SelectSession(vm);
        RenderSessions();
        Check(Find<Border>("ConsoleNotice").Visibility == Visibility.Collapsed && Find<Button>("SessionAttention").IsEnabled,
            "La console graphique active expose Ctrl+Alt+Suppr");
        CloseGuestConsoles("test");
        Check(sessions.Count == 2 && !SessionSurfaces.Children.Contains(vm.Content), "Retrait de l’hôte ferme uniquement ses consoles");
        peerSession = null;
        SelectSession(ssh);
    }

    private static void VerifyNativeRdp(RemoteProfile profile)
    {
        using var host = new System.Windows.Forms.Integration.WindowsFormsHost();
        var activex = new RdpSession.RdpControl();
        host.Child = activex;
        var window = new Window
        {
            Content = host, Width = 640, Height = 480, Left = -32000, Top = -32000,
            ShowInTaskbar = false, ShowActivated = false, Opacity = 0
        };
        try
        {
            window.Show();
            window.UpdateLayout();
            _ = activex.Handle;
            var control = activex.Client ?? throw new InvalidOperationException("Client RDP Windows indisponible.");
            RdpSession.Configure(control, profile, 960, 690);
            var options = RdpSession.Get(control, "AdvancedSettings9")!;
            Check(Convert.ToInt32(RdpSession.Get(options, "RDPPort")) == profile.Port && (bool)RdpSession.Get(options, "EnableCredSspSupport")!,
                "Configuration native du contrôle RDP");
            var settings = RdpSession.Get(control, "TransportSettings")!;
            Check((string)RdpSession.Get(settings, "GatewayHostname")! == profile.Route &&
                Convert.ToInt32(RdpSession.Get(settings, "GatewayUsageMethod")) == 1, "Passerelle du contrôle RDP natif");
        }
        finally { window.Close(); }
    }
}
