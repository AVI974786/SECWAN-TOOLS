# NodePilot · Audit produit de la version 0.8.0

NodePilot cible le technicien Windows qui passe d’une alerte Proxmox à une console, puis à un accès SSH ou RDP. La valeur de ce parcours dépend de la rapidité d’accès aux machines, de la fidélité de la migration et de la lisibilité des sessions.

## Comparatif

| Outil | Usage documenté | Décision pour NodePilot |
| --- | --- | --- |
| mRemoteNG | Onglets et panneaux pour organiser plusieurs connexions | Afficher deux sessions indépendantes avec un séparateur réglable |
| MobaXterm | Terminaux fractionnés et outils intégrés | Comparer une console Proxmox avec un terminal, un bureau RDP ou une deuxième console |
| Devolutions RDM | Tableau de bord et paramètres d’affichage, accès et gestion des entrées | Réimporter des profils en corrigeant les ports et retrouver les connexions depuis une recherche unique |
| Proxmox VE et Datacenter Manager | Consoles natives et vue des ressources et états sur plusieurs sites | Ouvrir la console depuis une machine recherchée et garder les accès RDP/SSH associés dans le même espace de travail |

[mRemoteNG · Panels](https://mremoteng.readthedocs.io/en/v1.77.3-dev/user_interface/panels.html) · [MobaXterm · Documentation](https://mobaxterm.mobatek.net/documentation.html) · [Devolutions · Dashboard](https://docs.devolutions.net/rdm/commands/file/options/user-interface/dashboard/) · [Proxmox VE · Guide](https://pve.proxmox.com/pve-docs/pve-admin-guide.pdf) · [Proxmox Datacenter Manager · Interface](https://pdm.proxmox.com/docs/web-ui.html)

## Vérification par parcours

| Parcours | État |
| --- | --- |
| Migration des connexions | Champs SSH/RDP testés en RDM XML, JSON et CSV. L’aperçu différencie un port fourni, une valeur par défaut et une mise à jour. Les secrets restent dans l’outil source. |
| Naviguer dans le parc | Arborescence des dossiers, favoris et récents. Accès direct par nom, VMID, hôte ou port aux ressources, profils et sessions. |
| Diagnostiquer Proxmox | Inventaire multisite, métriques historiques et accès console. Les nœuds et ressources restent identifiés par leur site dans la recherche. |
| Utiliser les consoles | Mode focus, juxtaposition de deux sessions, clavier QEMU et zoom, texte réglable en SSH/LXC. RDP demande une résolution dynamique et dispose de la mise à l’échelle du client Windows. |
| Installer et mettre à jour | MSI et archive source produits. Le certificat de signature et une campagne de mise à niveau sur des postes réels restent à valider. |

## Priorités avant diffusion large

1. Valider une session QEMU et LXC sur Proxmox VE 8 et 9, avec un accès direct et derrière le proxy inverse utilisé en production. Vérifier les changements de disposition, la netteté et le redimensionnement.
2. Réimporter des carnets dépersonnalisés issus de versions réelles de Devolutions et mRemoteNG. Comparer le nombre de profils, les ports de destination, la hiérarchie et les accès via bastion.
3. Tester RDP avec une passerelle, deux écrans à DPI différents et un serveur qui refuse le changement de résolution. Répéter la vérification après le passage en mode focus.
4. Associer une signature Authenticode à l’installateur et vérifier la migration des profils depuis la version précédente sur un poste Windows propre.

## Écarts traités dans la version 0.8.0

| Besoin | Mise en œuvre |
| --- | --- |
| Rendre les actions repérables | Six menus avec raccourcis et actions adaptées à l’écran actif. |
| Tester un accès sans démarrer une session | Diagnostic DNS/TCP depuis le carnet. Le port et le premier relais découlent du profil, y compris pour les ports personnalisés. |
| Réutiliser un profil pour une machine comparable | Duplication modifiable avec nouvel identifiant. |
| Transférer des fichiers depuis un profil | Onglet SFTP avec les paramètres du profil SSH, utilisable à côté d’une console Proxmox. |
| Informer l’utilisateur des nouvelles versions | Notification liée aux releases GitHub stables qui contiennent un MSI compatible. |
| Préparer une diffusion reproductible | Build, contrôles Windows, SHA-256 et brouillon de release GitHub. |

Un navigateur SFTP graphique, le partage d’un coffre entre techniciens et les actions de masse restent des écarts de périmètre. Une extension à évaluer serait de sauvegarder un ensemble de sessions à rouvrir par projet.

[mRemoteNG · Raccourcis](https://mremoteng.readthedocs.io/en/latest/keyboard_shortcuts.html) · [MobaXterm · Outils SSH](https://mobaxterm.mobatek.net/documentation.html) · [Devolutions · Actions du tableau de bord](https://docs.devolutions.net/rdm/commands/file/options/user-interface/dashboard/)

Le périmètre de comparaison porte sur ces parcours. La recette locale simule les transports console et vérifie le lancement des clients. Elle ne mesure pas les performances sur un parc client.
