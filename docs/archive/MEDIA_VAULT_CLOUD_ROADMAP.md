# Media Vault + Cloud Storage Roadmap

> **Dokument archiwalny od 2026-12-30.** Etapy M0–M2 opisują istniejący kod. Etapy M4–M7 są sprzeczne z [audytem](../architecture/AUDIT_2026-12-30.md): adaptery chmurowe nie są zgodne z prawdziwymi API (F-14). [ADR 0003](../adr/0003-vault-storage-engine-two-track-and-crypto-agility.md) proponuje je usunąć.

## Cel

Umożliwić użytkownikowi lokalne dodawanie zdjęć, filmów, PDF i innych dokumentów do odblokowanego Vault, ich bezpieczny podgląd oraz opcjonalne przechowywanie zaszyfrowanych artefaktów u wybranego dostawcy:

- lokalnie,
- Google Drive,
- Microsoft OneDrive,
- Azure Blob Storage,
- AWS S3.

Plan nie zmienia podstawowych granic produktu:

- provider nigdy nie otrzymuje jawnej zawartości Vault,
- provider nie otrzymuje hasła, recovery tokena, DEK ani private key,
- UI otrzymuje kontrolowany stream, nie ścieżkę wewnętrzną ani klucz,
- lokalny tryb działa bez konta cloud i bez sieci,
- sync pozostaje oddzielnym programem i wymaga własnej bramki bezpieczeństwa.

## Model produktu

```text
Lokalny plik użytkownika
        │ jawny wybór
        ▼
Media Intake
        │ walidacja, limity, hash
        ▼
Atlasum.Vault
        │ AES-256-GCM + authenticated manifest
        ├──────────────► lokalny preview: image / PDF / video stream
        │
        └──────────────► encrypted blob package
                              │
                              ├─ Google Drive
                              ├─ OneDrive
                              ├─ Azure Blob
                              └─ AWS S3
```

Drive, OneDrive i S3/Blob są magazynem zaszyfrowanych obiektów. Nie są źródłem prawdy ani właścicielem reguł Vault.

## Wspólne stany

Każdy media object ma jawne stany lokalne:

- `AvailableLocal` - pełna zawartość jest lokalnie w Vault,
- `Locked` - Vault istnieje, ale DEK nie jest dostępny,
- `CloudOnlyEncrypted` - lokalna kopia została jawnie usunięta po potwierdzeniu poprawnego remote backupu,
- `Downloading` - fragmenty są pobierane, ale nie są jeszcze gotowe do użycia,
- `Verifying` - pakiet jest sprawdzany kryptograficznie,
- `Corrupted` - integralność nie przeszła,
- `Unavailable` - provider lub nośnik jest niedostępny,
- `Conflict` - lokalna i remote wersja nie mogą być automatycznie scalone.

Usunięcie lokalnej kopii nigdy nie następuje automatycznie po pierwszym uploadzie. Wymaga osobnego potwierdzenia, zweryfikowanego backupu i jawnie wybranej polityki kopii.

## Wymagania bezpieczeństwa przekrojowe

1. Wszystkie provider API otrzymują tylko ciphertext i jawne, minimalne metadane techniczne.
2. Hasło, recovery token, DEK, private key i pełny plaintext nigdy nie trafiają do requestu provider API, logu ani crash reportu.
3. Upload używa wersjonowanej nazwy obiektu i idempotentnego commit; nie nadpisuje poprawnej wersji.
4. Download ogranicza bufor w pamięci, używa chunków i jest anulowalny.
5. Nowy remote object jest ogłaszany dopiero po local prepare, upload, provider ETag/version confirmation i local cryptographic verification.
6. Browser/MAUI preview pracuje na kontrolowanym streamie z krótkim lease; `Lock` zamyka stream.
7. Miniatury są tworzone lokalnie; jawne policy określa, czy mogą być trwałe.
8. PDF i media player nie otrzymują nieszyfrowanego URL publicznego ani trwałej ścieżki do temp.
9. Wideo używa chunk/range streaming, bez rozpakowywania całego filmu do pamięci.
10. Awaria Drive/OneDrive/Azure/S3 nie blokuje lokalnego Vault.

