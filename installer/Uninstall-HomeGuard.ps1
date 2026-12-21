<#
.SYNOPSIS
    Removes HomeGuard from this computer.

.DESCRIPTION
    Run from an elevated PowerShell. The installer leaves a copy in %ProgramFiles%\HomeGuard; the
    package folder's copy works too. It:
      1. stops the service,
      2. runs HomeGuard.Service.exe cleanup: removes HomeGuard's section from the hosts file, flushes
         the DNS cache and restores the browser DoH policies to their values before HomeGuard
         (backups in state.json),
      3. deletes the service,
      4. removes %ProgramFiles%\HomeGuard from the machine PATH and deletes the folder,
      5. with -RemoveData, also deletes %ProgramData%\HomeGuard (policy, state, logs) and the Event Log source.

    If cleanup fails, the script stops before deleting the service and the binaries, so running it
    again retries the cleanup.

.PARAMETER RemoveData
    Also delete %ProgramData%\HomeGuard and unregister the "HomeGuard" Event Log source.

.PARAMETER Force
    Do not ask for confirmation.

.EXAMPLE
    & "$env:ProgramFiles\HomeGuard\Uninstall-HomeGuard.ps1"
#>
#Requires -RunAsAdministrator
[CmdletBinding()]
param(
    [switch]$RemoveData,
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Import-Module (Join-Path $PSScriptRoot 'HomeGuard.Setup.psm1') -Force
$layout = Get-HomeGuardLayout

if (-not $Force) {
    Write-Warning "This removes HomeGuard from ${env:COMPUTERNAME}: apps and websites will no longer be blocked."
    $answer = Read-Host 'Type uninstall to continue'
    if ($answer -ne 'uninstall') { Write-Host 'Cancelled.'; return }
}

# The install folder is deleted below; it must not be the current directory.
Set-Location -LiteralPath $env:SystemRoot

# 1. Stop. A running service would put its changes straight back.
Write-HomeGuardStep 'Stopping the service'
Stop-HomeGuardService

# 2. Undo system changes while the binaries are still there.
Write-HomeGuardStep 'Removing the hosts section and restoring the browser policies'
$serviceExe = Join-Path $layout.InstallDir $layout.ServiceExe
if (-not (Test-Path -LiteralPath $serviceExe)) {
    # Installed files already gone (an earlier, interrupted run): use the package copy if there is one.
    $serviceExe = Join-Path (Join-Path $PSScriptRoot 'bin') $layout.ServiceExe
}
if (Test-Path -LiteralPath $serviceExe) {
    $exitCode = Invoke-HomeGuardCleanup -ServiceExePath $serviceExe
    if ($exitCode -ne 0) {
        throw ("Cleanup failed (exit code $exitCode). The service is stopped but still installed; fix the problem shown above " +
            "and run this script again. Or check $($layout.HostsPath) and HKLM:\SOFTWARE\Policies by hand.")
    }
}
else {
    Write-Warning "$($layout.ServiceExe) not found: check $($layout.HostsPath) and HKLM:\SOFTWARE\Policies by hand."
}

# 3. Service.
Write-HomeGuardStep 'Removing the service and files'
Remove-HomeGuardServiceDefinition

# 4. PATH and binaries.
if (Update-MachinePath -Folder $layout.InstallDir -Remove) {
    Write-Host "Removed $($layout.InstallDir) from the machine PATH."
}
if (Test-Path -LiteralPath $layout.InstallDir) {
    Write-Host "Removing $($layout.InstallDir)..."
    Remove-Item -LiteralPath $layout.InstallDir -Recurse -Force
}

# 5. Data.
if ($RemoveData) {
    if (Test-Path -LiteralPath $layout.DataDir) {
        Write-Host "Removing $($layout.DataDir)..."
        Remove-Item -LiteralPath $layout.DataDir -Recurse -Force
    }
    Unregister-HomeGuardEventSource
}
elseif (Test-Path -LiteralPath $layout.DataDir) {
    Write-Host "Kept $($layout.DataDir) (policy, state and logs; use -RemoveData to delete it)."
}

# Check the result.
Write-HomeGuardStep 'Checking'
$problems = 0
if (Get-Service -Name $layout.ServiceName -ErrorAction SilentlyContinue) {
    Write-Warning 'The service is marked for deletion and disappears when no program has it open (close Services or Task Manager, or restart).'
}
if (-not (Test-HostsFileClean -Path $layout.HostsPath)) {
    Write-Warning "$($layout.HostsPath) still has a HomeGuard section."
    $problems++
}
if ($problems -eq 0) {
    Write-Host 'HomeGuard has been removed.'
}
