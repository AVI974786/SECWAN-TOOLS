# NodePilot 0.8.0 pour Windows

NodePilot réunit l’inventaire Proxmox, les consoles VM et LXC, et les sessions SSH et RDP dans une application Windows.

- **Menus principaux** avec les commandes de fichiers, de connexions, d’inventaire Proxmox et de sessions.
- **Tester le port** vérifie le DNS et l’accès TCP au port du profil, ou au premier relais lorsqu’un bastion ou une passerelle est configuré.
- **Dupliquer le profil** ouvre une copie modifiable avec ses paramètres de connexion.
- **Transfert SFTP** utilise le port, le bastion et la clé d’un profil SSH dans un onglet de transfert dédié.
- **Mises à jour** vérifie les versions stables sur GitHub et affiche une notification lorsqu’un nouvel installateur x64 est disponible.

## Installation

Télécharge `NodePilot-0.8.0-x64.msi` dans les fichiers de cette release. Installe [.NET Desktop Runtime 10 x64](https://dotnet.microsoft.com/download/dotnet/10.0) si Windows le demande. Pour vérifier le téléchargement, compare son SHA-256 à celui du fichier `NodePilot-0.8.0-x64.msi.sha256`.

Pour signaler un problème, indique la version de Windows et le parcours concerné dans **Issues**. Retire les identifiants et les adresses privées des captures et des exemples.
