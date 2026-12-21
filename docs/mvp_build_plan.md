# HomeGuard: Phase 1 (MVP) Build Plan

*Companion to [project_overview.md](project_overview.md) v1.1. Written December 2026.*

This document covers **Phase 1 only**: local application and website blocking, enforced by a Windows service and configured from a local JSON file. The hub, remote sync, signing, screen time and everything else from phases 2 to 4 are out of scope here, except where a small decision now avoids rework later (these are marked *phase-2 ready*).

---

## Progress tracker

Update the status column as work moves along. The first milestone that is not **Done** is the next thing to build.

| # | Milestone | Status | Depends on |
|---|---|---|---|
| M0 | Development environment and repository scaffolding | Done | — |
| M1 | Policy contract: schema, models, loading, last-known-good | Done | M0 |
| M2 | Service skeleton: hosting, logging, config, policy watcher, dev install scripts | Done | M1 |
| M3 | App blocking: rule matching engine (pure logic) | Done | M1 |
| M4 | App blocking: process monitoring and termination | Done | M2, M3 |
| M5 | Web blocking: managed `hosts` section, DNS flush, tamper re-apply | Done | M2 |
| M6 | Web blocking: browser DoH policies | Done | M5 |
| M7 | Admin CLI and service control channel | Done | M4, M6 |
| M8 | Production installer and uninstaller | Done | M7 |
| M9 | Acceptance testing in the VM, then deployment to the laptop | Not started | M8 |
| M10 | *(Optional)* Helper app with "blocked" toasts | Not started | M7 |

Status values: **Not started**, **In progress**, **Blocked**, **Done**. A milestone is Done only when all of its exit criteria are checked.

**Next step:** M9.

---

## 1. Dependencies and environment setup

### 1.1 Development machine

The development machine is Windows 11 Home. Two consequences:

- **Hyper-V is not available** on Home, so the test VM needs VirtualBox or VMware Workstation.
- **Do not run the service for real on the development machine.** It edits the `hosts` file, writes browser policies and kills processes. Develop and unit-test on the host; run the installed service only in the VM. The service gets a `DryRun` setting (see M2) so it can also run on the host as a console app, logging what it *would* do.

### 1.2 Tools to install on the development machine

| Tool | Version | Purpose | Install |
|---|---|---|---|
| Git | latest | Source control | `winget install Git.Git` |
| .NET SDK | **10.0** (current LTS, supported to Nov 2028) | Build the service, CLI, helper and tests | `winget install Microsoft.DotNet.SDK.10` |
| IDE | Visual Studio 2026 (Community) with the *.NET desktop development* workload, **or** VS Code with the C# Dev Kit, **or** JetBrains Rider | Editing and debugging | `winget install Microsoft.VisualStudio.Community` or `winget install Microsoft.VisualStudioCode` |
| PowerShell | 7.x | Installer scripts, automation | `winget install Microsoft.PowerShell` |
| Sysinternals Suite | latest | Process Explorer (inspect processes, version info, signatures), Process Monitor, `sigcheck` | `winget install Microsoft.Sysinternals.Suite` |
| VirtualBox 7.x **or** VMware Workstation Pro (free for personal use) | latest | Test VM (Windows 11 needs virtual TPM 2.0 and Secure Boot; both products support them) | `winget install Oracle.VirtualBox` |
| Windows 11 ISO | current release | Installing the test VM | Microsoft's "Download Windows 11" page (Media Creation Tool or ISO) |

**Not needed in phase 1:** Node.js, SQLite, cloudflared, Tailscale. Those arrive with the hub in phase 2.

Verify the toolchain:

```powershell
git --version
dotnet --list-sdks        # expect a 10.0.x entry
pwsh --version
```

### 1.3 NuGet packages

Managed centrally in `Directory.Packages.props` at the repository root so versions are pinned in one place. Microsoft.Extensions.* packages stay on the 10.0.x line to match the .NET 10 LTS runtime.