## Faza M0 - kontrakt i rodzaje mediów

Cel: zamknąć format i kontrakty przed implementacją preview.

Status implementacyjny: kontrakt M0, opcjonalny manifest mediów i testy syntetyczne
są zaimplementowane w `Atlasum.Vault`. Bramka M0 nie zmienia V5 adaptera i nie
dodaje intake, UI, HTTP range, uploadu ani providerów.

Zakres:

- katalog mediów jako część manifestu Vault, nie osobna baza providerów,
- model `MediaObject`: ID, opaque path, MIME, length, timestamps, content hash, encryption epoch,
- allow-list typów: JPEG, PNG, WebP, PDF, MP4, WebM; inne dają `Unsupported`,
- bezpieczne wykrywanie sygnatury pliku niezależnie od rozszerzenia,
- limity rozmiaru, liczby części, czasu i pamięci,
- stan `Locked` jako default przed każdym odczytem.

Test rozstrzygający:

- sfałszowane rozszerzenie nie aktywuje preview,
- duży plik jest odrzucany przed nieograniczoną alokacją,
- brak dostępu do Vault nie zwraca metadanych treści.

Kryterium przejścia:

- istnieje testowany manifest media i kontrakt streamu,
- security review nie ma otwartego `HIGH/CRITICAL`.

Stan po implementacji:

- format payloadu z sekcją media jest wersjonowany i zachowuje odczyt starszych
  payloadów V1 bez sekcji mediów,
- allow-list jest ograniczona do JPEG, PNG, WebP, PDF, MP4 i WebM,
- sygnatura musi zgadzać się z deklarowanym MIME; rozszerzenie nie uczestniczy
  w decyzji,
- domyślne limity: 64 MiB na obiekt, 1 MiB na chunk, 64 chunky, 4 KiB probe
  i 5-minutowy lease,
- interfejs nie przyjmuje hasła, klucza, ścieżki fizycznej ani publicznego URL,
- M1/M2 pozostają poza zakresem i nie są implementowane przez tę zmianę.

Walidacja 2026-12-25:

- Vault: 44/44,
- pełna regresja Core + Integration + Vault + SecureSync: 157/157,
- build Release Web i Console: 0 ostrzeżeń, 0 błędów,
- security review: brak otwartego `HIGH/CRITICAL`; wykryty `MEDIUM` race między
  invalidation/expiry a delivery został naprawiony i ponownie zweryfikowany jako
  `Resolved`.

## Faza M1 - lokalny intake do Vault

Cel: dodać zdjęcie, film lub PDF do Vault bez żadnego providera.

Status implementacyjny: lokalny intake M1 jest zaimplementowany w `Atlasum.Vault`,
adapterze `Atlasum.Infrastructure.Vault` oraz hostach Web/MAUI. Współdzielone
`Application` i `Presentation` nadal nie przyjmują hasła, klucza ani fizycznej
ścieżki Vault.

Zakres:

- jawny wybór pliku w Web/Windows/Android,
- copy-by-chunk z lokalnego pliku do Vault,
- hash i signature check,
- atomowa publikacja nowej generacji Vault,
- brak automatycznego usunięcia oryginału,
- anulowanie pozostawia poprzedni aktywny Vault.

Test rozstrzygający:

- przerwanie w środku uploadu lokalnego nie zmienia aktywnego Vault,
- oryginał zachowuje path, size i mtime,
- nowy entry jest widoczny dopiero po lock/unlock.

Kryterium przejścia:

- użytkownik dodaje lokalnie syntetyczny JPG/PDF/MP4,
- restart procesu zachowuje entry,
- checksum i Vault integrity przechodzą.

Stan po implementacji:

- Web używa jawnie wybranego `IFormFile`; Windows/Android używają natywnego
  `FilePicker`,
- strumień jest czytany chunkami po 1 MiB, hashowany SHA-256 i walidowany przez
  sygnaturę M0,
- metadata `MediaObject` i plaintext entry są publikowane w jednej nowej
  generacji Vault,
- cancellation jest obserwowane podczas odczytu, zapisu tymczasowej generacji i
  bezpośrednio przed atomowym `File.Move`,
