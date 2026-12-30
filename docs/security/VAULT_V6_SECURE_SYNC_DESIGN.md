# Vault V6 - SecureSync design preview

> **Status z 2026-12-30: raport z prototypu.** `Atlasum.SecureSync` nie ma transportu sieciowego ani hosta. [ADR 0004](../adr/0004-sync-architecture-cloud-first-and-p2p.md) proponuje Syncthing zamiast własnego protokołu.

## Status

Status: **design preview + synthetic protocol spike**, nie release produkcyjny.

Data implementacji: 2026-12-24.

`Atlasum.SecureSync` implementuje wyłącznie transport-neutralny protokół lokalny z dwiema syntetycznymi tożsamościami urządzeń. Nie istnieją backend, relay, public API, hosting, aplikacja mobilna ani OS secure key store. Bramka V6 wymaga ich osobnej walidacji przed użyciem rzeczywistych danych.

## Cel

Udostępnić możliwy do przeglądu, testowalny model synchronizacji E2EE. Zwykły transport:

- otrzymuje zaszyfrowane chunki,
- otrzymuje jawne ograniczone metadane techniczne,
- nie otrzymuje plaintextu,
- nie otrzymuje prywatnych kluczy urządzeń,
- nie może odzyskać data key bez zatwierdzonego recipient wrappera.

## Model zagrożeń

| Scenariusz | Kontrola w design preview | Produkcyjny warunek |
| --- | --- | --- |
| Nieuczciwa lub przejęta sieć | Manifest Ed25519, AEAD chunków, AAD obiektu/generacji/chunk index | Realny transport TLS/Noise lub zatwierdzony odpowiednik i cert pinning/polityka |
| Przejęty server | Tylko ciphertext i publiczne metadane; brak private key | Autoryzacja API, rate limiting, monitoring, oddzielenie tenant/space |
| MITM podczas pairing | OOB code 256-bit + podpis Ed25519 i commitment invitation/response | QR/jednorazowy kod w mobile/Desktop UI i UX potwierdzenia fingerprintu |
| Zły OOB code | `PairingRejectedException` przed trust | Limit prób, timeout i zatarcie kodu |
| Kradzież jednego urządzenia | Cofnięcie trustu blokuje nowe odbiory | OS keystore, remote revoke, rotacja data key i usuwanie envelope |
| Utrata wszystkich urządzeń | Brak automatycznego recovery w spike | Jawnie zatwierdzony recovery model z wieloma urządzeniami albo escrow bez server access |
| Przerwany transfer | Idempotentne chunki, commit dopiero po complete | Resume cursor, quota, retry policy, trwały journal |
| Uszkodzony chunk | Digest manifestu i AES-GCM auth | Log/audit bez plaintextu i kontrollowany re-fetch |
| Replay/stary commit | Lokalny `commitId` i wersje/base version | Persisted monotonic head albo zewnętrzny trusted checkpoint |
| Podmiana commit ID przez transport | Wymóg `manifest.CommitId == requested commit` | Kontrakt i podpisana referencja fetch |
| Revokacja po utworzeniu uploadu | Rewalidacja każdego recipienta przed upload i commit | Atomowość authorization snapshot i rozgłaszanie revocation |
| Konflikt wersji | Jawny `Conflict`, brak silent overwrite | UX merge/choose/retry z pełnym audytem |

## Tożsamości i pairing

Każde urządzenie ma:

- Ed25519 public/private identity do podpisu invitation, response i manifestu,
- X25519 public/private identity do recipient key wrapping,
- stabilny `Guid` jako identyfikator logiczny.

Pairing:

1. initiator tworzy podpisaną invitation,
2. tworzy one-time code 256 bitów dla kanału OOB i identity-bound invitation proof,
3. akceptor potwierdza identyczny code,
4. sprawdza invitation signature,
5. podpisuje response z invitation hash i code hash,
6. akceptor tworzy `HMAC-SHA256(raw pairing code, invitation hash || acceptor identity)`,
7. initiator sprawdza invitation ID, identity-bound proof i response signature,
8. oba urządzenia oddzielnie dodają peer do własnego trust registry.

Sam ruch sieciowy lub obecność urządzenia nie wystarcza do pairing. W spike kod jest przenoszony poza transportem ręcznie; realny V6 powinien użyć QR albo krótkiego, ograniczonego czasem kodu z fingerprintem.

## Hierarchia kluczy

Dla jednego obiektu:

1. Tworzony jest 256-bitowy data key.
2. Każdy chunk jest szyfrowany AES-256-GCM z własnym 96-bitowym nonce.
3. Dla każdego zatwierdzonego device generowany jest ephemeral X25519 pair.
4. ECDH X25519 + HKDF-SHA-256 wyprowadza recipient wrapping key.
5. Data key jest zawijany AES-256-GCM.
6. Ed25519 podpisuje manifest, listę recipientów, envelope, chunk hash/nonce/length oraz wersje.

