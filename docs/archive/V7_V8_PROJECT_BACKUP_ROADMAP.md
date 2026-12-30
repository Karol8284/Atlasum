# Atlasum — roadmapa V7–V8: szyfrowany backup projektów i auto-sync w tle

> **Dokument archiwalny od 2026-12-30.** Część statusów `DONE` jest sprzeczna z kodem, a opisana funkcja może zgubić dane ([audyt](../architecture/AUDIT_2026-12-30.md): F-01, F-02, F-03, F-27). Nie używać jej do prawdziwych danych.

## 1. Status i cel dokumentu

- **Status:** `READY FOR EXECUTION` (utworzono `2026-12-30`).
- **Powiązana decyzja architektoniczna:** [ADR 0001](../adr/0001-encrypted-project-backup-and-auto-sync.md).
- **Cel biznesowy:** umożliwić bezpieczną codzienną pracę na zwykłych lokalnych folderach projektów (np. `C:\Private Space`), z szyfrowanym backupem zachowującym strukturę katalogów w wybranym podfolderze Sejfu (`Vault`), automatyczną wysyłką zaszyfrowanych paczek do chmury oraz deterministycznym odtwarzaniem 1:1 po awarii dysku.
- **Poza zakresem:** wirtualny dysk (`WinFsp`/`Dokany`/`WebDAV`), wbudowane modele AI oraz edytory dokumentów wewnątrz rdzenia Vault.

```mermaid
flowchart LR
    V71["V7.1: LogicalPath + Mapowania<br/>+ Batch Snapshot + Restore 1:1"] --> V72["V7.2: Szyfrowany Backup/Restore<br/>do chmury (M3-M7) + UI / CLI"]
    V72 --> V73["V7.3: Jawny Push / Pull<br/>między urządzeniami + Konflikty"]
    V73 --> V81["V8.1: Detektor zmian<br/>(Watcher + Polling) + Debounce"]
    V81 --> V82["V8.2: Opt-in Auto-Backup w tle<br/>+ Kolejka offline + Retencja"]
    V82 --> V83["V8.3: Ustawienia w UI / Panel statusu<br/>+ Stress & Recovery Gate"]
```

---

## 2. Niezmienniki bezpieczeństwa (obowiązują w każdym etapie)

1. **Źródłowy folder projektu jest wyłącznie read-only podczas backupu** — backup nigdy nie modyfikuje ani nie usuwa plików w `C:\Private Space`.
2. **Zero plaintextu i kluczy w chmurze** — dostawcy chmury (`GoogleDrive`, `OneDrive`, `AzureBlob`, `S3`) otrzymują wyłącznie zaszyfrowane paczki i minimalne metadane techniczne.
3. **Fail-closed dla sesji Sejfu** — gdy Sejf jest zablokowany, żaden mechanizm (w tym auto-backup `V8`) nie ma dostępu do klucza; hasło nigdy nie jest zapisywane jawnie na dysku.
4. **Ochrona przed path traversal** — każda ścieżka `LogicalPath` jest normalizowana (`/`, brak `..`, brak liter dysków, brak ścieżek absolutnych), zarówno przy zapisie, jak i przy `restore`.
5. **Retencja zamiast nadpisywania** — nowa generacja backupu nie niszczy jedynej poprzedniej poprawnej kopii (ochrona przed przypadkowym usunięciem plików lub ransomware).
6. **Zasada 3-2-1 w okresie preview** — nie używać nowych etapów `V7`/`V8` jako jedynej kopii jedynych danych przed przejściem bramki `backup -> wipe -> restore -> SHA-256`.

---

## 3. Linia V7 — Szyfrowany backup projektów, chmura i restore

### Etap V7.1 — Struktura folderów (`LogicalPath`), mapowania i lokalny Batch Snapshot + Restore

**Cel:** zapisać dowolny folder projektu do wybranego podfolderu w Sejfie z zachowaniem pełnej struktury katalogów, wykluczeniami i weryfikowalnym odtwarzaniem 1:1.

