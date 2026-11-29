# Publier NodePilot sur GitHub

## Préparer le dépôt

Le dépôt de distribution est [AVI974786/SECWAN-TOOLS](https://github.com/AVI974786/SECWAN-TOOLS). La branche `main` contient les sources de NodePilot et le workflow Windows. Les installateurs signés sont destinés à [GitHub Releases](https://github.com/AVI974786/SECWAN-TOOLS/releases).

1. Dans **Settings → Code security**, active les signalements privés de vulnérabilités pour le parcours indiqué dans `SECURITY.md`.
2. Vérifie le résultat de **NodePilot Windows** sur `main`. Le job produit un paquet de validation dans [GitHub Actions](https://github.com/AVI974786/SECWAN-TOOLS/actions).

## Préparer une release

Le fichier `release.json` porte la version et le dépôt consulté par l’avertisseur de mise à jour. Augmente le numéro et génère un nouveau `productCode` pour chaque nouvelle version MSI. Ajoute `NodePilot-X.Y.Z-Notes.md` avant de créer le tag. Le workflow injecte automatiquement le dépôt de distribution dans l’installateur.

1. Crée le tag `v0.8.0` depuis le commit vérifié de la branche par défaut.
2. Configure d’abord l’identité de signature. Lance **Actions → NodePilot Windows → Run workflow** avec ce tag lorsque le runner peut utiliser ce certificat. Pour une signature effectuée ailleurs, utilise le parcours manuel décrit ci-dessous.
3. Le workflow construit, teste et signe le MSI. Il vérifie le SHA-256 et l’horodatage avant de créer le brouillon dans **Releases**. Vérifie les notes, le nom de l’éditeur et les deux fichiers.
4. Installe le MSI sur un Windows propre et fais la mise à niveau depuis la version précédente sur un deuxième profil Windows. Vérifie l’ouverture d’une VM, une session SSH et une session RDP. Pour la version suivante, vérifie aussi l’alerte sur la version précédente.
5. Une fois le paquet validé, publie le brouillon comme release stable et marque-le comme dernière version. L’application consulte la dernière release stable publique qui contient son MSI x64.

## Signer l’installateur

Le paquet fourni pour les vérifications locales est non signé. Pour la diffusion grand public, utilise une identité d’éditeur cohérente et vérifie la signature du MSI final. Les protections de réputation Windows peuvent demander une validation même après signature.

| Méthode | Configuration |
| --- | --- |
| Certificat dans le magasin Windows de l’éditeur | Lance `Build-PublicRelease.ps1` sous PowerShell 7.6 avec `-GitHubRepository AVI974786/SECWAN-TOOLS -Tag v0.8.0 -RequireSignature -SigningThumbprint … -TimestampUrl …`. Le certificat et sa clé doivent être accessibles à SignTool. Crée un brouillon et joins le MSI et le SHA-256 produits dans `artifacts/public/0.8.0`. |
| Certificat exportable sur le runner | Renseigne les secrets GitHub `SIGNING_PFX_BASE64` et `SIGNING_PFX_PASSWORD`, ainsi que la variable `SIGNING_TIMESTAMP_URL`. Le job utilise SignTool et vérifie la signature avant de joindre le MSI au brouillon. |
| Microsoft Artifact Signing | Après validation de l’identité Secwan, utilise un profil `Public Trust` avec SignTool ou l’intégration GitHub Actions de Microsoft. Contrôle le paquet signé avant de préparer le brouillon. |

En l’absence de certificat configuré, les builds CI produisent des artefacts de test et la création du brouillon de release s’arrête. Pour contrôler un MSI final, lance `pwsh -NoProfile -File ./Test-PublicPackage.ps1 -PackagePath CHEMIN_DU_MSI -Smoke` depuis les sources. Place à côté le fichier `.msi.sha256` calculé **après** la signature. La validation de réputation SmartScreen dépend de Microsoft et de la politique du poste.

[GitHub · Releases](https://docs.github.com/en/repositories/releasing-projects-on-github/managing-releases-in-a-repository) · [GitHub · Licence](https://docs.github.com/en/repositories/managing-your-repositorys-settings-and-features/customizing-your-repository/licensing-a-repository) · [Microsoft · Signature publique](https://learn.microsoft.com/en-us/azure/artifact-signing/quickstart) · [Microsoft · SmartScreen](https://learn.microsoft.com/windows/apps/package-and-deploy/smartscreen-reputation)
