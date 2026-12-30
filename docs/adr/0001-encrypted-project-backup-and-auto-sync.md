# 0001 — Encrypted Project Backup, Restore and Opt-In Background Auto-Sync (V7–V8)

- **Status:** Accepted, partially superseded once [0002](0002-virtual-encrypted-drive-and-ide-workflow.md) and [0003](0003-vault-storage-engine-two-track-and-crypto-agility.md) are accepted
- **Date:** 2026-12-30

> **Annotation, 2026-12-30.** The original text below is unchanged.
>
> - Still valid: source folders stay ordinary local folders and are read-only for the backup pipeline.
> - Superseded by 0002: the blanket rejection of virtual drives. Documents may use Cryptomator through WinFsp; code stays on a BitLocker-protected disk.
> - Superseded by 0003: snapshots inside a single `.vault` file and reuse of the `M3`–`M7` cloud adapters.
> - The [audit](../architecture/AUDIT_2026-12-30.md) found that requirement 3 (verifiable 1:1 restore) is not met: findings F-01, F-02, F-03 and F-04.

## Context

The user maintains private local project folders (such as `C:\Private Space`) containing documents, notes, and subfolders intentionally excluded from GitHub. The requirements are:

1. Normal, fast local editing on a laptop using standard tools (VS Code, Git, Python, LaTeX, Office) without filesystem driver overhead.
2. End-to-end encrypted backup of selected local folders into designated Vault subfolders, synced to cloud object storage (Google Drive, OneDrive, Azure Blob, AWS S3) so data is not lost on disk failure.
3. Reliable, verifiable 1:1 restore on a clean machine using only the Vault password or recovery token.
4. Optional, opt-in background auto-backup in `V8` while a Vault is unlocked, without storing plaintext passwords on disk and without embedding AI or office editors in the Vault core.

## Decision

1. **Adopt the "Local Working Folder + Encrypted Snapshot / Cloud Backup / Restore" model** for `V7`:
   - Source folders on disk remain standard local folders and are always read **read-only** by the backup pipeline.
   - Each Vault stores encrypted folder-mapping profiles (`source folder -> target Vault logical prefix`, exclusion rules, target cloud provider).
   - Snapshots store arbitrary project files with normalized `LogicalPath`, SHA-256 content hashes, and atomic batch commits.
   - Cloud providers receive ciphertext packages and minimal technical metadata only (reusing existing `M3`–`M7` adapters).
2. **Defer opt-in background auto-backup to `V8`:**
   - Disabled by default; enabled explicitly per Vault/mapping in Vault settings.
   - Runs **only while the Vault is unlocked** in memory (fail-closed when locked).
   - Requires debounce (15–30 s), temporary-file filtering, versioned snapshot retention (protection against accidental deletion/ransomware), offline queue with backoff, and dual change detection (`FileSystemWatcher` on native hosts + lightweight polling fallback for Docker/mounted volumes).
3. **Explicitly reject for `V7`–`V8`:**
   - Kernel-mode virtual drives (`WinFsp` / `Dokany`) and `WebDAV` mounting (high OS/driver complexity, incompatible with Android and Docker, breaks single-file Vault atomicity, leaks decrypted files to `%TEMP%` and OS indexers).
   - Embedding AI models or document editors inside `Atlasum.Vault`.

## Alternatives considered

1. **Virtual encrypted drive (`WinFsp` / `FUSE` / `WebDAV`)** — convenient for direct editing in arbitrary apps, but requires kernel drivers on Windows, lacks Android/Docker support, requires random-access chunked filesystem rewrite, and exposes decrypted data to all user processes and OS caches.
2. **In-browser editors only** — safe against temp-file leaks, but cannot replace VS Code, Git, LaTeX, or desktop workflows for full project folders.

## Consequences & risks

- **Positive:** Preserves Vault security boundary, works identically across local Windows/Linux/Docker, leverages existing `Atlasum.Vault` and `M3`–`M7` cloud adapters, and enables deterministic `backup -> restore -> SHA-256` verification.
- **Risks:**
  - Single-file `.vault` full rewrite becomes slow on large project folders until chunked/deduplicated storage is introduced; `V7.1` must enforce clear size/count limits and batch commits.
  - Users must not treat preview builds as the sole copy of irreplaceable data until full restore and corruption-recovery tests pass on realistic datasets.

## Review conditions

Revisit this decision if:
- Project backup sizes routinely exceed single-file Vault practical limits (triggering a dedicated chunked storage ADR before `V8`), or
- Native desktop requirements later justify an optional single-file checkout/re-import helper outside the Vault core.
