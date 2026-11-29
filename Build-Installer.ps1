param(
    [switch]$Check,
    [string]$GitHubRepository,
    [ValidatePattern('^[0-9A-Fa-f]{40}$')][string]$SigningThumbprint,
    [string]$TimestampUrl,
    [string]$SignToolPath = 'signtool.exe'
)

$ErrorActionPreference = 'Stop'
$release = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'release.json') -Raw | ConvertFrom-Json
$version = $release.version
$productCode = $release.productCode
if ($version -notmatch '^(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,4})$' -or
    $productCode -notmatch '^\{[0-9A-Fa-f-]{36}\}$') { throw 'Métadonnées de version MSI invalides.' }
$msiVersion = [version]$version
if ($msiVersion.Major -gt 255 -or $msiVersion.Minor -gt 255 -or $msiVersion.Build -gt 65535) {
    throw 'Version hors limites MSI.'
}
$upgradeCode = '{59AFB1A0-28A9-4C6F-84B0-B7C823DEA051}'
$packageCode = [guid]::NewGuid().ToString('B').ToUpperInvariant()

if ($SigningThumbprint) {
    if ($TimestampUrl -notmatch '^https?://[^\s]+$') { throw "Indique l'URL d'horodatage RFC 3161 de ton fournisseur." }
    $signTool = (Get-Command -Name $SignToolPath -CommandType Application -ErrorAction Stop).Source
}

function Sign-ReleaseFile([string]$Path) {
    if (-not $SigningThumbprint) { return }
    & $signTool sign /sha1 $SigningThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $Path | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Échec de signature pour $Path." }
    & $signTool verify /pa $Path | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Signature non vérifiée pour $Path." }
}

$stage = Join-Path $PSScriptRoot ('artifacts/installer/' + $packageCode.Trim('{}'))
$payload = Join-Path $stage 'Payload'
$tables = Join-Path $stage 'Tables'
[void](New-Item -ItemType Directory -Path $payload,$tables -Force)

& (Join-Path $PSScriptRoot 'Build-Preview.ps1') -Check:$Check -GitHubRepository $GitHubRepository
$preview = Join-Path $PSScriptRoot 'artifacts/preview'
foreach ($name in 'NodePilot.dll','NodePilot.runtimeconfig.json') {
    Copy-Item -LiteralPath (Join-Path $preview $name) -Destination $payload
}
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$launcher = Join-Path $payload 'NodePilot.exe'
$launcherSource = Join-Path $PSScriptRoot 'installer/Launcher.cs'
$icon = Join-Path $stage 'NodePilot.ico'
& dotnet (Join-Path $preview 'NodePilot.dll') --write-icon $icon
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $icon)) { throw "Génération de l'icône impossible." }
& $compiler /nologo /codepage:65001 /optimize+ /platform:x64 /target:winexe /reference:System.Windows.Forms.dll "/win32icon:$icon" "/out:$launcher" $launcherSource
if ($LASTEXITCODE -ne 0) { throw 'Compilation du lanceur Windows impossible.' }
Sign-ReleaseFile $launcher
Sign-ReleaseFile (Join-Path $payload 'NodePilot.dll')

$items = @(
    @{ Key = 'Launcher'; File = 'NodePilot.exe'; Short = 'NODEPIL.EXE' }
    @{ Key = 'Application'; File = 'NodePilot.dll'; Short = 'NODEPIL.DLL' }
    @{ Key = 'RuntimeConfig'; File = 'NodePilot.runtimeconfig.json'; Short = 'NODEPIL.JSN' }
)
$directives = @(
    '.OPTION EXPLICIT'
    '.Set CabinetNameTemplate=NodePilot.cab'
    '.Set Compress=ON'
    '.Set Cabinet=ON'
    '.Set CompressionType=MSZIP'
    '.Set DiskDirectoryTemplate=.'
    '.Set MaxDiskSize=0'
    '.Set InfFileName=Cabinet.inf'
    '.Set RptFileName=Cabinet.rpt'
)
foreach ($item in $items) {
    $directives += '"' + (Join-Path $payload $item.File) + '" "' + $item.Key + '"'
}
$ddf = Join-Path $stage 'Cabinet.ddf'
[IO.File]::WriteAllLines($ddf, $directives, [Text.Encoding]::Default)
Push-Location -LiteralPath $stage
try {
    & makecab.exe /F $ddf | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Compression du programme impossible.' }
} finally { Pop-Location }

