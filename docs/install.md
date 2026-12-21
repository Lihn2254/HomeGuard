# Installing HomeGuard

How to install, update, operate and remove HomeGuard on the child's computer (Windows 10 or 11, Home or Pro, 64-bit). Every command runs in **PowerShell opened as administrator** ("Run as administrator") from **your own administrator account**, never from the child's.

## 1. Before you start (once)

1. **A separate administrator account for you**, with a password the child does not know. Sign in to it for everything below.
2. **The child's account is a Standard user**: Settings → Accounts → Other users → the child → *Change account type* → *Standard User*. The installer refuses to continue if the child's account is an administrator, because an administrator can switch HomeGuard off.
3. Note the child's account name exactly as Windows knows it:

   ```powershell
   Get-LocalUser | Select-Object Name, Enabled
   ```

   HomeGuard supports local accounts (including ones signed in with a Microsoft account, which are local accounts on a home PC).

## 2. Build the package (development machine)

```powershell
.\installer\Build-Package.ps1 -Zip
```

This runs the unit tests, then produces `artifacts\HomeGuard-<version>\` (and a `.zip` of it):

| Item | What it is |
|---|---|
| `bin\` | `HomeGuard.Service.exe` (the service), `homeguard.exe` (the admin tool), `appsettings.json` |
| `Install-HomeGuard.ps1` | Installs or upgrades |
| `Uninstall-HomeGuard.ps1` | Removes everything HomeGuard changed |
| `HomeGuard.Setup.psm1` | Steps shared by the two scripts |
| `install.md` | This document |

Copy it to the child's computer (USB stick or network share). If you copied a zip that came through a browser, unblock it **before** extracting: `Unblock-File .\HomeGuard-<version>.zip`.

## 3. Prepare the policy

Write `policy.json` (format: `schema/policy.schema.json`; examples in `testdata/policies/valid/`). To find the values for an app rule, use `inspect` on the program's executable. It works from the package before anything is installed:

```powershell
.\bin\homeguard.exe inspect "C:\Path\To\Game.exe"
.\bin\homeguard.exe inspect "$((Get-AppxPackage *Minecraft*).InstallLocation)\Minecraft.Windows.exe"   # Store app
.\bin\homeguard.exe validate-policy .\policy.json
```

`inspect` prints the original file name, SHA-256, publisher and Store package family name, plus a rule you can paste into `apps.blocked`.

## 4. Install

From the package folder:

```powershell
powershell -ExecutionPolicy Bypass -File .\Install-HomeGuard.ps1 -ChildAccount kid -PolicyPath .\policy.json
```

(`-ExecutionPolicy Bypass` applies to this one PowerShell process; the scripts are not signed.) Several children: `-ChildAccount kid1, kid2`.

The installer checks the child accounts and validates the policy **before changing anything**. Then it installs to `C:\Program Files\HomeGuard`, secures `C:\ProgramData\HomeGuard` (SYSTEM and Administrators only), registers and starts the service (automatic start, restarts after a crash, only administrators can stop it) and puts `homeguard` on the `PATH`. It ends by showing `homeguard status` and a checklist of the manual hardening steps:

- [ ] Set a **BIOS/UEFI setup password** and disable booting from USB and the network, so nobody can start another operating system to get around Windows.
- [ ] Turn on **BitLocker** or **Device encryption** (Settings → Privacy & security → Device encryption).
- [ ] Sign in as the child and check that a blocked app closes and a blocked site does not load. Close and reopen browsers first.

## 5. Everyday use

Open a **new** PowerShell as administrator (the `PATH` change applies to new prompts):

| Task | Command |
|---|---|
| See what is enforced, recent blocks, pause state | `homeguard status` |
| Change the rules | Edit `C:\ProgramData\HomeGuard\policy.json` in Notepad opened as administrator, raise `policyVersion` and `updatedAtUtc`, save, then `homeguard reload`. The service also notices the change by itself within a second or two. |
| Check an edited copy before putting it in place | `homeguard validate-policy .\policy.json` |
| Find rule values for a program | `homeguard inspect <path to .exe>` |
| Pause blocking (e.g. homework needs a blocked site) | `homeguard pause 30` (minutes, at most 240). It ends on its own, also across restarts. `homeguard pause 0` resumes now. |

An invalid policy is never applied: the service keeps enforcing the last valid version and `homeguard status` shows why the file was rejected.

Exit codes, for scripts: `0` success, `1` invalid policy or refused request, `2` service not running, `3` access denied (not an elevated administrator). `homeguard status --json` prints the status as JSON.

## 6. Upgrade

Build a new package and run the installer again. Omit `-PolicyPath` to keep the installed policy:

```powershell
powershell -ExecutionPolicy Bypass -File .\Install-HomeGuard.ps1 -ChildAccount kid
```

It stops the service, replaces the binaries and starts it again. If anything fails, it restarts the service before reporting the error, so the computer stays protected.

## 7. Uninstall

```powershell
powershell -ExecutionPolicy Bypass -File "C:\Program Files\HomeGuard\Uninstall-HomeGuard.ps1"
```

You are asked to type `uninstall`. The script stops the service, removes HomeGuard's section from the hosts file and flushes the DNS cache, restores the browsers' secure-DNS policies to what they were before HomeGuard, deletes the service, takes `homeguard` off the `PATH` and deletes `C:\Program Files\HomeGuard`. `C:\ProgramData\HomeGuard` (policy, state, logs) is kept; add `-RemoveData` to delete it and the Event Log source as well. `-Force` skips the question.

If the cleanup step fails, the script stops before deleting anything else; fix the reported problem and run it again.

## 8. Troubleshooting

- **Logs:** `C:\ProgramData\HomeGuard\logs\homeguard-YYYYMMDD.log` (14 days kept). Warnings and errors also go to Event Viewer → Windows Logs → Application, source **HomeGuard**.
- **`homeguard` is not recognized:** open a new prompt, or run `& "C:\Program Files\HomeGuard\homeguard.exe"`.
- **`Access denied`:** the prompt is not elevated, or the account is not an administrator.
- **`The HomeGuard service is not running`:** `Get-Service HomeGuard`; `Start-Service HomeGuard`; check the log for the reason it stopped. Windows restarts it automatically after a crash.
- **A blocked site still loads:** close the browser completely and reopen it (browsers cache DNS); check `homeguard status` for a pause. After a major browser update, check that `chrome://policy`, `edge://policy` or `about:policies` still shows the DNS-over-HTTPS policy.
