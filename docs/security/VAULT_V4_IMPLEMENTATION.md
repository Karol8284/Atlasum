# Vault V4 - lokalny MVP

> **Status z 2026-12-30: aktualny opis formatu V1, liczby testów są historyczne.** [ADR 0003](../adr/0003-vault-storage-engine-two-track-and-crypto-agility.md) proponuje zamrozić ten format. Nie przechowywać w nim jedynej kopii prawdziwych danych.

## Status

Status: zaimplementowany lokalny slice V4 na danych syntetycznych.

Data implementacji: 2026-12-23.

`Atlasum.Vault` jest niezależnym projektem i nie jest referencjonowany przez `Core`, `Application`, `Infrastructure`, `Presentation`, Web, Console ani MAUI. Podstawowy Atlasum nadal działa identycznie przy braku/wyłączeniu modułu Vault.

## Zakres

Implementacja obsługuje:

- `Create`
- `Open`
- `Read`
- `Write`
- `VerifyIntegrity`
- `Lock`
- `Backup`
- `Recover`
- `GetStatus`

Format jest pojedynczym, binarnym plikiem Vault V1. Jawna nazwa, zawartość i manifest obiektów są zaszyfrowane, natomiast parser ujawnia tylko ograniczone metadane techniczne niezbędne do bezpiecznego odczytu.

## Kryptografia i format

V4 używa przypiętego pakietu `BouncyCastle.Cryptography 2.7.0`:

- password/recovery KDF: Argon2id version 1.3
- pamięć KDF: 64 MiB
- iteracje KDF: 3
- równoległość KDF: 1
- zawartość i wrappery: AES-256-GCM z tagiem 128 bitów
- DEK: 256 bitów z CSPRNG
- recovery token: 256 bitów
- nonce GCM: 96 bitów

Vault zawiera oddzielny password wrapper i recovery wrapper. `wrapper_catalog_tag` wiąże pełne serializowane wrapper blobs oraz nonce, długość i SHA-256 ciphertext payloadu. Tag katalogu uniemożliwia splicing payloadu ze starszej generacji, a osobne wrappery umożliwiają recovery bez przekazywania drugiego KEK do zwykłego zapisu.

Minimalna polityka hasła: 20 znaków, 12 różnych znaków i maksymalnie 1024 bajty UTF-8 po normalizacji NFC. Recovery token jest zwracany jednorazowo w formacie 64-znakowego hex i nie jest zapisywany jawnie przez Vault.

## Atomowość i blokada

Mutacja tworzy kompletny zaszyfrowany plik tymczasowy w tym samym katalogu, zapisuje go do nośnika przez `FileStream.Flush(true)`, a następnie atomowo zastępuje aktywny Vault. Test fault-injection przerywa zapis bezpośrednio przed zastąpieniem i potwierdza:

- poprzedni aktywny Vault pozostaje używalny,
- stan pamięci sesji jest cofany,
- plik tymczasowy jest usuwany,
- ponowne otwarcie zwraca poprzednią wartość.

Ekskluzywna blokada jest utrzymywana na trwałym pliku `.lock` przez cały stan `Open`. Drugi proces jest jawnie odrzucany. Plik blokady nie jest usuwany po zamknięciu, aby uniknąć wyścigu z użyciem nowego inode.

## Recovery

Recovery:

1. przyjmuje 256-bitowy token niezależny od hasła,
2. odtwarza DEK w pamięci,
3. weryfikuje oba wrappery, katalog i payload,
4. tworzy nowy password wrapper,
5. generuje nowy recovery token i wrapper,
6. zwiększa epoki obu wrapperów oraz generację,
7. atomowo publikuje nową generację,
8. pozostawia Vault w stanie `Locked`.

Poprzednie hasło/token nie otwierają nowej aktywnej generacji. Stare backupy pozostają własnymi artefaktami i mogą wymagać historycznych sekretów.

## Backup

`Backup`:

- wymaga otwartej sesji i udanego `VerifyIntegrity`,
- odmawia nadpisania istniejącego pliku,
- kopiuje wyłącznie zaszyfrowany artefakt,
- publikuje kopię atomowo bez aktywnego plaintextu,
- wykonuje strukturalną weryfikację powstałego backupu.

## Stany i błędy

Stan publiczny:

- `Closed`
- `Locked`
- `Open`
- `Corrupted`
- `Unavailable`

