# Atlasum.Vault

`Atlasum.Vault` is the local, single-device Vault library delivered by Atlasum V4. This package is a **technical preview** for synthetic testing and library consumers; it does not add Vault UI or integrate encrypted content with Atlasum Web, Console, MAUI, or the catalog.

## Public contract

```text
Create -> GetStatus -> Backup
Open -> Read / Write / VerifyIntegrity -> Lock
Recover -> replacement password and recovery token
```

Create a vault:

```csharp
using Atlasum.Vault;

using var creation = VaultStore.Create(
    "/approved/location/atlasum.vault",
    "a-long-password-with-at-least-12-distinct-chars!".AsMemory());

var recoveryToken = creation.GetRecoveryToken();
```

Store the recovery token independently. It is not encrypted and is a bearer capability equivalent to a second route into the Vault; the library does not persist the returned token.

Open, write, verify, and lock:

```csharp
using var session = VaultStore.Open("/approved/location/atlasum.vault", password.AsMemory());
session.Write("synthetic-entry", "synthetic data"u8.ToArray());
var content = session.Read("synthetic-entry");
var verification = session.VerifyIntegrity();
session.Backup("/approved/location/backup.vault");
session.Lock();
```

## M0 media contract

M0 adds a provider-neutral contract before local file intake or preview implementation:

- authenticated `MediaObject` and `MediaManifest` metadata in the encrypted Vault payload,
- a fixed allow-list for JPEG, PNG, WebP, PDF, MP4 and WebM,
- bounded signature validation that checks binary content rather than an extension,
- explicit object, chunk, signature-probe and stream-lease limits,
- read-only forward streams exposed through `IVaultMediaStreamProvider` and
  `MediaStreamLease`,
- explicit locked, unsupported, mismatch, corrupted, unavailable, size, chunk,
  cancellation and timeout failure states.

The default V1-compatible limits are 64 MiB per object, 1 MiB per chunk, 64 chunks,
a 4 KiB signature probe and a 5-minute stream lease. A lease rejects oversized reads
before invoking the underlying stream. Vault lock or lease invalidation prevents
future reads; the provider remains responsible for invalidating all active leases.

M0 intentionally does not implement file intake, UI, range HTTP responses, cloud
upload, or any provider adapter. Existing Vault V1 payloads without a media section
remain readable, and new empty Vaults retain the legacy payload shape.

Validation on 2026-12-25:

- focused Vault suite: 44/44,
- full Core/Integration/Vault/SecureSync regression: 157/157,
- Web and Console Release builds: 0 warnings and 0 errors,
- Vault package: `.nupkg` and `.snupkg` created successfully,
- focused security review: no open `HIGH` or `CRITICAL`; the reported `MEDIUM`
  invalidation/delivery race was fixed and rechecked as resolved.

Recovery requires a valid 64-character hexadecimal recovery token and a replacement password. It atomically rotates both wrappers and returns a new recovery token:

```csharp
using var recovery = VaultStore.Recover(
    "/approved/location/atlasum.vault",
    recoveryToken,
    replacementPassword.AsMemory());

var replacementRecoveryToken = recovery.GetRecoveryToken();
```

## Cryptographic profile

- `BouncyCastle.Cryptography` 2.7.0
- Argon2id version 1.3
- AES-256-GCM with 128-bit tags
- 256-bit data key and recovery token
- authenticated, versioned Vault V1 format
- no custom cipher or key-derivation implementation

## Safety boundaries

- V4 accepts only an approved local path; symbolic links and reparse-point paths are rejected.
- Mutations use an exclusive lock and an atomically published file.
- Backups are encrypted copies and never overwrite an existing destination.
- Wrong credentials are reported ambiguously as password/wrapper rejection.
- `Locked` structural verification does not claim authenticated payload integrity.
- Media metadata is available only from an explicitly unlocked `VaultSession`.
- MIME allow-list membership does not replace binary signature validation.
- `MediaStreamLease` is forward-only; it does not expose a physical path or key.
- A stream lease is not evidence that a future Web, MAUI, or cloud preview exists.
- Open-process memory compromise and full rollback of an entire older snapshot remain outside the V4 threat model.
- Do not use the technical preview with real sensitive data until its Windows and Android runtime behavior has been validated.

See `docs/VAULT_V4_IMPLEMENTATION.md` in the repository for implementation evidence and limitations.
