# Architecture Decision Records (ADR)

This directory stores short, immutable records for significant architectural or security decisions in Atlasum.

Historical decisions made before `v7` remain documented in:
- [PROJECT_ROADMAP.md](../PROJECT_ROADMAP.md)
- [VAULT_V3_SECURITY_DESIGN.md](../VAULT_V3_SECURITY_DESIGN.md)
- [VAULT_V6_SECURE_SYNC_DESIGN.md](../VAULT_V6_SECURE_SYNC_DESIGN.md)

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
