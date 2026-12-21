<#
.SYNOPSIS
    Installs or upgrades HomeGuard on this computer.

.DESCRIPTION
    Run from an elevated PowerShell (Windows PowerShell 5.1 or PowerShell 7), signed in as the
    parent's administrator account, in the package folder made by Build-Package.ps1. It:
      1. checks the child account(s): each must exist, be a local user and NOT be an administrator,
      2. validates the policy with the packaged homeguard.exe before changing anything,
      3. stops the service if it is already installed (upgrade),
      4. copies the binaries and the uninstaller to %ProgramFiles%\HomeGuard,
      5. creates %ProgramData%\HomeGuard and locks it to SYSTEM and Administrators,
      6. installs the policy, if one was given,
      7. registers the "HomeGuard" Event Log source,
      8. creates or updates the service (automatic start, LocalSystem, restart on failure,
         only SYSTEM and Administrators may stop it),
      9. adds %ProgramFiles%\HomeGuard to the machine PATH,
     10. starts the service and waits until homeguard status reports the policy in force,
     11. prints the manual hardening checklist.

    Running it again upgrades in place and keeps the installed policy unless -PolicyPath is given.
    If a step fails after the service was stopped, the script starts it again before giving up.

.PARAMETER ChildAccount
    The child's Windows account name(s), e.g. kid. Installation is refused if any of them is a
    member of Administrators: an administrator can switch HomeGuard off.

.PARAMETER PolicyPath
    Policy file to install as %ProgramData%\HomeGuard\policy.json. Required on the first install;
    on an upgrade, omit it to keep the current policy.

.PARAMETER SourcePath
    Folder with HomeGuard.Service.exe, homeguard.exe and appsettings.json. Default: .\bin next to this script.

.EXAMPLE
    .\Install-HomeGuard.ps1 -ChildAccount kid -PolicyPath .\policy.json

.EXAMPLE
    .\Install-HomeGuard.ps1 -ChildAccount kid
    Upgrade: replaces the binaries and keeps the installed policy.
#>
#Requires -RunAsAdministrator
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string[]]$ChildAccount,
    [string]$PolicyPath,
    [string]$SourcePath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Import-Module (Join-Path $PSScriptRoot 'HomeGuard.Setup.psm1') -Force
$layout = Get-HomeGuardLayout

if (-not $SourcePath) { $SourcePath = Join-Path $PSScriptRoot 'bin' }
if (-not (Test-HomeGuardPackage -SourcePath $SourcePath)) {
    throw "No HomeGuard package in '$SourcePath': expected $($layout.ServiceExe), $($layout.CliExe) and appsettings.json. Run Build-Package.ps1 or pass -SourcePath."
}
$SourcePath = (Resolve-Path -LiteralPath $SourcePath).Path
$packageCli = Join-Path $SourcePath $layout.CliExe
$installedPolicy = Join-Path $layout.DataDir 'policy.json'
$service = Get-Service -Name $layout.ServiceName -ErrorAction SilentlyContinue

# 1. Child accounts. Nothing is changed until every check has passed.
Write-HomeGuardStep 'Checking the child account(s)'
$interactive = Get-InteractiveUserSid
foreach ($name in $ChildAccount) {
    $sid = Resolve-AccountSid $name
    if (-not (Test-LocalUserAccount -Sid $sid)) {
        throw "'$name' is not a local user account of this computer. HomeGuard checks only local accounts; give the child's local account name."
    }
    if (Test-LocalAdministrator -Sid $sid) {
        throw ("Refusing to install: '$name' is a member of Administrators, so it could switch HomeGuard off. " +
            "Make it a Standard user first (Settings > Accounts > Other users > '$name' > Change account type), then run this again.")
    }
    if ($interactive -and $interactive -eq $sid) {
        Write-Warning "You are signed in as the child account '$name'. Install from your own administrator account instead, so the child never sees the admin password typed in."
    }
    Write-Host "  $name ($sid): standard user"
}

