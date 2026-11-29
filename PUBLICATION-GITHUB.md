# Publier NodePilot sur GitHub

## Préparer le dépôt

Le dépôt de distribution est [AVI974786/SECWAN-TOOLS](https://github.com/AVI974786/SECWAN-TOOLS). La branche `main` contient les sources de NodePilot et le workflow Windows. Les installateurs signés sont destinés à [GitHub Releases](https://github.com/AVI974786/SECWAN-TOOLS/releases).

1. Dans **Settings → Code security**, active les signalements privés de vulnérabilités pour le parcours indiqué dans `SECURITY.md`.
2. Vérifie le résultat de **NodePilot Windows** sur `main`. Le job produit un paquet de validation dans [GitHub Actions](https://github.com/AVI974786/SECWAN-TOOLS/actions).

### Renseigner la section About du dépôt

Sur la page du dépôt, ouvre la roue dentée à côté de **About** pour ajouter la description et les topics.

**Description**

> NodePilot for Windows — Proxmox VE dashboard, QEMU and LXC consoles, SSH/SFTP and Remote Desktop (RDP) manager with mRemoteNG import.

**Topics**

`nodepilot`, `proxmox`, `proxmox-ve`, `windows`, `ssh`, `rdp`, `sftp`, `remote-desktop`, `remote-access`, `mremoteng`, `lxc`, `wpf`

Pour l’image de partage, télécharge cette [capture du tableau de bord](docs/screenshots/nodepilot-proxmox-dashboard.png), puis ajoute-la via **Settings → Social preview**. Les captures proviennent de la démo et utilisent des données fictives.

## Préparer une release

Le fichier `release.json` porte la version et le dépôt consulté par l’avertisseur de mise à jour. Augmente le numéro et génère un nouveau `productCode` pour chaque nouvelle version MSI. Ajoute `NodePilot-X.Y.Z-Notes.md` avant de créer le tag. Le workflow injecte automatiquement le dépôt de distribution dans l’installateur.

1. Lance **Prepare NodePilot release draft** sur `main` depuis [GitHub Actions](https://github.com/AVI974786/SECWAN-TOOLS/actions). Le workflow prépare le tag et un brouillon avec les notes de version.
2. Configure l’identité de signature. Depuis **Actions → NodePilot Windows → Run workflow**, sélectionne la branche `main`, le tag et le fournisseur `azure` ou `certificate`.
3. Le workflow construit, teste et signe le MSI. Il vérifie le SHA-256 et l’horodatage avant de joindre les fichiers au brouillon dans **Releases**. Vérifie les notes, le nom de l’éditeur et les deux fichiers.
4. Installe le MSI sur un Windows propre et fais la mise à niveau depuis la version précédente sur un deuxième profil Windows. Vérifie l’ouverture d’une VM, une session SSH et une session RDP. Pour la version suivante, vérifie aussi l’alerte sur la version précédente.
5. Une fois le paquet validé, publie le brouillon comme release stable et marque-le comme dernière version. L’application consulte la dernière release stable publique qui contient son MSI x64.

## Signer l’installateur

Le paquet fourni pour les vérifications locales est non signé. Pour la diffusion grand public, utilise une identité d’éditeur cohérente et vérifie la signature du MSI final. Les protections de réputation Windows peuvent demander une validation même après signature.

| Méthode | Configuration |
| --- | --- |
| Certificat dans le magasin Windows de l’éditeur | Lance `Build-PublicRelease.ps1` sous PowerShell 7.6 avec `-GitHubRepository AVI974786/SECWAN-TOOLS -Tag v0.8.0 -RequireSignature -SigningThumbprint … -TimestampUrl …`. Le certificat et sa clé doivent être accessibles à SignTool. Crée un brouillon et joins le MSI et le SHA-256 produits dans `artifacts/public/0.8.0`. |
| Certificat exportable sur le runner | Renseigne les secrets GitHub `SIGNING_PFX_BASE64` et `SIGNING_PFX_PASSWORD`, ainsi que la variable `SIGNING_TIMESTAMP_URL`. Le job utilise SignTool et vérifie la signature avant de joindre le MSI au brouillon. |
| Azure Artifact Signing | Valide l’identité de l’organisation et configure le profil `Public Trust` et l’environnement GitHub ci-dessous. Sélectionne `azure` au lancement du workflow. |

### Relier Azure Artifact Signing à GitHub

1. Sur le [portail Azure](https://portal.azure.com/), configure un compte Artifact Signing, valide l’identité légale de l’organisation et crée un profil **Public Trust**. Prends le nom du compte, le nom du profil et l’URL régionale dans le portail.
2. Dans [Settings → Environments](https://github.com/AVI974786/SECWAN-TOOLS/settings/environments), crée l’environnement `nodepilot-signing`. Limite les déploiements à la branche `main`.
3. Dans Microsoft Entra, configure une identité fédérée pour l’application dédiée à GitHub Actions. Utilise l’émetteur `https://token.actions.githubusercontent.com` et l’audience `api://AzureADTokenExchange`. Pour le format immuable des nouveaux dépôts GitHub, le sujet de cet environnement est `repo:AVI974786@316751430/SECWAN-TOOLS@1476672149:environment:nodepilot-signing`. Vérifie le format dans les paramètres OIDC du dépôt.
4. Accorde à l’application le rôle **Artifact Signing Certificate Profile Signer**, au niveau du profil de certificat.
5. Ajoute les variables suivantes à l’environnement GitHub `nodepilot-signing`.

| Variable | Valeur |
| --- | --- |
| `AZURE_CLIENT_ID` | ID de l’application Entra dédiée |
| `AZURE_TENANT_ID` | ID du tenant Entra |
| `AZURE_SUBSCRIPTION_ID` | ID de l’abonnement contenant le compte de signature |
| `ARTIFACT_SIGNING_ENDPOINT` | URL HTTPS régionale du compte |
| `ARTIFACT_SIGNING_ACCOUNT` | Nom du compte Artifact Signing |
| `ARTIFACT_SIGNING_PROFILE` | Nom du profil Public Trust |

GitHub s’authentifie auprès d’Azure avec un jeton OIDC à durée limitée. Seul le job de signature reçoit ce droit. Le workflow recrée le SHA-256 après signature et contrôle le tag, la signature et l’horodatage avant de créer le brouillon.

[GitHub · OIDC dans Azure](https://docs.github.com/en/actions/how-tos/secure-your-work/security-harden-deployments/oidc-in-azure) · [GitHub · Format du sujet OIDC](https://docs.github.com/en/actions/reference/security/oidc#immutable-subject-claims) · [Microsoft · Rôles de signature](https://learn.microsoft.com/en-us/azure/artifact-signing/tutorial-assign-roles)

En l’absence de certificat configuré, les builds CI produisent des artefacts de test et la création du brouillon de release s’arrête. Pour contrôler un MSI final, lance `pwsh -NoProfile -File ./Test-PublicPackage.ps1 -PackagePath CHEMIN_DU_MSI -Smoke` depuis les sources. Place à côté le fichier `.msi.sha256` calculé **après** la signature. La validation de réputation SmartScreen dépend de Microsoft et de la politique du poste.

[GitHub · Releases](https://docs.github.com/en/repositories/releasing-projects-on-github/managing-releases-in-a-repository) · [GitHub · Licence](https://docs.github.com/en/repositories/managing-your-repositorys-settings-and-features/customizing-your-repository/licensing-a-repository) · [Microsoft · Signature publique](https://learn.microsoft.com/en-us/azure/artifact-signing/quickstart) · [Microsoft · SmartScreen](https://learn.microsoft.com/windows/apps/package-and-deploy/smartscreen-reputation)
