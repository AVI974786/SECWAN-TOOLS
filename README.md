# NodePilot — Client Proxmox VE et gestionnaire SSH/RDP pour Windows

NodePilot est une application de bureau pour administrer des hôtes **Proxmox VE** et retrouver ses connexions **SSH**, **SFTP** et **Bureau à distance (RDP)**. Depuis le tableau de bord multisite, sélectionnez une VM ou un conteneur **LXC** et ouvrez sa console dans un onglet Windows.

**Windows desktop client for Proxmox VE with VM consoles and an SSH and Remote Desktop connection manager.**

[Documentation en anglais](README.en.md) · [Guide d’utilisation](docs/guide-utilisation.md) · [Releases](https://github.com/AVI974786/SECWAN-TOOLS/releases) · [Signaler un problème](https://github.com/AVI974786/SECWAN-TOOLS/issues/new/choose)

![Tableau de bord NodePilot en mode démonstration avec deux sites Proxmox, leurs métriques CPU et mémoire et l’inventaire des VM et conteneurs LXC](docs/screenshots/nodepilot-proxmox-dashboard.png)

## Ce que NodePilot permet de faire

| Besoin | Dans NodePilot |
| --- | --- |
| Superviser plusieurs hôtes Proxmox | Inventaire par site, état des nœuds, VM et conteneurs, alertes de stockage et historiques CPU, RAM, réseau et disque selon les données disponibles |
| Ouvrir une console Proxmox | Écran VNC d’une VM QEMU ou terminal LXC dans un onglet, avec zoom, choix AZERTY/QWERTY pour les VM compatibles et affichage côte à côte |
| Gérer les connexions distantes | Profils SSH et RDP organisés en dossiers et favoris, connexion rapide, terminal SFTP, bastion SSH et passerelle RD Gateway |
| Migrer depuis mRemoteNG | Aperçu des dossiers et des ports personnalisés, détection des doublons et correction des profils importés avec le port par défaut |
| Connecter un hôte Proxmox | Mot de passe ou jeton API, code TOTP ou code de secours selon le compte, port HTTPS personnalisé et approbation d’un certificat privé par empreinte |

## Télécharger NodePilot pour Windows

[Télécharger NodePilot 0.8.0 Preview 1 pour Windows x64](https://github.com/AVI974786/SECWAN-TOOLS/releases/download/v0.8.0-preview.1/NodePilot-0.8.0-x64.msi). Cette préversion est **non signée**. Windows SmartScreen peut afficher un avertissement. Le fichier SHA-256 est disponible dans les [notes de la préversion](https://github.com/AVI974786/SECWAN-TOOLS/releases/tag/v0.8.0-preview.1). Les versions stables signées seront publiées dans [GitHub Releases](https://github.com/AVI974786/SECWAN-TOOLS/releases).

NodePilot requiert **Windows 11 x64** et le [.NET Desktop Runtime 10 x64](https://dotnet.microsoft.com/download/dotnet/10.0). Sur un poste de développement, utilisez le SDK .NET 10 x64 et suivez les [commandes de compilation](docs/guide-utilisation.md#compiler-depuis-les-sources).

À l’ouverture, choisissez **Essayer la démo** pour parcourir un inventaire fictif, ou **Ajouter un hôte** pour connecter un site. Pour utiliser une console, ouvrez **Machines**, sélectionnez une VM ou un LXC et cliquez sur **Console Proxmox**.

## Importer son carnet SSH et RDP

Les imports couvrent **mRemoteNG**, **Devolutions Remote Desktop Manager**, **PuTTY**, **MobaXterm**, **OpenSSH**, **Remmina** et les fichiers **RDP**, **CSV** et **TSV**. Le carnet peut aussi être exporté au format JSON NodePilot.

Avant de valider l’import, vérifiez les dossiers et la colonne **Port**. Pour réparer les profils SSH importés en 22, réimportez le fichier d’origine et vérifiez les lignes **Corriger le port**. Les mots de passe et les clés privées restent dans l’outil d’origine. [Formats d’import et procédure](docs/guide-utilisation.md#importer-et-exporter-le-carnet)

| Carnet de connexions SSH et RDP | Aperçu de l’import |
| --- | --- |
| [![Dossiers, favoris et profils SSH et RDP dans NodePilot](docs/screenshots/nodepilot-ssh-rdp.png)](docs/screenshots/nodepilot-ssh-rdp.png) | [![Aperçu d’import mRemoteNG et autres clients avec colonnes dossier, type et port](docs/screenshots/nodepilot-connection-import.png)](docs/screenshots/nodepilot-connection-import.png) |

## Documentation

- [Connexion Proxmox, double authentification et certificats privés](docs/guide-utilisation.md#connexion-proxmox)
- [Console QEMU et LXC et configuration du clavier](docs/guide-utilisation.md#console-des-machines)
- [Notes de version 0.8.0](NodePilot-0.8.0-Notes.md)
- [Préparer un MSI signé](PUBLICATION-GITHUB.md) · [Politique de sécurité](SECURITY.md)