# 2. Policy.
Write-HomeGuardStep 'Validating the policy'
$expectedVersion = -1
$requirePolicyFile = $true
if ($PolicyPath) {
    if (-not (Test-Path -LiteralPath $PolicyPath -PathType Leaf)) { throw "Policy file not found: $PolicyPath" }
    $PolicyPath = (Resolve-Path -LiteralPath $PolicyPath).Path
    & $packageCli validate-policy $PolicyPath
    if ($LASTEXITCODE -ne 0) { throw 'The policy is not valid. Nothing was installed or changed.' }
    $expectedVersion = [long](Get-Content -LiteralPath $PolicyPath -Raw | ConvertFrom-Json).policyVersion
}
elseif (Test-Path -LiteralPath $installedPolicy) {
    & $packageCli validate-policy $installedPolicy
    if ($LASTEXITCODE -ne 0) {
        Write-Warning 'The installed policy.json is not valid: the service keeps enforcing the last valid copy. Fix it, then run homeguard reload.'
        $requirePolicyFile = $false
    }
}
else {
    throw 'No policy is installed yet: pass -PolicyPath <file>. Nothing was installed or changed.'
}

try {
    # 3. Upgrade: stop the running service so its files can be replaced.
    if ($service) {
        Write-HomeGuardStep 'Stopping the installed service (upgrade)'
        Stop-HomeGuardService
    }

    # 4. Binaries, plus the uninstaller so it is at hand later.
    Write-HomeGuardStep "Copying files to $($layout.InstallDir)"
    Copy-HomeGuardFiles -SourcePath $SourcePath -InstallDir $layout.InstallDir
    foreach ($file in @('Uninstall-HomeGuard.ps1', 'HomeGuard.Setup.psm1')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $layout.InstallDir -Force
        Unblock-File -LiteralPath (Join-Path $layout.InstallDir $file) -ErrorAction SilentlyContinue
    }

    # 5. Data folder.
    Write-HomeGuardStep "Securing $($layout.DataDir)"
    Protect-HomeGuardDataDirectory -DataDir $layout.DataDir

    # 6. Policy.
    if ($PolicyPath) {
        Write-HomeGuardStep 'Installing the policy'
        Copy-Item -LiteralPath $PolicyPath -Destination $installedPolicy -Force
        Write-Host "  $PolicyPath -> $installedPolicy"
    }

    # 7-8. Event Log source and service.
    Write-HomeGuardStep 'Registering the service'
    Register-HomeGuardEventSource
    Install-HomeGuardServiceDefinition -InstallDir $layout.InstallDir

    # 9. homeguard.exe on the PATH for prompts opened from now on.
    if (Update-MachinePath -Folder $layout.InstallDir) {
        Write-Host "  Added $($layout.InstallDir) to the machine PATH (open a new prompt to use homeguard)."
    }

    # 10. Start and wait for the policy.
    Write-HomeGuardStep 'Starting HomeGuard'
    Start-HomeGuardService
    $installedCli = Join-Path $layout.InstallDir $layout.CliExe
    $null = Wait-HomeGuardReady -CliPath $installedCli -ExpectedVersion $expectedVersion -RequirePolicyFile:$requirePolicyFile
    & $installedCli status
}
catch {
    $current = Get-Service -Name $layout.ServiceName -ErrorAction SilentlyContinue
    if ($current -and $current.Status -eq 'Stopped') {
        Write-Warning 'Installation failed; starting the HomeGuard service again so the computer stays protected.'
        Start-Service -Name $layout.ServiceName -ErrorAction SilentlyContinue
    }
    throw
}

# 11. What the script cannot do.
Write-HomeGuardStep 'Installed. Finish the manual hardening (once per computer)'
Write-Host @"
  [ ] The child signs in only with: $($ChildAccount -join ', ') (Standard user; checked above).
  [ ] Your administrator account has a password the child does not know, and is the only admin
      besides the built-in one (Settings > Accounts > Other users).
  [ ] Set a BIOS/UEFI setup password and disable booting from USB or the network.
  [ ] Turn on BitLocker or Device encryption (Settings > Privacy & security > Device encryption).
  [ ] Sign in as the child and check that a blocked app closes and a blocked site does not load.

  Logs: $($layout.DataDir)\logs (admins only), and Event Viewer > Windows Logs > Application, source HomeGuard.
  Uninstall: $($layout.InstallDir)\Uninstall-HomeGuard.ps1 from an elevated PowerShell.
"@
