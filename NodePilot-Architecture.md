# NodePilot · Structure produit

NodePilot réunit le poste de supervision Proxmox et les accès quotidiens aux serveurs. Le parcours central part d’une VM en alerte, passe par ses métriques, puis ouvre sa console Proxmox, un terminal SSH ou son bureau à distance. Le carnet sert aussi aux serveurs physiques, VPS et postes Windows indépendants de Proxmox.

## Menu et gestes de travail

| Espace | Entrée | Usage |
| --- | --- | --- |
| Proxmox | Vue d’ensemble | Santé des hôtes, charge CPU et RAM, alertes, accès direct à la ressource concernée |
| Proxmox | Machines | Inventaire QEMU et LXC, recherche par nom ou VMID, console, SSH, RDP, historique par machine |
| Proxmox | Nœuds et stockage | État des nœuds, capacité des pools et historique des nœuds |
| Proxmox | Hôtes | Ajout testé, reconnexion, site web Proxmox et retrait local |
| Connexions | Tous les profils | Serveurs SSH et RDP rangés par dossier et filtrés par protocole ou recherche |
| Connexions | Favoris et Récents | Épingles et derniers lancements, avec accès à la VM liée lorsque présente dans l’inventaire |
| Connexions | Importer et exporter | Aperçu multi-fichiers, doublons, conservation des dossiers et archive JSON réimportable |
| Sessions | Onglets SSH et RDP | Naviguer entre sessions, relancer un onglet terminé et ouvrir une session séparée dans le client Windows |
| Global | Ctrl+J et Ctrl+K | Connexion ponctuelle et recherche dans l’espace actif |

## Structure technique

| Composant | Responsabilité |
| --- | --- |
| Application Windows | Navigation, commandes clavier, formulaires, inspecteur et logo |
| Client Proxmox | API HTTPS, inventaire, métriques RRD, diagnostics de connexion et WebSocket pour les consoles intégrées |
| Carnet local | Profils et groupes, dernier lancement, favoris et liens avec les invités |
| Intégration Windows | OpenSSH piloté via ConPTY et composant Bureau à distance de Windows hébergé dans l’application |
| Persistance | Hôtes dans `hosts.json`, profils dans `connections.json`, écritures atomiques par utilisateur |

Un lien vers une VM utilise l’adresse du site, le type QEMU ou LXC et le VMID. Deux sites avec le même VMID gardent des connexions distinctes. L’adresse SSH ou RDP de la VM est renseignée à la création de son profil. Une migration d’un nœud vers un autre au sein du même cluster conserve le lien.

Le jeton API Proxmox et la session du navigateur ont des rôles distincts. Le jeton éventuellement mémorisé est protégé par DPAPI sous le compte Windows. Les profils SSH enregistrent le chemin de la clé sélectionnée. OpenSSH gère la vérification de la clé d’hôte et l’authentification. Windows gère l’authentification RDP. Les récents indiquent le moment du lancement du client.

## Parcours de référence

1. **Incident sur une VM Proxmox.** Ouvrir une alerte ou chercher le VMID, sélectionner la VM, vérifier l’historique, puis ouvrir la console ou le profil distant. Depuis le profil, **Voir dans Proxmox** revient à cette machine.
2. **Serveur ponctuel.** Utiliser **Ctrl+J**, choisir SSH ou RDP, saisir le serveur avec son port éventuel et lancer la session.
3. **Serveur récurrent.** Enregistrer un profil et le ranger par dossier. Le lancer par double-clic, avec Entrée ou depuis la machine associée.
4. **Connexion Proxmox.** Saisir l’adresse et le jeton API, tester les droits, puis valider l’ajout. Reconnaître une erreur TLS, DNS, jeton ou ACL depuis le formulaire.

## Validation de la version 0.5

| Parcours | Contrôle local | Essai sur infrastructure |
| --- | --- | --- |
| Hôtes et inventaire Proxmox | Réponse API simulée et consoles sur un WebSocket HTTPS local | Charger un cluster avec VM QEMU et LXC, puis ouvrir les consoles |
| Import et export | Fichiers d’essai, dossiers imbriqués, conflits et aller-retour JSON | Importer un carnet de travail et vérifier ses connexions représentatives |
| Sessions SSH et RDP | Entrées sorties ConPTY, navigation par onglets et configuration du contrôle RDP | Authentifier deux sessions simultanées, avec clé SSH et compte de domaine RDP |
| Bastion et passerelle | Routage du profil converti en options OpenSSH ou RDP | Vérifier une connexion via chaque relais |
| Installation Windows | Comparaison des fichiers du MSI et lancement de l’exécutable extrait | Tester une installation propre et une mise à jour de la version 0.4 |

[OpenSSH pour Windows](https://learn.microsoft.com/en-us/windows-server/administration/openssh/openssh_overview) · [Client Bureau à distance Windows](https://learn.microsoft.com/fr-fr/windows-server/administration/windows-commands/mstsc) · [Carnet de connexions mRemoteNG](https://mremoteng.readthedocs.io/en/latest/user_interface/connections.html)