| Package | Used by | Purpose |
|---|---|---|
| `Microsoft.Extensions.Hosting` | Service | Generic host, DI, configuration, background services |
| `Microsoft.Extensions.Hosting.WindowsServices` | Service | Run the worker as a Windows service (`UseWindowsService`) |
| `System.Management` | Service | WMI `Win32_ProcessStartTrace` subscription |
| `Serilog.Extensions.Hosting`, `Serilog.Settings.Configuration` | Service, CLI | Logging pipeline configured from `appsettings.json` |
| `Serilog.Sinks.Console` | Service | Console output when run outside a service (dev runs) |
| `Serilog.Sinks.File` | Service | Rolling log files |
| `Serilog.Sinks.EventLog` | Service | Warnings and errors to the Windows Event Log |
| `JsonSchema.Net` (json-everything) | Core | JSON Schema validation (draft 2020-12) on top of `System.Text.Json`. Source is MIT; the bundled maintenance-fee EULA only applies to revenue-generating users with ≥ US$10,000 annual revenue, so this personal project is exempt (checked in M1). |
| `System.CommandLine` (2.x) | CLI | Argument parsing for `homeguard` commands |
| `xunit.v3`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk` | Tests | Test framework |
| `Shouldly` *(optional)* | Tests | Readable assertions (avoid FluentAssertions v8+, which is commercially licensed) |

Win32 APIs that have no managed wrapper are called through `[LibraryImport]` P/Invoke in a single `NativeMethods` class:

| API | DLL | Used for |
|---|---|---|
| `OpenProcess`, `QueryFullProcessImageNameW` | kernel32 | Image path of a newly started process |
| `GetPackageFamilyName` | kernel32 | Package family name of Store app processes |
| `WinVerifyTrust` (+ `WTHelperProvDataFromStateData` etc.) | wintrust | Verify Authenticode signature and read the signer (publisher) |
| `DnsFlushResolverCache` | dnsapi | Flush the DNS cache (fallback: run `ipconfig /flushdns`) |
| `OpenProcessToken`, `GetTokenInformation` | advapi32 | Owner and elevation of a process, for the exemption rules in M4 |

### 1.4 Test VM setup (do this during M0, before any enforcement code exists)

1. Create a VM: 2+ vCPUs, 4–8 GB RAM, 64 GB disk, EFI + Secure Boot + TPM 2.0 enabled.
2. Install **Windows 11 Home** from the ISO (activation is not needed for testing).
3. Create two local accounts that mirror the real laptop:
   - `hgadmin`: Administrator, password known only to you.
   - `kid`: **Standard user**.
4. Install Chrome, Edge (built in) and Firefox. Sign in to nothing.
5. Install the Sysinternals Suite.
6. Set up a way to move builds into the VM: a shared folder (read-only from the VM side) or copying a zip.
7. Take a snapshot named **`baseline-clean`**. Every acceptance run in M9 starts from this snapshot, and any experiment that goes wrong is undone by reverting to it.

### 1.5 Repository scaffolding

Target layout for the end of phase 1 (follows section 4 of the overview; `hub/` is not created yet):

```
HomeGuard/
  .editorconfig
  .gitattributes              # normalise line endings; *.ps1 and *.json as text
  .gitignore                  # standard VisualStudio .gitignore + publish/ output
  global.json                 # pins the .NET SDK feature band and opts into Microsoft.Testing.Platform
  Directory.Build.props       # net10.0-windows, Nullable, warnings as errors, analyzers (applies to client/ and tests/)
  Directory.Packages.props    # central package versions
  .github/workflows/build.yml # CI: build + non-integration tests on windows-latest
  README.md
  schema/
    policy.schema.json        # the shared policy contract
  testdata/
    policies/
      valid/                  # policies that must load
      invalid/                # policies that must be rejected, one defect per file
    hosts/                    # sample hosts files for merge tests
  client/
    HomeGuard.slnx
    HomeGuard.Core/           # policy model, loading, validation, matching, hosts rendering
    HomeGuard.Service/        # Windows service (worker)
    HomeGuard.Cli/            # admin tool, executable name: homeguard.exe
    HomeGuard.Helper/         # optional, M10
  tests/
    HomeGuard.Core.Tests/         # pure unit tests, run anywhere
    HomeGuard.Service.Tests/      # tests needing Windows APIs; some need admin (VM only)
  installer/
    Install-HomeGuard.ps1
    Uninstall-HomeGuard.ps1
    dev/                      # quick dev-loop scripts used inside the VM
  docs/
    project_overview.md
    mvp_build_plan.md
```

**Design rule for testability:** everything that decides *what* to do lives in `HomeGuard.Core` as pure code (rule matching, hosts text merging, policy validation). Everything that *does* it (WMI, killing processes, writing files and registry) lives in `HomeGuard.Service` behind small interfaces (`IProcessInspector`, `IProcessTerminator`, `IHostsFile`, `IRegistryWriter`, `IClock`). Core is unit-tested on the host; the thin Windows layer is tested in the VM.

---

## 2. Decisions to settle before or during M1

These are not answered by the overview and affect the code. Recommended defaults are given; record the final choice in this file.

| # | Question | Recommended default |
|---|---|---|
| D1 | Which apps and sites go in the first policy? (open question from the overview) | Collect 3–5 real apps and 5–10 domains before M3. They become the M9 test cases. Use `homeguard inspect` (M7) to get exact rule values. |
| D2 | Should app rules apply to administrators too? A rule like `cmd.exe` would otherwise lock out the admin account. | **No.** Only enforce on processes in an interactive session (session ID ≠ 0) whose token is **not elevated and not a member of Administrators**. The child's standard account is always covered; `hgadmin` keeps full control. |
| D3 | What does a rule with `originalFileName` do when the exe has no version info? | Fall back to the image's actual file name and log that the fallback was used. |
| D4 | What does the service do on first start with no valid policy and no last-known-good? | Run with an empty policy (enforce nothing), log an error to the Event Log, keep watching for a valid file. |
| D5 | Should the policy file be readable by the child? | No. ACL on `%ProgramData%\HomeGuard\` is SYSTEM + Administrators only, as in the overview. |
| D6 | Service name and paths | Service `HomeGuard`, binaries in `%ProgramFiles%\HomeGuard\`, data in `%ProgramData%\HomeGuard\` (`policy.json`, `policy.lkg.json`, `state.json`, `logs\`). |

---

## 3. Milestones

Each milestone lists its goal, tasks, deliverables and exit criteria. Estimates are rough, in part-time working days.

### M0: Development environment and repository scaffolding (≈1 day)

**Goal:** a building, testing, empty solution, plus a test VM ready to receive it.

**Tasks**

- [x] Install the tools in section 1.2 and verify them.
- [x] Build the test VM as in section 1.4 and take the `baseline-clean` snapshot.
- [x] Commit the move of `project_overview.md` into `docs/`.
- [x] Add `.gitignore`, `.gitattributes`, `.editorconfig`, `global.json` (`"rollForward": "latestFeature"`), `README.md`.
- [x] Create `client/HomeGuard.slnx` with Core, Service (`dotnet new worker`), Cli (`dotnet new console`) and the two test projects.
- [x] Add `Directory.Build.props` (repository root, so `tests/` inherits it too): `TargetFramework=net10.0-windows`, `Nullable=enable`, `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, `ImplicitUsings=enable`.
- [x] Add `Directory.Packages.props` with the packages from section 1.3. (`JsonSchema.Net` is pinned but not referenced until its licence is confirmed in M1.)
- [x] *(Optional but cheap)* GitHub Actions workflow on `windows-latest`: `dotnet build` + `dotnet test --solution client/HomeGuard.slnx -- --filter-not-trait "Category=Integration"`.

