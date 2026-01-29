[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [string]$Runtime,

    [string]$OutputRoot = 'build'
)

$ErrorActionPreference = 'Stop'
$env:AVALONIA_TELEMETRY_OPTOUT = '1'

function Get-DefaultRuntime {
    $architecture = switch ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()) {
        'X64' { 'x64'; break }
        'Arm64' { 'arm64'; break }
        'X86' { 'x86'; break }
        default { throw "Unsupported operating-system architecture: $($_)" }
    }

    if ([System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([System.Runtime.InteropServices.OSPlatform]::Windows)) {
        return "win-$architecture"
    }

    if ([System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([System.Runtime.InteropServices.OSPlatform]::Linux)) {
        return "linux-$architecture"
    }

    if ([System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([System.Runtime.InteropServices.OSPlatform]::OSX)) {
        return "osx-$architecture"
    }

    throw 'Unsupported operating system. Pass an explicit .NET runtime identifier with -Runtime.'
}

$repositoryRoot = (Resolve-Path $PSScriptRoot).Path
$projectPath = Join-Path $repositoryRoot 'src\GitEdit.App\GitEdit.App.csproj'
$Runtime = if ([string]::IsNullOrWhiteSpace($Runtime)) { Get-DefaultRuntime } else { $Runtime }

if ([System.IO.Path]::IsPathRooted($OutputRoot)) {
    $outputPath = $OutputRoot
} else {
    $outputPath = Join-Path $repositoryRoot $OutputRoot
}

if (-not (Test-Path -LiteralPath $projectPath)) {
    throw "Application project was not found: $projectPath"
}

New-Item -ItemType Directory -Force -Path $outputPath | Out-Null

Write-Host "Publishing GitEdit ($Configuration, $Runtime)..." -ForegroundColor Cyan

$restoreArguments = @(
    'restore'
    $projectPath
    '--configfile'
    (Join-Path $repositoryRoot 'NuGet.Config')
    '--runtime'
    $Runtime
    '--ignore-failed-sources'
    '-p:NuGetAudit=false'
)

& dotnet @restoreArguments
if ($LASTEXITCODE -ne 0) {
    throw "dotnet restore failed with exit code $LASTEXITCODE."
}

$publishArguments = @(
    'publish'
    $projectPath
    '--configuration'
    $Configuration
    '--runtime'
    $Runtime
    '--self-contained'
    'true'
    '--no-restore'
    '--output'
    $outputPath
    '-p:PublishSingleFile=true'
    '-p:IncludeNativeLibrariesForSelfExtract=true'
    '-p:PublishTrimmed=false'
    '-p:DebugType=None'
    '-p:DebugSymbols=false'
    '-p:CopyOutputSymbolsToPublishDirectory=false'
)

& dotnet @publishArguments
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

$publishedBinaryName = if ($Runtime.StartsWith('win-', [System.StringComparison]::OrdinalIgnoreCase)) {
    'GitEdit.App.exe'
} else {
    'GitEdit.App'
}

$binaryName = if ($Runtime.StartsWith('win-', [System.StringComparison]::OrdinalIgnoreCase)) {
    'GitEdit.exe'
} else {
    'GitEdit'
}

$publishedBinaryPath = Join-Path $outputPath $publishedBinaryName
$binaryPath = Join-Path $outputPath $binaryName
if (-not (Test-Path -LiteralPath $publishedBinaryPath)) {
    throw "Expected published binary was not created: $publishedBinaryPath"
}

if ($publishedBinaryPath -ne $binaryPath) {
    Move-Item -LiteralPath $publishedBinaryPath -Destination $binaryPath -Force
}

if (-not (Test-Path -LiteralPath $binaryPath)) {
    throw "Expected single-file binary was not created: $binaryPath"
}

$symbolFiles = @(Get-ChildItem -LiteralPath $outputPath -Filter '*.pdb' -File -ErrorAction SilentlyContinue)
foreach ($symbolFile in $symbolFiles) {
    Remove-Item -LiteralPath $symbolFile.FullName -Force
}

$unexpectedEntries = @(Get-ChildItem -LiteralPath $outputPath -Force | Where-Object { $_.Name -ne $binaryName })
if ($unexpectedEntries.Count -gt 0) {
    $names = $unexpectedEntries.Name -join ', '
    throw "Single-file publish left unexpected entries in ${outputPath}: $names"
}

Write-Host "Built: $binaryPath" -ForegroundColor Green
