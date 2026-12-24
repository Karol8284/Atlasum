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
- Open-process memory compromise and full rollback of an entire older snapshot remain outside the V4 threat model.
- Do not use the technical preview with real sensitive data until its Windows and Android runtime behavior has been validated.

See `docs/VAULT_V4_IMPLEMENTATION.md` in the repository for implementation evidence and limitations.