function Write-MsiTable {
    param([string]$Name,[string]$Fields,[string]$Types,[string]$Keys,[string[]]$Rows)

    $format = @($Fields, $Types, "$Name~$Keys") + $Rows
    $lines = $format | ForEach-Object { $_.Replace('~', [char]9) }
    [IO.File]::WriteAllLines((Join-Path $tables "$Name.idt"), [string[]]$lines, [Text.Encoding]::ASCII)
}

Write-MsiTable _SummaryInformation 'PropertyId~Value' 'i2~l255' 'PropertyId' @(
    '1~1252', '2~Installation Database', '3~NodePilot', '4~NodePilot',
    '5~Installer, Proxmox, Windows', '7~x64;1033', "9~$packageCode", '14~500', '15~10', '19~2'
)
Write-MsiTable Property 'Property~Value' 's72~l0' 'Property' @(
    "ProductCode~$productCode", "UpgradeCode~$upgradeCode", "ProductVersion~$version",
    'ProductName~NodePilot', 'ProductLanguage~1033', 'Manufacturer~NodePilot',
    'ARPNOMODIFY~1', 'SecureCustomProperties~NODEPILOT_OLD;NODEPILOT_NEWER'
)
Write-MsiTable Directory 'Directory~Directory_Parent~DefaultDir' 's72~S72~l255' 'Directory' @(
    'TARGETDIR~~SourceDir', 'LocalAppDataFolder~TARGETDIR~.', 'UserPrograms~LocalAppDataFolder~Programs',
    'INSTALLDIR~UserPrograms~NodePilot', 'ProgramMenuFolder~TARGETDIR~.'
)
Write-MsiTable Feature 'Feature~Feature_Parent~Title~Description~Display~Level~Directory_~Attributes' 's38~S38~L64~L255~I2~i2~S72~i2' 'Feature' @(
    'NodePilot~~NodePilot~Proxmox and remote connections~1~1~INSTALLDIR~8'
)
Write-MsiTable FeatureComponents 'Feature_~Component_' 's38~s72' 'Feature_~Component_' @('NodePilot~NodePilotFiles')
Write-MsiTable Component 'Component~ComponentId~Directory_~Attributes~Condition~KeyPath' 's72~S38~s72~i2~S255~S72' 'Component' @(
    'NodePilotFiles~{CBB235AF-8FA8-4E99-8AE5-3189241D49A6}~INSTALLDIR~260~~InstallMarker'
)
Write-MsiTable Registry 'Registry~Root~Key~Name~Value~Component_' 's72~i2~l255~L255~L0~s72' 'Registry' @(
    'InstallMarker~1~Software\NodePilot~InstalledPath~[INSTALLDIR]~NodePilotFiles'
)
Write-MsiTable Shortcut 'Shortcut~Directory_~Name~Component_~Target~Arguments~Description~Hotkey~Icon_~IconIndex~ShowCmd~WkDir~DisplayResourceDLL~DisplayResourceId~DescriptionResourceDLL~DescriptionResourceId' 's72~s72~l128~s72~s72~S255~L255~I2~S72~I2~I2~S72~S255~I2~S255~I2' 'Shortcut' @(
    'StartNodePilot~ProgramMenuFolder~NodePilot~NodePilotFiles~[#Launcher]~~Proxmox - SSH - RDP~0~~~1~INSTALLDIR~~~~'
)
Write-MsiTable Upgrade 'UpgradeCode~VersionMin~VersionMax~Language~Attributes~Remove~ActionProperty' 's38~S20~S20~S255~i4~S255~s72' 'UpgradeCode~VersionMin~VersionMax~Language~Attributes' @(
    "$upgradeCode~~$version~~0~~NODEPILOT_OLD", "$upgradeCode~$version~~~2~~NODEPILOT_NEWER"
)
Write-MsiTable LaunchCondition 'Condition~Description' 's255~l255' 'Condition' @(
    'NOT NODEPILOT_NEWER OR Installed~A newer version of NodePilot is already installed.',
    'NOT ALLUSERS OR Installed~NodePilot is installed for the current Windows user.'
)
$fileRows = for ($index = 0; $index -lt $items.Count; $index++) {
    $item = $items[$index]
    $size = (Get-Item -LiteralPath (Join-Path $payload $item.File)).Length
    "$($item.Key)~NodePilotFiles~$($item.Short)|$($item.File)~$size~~~16896~$($index + 1)"
}
Write-MsiTable File 'File~Component_~FileName~FileSize~Version~Language~Attributes~Sequence' 's72~s72~l255~i4~S72~S20~I2~i2' 'File' $fileRows
Write-MsiTable Media 'DiskId~LastSequence~DiskPrompt~Cabinet~VolumeLabel~Source' 'i2~i4~L64~S255~S32~S72' 'DiskId' @(
    "1~$($items.Count)~~#NodePilot.cab~~"
)
Write-MsiTable InstallExecuteSequence 'Action~Condition~Sequence' 's72~S255~I2' 'Action' @(
    'FindRelatedProducts~~25', 'LaunchConditions~~100', 'ValidateProductID~~700',
    'CostInitialize~~800', 'FileCost~~900', 'CostFinalize~~1000', 'InstallValidate~~1400',
    'InstallInitialize~~1500', 'RemoveExistingProducts~NODEPILOT_OLD~1505', 'ProcessComponents~~1600',
    'UnpublishFeatures~~1800', 'RemoveRegistryValues~~2600', 'RemoveShortcuts~~3200',
    'RemoveFiles~~3500', 'InstallFiles~~4000', 'CreateShortcuts~~4500', 'WriteRegistryValues~~5000',
    'RegisterUser~~6000', 'RegisterProduct~~6100', 'PublishFeatures~~6300', 'PublishProduct~~6400',
    'InstallFinalize~~6600'
)
Write-MsiTable InstallUISequence 'Action~Condition~Sequence' 's72~S255~I2' 'Action' @(
    'FindRelatedProducts~~25', 'LaunchConditions~~100', 'ValidateProductID~~700',
    'CostInitialize~~800', 'FileCost~~900', 'CostFinalize~~1000', 'ExecuteAction~~1300'
)
Write-MsiTable AdminExecuteSequence 'Action~Condition~Sequence' 's72~S255~I2' 'Action' @(
    'CostInitialize~~800', 'FileCost~~900', 'CostFinalize~~1000', 'InstallValidate~~1400',
    'InstallInitialize~~1500', 'InstallAdminPackage~~3900', 'InstallFiles~~4000', 'InstallFinalize~~6600'
)

