# Atlasum

Atlasum is a local-first application for inventorying, analyzing, and safely organizing large file collections. It is built with C#/.NET and stores scan history and catalog metadata locally in SQLite. Scanning is read-only; file changes require a separate, validated operation plan and explicit confirmation.

## Current status

Vault V3 completed the security-design gate, and Vault V4 now provides a local encrypted library as a **technical preview**. The package is not integrated with Web, Console, MAUI, or the catalog; that belongs to V5. The full product release gate remains open because Windows and Android MAUI runtime smoke tests have not been completed in their native environments.

This status is evidence-based and distinguishes successful builds from platform runtime tests:

| Area | Status | Latest evidence |
| --- | --- | --- |
| Core tests | PASS | 22/22 on 2026-12-23 |
| Integration tests | PASS | 57/57 on 2026-12-23 |
| Vault V4 tests | PASS | 13/13 on 2026-12-23 |
| Vault NuGet technical preview | PASS | Local `.nupkg` packed without warnings and passed a fresh-package consumer smoke |
| Web and Console Release builds | PASS | Both built with 0 warnings and 0 errors on 2026-12-23 |
| Published Web health check | PASS | `GET /health` returned HTTP 200 and `Healthy` |
| Full solution build on Linux | BLOCKED | The solution includes the Windows MAUI target and Windows XAML tooling |
| Windows MAUI build and smoke test | BLOCKED / NOT RUN | Linux cannot execute the Windows XAML compiler; no Windows host was available |
| Android MAUI build and smoke test | BLOCKED / NOT RUN | Android SDK, `adb`, emulator, and device were unavailable; the SDK build stopped with `XA5300` |

Do not treat the Linux build results as proof that Windows or Android runs correctly. Close the V2 product gate only after the Windows and Android smoke scenarios in [the V2 validation report](docs/VAULT_V2_BOUNDARY.md) have passed and their evidence has been recorded. The [project roadmap](docs/PROJECT_ROADMAP.md) describes the broader milestones.

## Hosts

| Project | Purpose |
| --- | --- |
| `Atlasum.Console` | Command-line interface for scanning, analysis, catalog maintenance, and automation |
| `Atlasum.Web` | Local browser host; the current Linux user interface |
| `Atlasum.Maui` | MAUI Blazor Hybrid host targeting Windows and Android |
| `Atlasum.Presentation` | Razor UI shared by Web and MAUI |
| `Atlasum.Core` | Core models, rules, and persistence contracts |
| `Atlasum.Application` | Use cases and application workflows |
| `Atlasum.Infrastructure` | SQLite and file-system adapters |
| `Atlasum.Vault` | Optional local encrypted Vault V4 library; no host integration yet |

The application is local-first. The Web host listens on localhost; Linux is supported through Web and Console, not a native MAUI target. Windows and Android have platform-specific folder access and require native validation.

## Build and test

The projects target `net10.0`; install a compatible .NET SDK before building.

Run the focused automated suites:

```bash
dotnet test tests/Atlasum.Core.Tests/Atlasum.Core.Tests.csproj
dotnet test tests/Atlasum.IntegrationTests/Atlasum.IntegrationTests.csproj
dotnet test tests/Atlasum.Vault.Tests/Atlasum.Vault.Tests.csproj
```

Build the Web and Console Release targets:

```bash
dotnet build src/Atlasum.Web/Atlasum.Web.csproj -c Release
dotnet build src/Atlasum.Console/Atlasum.Console.csproj -c Release
dotnet pack src/Atlasum.Vault/Atlasum.Vault.csproj -c Release
```

Run the local Web host:

```bash
dotnet run --project src/Atlasum.Web/Atlasum.Web.csproj
```

The Web health endpoint is available at `http://localhost:5278/health`.

The latest recorded test run used .NET SDK 11.0.101 on Ubuntu 24.04 while targeting `net10.0`. That environment required `DOTNET_ROLL_FORWARD=Major` to run the .NET 10 test assemblies. The exact commands, build results, platform blockers, and required host smoke scenarios are in [docs/VAULT_V2_BOUNDARY.md](docs/VAULT_V2_BOUNDARY.md).

## Local database backup and recovery

The Console provides backup, verification, and confirmed restore commands:

```text
atlasum [--database <active-db>] database backup <output-db>
atlasum database verify <backup-db>
atlasum [--database <active-db>] database restore <backup-db> --confirm
```

The catalog database backup is not encrypted and is not a Vault backup. Close all Atlasum hosts using the active database before restoring it.

## Vault boundary

Vault V3 defined the security model. Vault V4 implements a separate local library using BouncyCastle Argon2id/AES-GCM on synthetic data, but still does not integrate with product hosts or expose a Vault UI. The package is a technical preview: do not use it as a production Vault or with real sensitive data until the required Windows/Android runtime evidence is complete. V5 will define the controlled adapter and UI contract.

See [the V4 implementation report](docs/VAULT_V4_IMPLEMENTATION.md) for validation evidence, package limitations, recovery semantics, and release conditions.