**Exit criteria**

- [x] `dotnet build client/HomeGuard.slnx` and `dotnet test --solution client/HomeGuard.slnx` succeed from a clean clone. (`dotnet test` on the .NET 10 SDK needs `--solution` because the repository uses Microsoft.Testing.Platform.)
- [x] The VM boots, both accounts exist, `kid` is a Standard user, the snapshot exists.

---

### M1: Policy contract, models, loading and last-known-good (≈2 days)

**Goal:** the policy format is pinned down by a JSON Schema, and the client can load a policy file safely: valid files are applied, invalid ones are rejected without losing the previous policy.

**Tasks**

- [x] Write `schema/policy.schema.json` (draft 2020-12) from overview section 3.4:
  - `schemaVersion`: `const: 1`. `policyVersion`: integer ≥ 1. `updatedAtUtc`: `date-time` string.
  - `apps.blocked[]`: `label` (required, non-empty) and `match` with the four optional fields; **at least one** match field must be non-null (enforce with `anyOf` / `minProperties`).
  - `sha256`: `^[A-Fa-f0-9]{64}$`. `originalFileName`: ends in `.exe`. `packageFamilyName`: `^[^_]+_[a-z0-9]{13}$`.
  - `web.blockedDomains[]`: `domain` as a lower-case hostname pattern (no scheme, path, port or wildcard), `includeWww` boolean, `subdomains` array of single DNS labels.
  - `screenTime`: `null` only in schema v1 (reserved for phase 3).
  - `additionalProperties: false` everywhere, so typos are errors instead of silently ignored rules.
  - *As built:* `updatedAtUtc` must end in `Z`; `includeWww` (default `true`) and `subdomains` (default `[]`) may be omitted; `screenTime` may be omitted; size caps on every array.
- [x] Add fixtures in `testdata/policies/valid/` (minimal, full example from the overview, apps-only, web-only, empty lists) and `invalid/` (one defect per file: bad JSON, wrong `schemaVersion`, empty match, bad hash, domain with `https://`, unknown property, etc.). *Phase-2 ready:* the hub's Vitest suite will reuse these same files.
  - *As built:* 5 valid and 35 invalid fixtures. `testdata/policies/invalid-expectations.json` records, for each invalid file, the stage that must reject it (`parse`, `schema` or `semantic`) and the JSON Pointer of the bad value, so both test suites check the *reason*, not just the rejection.
- [x] Hand-write C# records in `HomeGuard.Core/Policies/` (`Policy`, `AppRule`, `AppMatch`, `DomainRule`) with `System.Text.Json` source generation. Generating them from the schema is optional; a test that round-trips every valid fixture keeps them in step.
  - *As built:* unknown JSON members are disallowed on deserialization, so a schema property missing from the model fails the tests. Optional `DomainRule` members are constructor parameters, because System.Text.Json sets a missing init-only property to `default` (an omitted `includeWww` would have become `false`).
- [x] `PolicyLoader`: read bytes → validate against the schema (embedded resource) → deserialize → semantic checks the schema cannot express (duplicate domains, a rule that would match a protected process name) → return `Result<Policy, PolicyError[]>`. *Phase-2 ready:* it takes raw bytes, so signature verification can later be inserted before parsing.
  - *As built:* also rejects invalid UTF-8, duplicate JSON properties, comments and trailing commas, and inputs over 1 MiB. Schema errors are rewritten into plain-language messages. The protected-process name list (`Core/Safety/ProtectedProcesses.cs`) was created here for validation; M3 adds the runtime path check.
- [x] `PolicyStore`: holds the current policy; on a successful load, atomically writes `policy.lkg.json` (temp file + `File.Replace`); on failure, keeps the current policy and records the error. Implements decision D4.
- [x] Normalisation helpers: domains lower-cased and IDN-converted to punycode, filenames compared case-insensitively.
  - *As built:* policies must already hold canonical domains (the schema rejects `Example.com` rather than guessing); `DomainNames.TryNormalize` converts user input for tools such as the CLI.

**Exit criteria**

- [x] Every file in `testdata/policies/valid/` loads; every file in `invalid/` is rejected with a readable error naming the field.
- [x] Unit tests prove a bad file after a good one leaves the good one active and the LKG file unchanged.

---

### M2: Service skeleton (≈2 days)

**Goal:** a Windows service that installs, starts automatically, recovers from crashes, logs, and reloads the policy when the file changes. No enforcement yet.

**Tasks**

- [x] `Program.cs`: generic host with `UseWindowsService(o => o.ServiceName = "HomeGuard")`, Serilog, DI registrations.
- [x] `appsettings.json` (service settings, **separate from the policy**): `DataDirectory`, `HostsFilePath` (overridable for tests), `DryRun` (default `false`), `ProcessSweepIntervalSeconds`, `HostsCheckIntervalSeconds`.
  - *As built:* also `AllowConsoleEnforcement`, policy debounce and re-check intervals and log retention, all range-checked at start-up. Outside a Windows service, `DryRun` is **forced on** unless `AllowConsoleEnforcement` is true, so the exe can't enforce on the development machine by accident. `appsettings.Development.json` (used by `dotnet run`) points at `%LOCALAPPDATA%\HomeGuard-dev` and is never published.
