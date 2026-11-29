param(
    [Parameter(Mandatory)][string]$PackagePath,
    [switch]$AllowUnsigned,
    [switch]$Smoke
)

$ErrorActionPreference = 'Stop'
$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'release.json') -Raw | ConvertFrom-Json
$package = Get-Item -LiteralPath $PackagePath
$expectedName = "NodePilot-$($manifest.version)-x64.msi"
if ($package.PSIsContainer -or $package.Name -cne $expectedName) { throw "Nom du MSI attendu. $expectedName" }

$digest = (Get-FileHash -LiteralPath $package.FullName -Algorithm SHA256).Hash
$reference = (Get-Content -LiteralPath ($package.FullName + '.sha256') -Raw).Trim()
if ($reference -ine "$digest *$expectedName") { throw 'Le fichier SHA-256 ne correspond pas au MSI.' }

$installer = New-Object -ComObject WindowsInstaller.Installer
$database = $installer.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $installer, @($package.FullName, 0))
$summary = $database.GetType().InvokeMember('SummaryInformation', 'GetProperty', $null, $database, @(0))
$platform = $summary.GetType().InvokeMember('Property', 'GetProperty', $null, $summary, @(7))
$properties = @{}
$view = $database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $database, @('SELECT * FROM Property'))
try {
    [void]$view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null)
    while ($record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)) {
        $key = $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(1))
        $properties[$key] = $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(2))
    }
} finally {
    [void]$view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
}
if ($platform -notmatch '^x64;' -or $properties.ProductName -cne 'NodePilot' -or
    $properties.ProductVersion -cne $manifest.version -or $properties.ProductCode -ine $manifest.productCode) {
    throw 'Métadonnées MSI incohérentes avec release.json.'
}

$signature = Get-AuthenticodeSignature -FilePath $package.FullName
if ($signature.Status -ne 'Valid' -or -not $signature.TimeStamperCertificate) {
    if (-not $AllowUnsigned -or $signature.Status -ne 'NotSigned') {
        throw "Publication bloquée. Le MSI doit avoir une signature Authenticode valide et horodatée. État $($signature.Status)."
    }
}

$evidence = $null
if ($Smoke) {
    if (-not ('InstallerDatabase' -as [type])) {
        Add-Type -Path (Join-Path $PSScriptRoot 'installer/InstallerDatabase.cs')
    }
    $stage = Join-Path $PSScriptRoot ('artifacts/package-verification/' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stage | Out-Null
    $cabinet = Join-Path $stage 'Embedded.cab'
    $reader = [InstallerDatabase]::new($package.FullName, $true)
    try { $reader.ExtractCabinet($cabinet) } finally { $reader.Dispose() }
    & expand.exe '-F:*' $cabinet $stage | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Impossible de décompresser le MSI.' }
    foreach ($item in @{ Launcher = 'NodePilot.exe'; Application = 'NodePilot.dll'; RuntimeConfig = 'NodePilot.runtimeconfig.json' }.GetEnumerator()) {
        Rename-Item -LiteralPath (Join-Path $stage $item.Key) -NewName $item.Value
    }
    $evidence = Join-Path $stage 'verification.png'
    $launch = Start-Process -FilePath (Join-Path $stage 'NodePilot.exe') -ArgumentList ('--ui-smoke "' + $evidence + '"') -WindowStyle Hidden -PassThru -Wait
    if ($launch.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $evidence)) {
        throw 'La vérification du lanceur extrait a échoué.'
    }
    if ((Get-FileHash -LiteralPath $package.FullName -Algorithm SHA256).Hash -ne $digest) { throw 'Le MSI a changé pendant le contrôle.' }
}

[pscustomobject]@{
    Package = $expectedName
    WindowsPlatform = $platform
    Version = $properties.ProductVersion
    SHA256 = $digest
    SignatureStatus = $signature.Status
    SignerThumbprint = $signature.SignerCertificate.Thumbprint
    Timestamped = [bool]$signature.TimeStamperCertificate
    LauncherEvidence = $evidence
}
