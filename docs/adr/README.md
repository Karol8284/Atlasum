# Architecture Decision Records (ADR)

This directory stores short, immutable records for significant architectural or security decisions in Atlasum.

## Index

| ADR | Decision | Status |
| --- | --- | --- |
| [0001](0001-encrypted-project-backup-and-auto-sync.md) | Encrypted project backup and opt-in auto-sync (V7–V8) | Accepted, partially superseded by 0002 and 0003 |
| [0002](0002-virtual-encrypted-drive-and-ide-workflow.md) | Separate profiles for code and documents; no custom file system before F6 | Proposed |
| [0003](0003-vault-storage-engine-two-track-and-crypto-agility.md) | restic and Cryptomator now, own engine later; `.vault` V1 frozen | Proposed |
| [0004](0004-sync-architecture-cloud-first-and-p2p.md) | Cloud as ciphertext storage first, Syncthing for P2P | Proposed |
| [0005](0005-plugin-and-external-app-ipc-contract.md) | Local IPC broker with per-client capabilities; MCP as a thin adapter | Proposed |
| [0006](0006-multi-disk-archive-6tb-8tb-strategy.md) | No own pooling; SQLite schema v2; staged hashing; batch plans | Proposed |
| [0007](0007-host-managed-storage-location-ux.md) | Host-owned location registry, safe deletion semantics and platform folder pickers | Proposed |

A `Proposed` record becomes binding only after the owner changes its status to `Accepted`.

Historical decisions made before `v7` remain documented in:
- [PROJECT_ROADMAP.md](../archive/PROJECT_ROADMAP.md)
- [VAULT_V3_SECURITY_DESIGN.md](../security/VAULT_V3_SECURITY_DESIGN.md)
- [VAULT_V6_SECURE_SYNC_DESIGN.md](../security/VAULT_V6_SECURE_SYNC_DESIGN.md)

## Naming

`NNNN-short-kebab-title.md` (for example: `0001-use-central-package-management.md`).

## Template

```markdown
# NNNN — Title

- **Status:** Proposed | Accepted | Superseded | Deprecated
- **Date:** YYYY-MM-DD

## Context
What problem or constraint motivates this decision?

## Decision
What exact choice are we making?

## Alternatives considered
1. Alternative A — pros/cons.
2. Alternative B — pros/cons.

## Consequences & risks
- Positive impacts.
- Negative trade-offs, operational cost, or migration risks.

## Review conditions
When should this decision be revisited?
```