- [x] Logging: rolling daily files in `%ProgramData%\HomeGuard\logs\` (keep 14 days); `Warning`+ to the Event Log under source `HomeGuard` (the source is registered by the install script, since that needs admin).
  - *As built:* a bootstrap logger records start-up failures before the host exists; console output when not running as a service.
- [x] `PolicyWatcherService` (`BackgroundService`): `FileSystemWatcher` on `policy.json` with ~500 ms debounce, plus a periodic re-read as a backstop in case events are missed. Raises a `PolicyChanged` event consumed by the enforcers built in M4–M6.
  - *As built:* watches the folder so save-by-rename is caught; recreates the watcher after an error; the same rejection is logged once, not on every re-read. `PolicyChanged` lives on `PolicyStore` (M1).
- [x] Start-up order: load policy (or LKG, per D4) **before** enforcers start, so there is no unprotected window after boot.
  - *As built:* the load happens in `PolicyWatcherService.StartAsync`, and it is registered first. Enforcers must be registered after it.
- [x] Unhandled-exception handling: log and let the process exit, so the service recovery settings restart it (better than limping on in a bad state).
  - *As built:* enforcement loops derive from `CriticalBackgroundService`, which logs a critical error, sets exit code 1 and stops the host. `sc.exe failureflag HomeGuard 1` makes Windows apply the recovery actions to non-zero exits too, not only to crashes.
- [x] The service re-applies the data folder ACL at every start (SYSTEM + Administrators only, owner Administrators), because `%ProgramData%` lets standard users create files.
- [x] Dev scripts in `installer/dev/`: `Publish.ps1` (`dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true`, no trimming), `Install-Dev.ps1`, `Uninstall-Dev.ps1`. Install-Dev:
  - copies binaries to `%ProgramFiles%\HomeGuard\`
  - creates `%ProgramData%\HomeGuard\` with a protected ACL (inheritance off; SYSTEM and Administrators full control only)
  - `New-Service -Name HomeGuard -StartupType Automatic -BinaryPathName ...`
  - `sc.exe failure HomeGuard reset= 86400 actions= restart/5000/restart/5000/restart/60000`
  - registers the Event Log source
  - *As built:* also resets ownership and ACLs of anything already in the data folder, sets the service's own permissions so only SYSTEM and Administrators can stop or reconfigure it (`sc.exe sdset`), asks for confirmation that it is running in the VM, and works in Windows PowerShell 5.1. Usage and the VM checklist are in `installer/dev/README.md`.

**Exit criteria** (run the checklist in `installer/dev/README.md` in the VM)

- [x] In the VM: the service installs, starts, survives a reboot, and is restarted within ~5 s after being killed from Task Manager as `hgadmin`.
- [x] Editing `policy.json` produces a "policy reloaded, version N" log line; a broken edit produces an error log line and the previous version stays active.
- [x] Logged in as `kid`: `sc stop HomeGuard` is denied, and `%ProgramData%\HomeGuard\` cannot be opened.
---

### M3: App blocking, rule matching engine (≈1–2 days, can run in parallel with M2)

**Goal:** given facts about a process, decide whether it is blocked. Pure, fully unit-tested logic.

**Tasks**

- [x] `ProcessFacts` record: `Pid`, `ImagePath`, `OriginalFileName?`, `Sha256?` (lazy), `Publisher?` (lazy), `PackageFamilyName?`, `SessionId`, `IsElevated`, `IsAdminMember`.
  - *As built:* the file facts (original filename, hash, publisher) are not fields of `ProcessFacts`; they come from `IExecutableInspector` on demand, so they can be cached per file rather than per process.
- [x] `AppRuleMatcher`: a rule matches when **all of its non-null fields** match; a process is blocked when **any** rule matches (overview section 3.4). Comparisons case-insensitive; publisher compared on the signer's subject CN. Decision D3 for missing version info.
  - *As built:* fields are compared cheapest first (package family name, original filename, publisher, hash), so a file is only hashed when everything else in the rule already matched. A trailing `.mui` in the version info is ignored (Windows binaries report e.g. `NOTEPAD.EXE.MUI`). The publisher is the CN of the embedded Authenticode signer, read but not verified: a tampered copy of a blocked app still reports its signer. Catalog-signed files (most of Windows) report no publisher.
- [x] Lazy, cached fact gathering: only hash or check signatures if some rule actually uses `sha256` or `publisher`. Cache by `(path, file size, last write time)` so repeated launches are cheap.
- [x] `ProtectedProcesses`: a hard-coded safety list that is never killed regardless of policy: `System`, `smss.exe`, `csrss.exe`, `wininit.exe`, `winlogon.exe`, `services.exe`, `lsass.exe`, `svchost.exe`, `dwm.exe`, `explorer.exe`, `fontdrvhost.exe`, `sihost.exe`, `ctfmon.exe`, `LogonUI.exe`, `userinit.exe`, `taskhostw.exe`, `RuntimeBroker.exe`, `SearchHost.exe`, `StartMenuExperienceHost.exe`, `ShellExperienceHost.exe`, `MsMpEng.exe`, plus HomeGuard's own executables. Match on full path under `%windir%` where possible, so a renamed game called `explorer.exe` in the Downloads folder is *not* protected.
  - *As built:* `ProtectedProcessGuard` checks each name against its expected folder: `%windir%` for Windows processes, the Defender folders for `MsMpEng.exe`, `MpDefenderCoreService.exe` and `NisSrv.exe`, and the install folder for HomeGuard. PIDs 0 and 4, processes without a usable image path, and the Windows shell packages (Start, Search, lock screen, sign-in) are always protected.
- [x] `EnforcementScope`: implements decision D2 (skip session 0, skip elevated or admin-owned processes).
- [x] The validator from M1 rejects rules that would match a protected process.
  - *As built:* it also rejects the publishers `Microsoft Windows` and `Microsoft Windows Publisher` and the protected shell package family names (fixtures `blocks-windows-publisher.json`, `blocks-shell-package.json`).
- [x] *As built:* `AppBlockEvaluator` combines the three: protected → exempt; session 0 → exempt without reading the file; otherwise match the rules, and report `Block`, or `Exempt` with the matching rule for elevated and admin processes so M4 can log that a rule was deliberately not applied.

**Exit criteria**

- [x] Unit tests cover: each match field alone, combined fields (all must match), renamed exe still matched by original filename, protected process never blocked, admin/elevated process exempt, missing version info fallback.

---

### M4: App blocking, process monitoring and termination (≈2–3 days)

**Goal:** blocked apps are closed within about a second of launch.

**Tasks**

- [x] `ProcessStartWatcher`: WMI `ManagementEventWatcher` on `SELECT * FROM Win32_ProcessStartTrace` (needs SYSTEM/admin, which the service has). On each event, gather facts by PID via `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `QueryFullProcessImageNameW`, `FileVersionInfo`, token info and `GetPackageFamilyName`.
  - *As built:* `WmiProcessStartSource` (events) and `WindowsProcessSystem` (inspection, snapshot, termination through `LibraryImport` P/Invoke). Administrator membership counts the group even when it is deny-only, which is how an admin's non-elevated (UAC-filtered) token carries it. A process whose token cannot be read is never treated as the child's. Session-0 processes skip the token queries.
