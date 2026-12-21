<#
    Shared install and uninstall steps for HomeGuard. Used by the production scripts
    (Install-HomeGuard.ps1, Uninstall-HomeGuard.ps1) and the development scripts in installer\dev.
    Works in Windows PowerShell 5.1 and PowerShell 7. Every function expects an elevated session.
#>
Set-StrictMode -Version Latest

$script:ServiceName = 'HomeGuard'
$script:ServiceExe = 'HomeGuard.Service.exe'
$script:CliExe = 'homeguard.exe'
$script:SidSystem = 'S-1-5-18'
$script:SidAdministrators = 'S-1-5-32-544'
$script:EnvironmentKey = 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
$script:HostsBeginMarker = '# >>> HomeGuard managed section'

# Default service permissions, minus user-defined control (CR) for interactive and service logons:
# SYSTEM and Administrators can stop/start/configure; everyone else can only query status.
$script:ServiceSddl = 'D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWLORC;;;IU)(A;;CCLCSWLORC;;;SU)'

function Get-HomeGuardLayout {
    <# Names and folders of an installation. #>
    [pscustomobject]@{
        ServiceName = $script:ServiceName
        InstallDir  = Join-Path $env:ProgramFiles 'HomeGuard'
        DataDir     = Join-Path $env:ProgramData 'HomeGuard'
        ServiceExe  = $script:ServiceExe
        CliExe      = $script:CliExe
        HostsPath   = Join-Path $env:SystemRoot 'System32\drivers\etc\hosts'
    }
}

function Write-HomeGuardStep {
    param([Parameter(Mandatory)][string]$Message)
    Write-Host ''
    Write-Host "== $Message" -ForegroundColor Cyan
}

function Invoke-Native {
    <# Runs a native command and throws, with its output, if it exits non-zero. #>
    param([Parameter(Mandatory)][string]$FilePath, [string[]]$ArgumentList = @())
    $output = & $FilePath @ArgumentList 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "$FilePath $($ArgumentList -join ' ') failed with exit code ${LASTEXITCODE}: $output"
    }
}

function Test-HomeGuardPackage {
    <# True when the folder holds the two executables and appsettings.json. #>
    param([Parameter(Mandatory)][string]$SourcePath)
    foreach ($name in @($script:ServiceExe, $script:CliExe, 'appsettings.json')) {
        if (-not (Test-Path -LiteralPath (Join-Path $SourcePath $name) -PathType Leaf)) { return $false }
    }
    return $true
}

# ---------------------------------------------------------------------------------------------
# Accounts
# ---------------------------------------------------------------------------------------------

function Resolve-AccountSid {
    <# The SID of an account name such as 'kid' or 'PC\kid'. Throws a readable error if unknown. #>
    param([Parameter(Mandatory)][string]$Name)
    try {
        return (New-Object System.Security.Principal.NTAccount($Name)).Translate([System.Security.Principal.SecurityIdentifier])
    }
    catch {
        throw "Account '$Name' was not found on this computer. Use the name shown by 'Get-LocalUser' (or 'net user')."
    }
}

function Test-LocalUserAccount {
    <# True when the SID is a local user account (Microsoft-account sign-ins on a home PC are local accounts too); false for groups and domain or cloud accounts. #>
    param([Parameter(Mandatory)][System.Security.Principal.SecurityIdentifier]$Sid)
    $match = @(Get-CimInstance -ClassName Win32_UserAccount -Filter "LocalAccount = TRUE AND SID = '$($Sid.Value)'")
    return $match.Count -gt 0
}

