<#
.SYNOPSIS
    Builds the HomeGuard install package for the real computer.

.DESCRIPTION
    Runs on the development machine. Runs the tests (unless -SkipTests), publishes HomeGuard.Service
    and homeguard.exe as single self-contained win-x64 executables (no .NET runtime needed on the
    target) and lays out the package:

        artifacts\HomeGuard-<version>\
            bin\                      HomeGuard.Service.exe, homeguard.exe, appsettings.json, symbols
            Install-HomeGuard.ps1
            Uninstall-HomeGuard.ps1
            HomeGuard.Setup.psm1
            install.md

    Copy the folder (or the zip from -Zip) to the target computer and follow install.md. Nothing on
    this machine is installed or changed apart from the output folder.

.PARAMETER OutputDirectory
    Where to put the package. Default: <repo>\artifacts\HomeGuard-<version>

.PARAMETER Configuration
    Build configuration. Default: Release

.PARAMETER SkipTests
    Do not run the unit tests first.

.PARAMETER Zip
    Also create <OutputDirectory>.zip.

.EXAMPLE
    .\installer\Build-Package.ps1 -Zip
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [string]$Configuration = 'Release',
    [switch]$SkipTests,
    [switch]$Zip
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
[xml]$buildProps = Get-Content -Raw (Join-Path $repoRoot 'Directory.Build.props')
$version = @($buildProps.Project.PropertyGroup | ForEach-Object { $_.SelectSingleNode('Version') } | Where-Object { $_ })[0].InnerText
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repoRoot "artifacts\HomeGuard-$version" }
$binDirectory = Join-Path $OutputDirectory 'bin'

if (-not $SkipTests) {
    Write-Host 'Running the unit tests...'
    & dotnet test --solution (Join-Path $repoRoot 'client\HomeGuard.slnx') --configuration $Configuration -- --filter-not-trait 'Category=Integration'
    if ($LASTEXITCODE -ne 0) { throw "Tests failed (exit code $LASTEXITCODE); no package built." }
}

if (Test-Path $OutputDirectory) { Remove-Item -Recurse -Force $OutputDirectory }
New-Item -ItemType Directory -Force $binDirectory | Out-Null

foreach ($project in @('HomeGuard.Service\HomeGuard.Service.csproj', 'HomeGuard.Cli\HomeGuard.Cli.csproj')) {
    Write-Host "Publishing $project ($Configuration, win-x64, self-contained)..."
    & dotnet publish (Join-Path $repoRoot "client\$project") `
        --configuration $Configuration `
        --runtime win-x64 `
        --self-contained true `
        -p:PublishSingleFile=true `
        --output $binDirectory
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }
}

# Symbols are useful for crash logs; anything else (e.g. development settings) must not ship.
$expected = @('HomeGuard.Service.exe', 'HomeGuard.Service.pdb', 'homeguard.exe', 'homeguard.pdb', 'HomeGuard.Core.pdb', 'appsettings.json')
$unexpected = @(Get-ChildItem $binDirectory | Where-Object { $_.Name -notin $expected })
if ($unexpected.Count -gt 0) { throw "Unexpected file(s) in the package: $($unexpected.Name -join ', ')" }
$settings = Get-Content -Raw (Join-Path $binDirectory 'appsettings.json') | ConvertFrom-Json
if ($settings.HomeGuard.DryRun -or $settings.HomeGuard.AllowConsoleEnforcement) {
    throw 'appsettings.json enables DryRun or AllowConsoleEnforcement; the package must enforce.'
}

foreach ($file in @('Install-HomeGuard.ps1', 'Uninstall-HomeGuard.ps1', 'HomeGuard.Setup.psm1')) {
    Copy-Item (Join-Path $PSScriptRoot $file) $OutputDirectory
}
Copy-Item (Join-Path $repoRoot 'docs\install.md') $OutputDirectory

if ($Zip) {
    $zipPath = "$OutputDirectory.zip"
    if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
    Compress-Archive -Path (Join-Path $OutputDirectory '*') -DestinationPath $zipPath
    Write-Host "Created $zipPath"
}

Write-Host ''
Write-Host "HomeGuard $version package ready in $OutputDirectory"
Write-Host 'On the target computer, from an elevated PowerShell in that folder (see install.md):'
Write-Host '  powershell -ExecutionPolicy Bypass -File .\Install-HomeGuard.ps1 -ChildAccount <name> -PolicyPath <policy.json>'
