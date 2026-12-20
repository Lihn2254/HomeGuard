# Development install (test VM only)

These scripts install the service in the **test VM** during development. The production installer arrives in M8.

| Script | Runs on | Does |
|---|---|---|
| `Publish.ps1` | Development machine | Builds a self-contained `HomeGuard.Service.exe` into `publish\`, plus these scripts and a sample policy. Changes nothing else. |
| `Install-Dev.ps1` | Test VM, elevated | Installs or upgrades the service. See the script header for every step. |
| `Uninstall-Dev.ps1` | Test VM, elevated | Removes the service and binaries; keeps the data folder unless `-RemoveData`. |

## Dev loop

1. On the development machine: `.\installer\dev\Publish.ps1` (add `-Zip` for a single file to copy).
2. Copy the `publish` folder into the VM (shared folder or zip).
3. In the VM, as `hgadmin`, open PowerShell **as administrator** in that folder and run:

   ```powershell
   # Windows blocks unsigned scripts by default; bypass for this one process only.
   # If you copied a zip from a browser download, run Unblock-File on it first.
   powershell -ExecutionPolicy Bypass -File .\Install-Dev.ps1 -PolicyPath .\sample-policy.json
   ```

4. Test as `kid` (switch user, don't log `hgadmin` out).
5. When the VM gets messy, revert to the `baseline-clean` snapshot.

Logs: `C:\ProgramData\HomeGuard\logs\homeguard-YYYYMMDD.log` (admins only). Warnings and errors also go to Event Viewer → Windows Logs → Application, source **HomeGuard**.

Running the exe outside a service (e.g. `.\HomeGuard.Service.exe` in a console) forces dry-run mode unless `--HomeGuard:AllowConsoleEnforcement=true` is passed. Only do that in the VM.

## M2 verification checklist

Run after a fresh install from `baseline-clean`.

| # | As | Do | Expect |
|---|---|---|---|
| 1 | hgadmin | `Get-Service HomeGuard \| Select-Object Name, Status, StartType` | `Running`, `Automatic` |
| 2 | hgadmin | Restart the VM, then `Get-Service HomeGuard` | `Running` without anyone logging in first |
| 3 | hgadmin | `Get-Process HomeGuard.Service` (note the Id), then `Stop-Process -Name HomeGuard.Service -Force` (or End task in Task Manager), wait ~10 s, `Get-Process HomeGuard.Service` | Running again with a **new** Id |
| 4 | hgadmin | Elevated Notepad: open `C:\ProgramData\HomeGuard\policy.json`, change `policyVersion` to 13, save | Log: `Policy version 13 in force (source: PolicyFile; ...)` within a second or two |
| 5 | hgadmin | Delete a closing `}` from the file and save | Log: `Rejected ...; keeping policy version 13` with the line and position; an Error in Event Viewer from source HomeGuard |
| 6 | hgadmin | Restart the service while the file is still broken: `Restart-Service HomeGuard` | Log: `policy.json is invalid; using the last-known-good copy (version 13)` |
| 7 | hgadmin | Fix the file and save | Log: `Policy version 13 in force (source: PolicyFile ...)` and `... is valid again` |
| 8 | kid | `sc.exe stop HomeGuard` | `[SC] OpenService FAILED 5: Access is denied.` |
| 9 | kid | `Stop-Service HomeGuard` | Error: cannot open the service |
| 10 | kid | `dir C:\ProgramData\HomeGuard` and `notepad C:\ProgramData\HomeGuard\policy.json` | Access denied |
| 11 | kid | `sc.exe query HomeGuard` | Shows `RUNNING` (status is readable, which is fine) |
| 12 | hgadmin | `icacls C:\ProgramData\HomeGuard` | Only `NT AUTHORITY\SYSTEM` and `BUILTIN\Administrators`, both `(OI)(CI)(F)`, no inherited entries |

## M4 verification checklist (app blocking)

Run after installing the M4 build. `app-blocking-test-policy.json` (shipped by `Publish.ps1`) blocks **Character Map** by original filename and **Calculator** by package family name. Neither is on the protected list. Keep an elevated PowerShell open as `hgadmin` to read the log:

```powershell
Get-Content C:\ProgramData\HomeGuard\logs\homeguard-*.log -Tail 20 -Wait
```

| # | As | Do | Expect |
|---|---|---|---|
| 1 | hgadmin | Install with the old sample policy: `powershell -ExecutionPolicy Bypass -File .\Install-Dev.ps1 -PolicyPath .\sample-policy.json` | Log: `App blocker started (dry run: False, 1 rule(s))` and `Watching process starts (WMI Win32_ProcessStartTrace)` |
| 2 | kid | Start Character Map (`Win+R` → `charmap`) and leave it open | It stays open |
| 3 | hgadmin | `Copy-Item .\app-blocking-test-policy.json C:\ProgramData\HomeGuard\policy.json` | Log: `Policy version 20 in force`, then `Blocked "Character Map" (rule 0, matched OriginalFileName)` for the copy `kid` left open. In `kid`'s session Character Map is gone. |
| 4 | kid | `Win+R` → `charmap` | Closes within about a second. Log: `Blocked "Character Map" ... user <VM>\kid session N, X ms after it started`, with X around 1000 or less |
| 5 | kid | `Copy-Item C:\Windows\System32\charmap.exe $HOME\Downloads\notgame.exe`, then run `notgame.exe` | Closed. Log shows `...\Downloads\notgame.exe` and `matched OriginalFileName` |
| 6 | kid | Open Calculator from the Start menu | Closed. Log: `Blocked "Calculator" (rule 1, matched PackageFamilyName)` with `CalculatorApp.exe` |
| 7 | kid | Right-click Character Map → *Run as administrator*, enter `hgadmin`'s password | Stays open. Log: `Rule "Character Map" matches ... but is not applied: Elevated` |
| 8 | hgadmin | In `hgadmin`'s own session, start `charmap` normally | Stays open. Log: `... is not applied: Administrator` |
| 9 | hgadmin | Pause for 5 minutes: `'{ "pausedUntilUtc": "' + (Get-Date).ToUniversalTime().AddMinutes(5).ToString('yyyy-MM-ddTHH:mm:ssZ') + '" }' \| Set-Content -Encoding ASCII C:\ProgramData\HomeGuard\state.json` | — |
| 10 | kid | Start `charmap` | Stays open. Log: `App blocking is paused until ...` |
| 11 | hgadmin | `Remove-Item C:\ProgramData\HomeGuard\state.json` | Within 15 s: `App blocking is active` and Character Map in `kid`'s session is closed |
| 12 | hgadmin | `Restart-Service HomeGuard` while `kid` has nothing blocked open; then as `kid` start `charmap` | Blocked again after the restart; nothing else in `kid`'s session (Explorer, Start, taskbar) was closed at any point |
| 13 | hgadmin | `Select-String 'ms after it started' C:\ProgramData\HomeGuard\logs\*.log` | Every new-launch block (rows 4–6) is around 1000 ms or less |

If WMI events fail, the log shows `Process start watcher failed; retrying in ...` and blocking still happens, but only through the 15-second sweep. Report that line if you see it.
