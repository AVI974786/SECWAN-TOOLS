param(
    [switch]$Check,
    [string]$GitHubRepository
)

$ErrorActionPreference = 'Stop'
if ($GitHubRepository -and $GitHubRepository -notmatch '^[a-zA-Z0-9][a-zA-Z0-9-]{0,38}/[a-zA-Z0-9_.-]{1,100}$') {
    throw 'Dépôt GitHub invalide. Format attendu OWNER/REPO.'
}
if (-not $IsWindows -or [Environment]::Version.Major -lt 10) {
    throw 'Utilise PowerShell 7.6 ou le SDK .NET 10 sous Windows.'
}
Add-Type -Path (Join-Path $PSHOME 'Microsoft.CodeAnalysis.dll')
Add-Type -Path (Join-Path $PSHOME 'Microsoft.CodeAnalysis.CSharp.dll')

$dotnet = (Get-Command dotnet -ErrorAction Stop).Source
$frameworks = @{}
foreach ($line in (& $dotnet --list-runtimes)) {
    if ($line -match '^(Microsoft\.(NETCore|WindowsDesktop)\.App) (10\.0\.\d+) \[(.+)\]$') {
        $name = $Matches[1]
        $version = [version]$Matches[3]
        if (-not $frameworks.ContainsKey($name) -or $frameworks[$name].Version -lt $version) {
            $frameworks[$name] = @{ Version = $version; Directory = Join-Path $Matches[4] $Matches[3] }
        }
    }
}
if (-not $frameworks.ContainsKey('Microsoft.WindowsDesktop.App') -or -not $frameworks.ContainsKey('Microsoft.NETCore.App')) {
    throw 'Installe le runtime .NET Desktop 10 x64.'
}

$runtimeLibraries = @{}
foreach ($name in 'Microsoft.NETCore.App','Microsoft.WindowsDesktop.App') {
    foreach ($dll in (Get-ChildItem -LiteralPath $frameworks[$name].Directory -Filter '*.dll')) {
        try {
            $null = [Reflection.AssemblyName]::GetAssemblyName($dll.FullName)
            $runtimeLibraries[$dll.Name] = $dll.FullName
        } catch [BadImageFormatException] { }
    }
}
$references = [System.Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
foreach ($library in $runtimeLibraries.Values) {
    $references.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($library))
}
$preview = Join-Path $PSScriptRoot 'artifacts/preview'
$qa = Join-Path $PSScriptRoot 'artifacts/checks'
[void](New-Item -ItemType Directory -Path $preview,$qa -Force)

function Build-Assembly {
    param([string]$Name,[string]$Output,[string[]]$Folders,[string]$Framework,
          [Microsoft.CodeAnalysis.OutputKind]$Kind,[string]$Xaml)

    $parse = [Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::Default.WithLanguageVersion(
        [Microsoft.CodeAnalysis.CSharp.LanguageVersion]::Latest)
    $trees = [System.Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]]::new()
    foreach ($folder in $Folders) {
        foreach ($source in (Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot $folder) -Filter '*.cs')) {
            $trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText(
                [IO.File]::ReadAllText($source.FullName), $parse, $source.FullName, [Text.Encoding]::UTF8,
                [Threading.CancellationToken]::None))
        }
    }
    $options = [Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new($Kind).
        WithOptimizationLevel([Microsoft.CodeAnalysis.OptimizationLevel]::Release).
        WithNullableContextOptions([Microsoft.CodeAnalysis.NullableContextOptions]::Enable).
        WithGeneralDiagnosticOption([Microsoft.CodeAnalysis.ReportDiagnostic]::Error)
    $compilation = [Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create($Name,$trees,$references,$options)
    $resources = [System.Collections.Generic.List[Microsoft.CodeAnalysis.ResourceDescription]]::new()
    if ($Xaml) {
        $xamlPath = Join-Path $PSScriptRoot $Xaml
        $resource = [Func[IO.Stream]]{ [IO.File]::OpenRead($xamlPath) }
        $resources.Add([Microsoft.CodeAnalysis.ResourceDescription]::new('NodePilot.Dashboard.xaml',$resource,$true))
        $release = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'release.json') -Raw | ConvertFrom-Json
        if ($GitHubRepository) { $release.repository = $GitHubRepository }
        $releaseText = $release | ConvertTo-Json -Compress
        $releaseResource = [Func[IO.Stream]]{ [IO.MemoryStream]::new([Text.Encoding]::UTF8.GetBytes($releaseText)) }
        $resources.Add([Microsoft.CodeAnalysis.ResourceDescription]::new('NodePilot.Release.json',$releaseResource,$true))
    }
    $assembly = Join-Path $Output "$Name.dll"
    $stream = [IO.File]::Create($assembly)
    try {
        $result = $compilation.Emit($stream,$null,$null,$null,$resources,$null,[Threading.CancellationToken]::None)
    } finally { $stream.Dispose() }
    if (-not $result.Success) {
        $result.Diagnostics | ForEach-Object { Write-Host $_.ToString() }
        throw "Compilation échouée : $Name"
    }
    $runtimeConfig = @{
        runtimeOptions = @{ tfm = 'net10.0'; framework = @{ name = $Framework; version = '10.0.0' } }
    } | ConvertTo-Json -Depth 4
    Set-Content -LiteralPath (Join-Path $Output "$Name.runtimeconfig.json") -Value $runtimeConfig -Encoding utf8
}

$core = @('src/NodePilot.Core','src/NodePilot.Proxmox')
$appBuild = @{
    Name = 'NodePilot'; Output = $preview; Folders = $core + 'src/NodePilot.App'
    Framework = 'Microsoft.WindowsDesktop.App'; Kind = 'WindowsApplication'; Xaml = 'src/NodePilot.App/Dashboard.xaml'
}
Build-Assembly @appBuild
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Lancer-NodePilot.cmd') -Destination $preview -Force
if ($Check) {
    $checksBuild = @{
        Name = 'NodePilot.Checks'; Output = $qa; Folders = $core + 'checks/NodePilot.Checks'
        Framework = 'Microsoft.NETCore.App'; Kind = 'ConsoleApplication'
    }
    Build-Assembly @checksBuild
    & $dotnet (Join-Path $qa 'NodePilot.Checks.dll')
    if ($LASTEXITCODE -ne 0) { throw "La recette de l’inventaire a échoué." }
    $screenshot = Join-Path $qa 'nodepilot-preview.png'
    $app = Join-Path $preview 'NodePilot.dll'
    $stderr = Join-Path $qa 'ui-error.log'
    $stdout = Join-Path $qa 'ui-output.log'
    $smoke = @{
        FilePath = $dotnet
        ArgumentList = '"' + $app + '" --ui-smoke "' + $screenshot + '"'
        WindowStyle = 'Hidden'
        Wait = $true
        PassThru = $true
        RedirectStandardError = $stderr
        RedirectStandardOutput = $stdout
    }
    $run = Start-Process @smoke
    if ($run.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $screenshot)) {
        Get-Content -LiteralPath $stderr,$stdout
        throw 'La recette de la fenêtre a échoué.'
    }
    Write-Output $screenshot
}
Write-Output $preview