Złe hasło i błąd tagu wrappera są mapowane do `VaultCredentialException` jako `CredentialOrWrapperRejected`. Błąd parsera, digestu wrappera, tagu katalogu lub tagu payloadu jest mapowany do `VaultCorruptedException`. Błąd storage, uprawnień albo wyłącznej blokady daje `VaultUnavailableException`.

## Testy syntetyczne

`tests/Atlasum.Vault.Tests` obejmuje:

- Create/Open/Read/Write/Lock/restart,
- zły password bez mutacji,
- tamper payloadu i metadanych,
- dwie otwarte sesje,
- backup bez overwrite,
- substitution aktywnego pliku po Open,
- awarię bezpośrednio przed atomic replace,
- poprawny i zły recovery token,
- awarię recovery przed replace,
- splicing payloadu starszej generacji.
- symlink/reparse path do aktywnego Vault.

Wynik 2026-12-23: **13/13 PASS**.

## Artefakt release

`Atlasum.Vault.csproj` jest pakietowalny jako NuGet technical preview:

```text
Atlasum.Vault.4.0.0-technical-preview.1.nupkg
Atlasum.Vault.4.0.0-technical-preview.1.snupkg
```

Pakiet zawiera `Atlasum.Vault.dll`, XML documentation i package README. Zależność `BouncyCastle.Cryptography 2.7.0` jest jawnie zadeklarowana w nuspec.

Dowód lokalny 2026-12-23:

| Obszar | Status | Dowód |
| --- | --- | --- |
| Pack | PASS | `dotnet pack src/Atlasum.Vault/Atlasum.Vault.csproj -c Release -o /tmp/atlasum-v4-package --nologo` — 0 warningów i 0 błędów |
| Package contents | PASS | `.nupkg` zawiera `lib/net10.0/Atlasum.Vault.dll`, XML docs i README; `.snupkg` zawiera PDB |
| Package dependency | PASS | nuspec przypina `BouncyCastle.Cryptography 2.7.0` do `net10.0` |
| Fresh consumer | PASS | Świeży projekt zainstalował lokalny `.nupkg`, wykonał `Create`, `Write`, `Open`, `VerifyIntegrity` i zakończył `Package smoke PASS: Open` |
| Hashes | PASS | SHA-256 artefaktów generuje workflow release i może zostać zweryfikowany z `SHA256SUMS` |

Rekomendowany release tego etapu:

```text
Tag: v4.0.0-technical-preview.1
Title: Atlasum Vault V4.0.0 Technical Preview
Scope: lokalna biblioteka Vault na syntetycznych danych, bez UI i integracji V5
```

Przed zmianą typu release na pełny `v4.0.0` należy:

1. uruchomić i zapisać pełny smoke na Windows,
2. potwierdzić działanie runtime Windows i Android w właściwych środowiskach,
3. opublikować artefakty z czystego tagu,
4. zweryfikować hashe z `SHA256SUMS`,
5. nie deklarować UI Vault ani integracji katalogu, które należą do V5.

## Bramka bezpieczeństwa

Niezależny security review V4: **PASS**, bez otwartych ustaleń `CRITICAL` lub `HIGH`.

Naprawione przed finalnym review:

- `wrapper_catalog_tag` wiąże payload nonce, długość i SHA-256 ciphertextu, co blokuje cross-generation splicing,
- sesja używa digesta dokładnie tego snapshotu bajtów, który został sparsowany i uwierzytelniony, co usuwa TOCTOU drugiego odczytu.

## Ograniczenia V4

- Vault pozostaje modułem bibliotecznym bez UI i bez adaptera `Infrastructure`.
- Nie jest wykonywana synchronizacja ani integracja z katalogiem.
- Ochrona przed oprogramowaniem odczytującym pamięć procesu `Open` pozostaje poza zakresem.
- Pełny rollback całego urządzenia i lokalnego head do starszego snapshotu wymagałby zewnętrznego monotonic anchor.
- Backup weryfikowany przez sesję jest uwierzytelniony kryptograficznie; strukturalna kontrola bez hasła nie zastępuje tej weryfikacji.
- Runtime Windows/Android należy potwierdzić na właściwych hostach przed pakietowaniem produktu. Lokalny dowód V4 pochodzi z Linux/.NET.

V4 nie otwiera V5. Następna bramka może rozpocząć kontrolowany adapter dopiero po osobnym zatwierdzeniu integracji i niezależnym review.
