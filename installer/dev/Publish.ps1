<#
.SYNOPSIS
    Builds the HomeGuard service and the admin CLI (homeguard.exe) for the test VM.

.DESCRIPTION
    Runs on the development machine. Publishes HomeGuard.Service and homeguard.exe as single
    self-contained win-x64 executables (no .NET runtime needed in the VM) and copies the dev install scripts and a
    sample policy next to it. Copy the whole output folder into the VM, then run Install-Dev.ps1
    there. Nothing on this machine is installed or changed apart from the output folder.

.PARAMETER OutputDirectory
    Where to put the package. Default: <repo>\publish

.PARAMETER Configuration
    Build configuration. Default: Release

.PARAMETER Zip
    Also create HomeGuard-dev.zip next to the output folder.

.EXAMPLE
    .\installer\dev\Publish.ps1 -Zip
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [string]$Configuration = 'Release',
    [switch]$Zip
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repoRoot 'publish' }
$serviceOutput = Join-Path $OutputDirectory 'HomeGuard.Service'

if (Test-Path $OutputDirectory) { Remove-Item -Recurse -Force $OutputDirectory }
New-Item -ItemType Directory -Force $OutputDirectory | Out-Null

Write-Host "Publishing HomeGuard.Service ($Configuration, win-x64, self-contained)..."
& dotnet publish (Join-Path $repoRoot 'client\HomeGuard.Service\HomeGuard.Service.csproj') `
    --configuration $Configuration `
    --runtime win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    --output $serviceOutput
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }

# The CLI goes into the same folder: Install-Dev.ps1 copies both to %ProgramFiles%\HomeGuard.
Write-Host "Publishing homeguard.exe ($Configuration, win-x64, self-contained)..."
& dotnet publish (Join-Path $repoRoot 'client\HomeGuard.Cli\HomeGuard.Cli.csproj') `
    --configuration $Configuration `
    --runtime win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    --output $serviceOutput
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }

# Symbols are useful for crash logs; anything else unexpected is worth knowing about.
$expected = @('HomeGuard.Service.exe', 'HomeGuard.Service.pdb', 'homeguard.exe', 'homeguard.pdb', 'HomeGuard.Core.pdb', 'appsettings.json')
Get-ChildItem $serviceOutput | Where-Object { $_.Name -notin $expected } |
    ForEach-Object { Write-Warning "Unexpected file in the package: $($_.Name)" }

Copy-Item (Join-Path $PSScriptRoot 'Install-Dev.ps1'), (Join-Path $PSScriptRoot 'Uninstall-Dev.ps1') $OutputDirectory
Copy-Item (Join-Path $PSScriptRoot '..\HomeGuard.Setup.psm1') $OutputDirectory
Copy-Item (Join-Path $repoRoot 'testdata\policies\valid\overview-example.json') (Join-Path $OutputDirectory 'sample-policy.json')
Copy-Item (Join-Path $repoRoot 'testdata\policies\valid\vm-app-blocking.json') (Join-Path $OutputDirectory 'app-blocking-test-policy.json')
Copy-Item (Join-Path $repoRoot 'testdata\policies\valid\vm-web-blocking.json') (Join-Path $OutputDirectory 'web-blocking-test-policy.json')

if ($Zip) {
    $zipPath = Join-Path (Split-Path $OutputDirectory -Parent) 'HomeGuard-dev.zip'
    if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
    Compress-Archive -Path (Join-Path $OutputDirectory '*') -DestinationPath $zipPath
    Write-Host "Created $zipPath"
}

Write-Host ""
Write-Host "Package ready in $OutputDirectory"
Write-Host "In the VM, from an elevated PowerShell in that folder:  .\Install-Dev.ps1 -PolicyPath .\sample-policy.json"
