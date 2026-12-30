# Atlasum

Atlasum is a local-first application for inventorying, analyzing, and safely organizing large file collections. It is built with C#/.NET and stores scan history and catalog metadata locally in SQLite. Scanning is read-only; file changes require a separate, validated operation plan and explicit confirmation.

## Current status

Atlasum provides local-first scanning, catalog management, operation plans with undo, a local Web host (`Atlasum.Web`) with `/drive` (read-only Google Drive metadata) and `/vaults` (local encrypted Vault management, M1 media intake, and M2 local preview), a diagnostic Console host (`Atlasum.Console`), and a shared Razor UI (`Atlasum.Presentation`) consumed by both `Atlasum.Web` and `Atlasum.Maui`.

Vault V3 completed the security-design gate, V4 provides a local encrypted library (`Atlasum.Vault`), V5 adds controlled host integration, and M0–M8 add local media intake, preview, encrypted cloud blob adapters, and sync orchestration previews. `Atlasum.Vault` and `Atlasum.SecureSync` remain **technical / design previews** — do not use them with real sensitive data until native Windows/Android runtime smoke tests and independent protocol reviews are complete.

This status is evidence-based and distinguishes successful builds from platform runtime tests:

| Area | Status | Latest evidence |
| --- | --- | --- |
| Core tests | PASS | 22/22 on 2026-12-30 (`DOTNET_ROLL_FORWARD=Major`) |
| Integration tests | PASS / NOT RUN | 117 passed; 1 Windows-only test skipped on 2026-12-30 (`DOTNET_ROLL_FORWARD=Major`) |
| Vault V4/V5/M0/M1 tests | PASS | 54/54 on 2026-12-30 (`DOTNET_ROLL_FORWARD=Major`) |
| SecureSync V6 design-preview tests | PASS | 19/19 on 2026-12-30 (`DOTNET_ROLL_FORWARD=Major`) |
| Web tests | PASS | 10/10 on 2026-12-30 (`DOTNET_ROLL_FORWARD=Major`) |
| Full regression after task 6 | PASS / NOT RUN | 220 passed; 1 Windows-only test skipped across five projects on 2026-12-30 |
| Windows validation gate | BLOCKED / NOT RUN | Gate execution unavailable: this Linux host has neither `powershell` nor `pwsh`; native Windows CI is pending |
| Vault NuGet technical preview | PASS | Local `.nupkg` packed without warnings and passed a fresh-package consumer smoke |
| Web and Console Release builds | PASS | Web: 71 warnings/0 errors; Console: 3 warnings/0 errors on 2026-12-30 (Linux, .NET SDK 11.0.101) |
| M1 Web intake smoke | PASS | Create/open/import/lock/reopen with synthetic mislabeled JPEG; 0 console errors |
| Published Web health check | PASS | `GET /health` returned HTTP 200 and `Healthy` |
| Full solution build on Linux | BLOCKED | The solution includes the Windows MAUI target and Windows XAML tooling |
| Windows MAUI build and smoke test | BLOCKED / NOT RUN | Linux cannot execute the Windows XAML compiler; no Windows host was available |
| Android MAUI build and smoke test | BLOCKED / NOT RUN | Android SDK, `adb`, emulator, and device were unavailable; the SDK build stopped with `XA5300` |

Do not treat the Linux build results as proof that Windows or Android runs correctly. Close the V2 product gate only after the Windows and Android smoke scenarios in [the V2 validation report](docs/security/VAULT_V2_BOUNDARY.md) have passed and their evidence has been recorded. The [project roadmap](docs/roadmap/MASTER_ROADMAP.md) describes the broader milestones.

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
| `Atlasum.Infrastructure.GoogleDrive` | Isolated Google Drive read-only metadata OAuth/API and encrypted blob adapter |
| `Atlasum.Infrastructure.OneDrive` | Isolated OneDrive encrypted blob adapter |
| `Atlasum.Infrastructure.AzureBlob` | Isolated Azure Blob encrypted blob adapter |
| `Atlasum.Infrastructure.S3` | Isolated AWS S3 encrypted blob adapter |
| `Atlasum.Vault` | Optional local encrypted Vault library (technical preview) |
| `Atlasum.Infrastructure.Vault` | Isolated Vault host adapter used by Console, Web and MAUI |
| `Atlasum.SecureSync` | V6 transport-neutral E2EE protocol design preview for synthetic testing |

The application is local-first. The Web host listens on localhost; Linux is supported through Web and Console, not a native MAUI target. Windows and Android have platform-specific folder access and require native validation.

## Build and test

The projects target `net10.0`; install a compatible .NET SDK before building.

Run the focused automated suites:

