<#
.SYNOPSIS
    Removes the development install of HomeGuard from the test VM.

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

$ServiceName = 'HomeGuard'
$InstallDir = Join-Path $env:ProgramFiles 'HomeGuard'
$DataDir = Join-Path $env:ProgramData 'HomeGuard'

$EnvironmentKey = 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment'

# Tells Explorer the environment changed, so prompts opened from now on see the new PATH.
function Send-EnvironmentChange {
    if (-not ('HomeGuardDev.EnvironmentNative' -as [type])) {
        Add-Type -Namespace HomeGuardDev -Name EnvironmentNative -MemberDefinition @"
[DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, UIntPtr wParam, string lParam, uint flags, uint timeout, out UIntPtr result);
"@
    }
    $result = [UIntPtr]::Zero
    # HWND_BROADCAST, WM_SETTINGCHANGE, SMTO_ABORTIFHUNG, 5 s.
    [void][HomeGuardDev.EnvironmentNative]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [UIntPtr]::Zero, 'Environment', 2, 5000, [ref]$result)
}

# Adds or removes a folder in the machine PATH. Returns $true if it changed anything.
function Update-MachinePath {
    param([Parameter(Mandatory)][string]$Folder, [switch]$Remove)
    $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($EnvironmentKey, $true)
    try {
        # Work on the raw value: entries such as %SystemRoot%\system32 must stay unexpanded.
        $raw = [string]$key.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        $entries = @($raw -split ';' | Where-Object { $_ })
        $isFolder = { param($entry) $entry.TrimEnd('\') -ieq $Folder.TrimEnd('\') }
        $present = @($entries | Where-Object { & $isFolder $_ }).Count -gt 0
        if ($Remove) {
            if (-not $present) { return $false }
            $entries = @($entries | Where-Object { -not (& $isFolder $_) })
        }
        else {
            if ($present) { return $false }
            $entries += $Folder
        }
        $key.SetValue('Path', ($entries -join ';'), [Microsoft.Win32.RegistryValueKind]::ExpandString)
    }
    finally {
        $key.Dispose()
    }
    Send-EnvironmentChange
    return $true
}

$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($service) {
    if ($service.Status -ne 'Stopped') {
        Write-Host "Stopping $ServiceName..."
        # A requested stop exits with code 0, so the recovery actions do not restart it.
        Stop-Service -Name $ServiceName -Force
        $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
    }

    Write-Host "Deleting the $ServiceName service..."
    & sc.exe delete $ServiceName | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "sc.exe delete failed with exit code $LASTEXITCODE." }
}
else {
    Write-Host "Service $ServiceName is not installed."
}

# The process can linger for a moment after the service reports Stopped.
Get-Process -Name 'HomeGuard.Service' -ErrorAction SilentlyContinue | Wait-Process -Timeout 15 -ErrorAction SilentlyContinue

# Undo system changes only now that the service is stopped; a running service would restore them.
$exe = Join-Path $InstallDir 'HomeGuard.Service.exe'
if (Test-Path $exe) {
    Write-Host 'Removing the hosts section and restoring the browser policies...'
    & $exe cleanup
    if ($LASTEXITCODE -ne 0) { Write-Warning "Cleanup failed with exit code $LASTEXITCODE; check $env:SystemRoot\System32\drivers\etc\hosts and HKLM:\SOFTWARE\Policies by hand." }
}

if (Test-Path $InstallDir) {
    Write-Host "Removing $InstallDir..."
    Remove-Item -Recurse -Force $InstallDir
}

if (Update-MachinePath -Folder $InstallDir -Remove) {
    Write-Host "Removed $InstallDir from the machine PATH."
}

if ($RemoveData -and (Test-Path $DataDir)) {
    Write-Host "Removing $DataDir..."
    Remove-Item -Recurse -Force $DataDir
}
elseif (Test-Path $DataDir) {
    Write-Host "Kept $DataDir (use -RemoveData to delete it)."
}

if ($RemoveEventSource -and [System.Diagnostics.EventLog]::SourceExists($ServiceName)) {
    Write-Host 'Removing the Event Log source...'
    [System.Diagnostics.EventLog]::DeleteEventSource($ServiceName)
}

Write-Host 'Done.'