function Get-LocalGroupMemberSid {
    <# SIDs of the members of a local group, expanding local groups nested in it. Uses ADSI, which also copes with orphaned and cloud members. #>
    param([Parameter(Mandatory)][string]$GroupName, [hashtable]$Visited = @{})
    if ($Visited.ContainsKey($GroupName)) { return }
    $Visited[$GroupName] = $true

    $group = [ADSI]"WinNT://$env:COMPUTERNAME/$GroupName,group"
    foreach ($member in @($group.Invoke('Members'))) {
        $type = $member.GetType()
        $sidBytes = $type.InvokeMember('objectSid', 'GetProperty', $null, $member, $null)
        if ($sidBytes) {
            New-Object System.Security.Principal.SecurityIdentifier(([byte[]]$sidBytes), 0)
        }

        $class = $type.InvokeMember('Class', 'GetProperty', $null, $member, $null)
        $path = [string]$type.InvokeMember('ADsPath', 'GetProperty', $null, $member, $null)
        if ($class -eq 'Group' -and $path -like "WinNT://$env:COMPUTERNAME/*") {
            Get-LocalGroupMemberSid -GroupName ($path.Split('/')[-1]) -Visited $Visited
        }
    }
}

function Test-LocalAdministrator {
    <# True when the account is in the local Administrators group, directly or through a local group. #>
    param([Parameter(Mandatory)][System.Security.Principal.SecurityIdentifier]$Sid)
    $administrators = (New-Object System.Security.Principal.SecurityIdentifier($script:SidAdministrators)).Translate([System.Security.Principal.NTAccount]).Value
    $groupName = $administrators.Split('\')[-1]
    foreach ($member in @(Get-LocalGroupMemberSid -GroupName $groupName)) {
        if ($member -eq $Sid) { return $true }
    }
    return $false
}

function Get-InteractiveUserSid {
    <# The SID of the user signed in at the console, or $null. The elevated installer itself runs with the admin's token. #>
    try {
        $name = (Get-CimInstance -ClassName Win32_ComputerSystem).UserName
        if ($name) { return Resolve-AccountSid $name }
    }
    catch {
        Write-Verbose "Cannot tell who is signed in: $_"
    }
    return $null
}

# ---------------------------------------------------------------------------------------------
# Service and files
# ---------------------------------------------------------------------------------------------

function Stop-HomeGuardService {
    <# Stops the service if it runs and waits for the process to exit. #>
    $service = Get-Service -Name $script:ServiceName -ErrorAction SilentlyContinue
    if ($service -and $service.Status -ne 'Stopped') {
        Write-Host "Stopping $($script:ServiceName)..."
        # A requested stop exits with code 0, so the recovery actions do not restart it.
        Stop-Service -Name $script:ServiceName -Force
        $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
    }

    # The process can linger for a moment after the service reports Stopped.
    Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($script:ServiceExe)) -ErrorAction SilentlyContinue |
        Wait-Process -Timeout 15 -ErrorAction SilentlyContinue
}

function Copy-HomeGuardFiles {
    <# Copies the files (not subfolders) of the package's binary folder into the install folder. %ProgramFiles% already lets only administrators write. #>
    param([Parameter(Mandatory)][string]$SourcePath, [Parameter(Mandatory)][string]$InstallDir)
    New-Item -ItemType Directory -Force $InstallDir | Out-Null
    foreach ($file in Get-ChildItem -LiteralPath $SourcePath -File) {
        $target = Join-Path $InstallDir $file.Name
        Copy-Item -LiteralPath $file.FullName -Destination $target -Force
        # Files from a download or a zip carry the internet zone mark; the installed copies must not.
        Unblock-File -LiteralPath $target -ErrorAction SilentlyContinue
    }
}

function Protect-HomeGuardDataDirectory {
    <# Creates the data folder: owner Administrators, no inheritance, SYSTEM + Administrators only. Existing contents are reset to inherit from it, in case a standard user created files there first. #>
    param([Parameter(Mandatory)][string]$DataDir)
    New-Item -ItemType Directory -Force $DataDir | Out-Null
    Invoke-Native icacls.exe @($DataDir, '/setowner', "*$($script:SidAdministrators)", '/T', '/C', '/Q')
    Invoke-Native icacls.exe @($DataDir, '/inheritance:r', '/grant:r', "*$($script:SidSystem):(OI)(CI)F", "*$($script:SidAdministrators):(OI)(CI)F", '/Q')
    if (Get-ChildItem -Force -LiteralPath $DataDir) {
        Invoke-Native icacls.exe @((Join-Path $DataDir '*'), '/reset', '/T', '/C', '/Q')
    }
}

