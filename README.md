# HomeGuard

A self-built parental control tool for one Windows laptop: application and website blocking, enforced locally by a Windows service.

- Project plan: [docs/project_overview.md](docs/project_overview.md)
- Phase 1 (MVP) build plan and progress tracker: [docs/mvp_build_plan.md](docs/mvp_build_plan.md)

## Requirements

- Windows 10/11
- .NET SDK 10.0 (pinned by `global.json`)
- PowerShell 7

## Build and test

```powershell
dotnet build client/HomeGuard.slnx
dotnet test --solution client/HomeGuard.slnx

# Skip tests that need admin rights or a test VM
dotnet test --solution client/HomeGuard.slnx -- --filter-not-trait "Category=Integration"
```

Do not install or run the service on a development machine: it edits the `hosts` file, browser policies and closes processes. Use the test VM (see the build plan, section 1.4).

## Repository layout

| Path | Contents |
|---|---|
| `schema/` | JSON Schema for the policy, the shared contract |
| `testdata/` | Shared test fixtures |
| `client/` | C# solution: `HomeGuard.Core`, `HomeGuard.Service`, `HomeGuard.Cli` |
| `tests/` | xUnit test projects |
| `installer/` | Install and uninstall scripts |
| `docs/` | Plans and documentation |
| `Directory.Build.props`, `Directory.Packages.props` | Shared build settings and pinned NuGet versions for all projects |
