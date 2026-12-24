# Atlasum.SecureSync

Transport-neutral E2EE synchronization spike for Atlasum V6. This package is a **design preview** for synthetic tests. It does not provide a server, relay, mobile application, OS secure-key-store implementation, or production transport.

The preview demonstrates:

- Ed25519 device signing identities,
- X25519 device key agreement,
- explicit out-of-band pairing,
- trust and revocation,
- encrypted resumable chunks,
- conflict detection and idempotent transport application.

Do not use real sensitive data. Production use requires a separate mobile/key-store/transport implementation and an independent cryptographic protocol review.