- domyślny limit intake M1 wynosi 16 MiB, aby ograniczyć jednoczesne pełne kopie
  wymagane przez monolityczny payload Vault V1; allow-list/kontrakt M0 pozostaje
  na 64 MiB,
- oryginalny plik jest tylko odczytywany; Atlasum nie usuwa, nie przenosi i nie
  zmienia jego ścieżki, rozmiaru ani mtime,
- M2 preview, range HTTP, upload cloud i providery nie są implementowane.

Walidacja 2026-12-26:

- Vault intake: 54/54 testów `PASS`,
- pełna regresja Core + Integration + Vault + SecureSync: 170/170 `PASS`,
- Web i Console Release: 0 warningów, 0 błędów; Vault `.nupkg`/`.snupkg`: `PASS`,
- Web runtime create/open/import/lock/reopen: `PASS` na syntetycznym JPG z
  fałszywym rozszerzeniem; 0 błędów konsoli,
- Windows/Android MAUI runtime: `NOT RUN` na hoście Linux,
- bramki Windows/Android pozostają wymagane przed produkcyjnym claimem.

## Faza M2 - lokalny preview w odblokowanym Vault

Cel: otworzyć media lokalnie przez kontrolowany stream.

Zakres:

- endpoint mediów w Web istniejący tylko przy aktywnej sesji Vault,
- JPEG/PNG/WebP przez image stream,
- PDF przez dedicated viewer albo osadzony browser PDF stream,
- MP4/WebM przez range streaming,
- `Cache-Control: no-store`, brak public URL i brak tokenu w query,
- limit lease sesji oraz lock unieważniający stream,
- brak miniatur poza Vault, dopóki miniatury nie zostaną osobno zaprojektowane.

Test rozstrzygający:

- random range dla MP4 zwraca właściwy fragment i status 206,
- lock zamyka istniejący stream,
- PDF i image nie trafiają do `assets`, logs ani browser cache jako trwale zapisane pliki,
- unsupported MIME daje jawny komunikat.

Kryterium przejścia:

- lokalnie można obejrzeć JPG/PNG/PDF i odtworzyć obsługiwany MP4/WebM,
- testy Windows i Web przechodzą,
- Android UI ma co najmniej bezpieczną decyzję `Supported`/`Unsupported`.

Status implementacyjny:

- Web udostępnia endpoint `/vault/media/{mediaObjectId}` wyłącznie dla aktywnej
  sesji przeglądarki,
- endpoint zwraca `200`, `206`, `416`, `423`, `409`, `415` lub `503` według
  kontrolowanego stanu media,
- odpowiedzi mają `Cache-Control: no-store`, `X-Content-Type-Options: nosniff`,
  `Accept-Ranges: bytes` i brak public URL,
- Range parser obsługuje losowy zakres, suffix i open-ended range,
- istniejący stream jest zerowany i unieważniany przez lock hosta.

Walidacja 2026-12-26:

- focused Integration range: 10/10,
- Web Release build: 0 warnings, 0 errors,
- runtime smoke: 206/200/416/no-store/423 PASS,
- Windows/Android native preview: NOT RUN.

## Faza M3 - provider-neutral encrypted blob

Cel: oddzielić Vault od konkretnych dostawców cloud.

Zakres:

- port `IEncryptedBlobStore`,
- wersjonowany `EncryptedObjectPackage`,
- `Put`, `GetRange`, `Verify`, `DeletePending` i `Commit`,
- provider receipt: ETag/version/opaque ID,
- lokalny manifest uploadu z `pending`/`committed` state,
- idempotentne retry i hash verification,
- local-folder adapter jako pierwszy dostawca testowy.

Test rozstrzygający:

- provider dostaje wyłącznie ciphertext,
- przerwane `Put` nie publikuje pending package jako committed,
- replay i duplikat nie nadpisują poprawnej wersji.

Kryterium przejścia:

- ten sam kontrakt działa z local blob store w testach,
- adapter cloud nie zawiera logiki Vault ani AES.

Status implementacyjny:

- `IEncryptedBlobStore` i `EncryptedObjectPackage` są w `Atlasum.Vault`,
- `LocalEncryptedBlobStore` jest pierwszym providerem testowym i nie zna
  plaintext ani AES Vault,
