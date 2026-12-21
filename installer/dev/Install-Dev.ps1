<#
.SYNOPSIS
    Installs or upgrades the HomeGuard service in the TEST VM.

.DESCRIPTION
    Development install for the test VM (the real computer uses installer\Install-HomeGuard.ps1,
    which shares its steps through installer\HomeGuard.Setup.psm1). Run it from an elevated
    PowerShell (Windows PowerShell 5.1 or PowerShell 7) inside the test VM, from the folder created
    by Publish.ps1. It:
      1. stops the service if it is already installed,
      2. copies the binaries to %ProgramFiles%\HomeGuard,
      3. creates %ProgramData%\HomeGuard and locks it to SYSTEM and Administrators,
      4. optionally installs a policy file,
      5. registers the "HomeGuard" Event Log source,
      6. creates the service (automatic start, LocalSystem) if missing,
      7. sets failure recovery (restart after 5 s, 5 s, 60 s; also on non-zero exit codes),
      8. restricts the service's own permissions so only SYSTEM and Administrators can stop it,
      9. adds %ProgramFiles%\HomeGuard to the machine PATH, so homeguard.exe works from any new prompt,
     10. starts the service and shows homeguard status and the end of its log.

    Do not run this on the development machine: the service changes system settings.

.PARAMETER SourcePath
    Folder containing HomeGuard.Service.exe and homeguard.exe. Default: .\HomeGuard.Service next to this script,
    or <repo>\publish\HomeGuard.Service when run from installer\dev.

.PARAMETER PolicyPath
    Policy file to install as %ProgramData%\HomeGuard\policy.json. Omit to keep the current one.

.PARAMETER Force
    Skip the "is this the test VM?" confirmation.

.EXAMPLE
    .\Install-Dev.ps1 -PolicyPath .\sample-policy.json
#>
#Requires -RunAsAdministrator
[CmdletBinding()]
param(
    [string]$SourcePath,
    [string]$PolicyPath,
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# The shared steps: next to this script in a Publish.ps1 package, one folder up in the repository.
$module = @((Join-Path $PSScriptRoot 'HomeGuard.Setup.psm1'), (Join-Path $PSScriptRoot '..\HomeGuard.Setup.psm1')) |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $module) { throw 'HomeGuard.Setup.psm1 not found next to this script or in installer\.' }
Import-Module $module -Force
$layout = Get-HomeGuardLayout

if (-not $SourcePath) {
    $candidates = @((Join-Path $PSScriptRoot 'HomeGuard.Service'), (Join-Path $PSScriptRoot '..\..\publish\HomeGuard.Service'))
    $SourcePath = $candidates | Where-Object { Test-HomeGuardPackage -SourcePath $_ } | Select-Object -First 1
    if (-not $SourcePath) { throw "Cannot find $($layout.ServiceExe) and $($layout.CliExe). Run Publish.ps1 first or pass -SourcePath." }
}
if (-not (Test-HomeGuardPackage -SourcePath $SourcePath)) { throw "$($layout.ServiceExe), $($layout.CliExe) or appsettings.json missing in $SourcePath." }
$SourcePath = (Resolve-Path $SourcePath).Path
if ($PolicyPath -and -not (Test-Path $PolicyPath)) { throw "Policy file not found: $PolicyPath" }

if (-not $Force) {
    Write-Warning "This installs a service that blocks apps and websites on THIS computer ($env:COMPUTERNAME)."
    $answer = Read-Host 'Is this the test VM? Type yes to continue'
    if ($answer -ne 'yes') { Write-Host 'Cancelled.'; return }
}

# 1. Stop an existing installation so its files can be replaced.
Stop-HomeGuardService

# 2. Binaries.
Write-Host "Copying binaries to $($layout.InstallDir)..."
Copy-HomeGuardFiles -SourcePath $SourcePath -InstallDir $layout.InstallDir

# 3. Data folder.
Write-Host "Securing $($layout.DataDir)..."
Protect-HomeGuardDataDirectory -DataDir $layout.DataDir

# 4. Policy.
if ($PolicyPath) {
    Write-Host "Installing policy from $PolicyPath..."
    Copy-Item -Path $PolicyPath -Destination (Join-Path $layout.DataDir 'policy.json') -Force
}

# 5-8. Event Log source, service, recovery, service permissions.
Register-HomeGuardEventSource
Install-HomeGuardServiceDefinition -InstallDir $layout.InstallDir

# 9. The admin CLI on the PATH (prompts opened from now on).
if (Update-MachinePath -Folder $layout.InstallDir) {
    Write-Host "Added $($layout.InstallDir) to the machine PATH; open a new prompt to use homeguard."
}

# 10. Start and report.
Start-HomeGuardService
Start-Sleep -Seconds 2

Get-Service -Name $layout.ServiceName | Format-Table -AutoSize Name, Status, StartType
& (Join-Path $layout.InstallDir $layout.CliExe) status
Write-Host ''
$log = Get-ChildItem (Join-Path $layout.DataDir 'logs') -Filter 'homeguard-*.log' -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime | Select-Object -Last 1
if ($log) {
    Write-Host "Last lines of $($log.FullName):"
    Get-Content $log.FullName -Tail 15
}