- [x] Handle the race where the process exits before inspection (treat as "nothing to do", log at debug level).
- [x] **Startup scan:** on service start and on every policy change, enumerate running processes and apply the policy, so an app already running when a rule is added gets closed.
- [x] **Periodic sweep** (default every 15 s) as a safety net for missed WMI events and for watcher reconnection after errors.
- [x] Reconnect the WMI watcher automatically if it faults (`Stopped` event), with backoff.
  - *As built:* 1 s doubling to 60 s; after reconnecting it requests a full scan, since starts may have been missed. All work (starts, scans) goes through one queue and one loop, and a scan is queued at most once at a time.
- [x] `ProcessTerminator`: `Process.Kill(entireProcessTree: true)`; re-check the protected list and scope immediately before killing. Honour `DryRun` (log only).
  - *As built:* not `Process.Kill`, which would also kill protected children. The process is opened with terminate rights; its start time is compared (so a reused PID is never hit) and the protected list and scope are re-checked through that same handle, then `TerminateProcess`. Children (found by parent PID and a start time after the parent's) are closed the same way, each with its own check. The service never closes itself.
- [x] Log every block as a structured event: rule label, which fields matched, image path, PID, user, session.
  - *As built:* the line also gives the time from process start to termination in ms (for the ~1 s exit criterion). Dry-run "would block" and "rule not applied" (admin, elevated) lines are logged once per process, not on every sweep.
- [x] Respect the pause state (M7 adds the command; here just read `state.json` → `pausedUntilUtc`).
  - *As built:* `ServiceStateFile` (Core) reads and writes it; the service re-reads it only when the file changes. An unreadable state file means "not paused".
- [ ] *Optional later upgrade, not MVP:* ETW kernel process provider for lower latency.

**Exit criteria (in the VM, as `kid`; run the M4 checklist in `installer/dev/README.md`)**

- [x] A blocked app is closed within ~1 s of launch, measured from the log timestamps.
- [x] Copying and renaming the blocked exe (e.g. `notgame.exe`) is still blocked via original filename.
- [x] A blocked Store app (matched by package family name) is closed.
- [x] The same app launched by `hgadmin` "Run as administrator" is *not* closed (D2).
- [x] An app running before the rule was added is closed after the policy is saved.

---

### M5: Web blocking, managed `hosts` section (≈2 days)

**Goal:** blocked domains resolve to nothing, the `hosts` file section is owned by HomeGuard and restored if altered.

**Tasks**

- [x] `HostsSectionRenderer` (Core, pure): policy → lines. For each domain: the domain itself, `www.` if `includeWww`, and each listed subdomain; each name mapped to both `0.0.0.0` and `::`. Sorted and de-duplicated for stable output.
- [x] `HostsFileMerger` (Core, pure): replace the text between markers, keeping everything outside them byte-for-byte:
  ```
  # >>> HomeGuard managed section - do not edit, changes are overwritten >>>
  ...
  # <<< HomeGuard managed section <<<
  ```
  Handle: no section yet (append), duplicated or orphaned markers (repair), CRLF vs LF, a missing trailing newline, and a UTF-8 BOM. Fixtures in `testdata/hosts/`.
  - *As built:* works on bytes, line by line, so content outside the section (any encoding, BOM, the user's line endings) is copied unchanged. The section uses the file's own line ending. Repairs: duplicate sections merge into one at the first one's place; an orphaned begin or end marker takes the adjacent `0.0.0.0`/`::` entry lines with it and keeps the user's lines. Passing no entries removes the section entirely (used by `cleanup`).
- [x] `HostsFileWriter` (Service): write to a temp file in the same folder, then `File.Replace` for atomicity; only write when content actually differs. If the file is read-only or locked (some antivirus tools), retry with backoff and log.
  - *As built:* uses `AtomicFile` (temp file + `File.Replace`); retries after 0.5 s, 2 s and 5 s, then waits for the next check. A read-only attribute is cleared for the write and set again afterwards.
- [x] Flush the DNS cache after each write (`DnsFlushResolverCache`, fallback `ipconfig /flushdns`).
- [x] `HostsGuardService`: `FileSystemWatcher` on `%windir%\System32\drivers\etc` + periodic check (default 60 s) that re-renders and re-applies when the managed section differs from the expected one.
  - *As built:* also re-applies after every policy change. A difference while the rules are unchanged is logged as a Warning ("was altered; restoring it"), which also reaches the Event Log. Honours `DryRun`.
- [x] *As built:* `HomeGuard.Service.exe cleanup` removes the section and flushes DNS. `Uninstall-Dev.ps1` runs it after stopping the service; M8's uninstaller and M6's browser policies will reuse it.
- [x] On pause (M7): remove the section's entries (keep the markers) and restore them when the pause ends.
  - *As built:* reads `state.json` like the app blocker; the change applies at the next check (at most 60 s), or at once when the pause is set or lifted through `homeguard pause` (M7).
- [x] Watch for Microsoft Defender flagging the `hosts` file (it reacts to redirects of some well-known domains). Note any domains that trigger it.
  - *As built:* no detection in the VM with the test domains (`example.com`, `example.net`). Re-check with the real D1 domains before M9.

**Exit criteria**

- [x] Unit tests: merging is idempotent, user content outside the markers survives, all edge cases above.
- [x] In the VM: after a policy save, `Resolve-DnsName example.com` (and `nslookup`, which skips the hosts file, for comparison) shows the block; `ping www.example.com` resolves to `0.0.0.0`.
- [x] As `hgadmin`, deleting a line inside the section → restored within the check interval.

---

### M6: Web blocking, browser DoH policies (≈1 day)

**Goal:** browsers cannot bypass the `hosts` file with their own encrypted DNS.

**Tasks**

- [x] `BrowserPolicyService` writes and re-asserts (on start and every check interval) these machine-wide policies:

  | Browser | Location | Value |
  |---|---|---|
  | Chrome | `HKLM\SOFTWARE\Policies\Google\Chrome` | `DnsOverHttpsMode` (REG_SZ) = `off` |
  | Edge | `HKLM\SOFTWARE\Policies\Microsoft\Edge` | `DnsOverHttpsMode` (REG_SZ) = `off` |
  | Firefox | `HKLM\SOFTWARE\Policies\Mozilla\Firefox\DNSOverHTTPS` | `Enabled` (DWORD) = `0`, `Locked` (DWORD) = `1` |

  Firefox reads registry policies on Windows, which survives Firefox updates better than a `policies.json` in the install folder. Keep `policies.json` as the fallback if testing shows otherwise.
  - *As built:* the list lives in `client/HomeGuard.Core/Web/BrowserPolicies.cs`. Values are only written when they differ; a value changed or deleted by someone else is put back with a Warning. The policies stay in force while enforcement is paused, since they block nothing by themselves. Honours `DryRun`.
- [x] Record prior values in `state.json` before overwriting, so the uninstaller can restore them.
  - *As built:* `registryBackups` in `state.json`, written once per value before HomeGuard first changes it (an unreadable `state.json` is never overwritten). `HomeGuard.Service.exe cleanup` restores each value or deletes it if it did not exist, removes HomeGuard's values that have no backup, and deletes policy keys left empty (never `SOFTWARE\Policies` itself).
- [x] *Nice to have:* the same `DnsOverHttpsMode` policy for Brave (`HKLM\SOFTWARE\Policies\BraveSoftware\Brave`), since it is Chromium-based and might be installed later.
- [x] Document a re-verification step after major browser updates (risk listed in the overview). *As built:* "After a major browser update" in `installer/dev/README.md`.

**Exit criteria (in the VM, as `kid`; run the M6 checklist in `installer/dev/README.md`)**

- [x] `chrome://policy`, `edge://policy` and `about:policies` show the DoH policy as active and enforced.
- [x] The secure DNS toggle in each browser's settings is greyed out / "managed by your organization".
- [x] A blocked domain fails to load in all three browsers (close and reopen the browser first; browsers keep their own short-lived DNS caches and open connections).

---

### M7: Admin CLI and service control channel (≈2 days)

**Goal:** `homeguard.exe` lets the admin inspect and control the service.

**Tasks**

- [x] Control channel: a named pipe `\\.\pipe\HomeGuard.Control` created by the service with a `PipeSecurity` granting access to SYSTEM and Administrators only. Because UAC filters the admin group out of non-elevated tokens, the CLI must run from an **elevated** prompt; the standard user cannot connect at all. Small JSON request/response messages.
  - *As built:* protocol and client in `client/HomeGuard.Core/Control/` (one request and one response per connection, each JSON preceded by a 4-byte length; 1 MB limit); server in `client/HomeGuard.Service/Control/`. The ACL also denies network logons. The first pipe instance is created with `FirstPipeInstance` and the next instance exists before a client is served, so another process cannot take over the name while the service runs; if the name is taken at start-up the service logs an Error and retries (enforcement is unaffected). The service identifies each client by process id and account in the log (`... by VM\hgadmin (pid N)`). One client at a time, 10 s limit per client. A console (dry-run) run also admits the user who started it, so the CLI can be tried on the development machine.
- [x] Commands:

  | Command | Behaviour |
  |---|---|
  | `homeguard status` | Service state, policy version and load time, last error, pause state, counts of app rules and blocked hostnames, last N blocks |
  | `homeguard reload` | Force re-read of `policy.json`; prints success or validation errors |
  | `homeguard pause <minutes>` | Break-glass: suspend app and web enforcement until a deadline (max e.g. 240 min). Stored as `pausedUntilUtc` in `state.json`, so it survives a service restart and ends on its own. `homeguard pause 0` resumes. |
  | `homeguard validate-policy [path]` | Validate a file **without** the service (runs Core locally). Use before saving edits. |
  | `homeguard inspect <exe-path>` | *Addition to the overview's list:* prints original filename, SHA-256, publisher and package family name, ready to paste into a rule. Answers decision D1 quickly. |

  - *As built:* `status` shows the service version and start time, dry run, the policy version, source and the time it came into force, rejection errors, the pause deadline, rule and host-name counts, and the last 10 app blocks (kept in memory since the service started; web blocks are not observable). `reload` goes through the policy watcher, so it is logged like any other reload. `pause` writes `pausedUntilUtc` (keeping the registry backups in `state.json`) and tells the app blocker and the hosts guard to re-check at once; when the deadline passes they pick it up at their next check (15 s and 60 s). `validate-policy` defaults to `%ProgramData%\HomeGuard\policy.json`. `inspect` reads the file only, so it works without the service and for any user: it derives the package family name from the Store install folder, prints notes (protected programs, Windows publishers, missing version info, no embedded signature) and a suggested rule (package family name, else original filename, else SHA-256; never publisher).
- [x] Exit codes: 0 success, 1 validation failure, 2 service unreachable, 3 access denied.
  - *As built:* 1 also covers a bad command line and a request the service refused; `validate-policy` of an unreadable file returns 3.
- [x] Copy `homeguard.exe` into `%ProgramFiles%\HomeGuard\` and add that folder to the machine `PATH` in the installer.
  - *As built:* `Publish.ps1` publishes `homeguard.exe` next to the service; `Install-Dev.ps1` adds the folder to the machine `PATH` (raw `REG_EXPAND_SZ` value, so `%SystemRoot%` entries stay unexpanded) and `Uninstall-Dev.ps1` removes it. M8 reuses this logic.

**Exit criteria (in the VM; run the M7 checklist in `installer/dev/README.md`)**

- [x] All commands work from an elevated prompt as `hgadmin` in the VM.
- [x] As `kid` (or non-elevated `hgadmin`), `status`/`pause`/`reload` fail with "access denied".
- [x] `pause 2` lets a blocked app run and a blocked site load; both are blocked again ~2 minutes later without any action, including across a service restart in between.

---

### M8: Production installer and uninstaller (≈1–2 days)

**Goal:** a repeatable, admin-only install for the real laptop.

**Tasks**

- [x] `installer/Install-HomeGuard.ps1 -ChildAccount <name> [-PolicyPath <file>]`:
  - [x] `#Requires -RunAsAdministrator`; abort otherwise.
  - [x] **Refuse to continue if `-ChildAccount` is a member of Administrators** (risk table in the overview). Also warn if the current user is the child account.
    - *As built:* `-ChildAccount` takes one or more names. Each must resolve to a **local user** (groups and domain or cloud accounts are refused; Microsoft-account sign-ins on a home PC are local accounts). Administrators membership is read through ADSI, including local groups nested in Administrators. The "signed in as the child" warning compares the console user (`Win32_ComputerSystem.UserName`), because the elevated installer itself runs with the admin's token.
  - [x] Validate the initial policy with `homeguard validate-policy` before installing anything.
    - *As built:* uses the package's own `homeguard.exe`. The first install requires `-PolicyPath`; an upgrade without it validates the installed policy and only warns if it is invalid (the service keeps the last-known-good copy).
  - [x] Install binaries, data folder ACLs, initial policy, Event Log source, service with recovery actions, `PATH` entry (reusing the M2 dev scripts' logic).
    - *As built:* the steps live in `installer/HomeGuard.Setup.psm1`, used by both the production and the dev scripts. Installed files are unblocked (no internet-zone mark). An existing service is re-pointed with `sc.exe config` (path, automatic start, LocalSystem). The uninstaller and the module are copied to `%ProgramFiles%\HomeGuard`, so uninstalling does not need the package.
  - [x] Start the service and wait until `homeguard status` reports the policy loaded.
    - *As built:* polls the new `homeguard status --json` for up to 60 s until `policy.json` is in force without errors at the expected `policyVersion`.
  - [x] Print a post-install checklist (the manual hardening from overview section 3.3: BIOS/UEFI password, USB boot off, BitLocker/device encryption).
  - [x] Idempotent: running it again upgrades in place (stop service → replace binaries → start).
    - *As built:* if a step fails after the service was stopped, the installer starts it again before reporting the error.
- [x] `installer/Uninstall-HomeGuard.ps1`: stop and delete the service; remove the hosts section and flush DNS; restore browser policy values from `state.json`; remove the `PATH` entry; keep `%ProgramData%\HomeGuard\` unless `-RemoveData` is given.
  - *As built:* asks for confirmation (type `uninstall`; `-Force` skips it). Runs `cleanup` before deleting anything; if cleanup fails it stops there, so running it again retries. `-RemoveData` also removes the Event Log source. Ends by checking that no service and no hosts section remain.
- [x] A short `docs/install.md` with the exact commands.
- [x] *As built:* `installer/Build-Package.ps1` runs the unit tests, publishes both executables and lays out `artifacts\HomeGuard-<version>\` (`bin\`, the scripts, the module, `install.md`; `-Zip` for one file). It refuses to package unexpected files or settings with `DryRun` or `AllowConsoleEnforcement` on.

**Exit criteria (in the VM; run the M8 checklist in `installer/dev/README.md`)**

- [x] From `baseline-clean`: install → verify → uninstall leaves no service, no hosts section, no HomeGuard browser policies.
- [x] The installer refuses to run non-elevated, and refuses when the child account is an admin.
- [x] Re-running the installer on an installed system upgrades without losing the policy.

---

### M9: Acceptance testing in the VM, then deployment (≈1–2 days)

**Goal:** prove every "Done when" criterion of phase 1, then install on the real laptop.

**Acceptance matrix** (run from `baseline-clean`, logged in as `kid` unless stated)

| Overview "Done when" criterion | Test procedure | Pass |
|---|---|---|
| A blocked app is closed within about a second, even after renaming the exe | Launch each D1 app, then a renamed copy; compare launch and kill timestamps in the log | [ ] |
| A blocked domain fails in Chrome, Edge and Firefox, DoH confirmed disabled | Load each D1 domain (+ `www.` and listed subdomains) in each browser; check the policy pages | [ ] |
| Rules persist across reboots and apply with no network | Disconnect the VM's network adapter, reboot, repeat both tests above | [ ] |
| The standard account cannot stop the service, edit the policy or edit `hosts` | As `kid`: `sc stop HomeGuard`, open `%ProgramData%\HomeGuard\policy.json`, save `hosts` in Notepad; all denied | [ ] |
| A malformed policy is rejected and the previous one kept | As `hgadmin`, save a broken `policy.json`; `homeguard status` shows the error and the old version, blocking continues | [ ] |
| *Added:* admin is never locked out | As `hgadmin` elevated, run a blocked app and `homeguard pause 5` | [ ] |
| *Added:* clean uninstall | Run the uninstaller, verify nothing remains | [ ] |

**Deployment tasks**

- [ ] Do the manual hardening on the real laptop first (overview section 3.3): create the admin account, switch the child to Standard user, BIOS/UEFI password, disable USB boot, enable device encryption.
- [ ] Install with the production installer and the D1 policy.
- [ ] Re-run the acceptance matrix on the laptop (short form: one app, one domain per browser, one reboot).
- [ ] Watch the logs for a week for false positives and unexpected blocks; tune rules.

**Exit criteria**

- [ ] All rows in the acceptance matrix pass in the VM and the short form passes on the laptop.
- [ ] Phase 1 is complete; update the overview's phase 1 checklist.

---

### M10 *(optional)*: Helper app with "blocked" toasts (≈1–2 days)

**Goal:** the child sees *why* an app closed, instead of it silently disappearing.

**Tasks**

- [ ] `HomeGuard.Helper`: a small WinForms (or WPF) tray app with no window, started for every user via `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run`.
- [ ] A second, **read-only notification** named pipe from the service that any interactive user can connect to; the service publishes "app X blocked" / "site X blocked" messages to the session they happened in.
- [ ] Show Windows toast notifications (`Microsoft.Toolkit.Uwp.Notifications` / Windows App SDK notifications, or a simple tray balloon to start).
- [ ] The helper is not security-critical: if it is killed, enforcement is unaffected (verify).

**Exit criteria**

- [ ] As `kid`, launching a blocked app shows a toast naming the rule label; killing the helper does not affect blocking.

---

## 4. Working practices for the MVP

- **Commit per task, tag per milestone** (`mvp-m0`, `mvp-m1`, ...), and update the progress tracker in the same commit that finishes a milestone.
- **Test levels:** Core unit tests run on every build on the host. Tests tagged `[Trait("Category", "Integration")]` need admin or real Windows state and run only in the VM.
- **VM dev loop:** `Publish.ps1` on the host → shared folder → `Install-Dev.ps1` in the VM as `hgadmin` → test as `kid` → revert to `baseline-clean` when the machine gets messy.
- **Safety while developing:** in the VM, `hgadmin` can always stop the service (`Stop-Service HomeGuard`) before the CLI exists; on the host, only ever run with `DryRun=true`.
- **Keep phase 2 in mind, but don't build it:** raw-byte policy loading (M1), shared `testdata/` fixtures (M1) and a structured status object (M7) are the only phase-2-ready choices needed now. Signing, sync, heartbeat and the hub are explicitly deferred.

## 5. Phase 1 risks specific to the build

| Risk | Mitigation in this plan |
|---|---|
| A bad rule kills something critical | Protected-process list (M3), admin exemption (D2), validator rejects such rules (M1), `pause` (M7), VM snapshots |
| WMI events are dropped or the watcher dies | Periodic sweep and automatic watcher reconnection (M4) |
| Hashing / signature checks slow down every process start | Only computed when a rule needs them, cached by file identity (M3) |
| `hosts` edits corrupt user content or the file is locked | Pure merger with fixtures, atomic replace, retry with backoff (M5) |
| Browsers keep cached DNS or open connections after a block | Documented in test procedures; accepted for the MVP |
| Defender reacts to `hosts` changes | Noted during M5 testing; affected domains recorded |
| Service accidentally run for real on the dev machine | `DryRun` setting and the "VM only" rule (section 1.1) |