- `Put` tworzy tylko pending manifest/blob, `Commit` publikuje go atomowo,
- `Verify`, `GetRange`, `DeletePending` i replay mają jawne stany,
- konflikt ID/generation/hash jest odrzucany zamiast nadpisywania.

Walidacja 2026-12-26:

- M3 local blob suite: 6/6,
- ciphertext-only boundary i replay suite są syntetyczne,
- realny cloud provider nie został dodany w tej fazie.

## Faza M4 - Google Drive upload/backup

Cel: umożliwić użytkownikowi jawnie wysłanie wybranego zaszyfrowanego Vault/preview package do Drive.

Zakres:

- OAuth rozszerzony tylko o wymagany scope,
- preferowany `drive.file`, nie pełny `drive`,
- wybór folderu aplikacji lub plików przez Google Picker,
- upload resumable,
- ETag/version i checksum,
- brak pobierania Drive wprost do UI; najpierw download zaszyfrowanego blobu,
- przycisk `Backup encrypted Vault`.

Test rozstrzygający:

- Drive folder zawiera ciphertext niezawierający jawnej nazwy/treści,
- przerwane upload/resume,
- revoke OAuth,
- quota i rate-limit,
- restore offline.

Kryterium przejścia:

- prawdziwy Drive smoke przechodzi na koncie testowym,
- download blob + local decrypt + preview przechodzą,
- live OAuth i testy błędów są zapisane.

Status implementacyjny:

- istnieje `GoogleDriveEncryptedBlobStore : IEncryptedBlobStore`,
- osobne OAuth `drive.file` jest dostępne przez `BeginEncryptedBlobAuthorization`,
- upload używa appDataFolder i opaque names; payload nie zawiera plaintext,
- package ma ID/generation/SHA-256/encryption epoch,
- local manifest przechowuje pending/committed state,
- live resumable upload/download/revoke: NOT RUN do czasu dostarczenia testowego
  Google account i OAuth credentials.

## Faza M5 - OneDrive

Cel: udostępnić ten sam kontrakt z Microsoft Graph/OneDrive.

Zakres:

- OAuth Microsoft,
- folder wybierany przez użytkownika,
- `driveItem` upload session/resume,
- ETag i version,
- brak pełnego dostępu do tenantu.

Test rozstrzygający:

- zgodność package/manifest z Drive i local provider,
- refresh/expiry tokena,
- conflict i restore po przerwaniu.

Kryterium przejścia:

- testy adaptera wykorzystują ten sam zestaw niezależny od providera,
- realny OneDrive smoke jest `PASS`.

Status implementacyjny:

- istnieje `OneDriveEncryptedBlobStore : IEncryptedBlobStore`,
- Graph upload session uses app-folder scope and 1 MiB chunks,
- remote metadata is ETag/CTag/ID/size, with a local pending/committed manifest,
- ciphertext-only range, verify, delete pending and commit are implemented,
- real Microsoft OAuth/token and tenant smoke: NOT RUN.

## Faza M6 - Azure Blob Storage

Cel: zapewnić provider do własnego zaszyfrowanego magazynu użytkownika.

Zakres:

- `Azure.Storage.Blobs`,
- auth użytkownika przez SAS/delegated credential albo zarządzany backend zgodnie z osobną decyzją,
- block upload/resume,
- versioning/immutability policy,
- lifecycle tiering zgodny z polityką odzyskiwania.

Ograniczenie:

- tworzenie Azure resource, storage account i koszty wymagają jawnej zgody użytkownika.

Kryterium przejścia:

- lokalny emulator/mock + realny storage smoke,
- koszt/retention/deletion policy zaakceptowane,
- sekrety nie trafiają do klienta ani repozytorium.

Status implementacyjny:

- istnieje `AzureBlobEncryptedBlobStore : IEncryptedBlobStore`,
- adapter używa SAS/delegated HTTP, block upload/blocklist i copy commit,
- ETag/content SHA-256/size są egzekwowane przez metadata i HEAD,
- live storage account, container i koszt: NOT RUN.

