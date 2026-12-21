# Development install (test VM only)

These scripts install the service in the **test VM** during development. The production scripts (`installer\Install-HomeGuard.ps1`, `Uninstall-HomeGuard.ps1`, packaged by `installer\Build-Package.ps1`; see `docs/install.md`) share their steps with these through `installer\HomeGuard.Setup.psm1`.

| Script | Runs on | Does |
|---|---|---|
| `Publish.ps1` | Development machine | Builds self-contained `HomeGuard.Service.exe` and `homeguard.exe` (admin CLI) into `publish\`, plus these scripts and the test policies. Changes nothing else. |
| `Install-Dev.ps1` | Test VM, elevated | Installs or upgrades the service and the CLI, and puts `homeguard` on the machine `PATH`. See the script header for every step. |
| `Uninstall-Dev.ps1` | Test VM, elevated | Removes the service, binaries and `PATH` entry; keeps the data folder unless `-RemoveData`. |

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

## M5 verification checklist (web blocking, hosts file)

`web-blocking-test-policy.json` blocks 5 names: `example.com` and `www.example.com` (`includeWww`), plus `example.net`, `www.example.net` and `api.example.net` (a domain is always blocked itself; its `subdomains` add the rest). `example.org` is not blocked. Keep the log tail from the M4 checklist open. `HOSTS` below is `C:\Windows\System32\drivers\etc\hosts`.

| # | As | Do | Expect |
|---|---|---|---|
| 1 | hgadmin | Before installing the M5 build: `Get-Content $env:SystemRoot\System32\drivers\etc\hosts` and keep the output | The stock file, no HomeGuard lines |
| 2 | hgadmin | Install the M5 build, then `Copy-Item .\web-blocking-test-policy.json C:\ProgramData\HomeGuard\policy.json` | Log: `Policy version 30 in force`, then `Hosts file ... updated: 5 name(s) blocked (policy changed); DNS cache flushed` |
| 3 | hgadmin | `Get-Content HOSTS` | The stock content unchanged, then the `# >>> HomeGuard managed section` block with `0.0.0.0` and `::` lines for the 5 names |
| 4 | kid | `Resolve-DnsName example.com` and `Resolve-DnsName www.example.net` | `0.0.0.0` and/or `::` |
| 5 | kid | `nslookup example.com` | Real addresses: nslookup asks the DNS server directly and skips the hosts file. This is the comparison, not a failure |
| 6 | kid | `Resolve-DnsName example.org` | Real addresses (not in the policy) |
| 7 | kid | `ping www.example.com` | The address in brackets is `0.0.0.0` or `::`, never a real server |
| 8 | kid | Open HOSTS in Notepad, change something, save | Access denied (standard users cannot write the hosts file) |
| 9 | hgadmin | Elevated Notepad: delete the line `0.0.0.0 example.com` inside the section, save | Within a few seconds the line is back. Log: `The HomeGuard section of ... was altered; restoring it` (also a Warning in Event Viewer) |
| 10 | hgadmin | Elevated Notepad: delete the `# <<< HomeGuard managed section <<<` line, save | Restored within a few seconds, with exactly one section and no stray lines |
| 11 | hgadmin | Elevated Notepad: add `10.0.0.5 nas.local` above the section, save | The line stays; no "altered" warning |
| 12 | hgadmin | Pause (M4 row 9 command), wait up to 60 s | Log: `HomeGuard section of ... emptied while enforcement is paused`; `Resolve-DnsName example.com` gives real addresses; the markers remain |
| 13 | hgadmin | `Remove-Item C:\ProgramData\HomeGuard\state.json`, wait up to 60 s | The 5 names are back; `Resolve-DnsName example.com` gives `0.0.0.0` / `::` again |
| 14 | hgadmin | `Copy-Item .\app-blocking-test-policy.json C:\ProgramData\HomeGuard\policy.json` (no domains) | Log: `... updated: 0 name(s) blocked`; the section has only its two markers |
| 15 | hgadmin | Windows Security → Virus & threat protection → Protection history | No detection about the hosts file (e.g. `SettingsModifier:Win32/HostsFileHijack`). If there is one, note which domains were in the policy |
| 16 | hgadmin | Copy the web test policy back in, then `powershell -ExecutionPolicy Bypass -File .\Uninstall-Dev.ps1` | Prints `Removed the HomeGuard section from ... and flushed the DNS cache.`; HOSTS matches step 1 again (plus your `nas.local` line from row 11) |

