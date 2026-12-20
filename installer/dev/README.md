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