**Zakres:**
- **`Atlasum.Vault`:**
  - rozszerzenie modelu wpisów/manifestu o szyfrowany `LogicalPath` (np. `projekty/private-space/notatki/plan.md`) oraz obsługę dowolnych plików projektowych (nie tylko 6 typów mediów M0), z zachowaniem odrębnej allow-listy podglądu inline M2,
  - walidator `LogicalPath` (odrzuca `..`, `\`, prefiksy absolutne, puste segmenty, duplikaty case-insensitive),
  - **atomowy batch commit** — dodanie/aktualizacja/usunięcie wielu plików w jednej transakcji generacji Vaulta zamiast przepisywania pliku `.vault` per plik,
  - model konfiguracji mapowania (przechowywany w szyfrowanym manifeście lub lokalnej konfiguracji hosta): `MappingId`, `SourceFolderPath`, `TargetVaultPrefix`, `ExclusionPatterns` (domyślnie `.venv`, `bin`, `obj`, `node_modules`, `__pycache__`, `*.tmp`, `~$*`), `MaxFileSizeBytes`.
- **`Atlasum.Infrastructure.Vault` + `Atlasum.Console`:**
  - skan przyrostowy źródła (porównanie `LogicalPath`, rozmiar, `LastWriteTimeUtc`, `SHA-256` — szyfrowanie tylko nowych i zmienionych plików),
  - komendy CLI: `vault backup-folder`, `vault verify-snapshot`, `vault restore-folder` (zawsze do pustego lub jawnie wskazanego katalogu docelowego, bez nadpisywania bez `--confirm`),
  - raport podsumowania: liczba plików dodanych, zaktualizowanych, niezmienionych, pominiętych przez wykluczenia oraz błędów odczytu.

**Test rozstrzygający:**
- Backup folderu testowego z zagnieżdżonymi podkatalogami, plikami binarnymi, polskimi znakami i wykluczonym `.venv`/`bin` → `restore` do nowego folderu → 100% zgodność drzewa i SHA-256 wszystkich dozwolonych plików; pliki wykluczone nie występują.
- Próba wstrzyknięcia `LogicalPath` typu `../../evil.txt` jest odrzucana zarówno przy zapisie, jak i przy `restore`.
- Przerwanie batch commitu w połowie pozostawia poprzednią poprawną generację Vaulta nietkniętą.

**Kryterium zakończenia (DoD):**
- testy jednostkowe w `Atlasum.Vault.Tests` i integracyjne w `Atlasum.IntegrationTests` = `PASS`,
- pełna regresja 5 projektów testowych w Dockerze = `PASS`.

---

### Etap V7.2 — Chmurowy Backup / Verify / Restore + UI w `/vaults`

**Cel:** spiąć lokalne snapshoty z `V7.1` z istniejącymi adapterami chmurowymi (`M3`–`M7`: `Local`, `GoogleDrive`, `OneDrive`, `AzureBlob`, `S3`) oraz udostępnić konfigurację i nawigację po folderach w `/vaults`.

**Zakres:**
- **Orkiestracja backupu chmurowego (`Atlasum.Infrastructure.Vault`):**
  - wersjonowany upload zaszyfrowanego pakietu snapshotu z idempotentnym commit (nowy obiekt po generacji, bez nadpisywania poprzedniej poprawnej wersji),
  - weryfikacja integralności remote (`verify`: sprawdzenie ETag/rozmiaru/hasha i manifestu),
  - pełne odtwarzanie z chmury (`restore`: pobranie chunków z limitem pamięci → weryfikacja kryptograficzna → odtworzenie lokalnego folderu projektu 1:1).
- **UI w `Atlasum.Web` (`/vaults`):**
  - wybór **wielu plików** (`multiple`) i **całych folderów** (`webkitdirectory`) z zachowaniem struktury w wybranym podfolderze Sejfu,
  - nawigacja po wirtualnych folderach (drzewo + breadcrumbs) połączona z istniejącym podglądem M2 (`Obrazy`, `PDF`, `Wideo`, plus bezpieczny podgląd tekstowy `<pre>` dla `.md`/`.txt`/`.json`),
  - sekcja „Powiązane foldery (Backup)”: dodanie/edycja mapowania `folder źródłowy → podfolder Sejfu`, ręczny przycisk `Wykonaj backup teraz`, status ostatniego snapshotu i wynik weryfikacji.

**Test rozstrzygający:**
- End-to-end test na syntetycznym providerze chmurowym: `backup -> symulacja utraty lokalnego dysku -> restore z chmury -> weryfikacja SHA-256` = `PASS`.
- Awaria sieci lub błąd `503` providera nie uszkadza lokalnego Sejfu ani poprzedniego snapshotu w chmurze.

**Kryterium zakończenia (DoD):**
- testy integracyjne chmurowego `backup / verify / restore` oraz testy HTTP w `Atlasum.Web.Tests` = `PASS`,
- ręczny smoke test w przeglądarce (`http://localhost:5278/vaults`): import folderu, nawigacja po podfolderach, podgląd pliku, backup i restore.

---

### Etap V7.3 — Praca na dwóch maszynach: jawny `Push / Pull` i wykrywanie konfliktów

**Cel:** umożliwić bezpieczną pracę nad tym samym projektem (np. PC + laptop) bez cichego nadpisywania plików.

**Zakres:**
- komendy / akcje `status` (porównanie lokalnego folderu z ostatnim snapshotem w chmurze), `push` (wysłanie nowej generacji z warunkiem zgodności `baseGeneration`) oraz `pull` (pobranie zmian na drugą maszynę),
- twarde wykrywanie konfliktów: jeśli ten sam plik zmienił się lokalnie i w chmurze od ostatniego wspólnego snapshotu → status `Conflict` i jawny wybór użytkownika (zachowaj lokalny / pobierz zdalny / zachowaj oba z sufiksem konfliktu), nigdy silent last-write-wins,
- ponowne wykorzystanie kontraktu konfliktów z `Atlasum.SecureSync` / `M8`.

**Test rozstrzygający:**
- Dwie symulowane maszyny modyfikują ten sam plik niezależnie → druga próba `push`/`pull` zwraca jawny `Conflict` bez utraty żadnej wersji.

**Kryterium zakończenia (DoD):**
- testy konfliktów i idempotencji = `PASS`,
- pełna regresja i gotowość do wydania **`v7.0.0`**.

---

## 4. Linia V8 — Automatyczny backup w tle (Opt-In)

> **Warunek wejścia do `V8`:** zamknięte i zweryfikowane `V7.1`–`V7.3` (w tym udowodnione odtwarzanie 1:1 na realnym projekcie testowym).

### Etap V8.1 — Detektor zmian w folderze źródłowym (`Watcher` + `Polling`) i Debounce

**Cel:** niezawodnie wykrywać zmiany w przypiętych folderach projektów bez obciążania CPU i bez reagowania na pliki w trakcie zapisu.

**Zakres:**
- hybrydowy detektor zmian per mapowanie:
  - tryb natywny (`FileSystemWatcher` na Windows/Linux) + lekki okresowy skan fallback (np. co 2–5 min, wymagany m.in. dla wolumenów montowanych w Dockerze),
- konfigurowalne okno **debounce** (domyślnie `20 s` od ostatniej zmiany w danym mapowaniu),
- filtrowanie plików tymczasowych edytorów (`~$*`, `*.tmp`, `*.part`, `.crdownload`, pliki lockujące Git `.git/index.lock`) oraz bezpieczne ponawianie, gdy plik jest chwilowo zablokowany przez IDE.

**Test rozstrzygający:**
- Seria 50 szybkich zapisów w ciągu 2 sekund wyzwala dokładnie **1** zadanie backupu po upływie okna debounce.
- Zablokowany plik nie zawiesza kolejki i jest pomijany z ponowieniem w kolejnym cyklu.

---

### Etap V8.2 — Silnik auto-backupu w tle, kolejka offline i polityka retencji

**Cel:** automatycznie szyfrować zmiany i wysyłać je do chmury w tle wyłącznie dla odblokowanego Sejfu, z odpornością na brak sieci i przypadkowe usunięcia.

**Zakres:**
- **Opt-in per Sejf / per mapowanie:** domyślnie `AutoBackupEnabled = false`.
- **Granica sesji:** silnik działa tylko wtedy, gdy Sejf jest aktywnie odblokowany w pamięci; po `Lock`, wygaśnięciu sesji lub zamknięciu procesu bezpiecznie kończy bieżący atomowy krok (lub anuluje przed commitem) i zatrzymuje watcher.
- **Kolejka offline + backoff:** przy braku internetu lub `429`/`503` od providera lokalny zaszyfrowany snapshot pozostaje zapisany, a wysyłka do chmury ponawia się z exponential backoff + jitter i idempotentnym commit.
- **Polityka retencji snapshotów:** przechowywanie ostatnich `N` generacji (np. domyślnie `10` ostatnich snapshotów lub `14` dni) — usunięcie pliku lokalnie tworzy nową generację bez kasowania starszych generacji, umożliwiając cofnięcie się po błędzie lub ransomware.
- **Osobny tryb sesji roboczej (opcjonalny po review):** konfiguracja czasu bezczynności dla pracy ciągłej na laptopie (z wyraźnym ostrzeżeniem o ryzyku odblokowanej sesji w RAM; brak zapisu hasła na dysku).

**Test rozstrzygający:**
- Symulacja: włączony auto-backup → edycja 3 plików → odłączenie sieci → ponowne połączenie → zaszyfrowana generacja trafia do chmury dokładnie raz, bez duplikatów i bez utraty danych.
- Symulacja przypadkowego usunięcia pliku → starsza generacja w retencji nadal pozwala odtworzyć usunięty plik 1:1.
- Kliknięcie `Zablokuj` natychmiast zatrzymuje dostęp do klucza i wstrzymuje auto-backup.

---

### Etap V8.3 — Panel ustawień w `/vaults`, diagnostyka i bramka stabilności `V8`

**Cel:** pełna widoczność działania auto-backupu bez „czarnej skrzynki”.

**Zakres:**
- przełącznik w ustawieniach Sejfu: **„Automatyczny backup w tle (gdy Sejf jest odblokowany)”** + konfiguracja:
  - przypięte mapowania (`folder źródłowy → podfolder Sejfu`),
  - okno debounce,
  - polityka retencji (liczba zachowanych generacji),
  - wykluczenia.
- panel statusu na żywo w `/vaults`: stan (`Wyłączony` / `Nasłuchuje` / `Szyfruje` / `Wysyła do chmury` / `Offline — w kolejce` / `Wstrzymany — Sejf zablokowany`), czas ostatniego udanego backupu, liczba oczekujących zmian, historia ostatnich generacji z przyciskiem `Przywróć tę wersję`,
- stress test (setki plików, szybkie edycje, restart hosta, symulacja uszkodzonego transferu) + aktualizacja dokumentacji i release **`v8.0.0`**.

---

## 5. Tablica postępu

| Etap | Nazwa | Linia | Status | Zależności |
| --- | --- | --- | --- | --- |
| `V7.1` | `LogicalPath`, mapowania folderów, batch snapshot i `restore` 1:1 | `V7` | `DONE` | `LogicalPathValidator`, `ProjectBackupMapping`, `VaultSession.CommitBatch`, `ProjectBackupService`, testy `PASS` |
| `V7.2` | Chmurowy `backup / verify / restore` (M3–M7) + drzewo i multi-file UI w `/vaults` | `V7` | `DONE` (`v8.0.0`) | Silnik chmurowy `PushVaultToCloudAsync` / `PullVaultFromCloudAsync` + sekcja mapowań, snapshotów i indeksu `LogicalPath` w `/vaults` |
| `V7.3` | Jawny `Push / Pull` między maszynami + wykrywanie konfliktów | `V7` | `DONE` | `ProjectSyncStatus.Conflict` + testy obu kierunków (`push`/`pull`) = `PASS` |
| `V8.1` | Detektor zmian (`FileSystemWatcher` + `Polling`) + debounce + filtry temp | `V8` | `DONE` | `AutoBackupEngine` + testy debounce i filtrów temp = `PASS` |
| `V8.2` | Silnik opt-in auto-backupu w tle, kolejka offline i retencja generacji | `V8` | `DONE` | Retencja generacji w `ProjectBackupService`, `PauseForLock`, `OfflineQueued` = `PASS` |
| `V8.3` | Ustawienia Sejfu w UI, panel statusu, historia wersji i bramka stabilności | `V8` | `DONE` (`v8.0.0`) | Formularz mapowań + przełącznik opt-in auto-backupu, live status, historia snapshotów z `Przywróć` w `/vaults` + testy HTTP = `PASS` |