Browsers may still reach blocked sites through their own encrypted DNS (DoH) until M6; test with `Resolve-DnsName` and `ping` here, not with a browser.

## M6 verification checklist (browser DoH policies)

Chrome, Edge and Firefox must be installed in the VM (section 1.4 of the build plan). Start from the M5 state: the web test policy in force (`example.com`, `www.example.com`, `example.net`, `www.example.net`, `api.example.net` blocked).

| # | As | Do | Expect |
|---|---|---|---|
| 1 | hgadmin | Before installing the M6 build, create a Chrome policy of your own: `reg add HKLM\SOFTWARE\Policies\Google\Chrome /v DnsOverHttpsMode /t REG_SZ /d secure /f` | A pre-existing machine policy that HomeGuard must back up and later restore |
| 2 | hgadmin | Install the M6 build | Log: five lines `<Browser>: set ... (HKLM key SOFTWARE\Policies\...)` for Chrome, Edge, Brave and Firefox (two values) |
| 3 | hgadmin | `Get-Content C:\ProgramData\HomeGuard\state.json` | `registryBackups` with five entries; Chrome's has `"existed": true`, `"kind": "String"`, `"data": "secure"`; the others `"existed": false` |
| 4 | kid | Chrome: `chrome://policy` → *Reload policies* | `DnsOverHttpsMode` = `off`, source *Platform*, level *Mandatory*, status OK |
| 5 | kid | Edge: `edge://policy` → *Reload policies* | Same as row 4 |
| 6 | kid | Firefox: `about:policies` | Active, `DNSOverHTTPS` with `Enabled: false`, `Locked: true` |
| 7 | kid | Each browser's secure DNS setting (Chrome/Edge: Settings → Privacy → *Use secure DNS*; Firefox: Settings → Privacy & Security → DNS over HTTPS) | Off and greyed out, with a "managed by your organization" notice |
| 8 | kid | Close each browser completely (check the tray for Edge), reopen, visit `http://example.com` and `https://www.example.net` | The page does not load in any of the three browsers |
| 9 | kid | Visit `https://example.org` in each browser | Loads: only the listed domains fail |
| 10 | hgadmin | `reg add HKLM\SOFTWARE\Policies\Microsoft\Edge /v DnsOverHttpsMode /t REG_SZ /d automatic /f`, wait up to 60 s | Log: `Edge: policy value DnsOverHttpsMode (HKLM key ...) was changed or removed; restored it`; `reg query` shows `off` again |
| 11 | hgadmin | `reg delete HKLM\SOFTWARE\Policies\Mozilla\Firefox\DNSOverHTTPS /f`, wait up to 60 s | Both Firefox values are back |
| 12 | hgadmin | `powershell -ExecutionPolicy Bypass -File .\Uninstall-Dev.ps1` | Output: `Restored SOFTWARE\Policies\Google\Chrome\DnsOverHttpsMode.` and `Removed ...` for the other four |
| 13 | hgadmin | `reg query HKLM\SOFTWARE\Policies\Google\Chrome /v DnsOverHttpsMode`; `reg query HKLM\SOFTWARE\Policies\Mozilla` | Chrome is back to `secure` (row 1); the Mozilla key no longer exists (HomeGuard created it). Afterwards remove your own value: `reg delete HKLM\SOFTWARE\Policies\Google\Chrome /v DnsOverHttpsMode /f` |

### After a major browser update

Browsers occasionally rename or retire policies. After a major Chrome, Edge or Firefox update on the laptop (or at least monthly), repeat rows 4–8 as the child: the policy page shows the DoH policy without errors, the setting is greyed out, and a blocked domain does not load. If a policy page reports the policy as unknown or deprecated, update `client/HomeGuard.Core/Web/BrowserPolicies.cs`.