if (-not ('InstallerDatabase' -as [type])) {
    Add-Type -Path (Join-Path $PSScriptRoot 'installer/InstallerDatabase.cs')
}
$name = "NodePilot-$version-x64.msi"
$extractedCabinet = Join-Path $stage 'Embedded.cab'
$msi = [InstallerDatabase]::new((Join-Path $stage $name))
try {
    foreach ($table in (Get-ChildItem -LiteralPath $tables -Filter '*.idt')) {
        $msi.Import($tables, $table.Name)
    }
    $msi.Embed('NodePilot.cab', (Join-Path $stage 'NodePilot.cab'))
    $msi.Commit()
    if ($Check) { $msi.ExtractCabinet($extractedCabinet) }
} finally { $msi.Dispose() }
if ($Check) {
    $extracted = Join-Path $stage 'Extracted Program'
    [void](New-Item -ItemType Directory -Path $extracted)
    & expand.exe '-F:*' $extractedCabinet $extracted | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Le contenu du MSI ne peut pas être extrait.' }
    foreach ($item in $items) {
        $original = Join-Path $payload $item.File
        $unpacked = Join-Path $extracted $item.Key
        if ((Get-FileHash -LiteralPath $original).Hash -ne (Get-FileHash -LiteralPath $unpacked).Hash) {
            throw "Fichier MSI corrompu : $($item.File)"
        }
        Rename-Item -LiteralPath $unpacked -NewName $item.File
    }
    $render = Join-Path $stage 'Launcher verification.png'
    $run = Start-Process -FilePath (Join-Path $extracted 'NodePilot.exe') -ArgumentList ('--ui-smoke "' + $render + '"') -Wait -PassThru -WindowStyle Hidden
    if ($run.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $render)) { throw 'Le lanceur Windows ne démarre pas NodePilot.' }
}
Sign-ReleaseFile (Join-Path $stage $name)
Copy-Item -LiteralPath (Join-Path $stage $name) -Destination (Join-Path $PSScriptRoot $name) -Force
Write-Output (Join-Path $PSScriptRoot $name)