## Faza M7 - AWS S3

Cel: dodać S3 jako równoległy provider-neutral adapter.

Zakres:

- AWS SDK S3,
- multipart upload,
- bucket versioning,
- object lock/retention opcjonalnie,
- policy IAM o najmniejszym zakresie,
- region selection i presigned access nieujawniający kluczy AWS.

Ograniczenie:

- tworzenie bucketu, IAM, billing i KMS wymaga osobnej zgody; KMS dostawcy nie zastępuje szyfrowania Atlasum.

Kryterium przejścia:

- S3 multipart/resume/restore przechodzi ten sam suite co Azure i Drive,
- IAM policy jest udokumentowana i zweryfikowana.

Status implementacyjny:

- istnieje `S3EncryptedBlobStore : IEncryptedBlobStore`,
- multipart initiate/upload/complete i copy commit są zaimplementowane,
- ETag, SHA-256 metadata, range i pending/committed manifest są obecne,
- live bucket, versioning, IAM/billing i KMS: NOT RUN.

## Faza M8 - synchronizacja media między urządzeniami

Cel: użyć `Atlasum.SecureSync` po jego produkcyjnym utwardzeniu.

Wymagania przed rozpoczęciem:

- OS key store,
- persisted monotonic head,
- server/transport authorization,
- realne parowanie z QR/OOB,
- encrypted metadata albo jawna polityka ujawnienia,
- conflict UX i anti-rollback.

Zakres:

- manifest media + encrypted blob transfer,
- selective sync folder/object,
- offline queue,
- conflict resolve,
- revocation i device recovery.

Kryterium przejścia:

- to samo plaintext media jest dostępne na dwóch zatwierdzonych urządzeniach,
- provider nie potrafi odszyfrować,
- cofnięte urządzenie nie otrzymuje nowego envelope,
- konflikt nigdy nie kończy się cichym last-write-wins.

Status implementacyjny:

- `MediaSyncCoordinator` synchronizuje opaque media payload przez
  `SecureSyncEnvelope`,
- `MediaSyncOfflineQueue` persists commit metadata i encrypted upload wire
  bytes bez plaintext,
- queued upload can be restored for retry, conflict is explicit, revoke uses
  existing trust registry,
- live QR/OOB pairing, OS key store, server authorization, persisted monotonic
  head and real mobile/desktop transport: NOT RUN.

## Release gates

| Release | Minimalny dowód |
| --- | --- |
| `M1 Local Intake` | Create/Write/Restart/Integrity na danych syntetycznych |
| `M2 Local Preview` | JPG/PNG/PDF/MP4 stream + Lock + range tests |
| `M3 Blob Contract` | local provider i provider-independent test suite |
| `M4 Drive Backup` | realny OAuth + upload/resume/download/decrypt |
| `M5 OneDrive` | realny Graph adapter + parity suite |
| `M6 Azure` | approved resources + Blob parity suite + recovery |
| `M7 S3` | approved bucket/IAM + S3 parity suite + recovery |
| `M8 Multi-device` | pełny SecureSync production gate + mobile/desktop smoke |

## Niewłaściwe skróty

Nie dopuszczać:

- wysyłania jawnych plików z nadzieją na szyfrowanie po stronie provider,
- używania provider KMS jako jedynej kryptografii,
- zapisywania hasła/tokenu Vault w cloud secret provider jako obejścia UI,
- automatycznego kasowania lokalnego oryginału po uploadzie,
- publicznych URL do plaintext preview,
- całego pliku jako jeden nieograniczony buffer,
- integracji wszystkich providerów przed wspólnym kontraktem i local test provider.

## Rekomendowana kolejność

1. M0 - kontrakt i typy.
2. M1 - lokalny intake.
3. M2 - lokalny preview.
4. M3 - provider-neutral contract.
5. M4 - Google Drive.
6. M5 - OneDrive.
7. M6 - Azure.
8. M7 - S3.
9. M8 - wielourządzeniowość.

Pierwszy task po tej roadmapie powinien być wyłącznie `M0`, nie provider ani UI. Dzięki temu nie powstanie pięć różnych implementacji backupu z różnymi regułami bezpieczeństwa.