## M7 verification checklist (admin CLI and control channel)

`homeguard` runs from any **new** prompt once `Install-Dev.ps1` has put `C:\Program Files\HomeGuard` on the machine `PATH`. A session that was already signed in (e.g. `kid`'s) keeps its old `PATH` until it signs out, so rows for `kid` use the full path. Keep the log tail from the M4 checklist open. `homeguard pause` replaces hand-editing `state.json` (M4 row 9).

| # | As | Do | Expect |
|---|---|---|---|
| 1 | hgadmin | Install the M7 build: `powershell -ExecutionPolicy Bypass -File .\Install-Dev.ps1 -PolicyPath .\web-blocking-test-policy.json` | Prints `Added C:\Program Files\HomeGuard to the machine PATH` (first time only), then the output of `homeguard status`: version 30, `1 app rule(s); 2 domain rule(s), 5 host name(s)`, `Enforcement:  active`, `Policy file:  OK`. Log: `Control channel listening on pipe HomeGuard.Control` |
| 2 | hgadmin | A **new** elevated PowerShell in any folder: `where.exe homeguard`, then `homeguard status; $LASTEXITCODE` | `C:\Program Files\HomeGuard\homeguard.exe`; the status as in row 1, then `0` |
| 3 | kid | `Win+R` → `charmap` | Closed (as in M4) |
| 4 | hgadmin | `homeguard status` | Under *Recent app blocks*: the time, `Character Map`, `C:\Windows\System32\charmap.exe`, `<VM>\kid` |
| 5 | hgadmin | `homeguard validate-policy; $LASTEXITCODE` | `C:\ProgramData\HomeGuard\policy.json is valid: policy version 30, 1 app rule(s), 2 domain rule(s) (5 host name(s)).`, `0` |
| 6 | hgadmin | In the package folder: `homeguard validate-policy .\app-blocking-test-policy.json; $LASTEXITCODE`, then `'{ "schemaVersion": 1 }' \| Set-Content $env:TEMP\bad.json; homeguard validate-policy $env:TEMP\bad.json; $LASTEXITCODE` | First: valid, version 20, `2 app rule(s), 0 domain rule(s)`, `0`. Second: `... is NOT valid` with `[Schema]` lines, `1` |
| 7 | hgadmin | `homeguard inspect C:\Windows\System32\charmap.exe` | `originalFileName:   charmap.exe`, a 64-character `sha256`, and a suggested rule with `"originalFileName": "charmap.exe"` |
| 8 | hgadmin | `homeguard inspect "$((Get-AppxPackage Microsoft.WindowsCalculator).InstallLocation)\CalculatorApp.exe"` | `packageFamilyName:  Microsoft.WindowsCalculator_8wekyb3d8bbwe` (the value in `app-blocking-test-policy.json`) and a suggested rule using it |
| 9 | hgadmin | Elevated Notepad: delete a closing `}` from `C:\ProgramData\HomeGuard\policy.json`, save; then `homeguard reload; $LASTEXITCODE` and `homeguard status` | `policy.json was rejected; still enforcing version 30:` with a `[Parse]` line and position, `1`. Status: `Policy file:  REJECTED, still enforcing version 30` |
| 10 | hgadmin | Put the `}` back, save; `homeguard reload; $LASTEXITCODE` | `Policy version 30 is ... in force`, `0`; status shows `Policy file:  OK` again |
| 11 | hgadmin | `homeguard pause 999; $LASTEXITCODE` and `homeguard pause soon; $LASTEXITCODE` | `Minutes must be from 0 to 240.` and a parse error; both `1`; nothing in the log |
| 12 | hgadmin | `homeguard pause 2` (note the time) | `Enforcement paused until <time>`. Log: `Enforcement paused for 2 minute(s), until ..., by <VM>\hgadmin (pid N)`, then within a few seconds `HomeGuard section of ... emptied while enforcement is paused` and `App blocking is paused until ...` |
| 13 | kid | Start `charmap`; in PowerShell `Resolve-DnsName example.com` | Character Map stays open; real addresses |
| 14 | hgadmin | Within the 2 minutes: `Restart-Service HomeGuard`, then `homeguard status` | Still `PAUSED until <the same time>`: the pause survives a restart |
| 15 | — | Do nothing until the deadline has passed | Within about 15 s after it: `App blocking is active` and `kid`'s Character Map is closed. Within about 60 s: `Hosts file ... updated: 5 name(s) blocked`, and `Resolve-DnsName example.com` as `kid` gives `0.0.0.0` / `::` again |
| 16 | hgadmin | `homeguard pause 30`, then `homeguard pause 0` | `Enforcement resumed.`; log `Enforcement resumed by <VM>\hgadmin ...`; `charmap` as `kid` is closed again straight away |
| 17 | kid | `& 'C:\Program Files\HomeGuard\homeguard.exe' status; $LASTEXITCODE`, the same with `pause 60` and with `reload` | Each prints `Access denied. Only administrators can control HomeGuard: run this from an elevated prompt (Run as administrator).` and `3`; the log shows no pause or reload |
| 18 | hgadmin | A **non-elevated** PowerShell: `homeguard status; $LASTEXITCODE` | Access denied, `3` |
| 19 | kid | `& 'C:\Program Files\HomeGuard\homeguard.exe' validate-policy; $LASTEXITCODE`, then the same exe with `inspect C:\Windows\System32\charmap.exe` | `Access denied reading C:\ProgramData\HomeGuard\policy.json ...`, `3`; `inspect` works (it reads only the exe) |
| 20 | hgadmin | `Stop-Service HomeGuard; homeguard status; $LASTEXITCODE`, then `Start-Service HomeGuard` | After about 3 s: `The HomeGuard service is not running or not answering ...`, `2` |
| 21 | hgadmin | `powershell -ExecutionPolicy Bypass -File .\Uninstall-Dev.ps1`, then `where.exe homeguard` in a new prompt | Prints `Removed C:\Program Files\HomeGuard from the machine PATH.`; `where.exe` finds nothing. Reinstall afterwards if you continue testing |

## M8 verification checklist (production installer)

Start from the `baseline-clean` snapshot (no HomeGuard installed). On the development machine run `.\installer\Build-Package.ps1 -Zip` and `.\installer\dev\Publish.ps1`; copy `artifacts\HomeGuard-<version>` into the VM, plus `web-blocking-test-policy.json` and `app-blocking-test-policy.json` from `publish\` into the same folder. Run everything from that folder. `INSTALL` below is `powershell -ExecutionPolicy Bypass -File .\Install-HomeGuard.ps1`.

| # | As | Do | Expect |
|---|---|---|---|
| 1 | hgadmin | A **non-elevated** PowerShell: `INSTALL -ChildAccount kid -PolicyPath .\web-blocking-test-policy.json` | Refused: the script needs to run as administrator. `Get-Service HomeGuard` finds nothing |
| 2 | hgadmin | Elevated from here on. Make `kid` an admin for a moment: `Add-LocalGroupMember -SID S-1-5-32-544 -Member kid`; then `INSTALL -ChildAccount kid -PolicyPath .\web-blocking-test-policy.json` | `Refusing to install: 'kid' is a member of Administrators ...`; nothing installed (`Get-Service HomeGuard` finds nothing, no `C:\Program Files\HomeGuard`). Afterwards: `Remove-LocalGroupMember -SID S-1-5-32-544 -Member kid` |
| 3 | hgadmin | `INSTALL -ChildAccount nobody -PolicyPath .\web-blocking-test-policy.json`, then the same with `-ChildAccount Users` | `Account 'nobody' was not found ...`; `'Users' is not a local user account ...`. Nothing installed |
| 4 | hgadmin | `'{ "schemaVersion": 1 }' \| Set-Content $env:TEMP\bad.json; INSTALL -ChildAccount kid -PolicyPath $env:TEMP\bad.json` | The `[Schema]` problems, then `The policy is not valid. Nothing was installed or changed.` |
| 5 | hgadmin | `INSTALL -ChildAccount kid` (no policy) | `No policy is installed yet: pass -PolicyPath <file>. ...` |
| 6 | hgadmin | `INSTALL -ChildAccount kid -PolicyPath .\web-blocking-test-policy.json` | Steps from *Checking the child account(s)* (`kid (S-1-5-21-...): standard user`) to *Starting HomeGuard*, then `homeguard status` with version 30, `Policy file:  OK`, then the hardening checklist |
| 7 | hgadmin | `Get-Service HomeGuard \| Select-Object Status, StartType`; `sc.exe qfailure HomeGuard`; `sc.exe qfailureflag HomeGuard`; `icacls C:\ProgramData\HomeGuard`; `Get-ChildItem 'C:\Program Files\HomeGuard'` | `Running`, `Automatic`; restart actions 5000/5000/60000 ms; failure flag `TRUE`; only SYSTEM and Administrators; the two exes, `appsettings.json`, symbols, `Uninstall-HomeGuard.ps1`, `HomeGuard.Setup.psm1` |
| 8 | hgadmin | A **new** elevated prompt: `homeguard status`; `Get-Content C:\Windows\System32\drivers\etc\hosts`; `reg query HKLM\SOFTWARE\Policies\Google\Chrome` | Status as in row 6; the hosts section with the 5 names; `DnsOverHttpsMode` = `off` |
| 9 | kid | `charmap`; `Resolve-DnsName example.com` | Closed; `0.0.0.0` / `::` |
| 10 | hgadmin | Change the installed policy: `Copy-Item .\app-blocking-test-policy.json C:\ProgramData\HomeGuard\policy.json`; `homeguard reload` | `Policy version 20 is ... in force` |
| 11 | hgadmin | Upgrade in place without a policy: `INSTALL -ChildAccount kid` | *Stopping the installed service (upgrade)*, files copied, service started; `homeguard status` still shows **version 20**: the installed policy was kept. Log: a service stop and start |
| 12 | hgadmin | Upgrade with a policy: `INSTALL -ChildAccount kid -PolicyPath .\web-blocking-test-policy.json` | Status shows version 30 again |
| 13 | hgadmin | `powershell -ExecutionPolicy Bypass -File 'C:\Program Files\HomeGuard\Uninstall-HomeGuard.ps1'`, answer `no` | `Cancelled.`; `Get-Service HomeGuard` still `Running` |
| 14 | hgadmin | The same, answer `uninstall` | Cleanup lines (`Removed the HomeGuard section ...`, browser policies restored or removed), service and files removed, `Removed C:\Program Files\HomeGuard from the machine PATH.`, `Kept C:\ProgramData\HomeGuard ...`, `HomeGuard has been removed.` |
| 15 | hgadmin | `Get-Service HomeGuard`; `Select-String HomeGuard C:\Windows\System32\drivers\etc\hosts`; `reg query HKLM\SOFTWARE\Policies\Google\Chrome`; `reg query HKLM\SOFTWARE\Policies\Mozilla`; `Test-Path 'C:\Program Files\HomeGuard'`; `where.exe homeguard` in a new prompt | No service; no hosts lines; both `reg query` report the key was not found (on `baseline-clean` there were no browser policies); `False`; not found |
| 16 | kid | `charmap`; `Resolve-DnsName example.com` | Stays open; real addresses |
| 17 | hgadmin | Reinstall over the kept data: `INSTALL -ChildAccount kid` | Installs using the kept `policy.json` (version 30) without `-PolicyPath` |
| 18 | hgadmin | `powershell -ExecutionPolicy Bypass -File 'C:\Program Files\HomeGuard\Uninstall-HomeGuard.ps1' -RemoveData -Force` | No question asked; `Removing C:\ProgramData\HomeGuard...`, `Removing the Event Log source...`. Then `Test-Path C:\ProgramData\HomeGuard` and `[Diagnostics.EventLog]::SourceExists('HomeGuard')` are both `False` |