```bash
dotnet test tests/Atlasum.Core.Tests/Atlasum.Core.Tests.csproj
dotnet test tests/Atlasum.IntegrationTests/Atlasum.IntegrationTests.csproj
dotnet test tests/Atlasum.Vault.Tests/Atlasum.Vault.Tests.csproj
dotnet test tests/Atlasum.SecureSync.Tests/Atlasum.SecureSync.Tests.csproj
dotnet test tests/Atlasum.Web.Tests/Atlasum.Web.Tests.csproj
```

Build the Web and Console Release targets:

```bash
dotnet build src/Atlasum.Web/Atlasum.Web.csproj -c Release
dotnet build src/Atlasum.Console/Atlasum.Console.csproj -c Release
dotnet pack src/Atlasum.Vault/Atlasum.Vault.csproj -c Release
```

Preview a Vault from Console:

```bash
dotnet run --project src/Atlasum.Console -- vault preview <vault-path>
```

The password is read interactively without echo. The session is locked before the command exits.

Run the local Web host:

```bash
dotnet run --project src/Atlasum.Web/Atlasum.Web.csproj
```

Run tests or the Web host in Docker (Linux container; does not replace native Windows/Android MAUI runtime smoke tests):

```bash
# Run all non-MAUI automated test suites inside the SDK container
docker build --target test -t atlasum-test .

# Build and run Atlasum.Web bound strictly to host loopback
docker build --target web -t atlasum-web .
docker run --rm -p 127.0.0.1:5278:5278 -v atlasum-data:/data atlasum-web
```

Inside the container, `Atlasum__Web__BindAnyInterface=true` enables Kestrel to accept forwarded connections from the container bridge; outside Docker, `Atlasum.Web` binds to `localhost` by default. Always publish the port with `127.0.0.1:5278:5278`.

## Google Drive read-only UI

The local Web host now includes `/drive` for metadata-only Google Drive browsing. OAuth uses PKCE and the `drive.metadata.readonly` scope; file content is not downloaded and Atlasum cannot upload or modify Drive files. Access tokens are process-local and are cleared on disconnect or restart.

Google OAuth credentials are local secrets. See [docs/reference/GOOGLE_DRIVE_READONLY.md](docs/reference/GOOGLE_DRIVE_READONLY.md) for the Google Cloud Console setup, User Secrets commands, callback URI, validation and limitations.

## Local Vaults

The local Web host also provides `/vaults` for creating, opening, backing up, recovering, and locking local `.vault` files. Vault lifecycle is independent from Google Drive. Passwords and recovery tokens are handled only by the Web host and `Atlasum.Infrastructure.Vault`, not by shared `Application` or `Presentation`.

The Web host stores Vaults under `<LocalApplicationData>/Atlasum/Vaults` by default. Set `Atlasum:Vault:Directory` to choose another directory; Docker configures `/data/vaults` inside the persistent `/data` volume.

M1 adds explicit local intake for JPEG, PNG, WebP, PDF, MP4 and WebM. The
binary signature, declared size, hash and atomic generation are validated before
media becomes visible. Web and MAUI use host-owned pickers and never delete or
rewrite the original. The local V1 intake limit is 16 MiB until chunked Vault
persistence is designed; the M0 64 MiB stream contract remains unchanged.

See [docs/reference/LOCAL_VAULT_UI.md](docs/reference/LOCAL_VAULT_UI.md) for lifecycle, storage paths, session expiry, tests, and platform limitations.

The Web health endpoint is available at `http://localhost:5278/health`.

The latest recorded test run used .NET SDK 11.0.101 on Ubuntu 24.04 while targeting `net10.0`. That environment required `DOTNET_ROLL_FORWARD=Major` to run the .NET 10 test assemblies. The exact commands, build results, platform blockers, and required host smoke scenarios are in [docs/security/VAULT_V2_BOUNDARY.md](docs/security/VAULT_V2_BOUNDARY.md).

## Local database backup and recovery

The Console provides backup, verification, and confirmed restore commands:

```text
atlasum [--database <active-db>] database backup <output-db>
atlasum database verify <backup-db>
atlasum [--database <active-db>] database restore <backup-db> --confirm
```

The catalog database backup is not encrypted and is not a Vault backup. Close all Atlasum hosts using the active database before restoring it.

## Vault boundary

Vault V3 defined the security model, V4 implements the local BouncyCastle Argon2id/AES-GCM library, V5 adds controlled read-only host integration, and M1 adds local media intake. `Application` never accepts password, key, secret, or physical Vault path. The package and integration remain technical previews: do not use them with real sensitive data until the required Windows/Android runtime evidence is complete. M2 preview and V6 synchronization remain separate gates.

V6 `Atlasum.SecureSync` is a transport-neutral design preview with synthetic device pairing, encrypted resumable chunks, idempotency and conflict tests. It is not a backend, mobile application, or production synchronization service; see [the V6 design report](docs/security/VAULT_V6_SECURE_SYNC_DESIGN.md).

See [the V4 implementation report](docs/security/VAULT_V4_IMPLEMENTATION.md) for validation evidence, package limitations, recovery semantics, and release conditions.