function Register-HomeGuardEventSource {
    <# The Event Log source needs admin rights, so the service cannot create it itself. #>
    if (-not [System.Diagnostics.EventLog]::SourceExists($script:ServiceName)) {
        Write-Host 'Registering the Event Log source...'
        [System.Diagnostics.EventLog]::CreateEventSource($script:ServiceName, 'Application')
    }
}

function Unregister-HomeGuardEventSource {
    if ([System.Diagnostics.EventLog]::SourceExists($script:ServiceName)) {
        Write-Host 'Removing the Event Log source...'
        [System.Diagnostics.EventLog]::DeleteEventSource($script:ServiceName)
    }
}

function Install-HomeGuardServiceDefinition {
    <# Creates the service, or points an existing one at the install folder; then sets recovery and permissions. #>
    param([Parameter(Mandatory)][string]$InstallDir)
    $binaryPath = '"{0}"' -f (Join-Path $InstallDir $script:ServiceExe)
    $description = 'Enforces the HomeGuard parental control policy (app and website blocking).'
    if (-not (Get-Service -Name $script:ServiceName -ErrorAction SilentlyContinue)) {
        Write-Host "Creating the $($script:ServiceName) service..."
        New-Service -Name $script:ServiceName -BinaryPathName $binaryPath -DisplayName 'HomeGuard' `
            -Description $description -StartupType Automatic | Out-Null
    }
    else {
        Invoke-Native sc.exe @('config', $script:ServiceName, 'binPath=', $binaryPath, 'start=', 'auto', 'obj=', 'LocalSystem')
        Set-Service -Name $script:ServiceName -Description $description
    }

    # Recovery: restart on crash, and also when the service stops itself with a non-zero exit code.
    Invoke-Native sc.exe @('failure', $script:ServiceName, 'reset=', '86400', 'actions=', 'restart/5000/restart/5000/restart/60000')
    Invoke-Native sc.exe @('failureflag', $script:ServiceName, '1')

    # Only SYSTEM and Administrators may stop, pause or reconfigure the service.
    Invoke-Native sc.exe @('sdset', $script:ServiceName, $script:ServiceSddl)
}

function Start-HomeGuardService {
    Write-Host "Starting $($script:ServiceName)..."
    Start-Service -Name $script:ServiceName
    (Get-Service -Name $script:ServiceName).WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
}

function Remove-HomeGuardServiceDefinition {
    if (Get-Service -Name $script:ServiceName -ErrorAction SilentlyContinue) {
        Write-Host "Deleting the $($script:ServiceName) service..."
        Invoke-Native sc.exe @('delete', $script:ServiceName)
    }
}

function Wait-HomeGuardReady {
    <#
        Waits until 'homeguard status --json' answers and, with -RequirePolicyFile, reports policy.json
        in force without errors (and -ExpectedVersion, if given). Returns the status object; throws on timeout.
    #>
    param(
        [Parameter(Mandatory)][string]$CliPath,
        [long]$ExpectedVersion = -1,
        [switch]$RequirePolicyFile,
        [int]$TimeoutSeconds = 60
    )
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $last = ''
    while ($true) {
        $output = & $CliPath status --json 2>&1
        if ($LASTEXITCODE -eq 0) {
            $status = ($output | Out-String) | ConvertFrom-Json
            $last = "policy version $($status.policyVersion) from $($status.policySource), $(@($status.policyErrors).Count) error(s)"
            $versionOk = $ExpectedVersion -lt 0 -or $status.policyVersion -eq $ExpectedVersion
            $fileOk = -not $RequirePolicyFile -or ($status.policySource -eq 'PolicyFile' -and @($status.policyErrors).Count -eq 0)
            if ($versionOk -and $fileOk) { return $status }
        }
        else {
            $last = ($output | Out-String).Trim()
        }

        if ((Get-Date) -gt $deadline) {
            throw "The service did not report the policy in force within $TimeoutSeconds s. Last answer: $last"
        }
        Start-Sleep -Seconds 1
    }
}

function Invoke-HomeGuardCleanup {
    <# Runs 'HomeGuard.Service.exe cleanup' (hosts section, DNS flush, browser policies). Returns its exit code. #>
    param([Parameter(Mandatory)][string]$ServiceExePath)
    & $ServiceExePath cleanup | ForEach-Object { Write-Host "  $_" }
    return $LASTEXITCODE
}

function Test-HostsFileClean {
    <# True when the hosts file has no HomeGuard section (or does not exist). #>
    param([string]$Path = (Join-Path $env:SystemRoot 'System32\drivers\etc\hosts'))
    if (-not (Test-Path -LiteralPath $Path)) { return $true }
    return -not (Select-String -LiteralPath $Path -SimpleMatch -Pattern $script:HostsBeginMarker -Quiet)
}

# ---------------------------------------------------------------------------------------------
# Machine PATH
# ---------------------------------------------------------------------------------------------

function Send-EnvironmentChange {
    <# Tells Explorer the environment changed, so prompts opened from now on see the new PATH. #>
    if (-not ('HomeGuardSetup.EnvironmentNative' -as [type])) {
        Add-Type -Namespace HomeGuardSetup -Name EnvironmentNative -MemberDefinition @"
[DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, UIntPtr wParam, string lParam, uint flags, uint timeout, out UIntPtr result);
"@
    }
    $result = [UIntPtr]::Zero
    # HWND_BROADCAST, WM_SETTINGCHANGE, SMTO_ABORTIFHUNG, 5 s.
    [void][HomeGuardSetup.EnvironmentNative]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [UIntPtr]::Zero, 'Environment', 2, 5000, [ref]$result)
}

function Update-MachinePath {
    <#
        Adds or removes a folder in the machine PATH. Returns $true if it changed anything.
        -Hive and -KeyPath exist for tests (a scratch key under HKEY_CURRENT_USER).
    #>
    param(
        [Parameter(Mandatory)][string]$Folder,
        [switch]$Remove,
        [Microsoft.Win32.RegistryKey]$Hive = [Microsoft.Win32.Registry]::LocalMachine,
        [string]$KeyPath = $script:EnvironmentKey,
        [switch]$NoBroadcast
    )
    $key = $Hive.OpenSubKey($KeyPath, $true)
    if (-not $key) { throw "Registry key $KeyPath not found." }
    try {
        # Work on the raw value: entries such as %SystemRoot%\system32 must stay unexpanded.
        $raw = [string]$key.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        $entries = @($raw -split ';' | Where-Object { $_ })
        $target = $Folder.TrimEnd('\')
        $present = @($entries | Where-Object { $_.TrimEnd('\') -ieq $target }).Count -gt 0
        if ($Remove) {
            if (-not $present) { return $false }
            $entries = @($entries | Where-Object { $_.TrimEnd('\') -ine $target })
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

    if (-not $NoBroadcast) { Send-EnvironmentChange }
    return $true
}

Export-ModuleMember -Function @(
    'Get-HomeGuardLayout', 'Write-HomeGuardStep', 'Invoke-Native', 'Test-HomeGuardPackage',
    'Resolve-AccountSid', 'Test-LocalUserAccount', 'Test-LocalAdministrator', 'Get-InteractiveUserSid',
    'Stop-HomeGuardService', 'Copy-HomeGuardFiles', 'Protect-HomeGuardDataDirectory',
    'Register-HomeGuardEventSource', 'Unregister-HomeGuardEventSource',
    'Install-HomeGuardServiceDefinition', 'Start-HomeGuardService', 'Remove-HomeGuardServiceDefinition',
    'Wait-HomeGuardReady', 'Invoke-HomeGuardCleanup', 'Test-HostsFileClean',
    'Update-MachinePath', 'Send-EnvironmentChange')