Transport nie otrzymuje data key ani private device keys.

## Manifest i transfer

Manifest wiąże:

- package ID i commit ID,
- opaque object ID,
- origin device,
- base version i version,
- plaintext length i SHA-256,
- recipient envelopes,
- chunk index/length/nonce/ciphertext SHA-256,
- Ed25519 signature.

Upload:

1. wysyła idempotentnie każdy zaszyfrowany chunk,
2. jeśli transport przerwie sesję, `SyncUploadSession` może powtórzyć brakujące chunki,
3. rewaliduje approval recipientów,
4. commit manifestu następuje dopiero po komplecie chunków,
5. powtórzenie commitu przez ten sam ID daje `AlreadyPresent`.

Apply:

1. wymaga zgodności requested i returned `CommitId`,
2. odrzuca niezgodny `baseVersion`,
3. stosuje commit dokładnie raz,
4. pobiera i sprawdza każdy chunk digest,
5. odszyfrowuje tylko przy currently trusted origin/local device,
6. sprawdza payload length/hash,
7. zwraca caller-owned plaintext.

## Konflikty

Brak silent last-write-wins. Jeżeli dwa commity mają ten sam `baseVersion`, pierwsze zastosowanie może przejść, a drugie daje `Conflict`. W V6 production trzeba zaprojektować UI/CLI do wyboru, merge albo nowej wersji. Design preview pozostawia konflikt jawnym wynikiem.

## Cofanie zaufania

Revocation:

- usuwa urządzenie z aktualnych recipientów przy nowych uploadach,
- blokuje apply package dla revoked origin/local,
- rewaliduje upload session przed first chunk i commit.

Nie może cofnąć odszyfrowania z już pobranej starszej kopii, z wcześniejszego backupu ani z envelope wygenerowanego przed revocation. Produkcyjne cofnięcie wymaga rotacji data key, dystrybucji nowego envelope i polityki usuwania lokalnych kopii.

## Metadane

Transport widzi:

- object ID, jeśli został tak nazwany przez klienta,
- device IDs i relacje recipient/origin,
- version/base version,
- plaintext length, chunk count/length, content hash,
- timing i volume.

W spike object ID musi być opaque. Użycie nazw plików lub ścieżek naruszałoby model. Produkcyjna wersja musi albo zaszyfrować manifest, albo jawnie zaakceptować ten format metadanych.

## Testy syntetyczne

`Atlasum.SecureSync.Tests` obejmuje:

- błędny out-of-band code,
- E2EE round-trip wielu chunków,
- idempotentny apply,
- konflikt dwóch wersji z tym samym base,
- przerwany upload i resume,
- tamper ciphertextu,
- revoked origin,
- revoked recipient po utworzeniu upload session,
- substituted manifest commit ID przez dishonest transport,
- brak syntetycznego plaintextu w encrypted transport.

Wynik 2026-12-24: **15/15 PASS**.

Rozszerzenie M8 2026-12-26:

- media sync payload jest zaszyfrowany przez istniejące recipient envelopes,
- offline queue zapisuje tylko commit metadata i encrypted upload wire bytes,
- queued upload można odtworzyć i ponowić,
- konflikt dwóch równoległych media commitów jest jawny,
- produkcyjny transport, QR/OOB UI, OS key store i persistent rollback head
  pozostają osobnym gate.

Macierz obejmuje dodatkowo:

- równoczesny apply dwóch konkurujących wersji z tym samym base,
- pairing invitation/response przez publiczne `FromWire`,
- aktywny MITM podmieniający identity mimo publicznego code hash,
- aktywny MITM podmieniający invitation identity mimo invitation signature,
- publiczny surface do rekonstrukcji manifestu/chunku przez normalnego konsumenta `ISyncTransport`.

## Niezależny review

Review techniczny: po poprawkach sprawdza pairing, envelope, manifest, transfer, retry, conflict i revoke.

W finalnym review zamknięto:

- brak synchronizacji `ApplyAsync`, mogący dopuścić dwa równoległe `Applied`,
- niewystarczający publiczny wire surface dla zewnętrznego transportu,
- zależność V6 design-preview release od niepowiązanych jobów MAUI/host.

Jawnie pozostają wymagania blokujące production:

- persisted monotonic head / trusted rollback anchor,
- OS secure key store i lifecycle private key,
- autoryzacja transport/server i rozgłaszanie revocation,
- zaszyfrowany manifest albo zatwierdzona polityka metadata,
- mobile background/platform adapter i źródłowy folder lifecycle,
- realna implementacja transportu, quota, rate limiting, audit i retention,
- key/data rotation i odzyskanie po utracie wszystkich urządzeń,
- produkcyjny protocol review.

Dlatego V6 jest wydaniem **design preview**, nie pełnym release systemu synchronizacji.
