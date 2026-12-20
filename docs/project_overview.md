# HomeGuard (working title): Windows Parental Control

*Project plan, v1.1 (December 2026)*

*Changes in v1.1: the hub is now Node.js with TypeScript; policies are signed with ECDSA P-256 over the raw bytes; a JSON Schema is the shared contract between hub and client; a polling strategy was added.*

## 1. Overview

HomeGuard is a self-built parental control tool for a single Windows laptop used by my child. It runs entirely under my control: no third-party accounts, no dependence on a specific browser, and no cloud service beyond what I host myself.

**Why not Microsoft Family Safety?** It forces the use of Edge for web filtering. HomeGuard filters across all browsers.

### Goals

- Block selected applications and websites reliably on the child's laptop, regardless of browser.
- Keep enforcement local, so rules still apply when the laptop is offline or away from home.
- Let me manage policies remotely (from home or away) through a server I host.
- Later, add screen time management.

### Non-goals / out of scope

| Out of scope | Reason |
|---|---|
| VPN, proxy, Tor and DNS-tunnel bypasses | The child lacks the skills for now. Revisit if that changes. |
| Safe Mode, USB boot and BIOS-level tampering | Mitigated by manual hardening (see section 3.3), not by code. |
| HTTPS interception (MITM proxy) | High complexity and security risk for little gain. |
| URL or path-level blocking (e.g. one YouTube video) | DNS-level filtering blocks whole domains only. |
| Remote desktop control of the laptop | A separate tool (Quick Assist, RustDesk) if ever needed. |
| Keylogging, screenshots, message monitoring | Not wanted. The goal is limits, not surveillance. |
| Non-Windows platforms; multiple children | Possible future work. |

## 2. Scope by phase (summary)

| Phase | Theme | Headline features |
|---|---|---|
| **1 (MVP)** | Local filtering | Application blocking and website blocking, enforced by a Windows service configured from a local file |
| **2** | Remote management | Public REST API behind Cloudflare Tunnel, admin UI over Tailscale, auto-sync, heartbeat, signed policies |
| **3** | Screen time | Daily limits, allowed hours, warnings, lock at limit, "request more time" |
| **4** | Polish and hardening | Local DNS resolver with wildcards, usage reports, alerts, MSI installer, signed auto-update |

## 3. Architecture

### 3.1 Target architecture (end state)

```
   CHILD'S LAPTOP (Windows Home, Standard user)            HOME SERVER (my PC)
  +--------------------------------------------+        +-----------------------------+
  |  HomeGuard.Service  (SYSTEM, auto-start)   |        |  HomeGuard.Hub (Node + TS)  |
  |   - Policy store (cached, signed)          | HTTPS  |   - Device API  /api/device |
  |   - App blocker (process watcher)          +------->|   - Admin UI + Admin API    |
  |   - Web blocker (hosts + browser policy)   | (pull) |   - SQLite                  |
  |   - Sync client  (boot + every N min)      |        |   - Policy signing key      |
  |   - Screen-time engine (phase 3)           |        +--------------+--------------+
  |                                            |                       |
  |  HomeGuard.Helper (user session, tray)     |        cloudflared tunnel (outbound only)
  |   - Toasts, warnings, lock screen          |        exposes ONLY /api/device/*
  +--------------------------------------------+                       |
                                                              Internet / Cloudflare
   MY PHONE / MY PC --- Tailscale ---> Admin UI (never publicly exposed)
```

**Key design principles**

