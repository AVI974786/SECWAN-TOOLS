param(
    [Parameter(Mandatory)][string]$GitHubRepository,
    [string]$Tag,
    [switch]$RequireSignature,
    [string]$SigningThumbprint,
    [string]$TimestampUrl,
    [string]$SignToolPath = 'signtool.exe'
)

$ErrorActionPreference = 'Stop'
$release = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'release.json') -Raw | ConvertFrom-Json
$version = $release.version
if ($Tag -and $Tag -cne "v$version") { throw "Le tag $Tag doit correspondre à v$version dans release.json." }
if ($RequireSignature -and -not $SigningThumbprint) {
    throw "Une identité Authenticode est nécessaire pour préparer une release publique."
}
if ($SigningThumbprint -and $TimestampUrl -notmatch '^https://[^\s]+$') {
    throw "Indique une URL HTTPS d’horodatage RFC 3161."
}

$options = @{ Check = $true; GitHubRepository = $GitHubRepository }
if ($SigningThumbprint) {
    $options.SigningThumbprint = $SigningThumbprint
    $options.TimestampUrl = $TimestampUrl
    $options.SignToolPath = $SignToolPath
}
& (Join-Path $PSScriptRoot 'Build-Installer.ps1') @options

$msiName = "NodePilot-$version-x64.msi"
$stage = Join-Path $PSScriptRoot "artifacts/public/$version"
[void](New-Item -Path $stage -ItemType Directory -Force)
$msi = Join-Path $stage $msiName
Copy-Item -LiteralPath (Join-Path $PSScriptRoot $msiName) -Destination $msi -Force
$hash = (Get-FileHash -LiteralPath $msi -Algorithm SHA256).Hash
Set-Content -LiteralPath (Join-Path $stage "$msiName.sha256") -Encoding ascii -Value "$hash *$msiName"
$verification = & (Join-Path $PSScriptRoot 'Test-PublicPackage.ps1') -PackagePath $msi -AllowUnsigned:(-not $SigningThumbprint)
if ($SigningThumbprint -and $verification.SignerThumbprint -ne $SigningThumbprint) {
    throw 'La signature du MSI final ne correspond pas au certificat attendu.'
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot "NodePilot-$version-Notes.md") -Destination (Join-Path $stage 'release-notes.md') -Force
if (-not $SigningThumbprint) {
    Add-Content -LiteralPath (Join-Path $stage 'release-notes.md') -Encoding utf8 -Value "`nCe paquet de validation est non signé."
}
Write-Output $stage
