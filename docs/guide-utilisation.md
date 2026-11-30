# Guide d’utilisation de NodePilot

[Retour à l’accueil du dépôt](../README.md) · [Documentation en anglais](../README.en.md)

## Installer sur Windows

Télécharge le MSI x64 depuis [GitHub Releases](https://github.com/AVI974786/SECWAN-TOOLS/releases). La [préversion 0.8.0 Preview 1](https://github.com/AVI974786/SECWAN-TOOLS/releases/tag/v0.8.0-preview.1) est non signée et Windows SmartScreen peut afficher un avertissement. Compare le SHA-256 du fichier téléchargé à celui publié sur la même page. Ouvre le MSI, puis cherche **NodePilot** dans le menu Démarrer. L’installation est prévue pour le compte Windows courant et place le programme dans `%LOCALAPPDATA%\Programs\NodePilot`. Pour désinstaller, ouvre **Paramètres → Applications → Applications installées → NodePilot**.

NodePilot vérifie la disponibilité d’une version stable au démarrage puis toutes les douze heures pendant son utilisation. **Aide → Vérifier les mises à jour** lance un contrôle immédiat. L’avertisseur ouvre la page GitHub de la version. Les paquets construits en local peuvent être associés au dépôt officiel dans **Aide → Configurer le dépôt GitHub**.

NodePilot requiert Windows 11 x64 et le runtime [.NET Desktop 10 x64](https://dotnet.microsoft.com/download/dotnet/10.0). `Ctrl+K` place le focus dans la recherche de l’espace actif, `Ctrl+J` ouvre la connexion rapide et `F5` actualise les sites depuis l’espace Proxmox.

## Connexions SSH et RDP

Clique sur **Connexions → Nouveau profil** pour enregistrer un serveur, ou sur **Connexion rapide** pour une session ponctuelle. En SSH, par exemple `ops@serveur.exemple.net:2222` indique l’utilisateur et le port. Pour un serveur RDP, saisis par exemple `bureau.exemple.net` ou `[2001:db8::20]:3390`. Les ports par défaut sont 22 en SSH et 3389 en RDP.

Les profils se lancent avec **Lancer la connexion**, par double-clic ou en appuyant sur Entrée. L’arborescence de gauche affiche les dossiers triés, leurs sous-dossiers et le nombre de profils. Un clic sur un dossier parent affiche aussi ses descendants. Utilise **Sans dossier**, **Favoris**, **Récents**, la recherche ou le filtre par protocole pour affiner la vue. La modification et la suppression se font dans le panneau du profil sélectionné.

**Sessions** regroupe les terminaux SSH et les bureaux RDP dans des onglets. SSH utilise le client OpenSSH de Windows, sa configuration locale, son agent ou la clé privée sélectionnée. Le terminal prend en charge les couleurs ANSI, l’historique à la molette et les raccourcis `Ctrl+Maj+C` et `Ctrl+Maj+V`. **Ouvrir dans Windows** démarre une autre session avec le client Windows, utile pour un émulateur ou un réglage RDP particulier.

Dans **Sessions**, choisis une seconde session dans **Comparer** pour afficher deux connexions côte à côte. Fais glisser le séparateur pour ajuster leur largeur. **Mode focus** maximise la fenêtre et libère la place occupée par la navigation principale. Le raccourci **Ctrl+Maj+F11** fonctionne depuis les surfaces gérées par NodePilot. Les terminaux SSH et LXC proposent le réglage de la taille du texte, la copie et le collage. Le bureau RDP demande un changement de résolution quand le serveur le permet. Sinon, le contrôle Windows ajuste l’image.

**Accès direct** ou **Ctrl+Maj+K** recherche ensemble les machines Proxmox, les profils SSH/RDP et les sessions ouvertes. Saisis par exemple un nom, un VMID, un hôte ou un port, puis ouvre le résultat avec **Entrée**.

Le menu **Connexions** permet de dupliquer un profil, de copier son adresse et de tester son port. Le diagnostic mesure la résolution DNS et l’ouverture TCP vers la destination configurée. Si un bastion SSH ou une passerelle RDP est renseigné, le test vérifie l’accès à ce relais. Les menus **Fichier**, **Proxmox**, **Sessions**, **Affichage** et **Aide** regroupent les autres actions de travail.

Depuis un profil SSH ou un onglet SSH, **Connexions → Transfert SFTP** ouvre un terminal de transfert dans **Sessions**, avec le serveur, le port, la clé et le bastion du profil. Dans le terminal, utilise `ls` pour lister, `get` pour télécharger et `put` pour envoyer.

Un profil SSH accepte un bastion tel que `ops@bastion.exemple.net:2222`. Un profil RDP accepte un utilisateur avec domaine et une passerelle RD Gateway. Windows gère la saisie des identifiants RDP.

Depuis une VM ou un LXC, **SSH…** ou **RDP…** crée un profil associé à la machine. Une fois le profil enregistré, le bouton ouvre la session intégrée. **Voir dans Proxmox** retrouve la machine liée depuis le carnet.

## Importer et exporter le carnet

Ouvre **Connexions → Importer…**, choisis un ou plusieurs fichiers, vérifie les profils cochés et la colonne **Port**, puis valide. Un port personnalisé dans l’adresse est conservé face à un champ resté sur le port standard. L’aperçu signale les doublons et les ports personnalisés contradictoires. L’identité d’une connexion tient compte du protocole, du serveur, du port, de l’utilisateur et du bastion ou de la passerelle. **Exporter le carnet…** crée une archive JSON réimportable.

Pour réparer les anciens profils restés en 22, importe à nouveau l’export d’origine. NodePilot lit notamment `Terminal.HostPort` dans les exports Devolutions. Quand le port personnalisé correspond à un profil unique resté sur le port standard, l’aperçu affiche **Corriger le port** et la transition, par exemple **22 → 2224**. Valide **Appliquer** pour mettre à jour les lignes cochées. **Port par défaut** indique que la source ne contient pas de port utilisable.

| Source | Fichier ou commande |
| --- | --- |
| mRemoteNG | Export XML lisible ou CSV. Pour un carnet entièrement chiffré, sélectionne les connexions dans mRemoteNG et exporte-les en CSV |
| Devolutions Remote Desktop Manager | Exports `.rdm` ou XML lisibles, et JSON contenant des entrées SSH Shell ou RDP. Depuis un coffre protégé, réexporte les connexions sans inclure les identifiants enregistrés. |
| PuTTY | **Lire PuTTY sur ce PC**, ou un export `.reg` de la branche Sessions |
| OpenSSH | `config` avec des hôtes nommés. L’import lit les adresses et utilisateurs, les ports et un éventuel bastion simple |
| MobaXterm | Export `.mxtsessions` d’un dossier ou fichier `.moba` d’une session |
| Remmina | Profils `.remmina` configurés en SSH ou RDP |
| Bureau à distance Windows | Fichiers `.rdp` |
| Autres gestionnaires | CSV ou TSV avec `Hostname` ou `Address`, et `Protocol` pour les profils RDP. Colonnes facultatives `Name`, `Port`, `Username`, `Domain`, `Folder`, `Favorite` |
| NodePilot | Archive JSON générée par **Exporter le carnet…** |

Les mots de passe, les clés privées et les commandes des sources restent dans les outils d’origine. L’aperçu indique les réglages avancés qui demandent une vérification. Associe les clés SSH depuis **Modifier le profil** si nécessaire.

[Structure produit et critères de validation](../NodePilot-Architecture.md)

## Connexion Proxmox

1. Clique sur **Ajouter un hôte**. Saisis le nom DNS, l’IP ou l’adresse HTTPS. Le champ **Port HTTPS** permet de choisir un port de 1 à 65 535. Quand il est vide, NodePilot utilise le port de l’adresse, ou 8006 pour un nom seul et 443 pour une URL HTTPS sans port. Le champ explicite est prioritaire et la destination calculée s’affiche sous l’adresse.
2. Saisis **Identifiant et mot de passe** et le même domaine que sur ton écran Proxmox. Un identifiant complet comme `root@pam` indique déjà le domaine. Pour la double authentification, NodePilot propose le code de ton application TOTP ou un code de secours selon les méthodes autorisées par Proxmox. Le mode **Jeton API** accepte un identifiant de la forme `utilisateur@realm!jeton` et le secret UUID. Un compte réservé à l’authentification web ou à une clé de sécurité peut passer par le mode jeton.
3. Clique sur **Tester la connexion**. La confirmation affiche l’adresse et le port réellement utilisés. Une fois le test réussi, clique sur **Ajouter l’hôte**.

Si Windows ne reconnaît pas le certificat HTTPS, NodePilot ouvre la section **Certificat privé**. Clique sur **Examiner le certificat…**, compare l’empreinte SHA‑256 à celle obtenue via un accès de confiance au serveur, puis sélectionne **Approuver et retester**. Termine avec **Ajouter l’hôte** quand la connexion est validée. L’approbation est enregistrée dans le profil pour ce certificat, cette adresse et ce port. Le remplacement du certificat demande une nouvelle approbation.

**Choisir la CA…** permet aussi de charger le fichier public `/etc/pve/pve-root-ca.pem` si le certificat est signé par la CA privée du cluster et couvre le nom de connexion. **Ouvrir cette adresse dans le navigateur** ouvre le nom et le port sélectionnés.

Le profil est conservé sur ce PC. La mémorisation du mot de passe ou du secret du jeton est facultative et protégée par Windows sous ton compte. Les comptes avec double authentification se reconnectent via **Reconnecter…** avec un nouveau code.

Pour effacer un profil et son secret mémorisé de ce PC, sélectionne-le sous **Hôtes**, clique sur **Retirer l’hôte…** et confirme. Tu peux aussi passer par le clic droit ou la touche **Suppr**. Le retrait est local à NodePilot et reste disponible pendant une actualisation.

Dans la démo, sélectionne un site fictif puis clique sur **Retirer ce site démo**. **Quitter la démo** retire tous les sites fictifs restants. La démo se charge sur demande et reste limitée à la session courante.

La connexion par mot de passe ouvre une session auprès de `/api2/json/access/ticket`. Le ticket de connexion reste en mémoire et peut être renouvelé avant son expiration. L’inventaire lit `/api2/json/version` et `/api2/json/cluster/resources`. Les ressources affichées dépendent des permissions. Les mesures absentes sont signalées et la date du relevé reste visible en cas d’échec d’actualisation. La capacité disque rapportée par PVE et le système de fichiers de l’invité ont des sources distinctes.

## Console des machines

Sélectionne une VM QEMU ou un conteneur LXC sur un site connecté, puis clique sur **Console Proxmox**. La machine s’ouvre dans **Sessions**. Une VM affiche son écran avec le clavier, la souris et **Ctrl+Alt+Suppr**. Un conteneur affiche un terminal. Les onglets restent ouverts pendant que tu consultes l’inventaire.

Dans une VM QEMU compatible avec les événements clavier étendus, sélectionne sa disposition dans **Clavier**. Tu peux choisir **Français · AZERTY**, **Anglais US · QWERTY** ou **Anglais UK · QWERTY**. **Disposition Windows** transmet les positions des touches. Le terminal LXC reçoit directement le texte saisi avec le clavier Windows.

**Ajuster** adapte la console graphique à la taille du volet. Les échelles de **100 % à 200 %** permettent de grossir les détails et d’utiliser les barres de défilement quand la console dépasse du volet.

NodePilot utilise la session Proxmox déjà active et son réglage de certificat HTTPS. Le compte ou le jeton doit disposer du droit `VM.Console` sur l’invité. Le port HTTPS saisi pour l’hôte sert également au WebSocket de console. Si tu passes par un proxy inverse, celui-ci doit transmettre la mise à niveau WebSocket. Les modèles et les machines de démonstration ne proposent pas de console. La console graphique utilise VNC.

## Tableau de bord

- Le filtre de site s’applique aux indicateurs, aux alertes, à l’historique et à l’inventaire. La recherche texte filtre uniquement l’inventaire.
- Le CPU est pondéré par le nombre de cœurs et la RAM par la capacité de chaque nœud mesuré. Les nœuds hors ligne et les sites dont l’actualisation a échoué sont exclus des calculs. Le nombre de nœuds couverts est visible.
- Les alertes de nœud hors ligne, stockage indisponible, stockage à 85 % et plus et pression CPU/RAM à 90 % et plus ouvrent directement la ressource concernée. Les seuils sont fixes dans cette préversion.
- Dans **Historique**, choisis le nœud, la VM ou le conteneur et une période de **1 h, 24 h ou 7 j**. **Voir les métriques** sélectionne la ressource de l’inspecteur. Les séries CPU, RAM et réseau sont complétées par l’attente E/S des nœuds ou le débit disque des invités, selon les données disponibles.
- Les séries utilisent `rrddata?timeframe=…&cf=AVERAGE` sur la ressource choisie. Le dernier point, la moyenne et le pic portent sur les échantillons valides de la période. Le pic est celui des moyennes par intervalle. Le réseau additionne réception et émission, et le disque lecture et écriture, si les deux mesures existent. Les trous de mesure interrompent la courbe.
- Les sites connectés sont actualisés toutes les 45 secondes. Le graphique recharge seulement l’historique affiché. Une réponse d’une sélection précédente ne remplace pas le graphique courant.

[Documentation de l’API Proxmox VE](https://pve.proxmox.com/pve-docs/api-viewer/) · [Source du contrat RRD des nœuds](https://github.com/proxmox/pve-manager/blob/master/PVE/API2/Nodes.pm)

## Compiler depuis les sources

Avec le SDK .NET 10 x64 installé sur Windows, à la racine du projet :

```powershell
dotnet build NodePilot.slnx
dotnet run --project src/NodePilot.App
dotnet run --project checks/NodePilot.Checks
```

Sur un poste Windows qui dispose de PowerShell 7.6 et du runtime Desktop 10 mais où le SDK est indisponible, le script de préversion compile à partir du compilateur Roslyn embarqué dans PowerShell. Il ne télécharge aucune dépendance.

```powershell
pwsh -NoProfile -File ./Build-Preview.ps1 -Check
pwsh -NoProfile -File ./Build-Installer.ps1 -Check
```

[Préparer et publier une release GitHub](../PUBLICATION-GITHUB.md) · [Signaler une vulnérabilité](../SECURITY.md)

Les résultats locaux se trouvent dans `artifacts/preview`, `artifacts/checks` et `artifacts/installer`. Le contrôle du MSI compare les fichiers extraits au build puis exécute le lanceur extrait. La recette vérifie le rendu, les scénarios Proxmox simulés, les imports, les entrées et sorties ConPTY locales et le paramétrage du contrôle RDP Windows. Un serveur de recette HTTPS valide également le WebSocket des consoles QEMU et LXC, avec affichage, saisie, souris et redimensionnement du terminal. L’installation complète et les connexions authentifiées sur de vrais serveurs restent des étapes de validation.
