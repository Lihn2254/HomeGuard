<#
.SYNOPSIS
    Installs or upgrades the HomeGuard service in the TEST VM.

.DESCRIPTION
    Development install used from M2 until the production installer (M8). Run it from an elevated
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

$ServiceName = 'HomeGuard'
$ExeName = 'HomeGuard.Service.exe'
$InstallDir = Join-Path $env:ProgramFiles 'HomeGuard'
$DataDir = Join-Path $env:ProgramData 'HomeGuard'
$SidSystem = '*S-1-5-18'
$SidAdministrators = '*S-1-5-32-544'
# Default service permissions, minus user-defined control (CR) for interactive and service logons:
# SYSTEM and Administrators can stop/start/configure; everyone else can only query status.
$ServiceSddl = 'D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWLORC;;;IU)(A;;CCLCSWLORC;;;SU)'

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

function Invoke-Native {
    param([Parameter(Mandatory)][string]$FilePath, [string[]]$ArgumentList = @())
    $output = & $FilePath @ArgumentList 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "$FilePath $($ArgumentList -join ' ') failed with exit code ${LASTEXITCODE}: $output"
    }
}

if (-not $SourcePath) {
    $candidates = @((Join-Path $PSScriptRoot 'HomeGuard.Service'), (Join-Path $PSScriptRoot '..\..\publish\HomeGuard.Service'))
    $SourcePath = $candidates | Where-Object { Test-Path (Join-Path $_ $ExeName) } | Select-Object -First 1
    if (-not $SourcePath) { throw "Cannot find $ExeName. Run Publish.ps1 first or pass -SourcePath." }
}
$SourcePath = (Resolve-Path $SourcePath).Path
if (-not (Test-Path (Join-Path $SourcePath $ExeName))) { throw "$ExeName not found in $SourcePath." }
if ($PolicyPath -and -not (Test-Path $PolicyPath)) { throw "Policy file not found: $PolicyPath" }

if (-not $Force) {
    Write-Warning "This installs a service that blocks apps and websites on THIS computer ($env:COMPUTERNAME)."
    $answer = Read-Host 'Is this the test VM? Type yes to continue'
    if ($answer -ne 'yes') { Write-Host 'Cancelled.'; return }
}

# 1. Stop an existing installation so its files can be replaced.
$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($service -and $service.Status -ne 'Stopped') {
    Write-Host "Stopping $ServiceName..."
    Stop-Service -Name $ServiceName -Force
    $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
}

# 2. Binaries. %ProgramFiles% already lets only administrators write.
Write-Host "Copying binaries to $InstallDir..."
New-Item -ItemType Directory -Force $InstallDir | Out-Null
Copy-Item -Path (Join-Path $SourcePath '*') -Destination $InstallDir -Recurse -Force

# 3. Data folder: owner Administrators, no inheritance, SYSTEM + Administrators only.
#    Existing contents are reset to inherit from it, in case a standard user created files here first.
Write-Host "Securing $DataDir..."
New-Item -ItemType Directory -Force $DataDir | Out-Null
Invoke-Native icacls.exe @($DataDir, '/setowner', $SidAdministrators, '/T', '/C', '/Q')
Invoke-Native icacls.exe @($DataDir, '/inheritance:r', '/grant:r', "${SidSystem}:(OI)(CI)F", "${SidAdministrators}:(OI)(CI)F", '/Q')
if (Get-ChildItem -Force $DataDir) {
    Invoke-Native icacls.exe @((Join-Path $DataDir '*'), '/reset', '/T', '/C', '/Q')
}

# 4. Policy.
if ($PolicyPath) {
    Write-Host "Installing policy from $PolicyPath..."
    Copy-Item -Path $PolicyPath -Destination (Join-Path $DataDir 'policy.json') -Force
}

# 5. Event Log source (needs admin, so the service cannot create it itself).
if (-not [System.Diagnostics.EventLog]::SourceExists($ServiceName)) {
    Write-Host 'Registering the Event Log source...'
    [System.Diagnostics.EventLog]::CreateEventSource($ServiceName, 'Application')
}

# 6. Service.
if (-not $service) {
    Write-Host "Creating the $ServiceName service..."
    New-Service -Name $ServiceName `
        -BinaryPathName ('"{0}"' -f (Join-Path $InstallDir $ExeName)) `
        -DisplayName 'HomeGuard' `
        -Description 'Enforces the HomeGuard parental control policy (app and website blocking).' `
        -StartupType Automatic | Out-Null
}
else {
    Set-Service -Name $ServiceName -StartupType Automatic
}

# 7. Recovery: restart on crash, and also when the service stops itself with a non-zero exit code.
Invoke-Native sc.exe @('failure', $ServiceName, 'reset=', '86400', 'actions=', 'restart/5000/restart/5000/restart/60000')
Invoke-Native sc.exe @('failureflag', $ServiceName, '1')

# 8. Only SYSTEM and Administrators may stop, pause or reconfigure the service.
Invoke-Native sc.exe @('sdset', $ServiceName, $ServiceSddl)

# 9. The admin CLI on the PATH (prompts opened from now on).
if (Update-MachinePath -Folder $InstallDir) {
    Write-Host "Added $InstallDir to the machine PATH; open a new prompt to use homeguard."
}

# 10. Start and report.
Write-Host "Starting $ServiceName..."
Start-Service -Name $ServiceName
(Get-Service -Name $ServiceName).WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
Start-Sleep -Seconds 2

Get-Service -Name $ServiceName | Format-Table -AutoSize Name, Status, StartType
$cli = Join-Path $InstallDir 'homeguard.exe'
if (Test-Path $cli) {
    & $cli status
    Write-Host ''
}
$log = Get-ChildItem (Join-Path $DataDir 'logs') -Filter 'homeguard-*.log' -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime | Select-Object -Last 1
if ($log) {
    Write-Host "Last lines of $($log.FullName):"
    Get-Content $log.FullName -Tail 15
}