1. **Enforcement is local.** The service applies the last cached policy at all times. Network loss or a disconnected tunnel never disables rules.
2. **Pull, not push.** The client polls the hub over outbound HTTPS, so there is no inbound connectivity to the laptop.
3. **Small public surface.** Only the device endpoints are reachable from the internet. The admin UI is reachable only through Tailscale on my own devices.
4. **Signed policies.** The hub signs every policy. The client verifies the signature with an embedded public key and rejects anything unsigned or tampered with. The signature covers the exact bytes sent, so no JSON canonicalization is needed across languages.
5. **One contract, two implementations.** The hub (TypeScript) and the client (C#) share a JSON Schema and test fixtures, so they cannot silently drift apart.
6. **Fail safe.** If a new policy is invalid or fails verification, keep the previous one and report the error.

### 3.2 Components

**HomeGuard.Service (Windows service, C#, runs as SYSTEM)**

- *Policy store:* loads the policy from `%ProgramData%\HomeGuard\` (ACL: SYSTEM and Administrators only).
- *App blocker:* subscribes to process-start events (WMI `Win32_ProcessStartTrace`, with ETW as a possible upgrade) and terminates blocked processes. Rules can match on:
  - original filename from the version info, so renaming the exe doesn't help
  - SHA-256 hash
  - code-signing publisher
  - package family name (Microsoft Store apps)

  A safety list of protected system processes prevents a bad rule from locking the machine.
- *Web blocker:*
  - maintains a clearly delimited managed section in the `hosts` file, mapping blocked domains to `0.0.0.0` and `::`
  - expands each domain with `www.` and listed subdomains, because `hosts` has no wildcards
  - flushes the DNS cache after changes
  - re-applies the section if it is altered
  - sets browser registry policies to disable built-in encrypted DNS (DoH), which would otherwise skip the `hosts` file (Chrome and Edge via registry policy, Firefox via `policies.json`)
- *Sync client (phase 2):* fetches the policy using the strategy in section 3.6, verifies the signature (section 3.7), caches the policy and sends a heartbeat.
- *Screen-time engine (phase 3):* tracks active session time and enforces limits and allowed hours.

**HomeGuard.Helper (C#, user session)**: a small tray or notification process that shows "blocked" toasts, time warnings and the lock overlay. It is not security-critical: if he kills it, the service keeps enforcing.

**HomeGuard.Hub (phase 2, home server, Node.js + TypeScript)**: an HTTP API plus an admin web UI, storing policies, devices and reports in SQLite. It runs as a background service on the home server and restarts on boot.

**HomeGuard.Cli (C#, admin tool)**: run from the admin account for local configuration and troubleshooting. Commands include `status`, `apply`, `pause` (a break-glass switch that disables enforcement for a set time) and `reload`.

### 3.3 Required environment and manual hardening

These are one-time setup tasks, not code, but the whole design depends on them:

- [ ] Create a **separate admin account** with a password only I know.
- [ ] Switch the child's account to **Standard user**. This is the most important protection.
- [ ] Install the service from the admin account, with automatic restart on failure.
- [ ] Set a **BIOS/UEFI password** and disable USB boot. Enable **BitLocker** or device encryption if available.
- [ ] Windows **Home** has no Group Policy or AppLocker, so the design uses registry policies and its own enforcement.

### 3.4 Policy format (draft)

```json
{
  "schemaVersion": 1,
  "policyVersion": 12,
  "updatedAtUtc": "2026-12-19T10:00:00Z",
  "apps": {
    "blocked": [
      {
        "label": "Example Game",
        "match": {
          "originalFileName": "examplegame.exe",
          "sha256": null,
          "publisher": null,
          "packageFamilyName": null
        }
      }
    ]
  },
  "web": {
    "blockedDomains": [
      { "domain": "example.com", "includeWww": true, "subdomains": ["m", "cdn"] }
    ]
  },
  "screenTime": null
}
```

A rule matches a process when all of its specified fields match. A process is blocked if any rule matches.

The signature is **not** part of the JSON. It is a detached signature over the exact policy bytes (see section 3.7). In phase 1 the file is edited locally and no signature is required. In phase 2 verification becomes mandatory for any policy received from the hub.

### 3.5 Device API (phase 2 draft)

| Endpoint | Purpose |
|---|---|
| `POST /api/device/enroll` | One-time enrollment with a single-use code. Returns the device token. |
| `GET /api/device/policy` | Returns the exact signed policy bytes as the body and the base64 signature in the `X-HomeGuard-Signature` header. Supports `ETag` and `If-None-Match`. |
| `POST /api/device/heartbeat` | Client version, applied policy version, status and last error. |
| `POST /api/device/logs` | Uploads logs when requested by the hub. |
| `POST /api/device/usage` | Usage reports (phase 3). |

Cloudflare Tunnel ingress is restricted to `/api/device/*`. The admin UI and admin API listen only on the Tailscale interface of the server. The device API uses per-device bearer tokens, rate limiting and request size limits.

### 3.6 Sync and polling strategy

Fetching an unchanged policy is a conditional request. The server replies `304 Not Modified` with a few hundred bytes, so the cost to the laptop is negligible even at short intervals.

| Situation | Behavior |
|---|---|
| Normal | Poll every **5 minutes** with ±15% random jitter. |
| Event triggers | Also sync at service start, on network change, on resume from sleep and on session unlock. |
| Pending "request more time" (phase 3) | Poll every **15 to 30 seconds** for up to about 5 minutes, then return to normal. |
| Errors | Exponential backoff up to about 30 minutes. |
| Floor | Never poll more often than every 15 seconds. |

Implementation notes:

- Reuse a single `HttpClient` for the life of the service, so connections are not opened from scratch each time.
- Use normal timers, never wake timers. The laptop is allowed to sleep, and it syncs on resume.
- Send the heartbeat on the normal interval only, not during fast polling.
- Long-polling and WebSockets are deliberately not used. Adaptive polling covers the one case where speed matters.

### 3.7 Signing and the shared contract

**Signing**

- **Algorithm:** ECDSA P-256 with SHA-256. Both Node.js `crypto` and .NET support it natively. In Node, pass `dsaEncoding: 'ieee-p1363'` when signing, so the signature format matches what .NET expects.
- **Raw-byte signing:** the hub stores each policy as a JSON string, signs those exact bytes and serves the same bytes. The client verifies the signature over the received bytes *before* parsing them. Because nothing is re-serialized, there is no canonical-JSON problem between languages.
- **Rollback protection:** `policyVersion` must increase. The client rejects a policy whose version is lower than the one it already applied.
- **Keys:** the private key lives only on the hub, in a file with restricted permissions. The public key is embedded in the client build. The client can embed two public keys (current and next) to allow rotation.

**Shared contract**

- `schema/policy.schema.json` is the single source of truth for the policy format.
- The hub validates against it before signing. The client validates it after verifying the signature.
- TypeScript types and C# types are generated from the schema where practical.
- `testdata/` holds shared fixtures: sample policies, a test key pair, valid signatures and tampered or invalid cases. The hub tests (Vitest) and client tests (xUnit) both run against them.

## 4. Tech stack

| Layer | Choice | Notes |
|---|---|---|
| Client language and runtime | **C# on .NET (current LTS)** | The best fit for Windows services, WMI and registry. Used for the service, helper and CLI only. |
| Client service | .NET Worker Service hosted as a Windows Service | Supports automatic recovery settings. |
| Helper UI | WPF or WinForms tray app | Minimal. Toasts and a lock overlay. |
| Hub runtime | **Node.js (current LTS) with TypeScript** | TypeScript, not plain JS, because policy handling is where type errors cause real bugs. |
| Hub API | Fastify or Hono | Rate limiting and security headers via plugins or middleware. |
| Hub admin UI | A small React app, or server-rendered pages | Keep it simple. Served only on the Tailscale interface. |
| Validation | JSON Schema (Ajv on the hub, a .NET schema validator on the client) | Shared contract, see section 3.7. |
| Database | SQLite (`better-sqlite3` or Node's built-in SQLite) | Enough for one household. |
| Signing | ECDSA P-256 over raw bytes | Private key on the hub, public key embedded in the client. |
| Hub hosting | NSSM, pm2 or Docker | Needed to run Node as a background service on the home server. |
| Transport | HTTPS through **Cloudflare Tunnel** (`cloudflared`) | Outbound-only from home. Needs a domain on Cloudflare. |
| Admin access | **Tailscale** on the server and my phone only | Not installed on the child's laptop. |
| Installer | PowerShell script (MVP), then MSI (WiX) | |
| Logging | Serilog (client) to file and Windows Event Log, a structured logger such as pino (hub) | |
| Tests | xUnit (client), Vitest (hub), Windows VM for integration testing | Shared fixtures run on both sides. |

**Suggested repository layout**

```
HomeGuard/
  schema/                  # JSON Schema: the shared policy contract
  testdata/                # shared fixtures: policies, test keys, signatures
  client/                  # C# solution
    HomeGuard.Core/        # policy models, matching, verification
    HomeGuard.Service/     # Windows service
    HomeGuard.Helper/      # tray/notification app
    HomeGuard.Cli/         # admin tool
  hub/                     # phase 2: Node.js + TypeScript API and admin UI
  tests/
  docs/
  installer/
```

## 5. Phase plan

Effort figures are rough estimates for part-time work.

### Phase 1: MVP, local application and web filtering (about 1 to 2 weeks)

Policies live in a local JSON file edited from the admin account. There is no hub yet.

**Features**

- [ ] Repository scaffolding, JSON Schema for the policy, C# policy model and loading with validation
- [ ] Windows service skeleton: installs, auto-starts, recovers on failure, logs
- [ ] Policy file in `%ProgramData%\HomeGuard\` with locked-down ACL and a file watcher that reloads on change
- [ ] **App blocking**
  - [ ] Process-start monitoring
  - [ ] Matching by original filename, hash, publisher and package family name
  - [ ] Termination of blocked processes
  - [ ] Safety list of protected system processes
  - [ ] Logging of every block
- [ ] **Web blocking**
  - [ ] Managed `hosts` section with `www.` and subdomain expansion
  - [ ] DNS cache flush
  - [ ] Automatic re-apply if the file is altered
  - [ ] Browser policies that disable DoH (Chrome, Edge, Firefox)
- [ ] Admin CLI: `status`, `reload`, `pause <minutes>`, `validate-policy`
- [ ] PowerShell installer and uninstaller (admin only)
- [ ] Optional: toast notification when something is blocked (helper app)

**Done when**

- A blocked app is closed within about a second of launching, even after renaming the executable.
- A blocked domain fails to load in Chrome, Edge and Firefox, with DoH settings confirmed disabled.
- Rules persist across reboots and still apply with no network.
- The standard account cannot stop the service, edit the policy file or edit the `hosts` file.
- A malformed policy file is rejected and the previous policy is kept.

### Phase 2: Remote management (about 2 to 3 weeks)

**Features**

- [ ] `HomeGuard.Hub` in Node.js and TypeScript: SQLite storage, policy editor, device list and admin UI
- [ ] Hub runs as a background service (NSSM, pm2 or Docker) and restarts on boot
- [ ] Policy versioning, schema validation, and ECDSA P-256 signing of the raw policy bytes in the hub
- [ ] Signature verification and rollback protection in the client
- [ ] Shared test fixtures in `testdata/`, run by both the hub and client test suites
- [ ] Device enrollment with a single-use code and per-device tokens (revocable)
- [ ] Device API (`/policy`, `/heartbeat`, `/logs`) with ETag caching, rate limiting and request limits
- [ ] Cloudflare Tunnel set up with ingress limited to `/api/device/*`
- [ ] Admin UI bound to the Tailscale interface only, with admin login
- [ ] Client sync following section 3.6: normal polling, event triggers, backoff, and the cached policy when offline
- [ ] Heartbeat with client version, applied policy version and last error
- [ ] "Not seen in N days" alert on the hub
- [ ] Remote diagnostics: the hub flags a log upload and the client sends it on the next sync

**Done when**

- A policy change made from my phone reaches the laptop within the sync interval, from any network.
- A tampered, unsigned or older-version policy is rejected by the client.
- The shared fixtures verify identically in the hub tests and the client tests.
- Revoking a device token stops its sync without affecting local enforcement.
- The admin UI is unreachable from the public internet.

### Phase 3: Screen time (about 1 to 2 weeks)

**Features**

- [ ] Active-session time tracking, counting only unlocked and active time
- [ ] Daily limits per weekday or weekend, and allowed time-of-day windows
- [ ] Usage counters persisted often, so a reboot doesn't reset the day
- [ ] Time calculated in UTC against a fixed home time zone, so time zone changes don't help
- [ ] Warnings at set thresholds (for example 10 and 1 minutes remaining)
- [ ] Lock the session at the limit, with a configurable grace period
- [ ] Extra time grants from the admin UI or CLI
- [ ] "Request more time" button in the helper, sending a request to the hub and switching the client to fast polling (section 3.6) until answered
- [ ] Usage reporting to the hub

**Done when**

- The session locks at the limit and stays locked outside allowed hours.
- Rebooting, sleeping or changing the time zone does not give extra time.
- An approved time request reaches the laptop within about 30 seconds.

### Phase 4: Polish and hardening (ongoing)

**Candidate features**

- [ ] Local DNS resolver with wildcard and subdomain matching, replacing the `hosts` approach
- [ ] Usage dashboards and weekly summaries
- [ ] Push notifications for alerts and time requests
- [ ] MSI installer and signed client auto-update
- [ ] Per-category domain lists and import of community blocklists
- [ ] Temporary allow rules (for example "allow this site for 1 hour")
- [ ] Revisit the out-of-scope items if the child's skills grow (VPN and proxy detection, Safe Mode protection)

## 6. Risks and open questions

| Risk or question | Mitigation |
|---|---|
| Child's account is still admin at deployment | Make the Standard-user switch a required step in the install checklist. The installer should refuse to finish if the current interactive user is an admin. |
| Bad rule blocks something critical | Protected-process safety list, the CLI `pause` command and a local last-known-good policy. |
| Hash-based rules go stale after app updates | Prefer original filename and publisher over hashes. Use hashes only for unsigned apps. |
| `hosts` can't match wildcards | Accept explicit subdomain lists for the MVP. The DNS resolver comes in phase 4. |
| Public endpoint is a new attack surface | Minimal endpoints, per-device tokens, signed policies, rate limits and Tailscale-only admin. |
| Hub and client drift apart (two languages) | JSON Schema as the single contract, raw-byte signing and shared test fixtures run by both test suites. |
| npm supply-chain risk on an internet-facing hub | Few dependencies, a committed lockfile, `npm audit` in the routine, and a pinned Node LTS version. |
| Signature format mismatch between Node and .NET | Use ECDSA P-256 with `ieee-p1363` encoding, and cover it with the shared fixtures from the start. |
| Home server or internet outage | Local enforcement continues. Consider hosting the API off-site later if downtime becomes a problem. |
| Browser updates change DoH policy names | Re-verify DoH settings after major browser updates. Add a periodic self-check. |
| Open question: which apps and sites to block first | Needed to build the initial policy and test cases. |
| Open question: domain name for the public API | Needed before phase 2. |

## 7. Next steps

1. Create the repository and structure (section 4), starting with the JSON Schema for the policy.
2. Draft the initial policy with the first apps and domains to block.
3. Build the service skeleton, then app blocking, then web blocking, in that order.
4. Set up a Windows Home VM with a Standard user for testing before touching the real laptop.
