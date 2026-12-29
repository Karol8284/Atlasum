# Security Policy

## Scope and current status

Atlasum is a **local-first** application. Some modules remain **technical or design previews**:

- `Atlasum.Vault` (local encrypted `.vault` files, Argon2id + AES-256-GCM) — **technical preview**.
- `Atlasum.SecureSync` (transport-neutral E2EE protocol spike) — **design preview**.
- Cloud encrypted blob adapters (`GoogleDrive`, `OneDrive`, `AzureBlob`, `S3`) — **preview / adapter implementations**.

Do **not** store real sensitive data in `Vault` or `SecureSync` until native platform runtime smoke tests (Windows/Android) and independent cryptographic/protocol reviews are completed.

## Reporting a vulnerability

If you discover a security issue in Atlasum:

1. Do **not** open a public issue with exploit details, secrets, or personal data.
2. Contact the repository owner privately via GitHub Security Advisories (or private repository communication).
3. Include a minimal reproduction, affected component/commit, and potential impact.

## Local security defaults

- `Atlasum.Web` binds to `localhost` by default (`Atlasum:Web:BindAnyInterface=false`).
- When running in Docker, always bind to loopback on the host: `-p 127.0.0.1:5278:5278`.
- Google OAuth credentials must stay in User Secrets or environment variables — never in source control.
- Decrypted media preview endpoints enforce `Cache-Control: no-store` and `X-Content-Type-Options: nosniff`, and return `423 Locked` when no Vault session is active.
