<#
.SYNOPSIS
    Removes the development install of HomeGuard from the test VM (no confirmation prompt; the real
    computer uses installer\Uninstall-HomeGuard.ps1).

.DESCRIPTION
    Stops the service and runs HomeGuard.Service.exe cleanup, which removes HomeGuard's section from
    the hosts file, flushes the DNS cache and restores the browser DoH policies to their values before
    HomeGuard (backups in state.json). Then deletes the service, removes %ProgramFiles%\HomeGuard and
    takes it off the machine PATH.
    The data folder (%ProgramData%\HomeGuard: policy, last-known-good copy, state, logs) is kept unless
    -RemoveData is given.

.PARAMETER RemoveData
    Also delete %ProgramData%\HomeGuard.

.PARAMETER RemoveEventSource
    Also unregister the "HomeGuard" Event Log source.

.EXAMPLE
    .\Uninstall-Dev.ps1 -RemoveData
#>
#Requires -RunAsAdministrator
[CmdletBinding()]
param(
    [switch]$RemoveData,
    [switch]$RemoveEventSource
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# The shared steps: next to this script in a Publish.ps1 package, one folder up in the repository.
$module = @((Join-Path $PSScriptRoot 'HomeGuard.Setup.psm1'), (Join-Path $PSScriptRoot '..\HomeGuard.Setup.psm1')) |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $module) { throw 'HomeGuard.Setup.psm1 not found next to this script or in installer\.' }
Import-Module $module -Force
$layout = Get-HomeGuardLayout
Set-Location -LiteralPath $env:SystemRoot

if (Get-Service -Name $layout.ServiceName -ErrorAction SilentlyContinue) {
    Stop-HomeGuardService
}
else {
    Write-Host "Service $($layout.ServiceName) is not installed."
}

# Undo system changes only now that the service is stopped; a running service would restore them.
$exe = Join-Path $layout.InstallDir $layout.ServiceExe
if (Test-Path $exe) {
    Write-Host 'Removing the hosts section and restoring the browser policies...'
    $exitCode = Invoke-HomeGuardCleanup -ServiceExePath $exe
    if ($exitCode -ne 0) { Write-Warning "Cleanup failed with exit code $exitCode; check $($layout.HostsPath) and HKLM:\SOFTWARE\Policies by hand." }
}

Remove-HomeGuardServiceDefinition

if (Update-MachinePath -Folder $layout.InstallDir -Remove) {
    Write-Host "Removed $($layout.InstallDir) from the machine PATH."
}

if (Test-Path $layout.InstallDir) {
    Write-Host "Removing $($layout.InstallDir)..."
    Remove-Item -Recurse -Force $layout.InstallDir
}

if ($RemoveData -and (Test-Path $layout.DataDir)) {
    Write-Host "Removing $($layout.DataDir)..."
    Remove-Item -Recurse -Force $layout.DataDir
}
elseif (Test-Path $layout.DataDir) {
    Write-Host "Kept $($layout.DataDir) (use -RemoveData to delete it)."
}

if ($RemoveEventSource) {
    Unregister-HomeGuardEventSource
}

Write-Host 'Done.'