# Sesja wykonawcza: 12 zadań na 30 h i ok. 4000 credits

| Pole | Wartość |
| --- | --- |
| Status | gotowe do uruchomienia; zadania 5 i 12 czekają na decyzje z rozdziału 1 |
| Czyta właściciel | rozdziały 1–3 i 6 |
| Czyta model | rozdział 4 i jedno zadanie z rozdziału 5 |
| Cel | zamknąć większość fazy F0 z [MASTER_ROADMAP.md](../roadmap/MASTER_ROADMAP.md) i zacząć F1 |
| Podstawa | ustalenia F-xx z [audytu](../architecture/AUDIT_2026-12-30.md) |

Poprawki z zadań 7–11 zostały wypróbowane na kopii repozytorium 2026-12-30. Przy każdym jest napisane, co dokładnie sprawdzono. Kod tych prób nie trafił do repozytorium.

## 1. Zanim zaczniesz

1. **Zapisz obecne zmiany commitem i utwórz gałąź.** Zrób to sam. Wszystkie dziesięć niezacommitowanych plików zmieniają też zadania 1–7. Bez commita nie odróżnisz pracy modelu od swojej i nie cofniesz jednej bez drugiej.
2. **Podejmij decyzje:**

| Decyzja | Blokuje | Gdzie |
| --- | --- | --- |
| Liczby retencji | zadanie 5 | tabela w zadaniu 5 |
| ADR 0003 ze statusem `Accepted` i instalacja restic | zadanie 12 | [ADR 0003](../adr/0003-vault-storage-engine-two-track-and-crypto-agility.md) |
| Pozostałe zadania | nic | można zacząć od razu |

3. **Sprawdź punkt startu.** Pełna regresja z rozdziału 4 powinna dać 210/210.
4. **Pracuj tylko na danych syntetycznych.** Nie włączaj auto-backupu dla prawdziwych folderów, dopóki zadania 1–5 nie są gotowe.

## 2. Jak prowadzić sesję

### Jedno zadanie, jeden czat

Każdy czat zacznij tym samym poleceniem, zmieniając numer:

```text
Przeczytaj w docs/prompts/EXECUTOR_SESSION_30H.md rozdział "4. Blok wspólny" i "Zadanie 1".
Wykonaj wyłącznie zadanie 1. Nie czytaj innych zadań ani dokumentów, których ono nie wymienia.
```

Po raporcie modelu:

1. Przejrzyj diff. Sprawdź, czy zmienione są tylko dozwolone pliki i czy żaden istniejący test nie został osłabiony.
2. Zrób commit i zamknij czat.
3. Zapisz zużycie credits obok zadania.

### Co najszybciej spala credits

| Nawyk | Zamiast tego |
| --- | --- |
| Długi czat przez kilka zadań | nowy czat na każde zadanie |
| Zwykłe `dotnet test`: 52 632 znaki ostrzeżeń po zmianie w `Atlasum.IntegrationTests` | cicha komenda z rozdziału 4: 354 znaki, a przy błędzie pełna treść asercji |
| Pełna regresja po każdej zmianie | w pętli tylko test z filtrem, regresja raz na końcu |
| Wklejanie całych logów | nazwa testu i pierwszy błąd |
| „Przejrzyj całe repo i popraw” | lista plików z zadania |
| Maksymalny reasoning do prostych zmian | poziom z tabeli w rozdziale 3 |
| Czwarta próba tą samą drogą | stop, nowy czat, mocniejszy model |

### Kiedy przerwać

- **Po zadaniach 1 i 2** porównaj zużycie z tabelą. Jeśli jest ponad 1,5 raza większe, usuń z planu zadania 12, 11 i 9, w tej kolejności.
- **Przy 60% budżetu** bez gotowych zadań 1–5 nie zaczynaj nowych. Dokończ te pięć.
- **Ten sam test nie przechodzi trzeci raz:** zamknij czat. W nowym podaj mocniejszemu modelowi tylko test, błąd i zmieniony plik.
- **Ostatnie 10%** zostaw na regresję i poprawki po przeglądzie.

Lepiej skończyć sesję z pięcioma zamkniętymi zadaniami niż z dwunastoma rozpoczętymi.

## 3. Kolejność i budżet

Udziały są propozycją, a nie pomiarem. Prawdziwe liczby poznasz po dwóch pierwszych zadaniach.

| Zadanie | Ustalenia | Wymaga | Udział | Credits | Model i reasoning (propozycja) |
| --- | --- | --- | ---: | ---: | --- |
| 1. Nieczytelny plik zostaje w kopii | F-01 | — | 8% | 320 | MAI Code 2, high |
| 2. Prawdziwy stan kopii | F-06 | 1 | 8% | 320 | MAI Code 2, high |
| 3. Manifest v2 i puste katalogi | F-02 | 1 | 12% | 480 | MAI Code 2, xhigh |
| 4. Sprawne repozytorium git | F-02 | 3 | 6% | 240 | MAI Code 2, high |
| 5. Retencja w czasie i bezpiecznik | F-03 | 2, 3 i decyzja | 12% | 480 | MAI Code 2, xhigh |
| 6. Dowiązania katalogów | F-08 | 1 | 3% | 120 | MAI Code 2 Flash, medium |
| 7. Host Web: katalog sejfów i filtr hosta | F-05, F-10 | — | 6% | 240 | MAI Code 2, high |
| 8. Bramka Windows, release i CI | F-25, F-26, F-29 | — | 8% | 320 | MAI Code 2, high |
| 9. Szybki start SQLite | F-18 | — | 4% | 160 | MAI Code 2 Flash, medium |
| 10. Android bez jawnych kopii | F-11, F-23 | 2 | 6% | 240 | MAI Code 2, high |
| 11. Sprzętowe AES-GCM | F-13 | — | 5% | 200 | MAI Code 2, high |
| 12. Szkielet integracji z restic | F-04, F-17 | ADR 0003 | 12% | 480 | MAI Code 2, xhigh |
| Rezerwa | | | 10% | 400 | przegląd zadań 3, 5 i 11 mocniejszym modelem |

Zadania 1–6 zmieniają te same pliki, więc wykonuj je po kolei. Zadania 7–9 i 11 są od nich niezależne, ale nadal po jednym naraz: dwa równoległe buildy w tym samym katalogu dają fałszywe błędy.

## 4. Blok wspólny

Te reguły obowiązują w każdym zadaniu, razem z `.github/copilot-instructions.md`.

**Kolejność pracy**

1. Przeczytaj pliki z listy „Przeczytaj”.
2. Napisz test rozstrzygający i uruchom go. Ma **nie przejść** z powodu opisanego w zadaniu.
3. Jeśli przechodzi od razu, zatrzymaj się i zgłoś to. Opis zadania jest wtedy nieaktualny.
4. Zrób najmniejszą zmianę, po której test przechodzi.
5. Uruchom pełną regresję raz.
6. Napisz raport.

**Zakazy**

- Żadnych operacji zmieniających stan Git: `commit`, `push`, `stash`, `reset`, `checkout`, `clean`, zmiana gałęzi.
- Żadnych zmian poza listą „Wolno zmienić”. Jeśli potrzebny jest inny plik, zatrzymaj się i zapytaj.
- Nie usuwaj, nie pomijaj i nie osłabiaj istniejących testów. Wolno dostosować test tylko wtedy, gdy zadanie zmienia kontrakt, którego on używa.
- Żadnych nowych pakietów NuGet, chyba że zadanie mówi inaczej.
- `SqliteConnection` zawsze z `Pooling=False`.
- `Atlasum.Application` i `Atlasum.Presentation` nie dostają haseł, kluczy, tokenów ani fizycznych ścieżek sejfu.
- Testy działają wyłącznie w katalogu tymczasowym, bez sieci i bez prawdziwych danych.

**Uruchamianie testów**

W pętli używaj tylko cichej komendy. Projekt i filtr podaje zadanie:

```powershell
dotnet test tests/<projekt>/<projekt>.csproj -c Release --nologo -clp:ErrorsOnly --logger "console;verbosity=minimal" --filter "<filtr>"
```

Pełna regresja, raz na końcu zadania:

```powershell
foreach ($name in 'Core.Tests','IntegrationTests','Vault.Tests','SecureSync.Tests','Web.Tests') {
    dotnet test "tests/Atlasum.$name/Atlasum.$name.csproj" -c Release --nologo -clp:ErrorsOnly --logger "console;verbosity=minimal"
    if ($LASTEXITCODE -ne 0) { throw "Regression failed: $name" }
}
```

- Do `dotnet build` też dodawaj `--nologo -clp:ErrorsOnly`.
- Nie łącz `dotnet test` z `Select-Object -First`. Przerywa to proces i daje fałszywy wynik.
- Nie uruchamiaj dwóch buildów naraz.

**Zatrzymaj się i zapytaj, gdy**

- ten sam test nie przechodzi po trzech próbach,
- kod wygląda inaczej, niż mówi zadanie,
- poprawka wymaga zmiany formatu, której zadanie nie opisuje.

**Raport końcowy**, po polsku, bez wklejania logów:

```text
Zadanie: <numer>
Test rozstrzygający przed zmianą: FAIL, <powód>
Test rozstrzygający po zmianie: PASS
Regresja: <liczba>/<liczba>
Zmienione pliki: <lista>
Nie sprawdzono: <NOT RUN lub BLOCKED z powodem>
Ryzyka: <jeśli są>
```

Kod, komentarze XML i nazwy testów po angielsku. Komentarz tylko tam, gdzie kod nie tłumaczy się sam.

## 5. Zadania

### Zadanie 1. Nieczytelny plik zostaje w kopii

**Problem (F-01):** plik zablokowany przez IDE wypada z nowej generacji, choć sejf ma jego dobrą wersję. Po kilku generacjach treść znika z sejfu na zawsze.

**Przeczytaj i wolno zmienić:**

- `src/Atlasum.Infrastructure.Vault/ProjectBackupService.cs`: `SnapshotFolder`, `EnumerateFilesSafely`
- `src/Atlasum.Vault/Backup/ProjectBackupContract.cs`: `ProjectSnapshotReport`
- `tests/Atlasum.IntegrationTests/ProjectBackupAndAutoSyncTests.cs`

**Oczekiwane zachowanie:**

| Sytuacja | Dziś | Ma być |
| --- | --- | --- |
| Plik zablokowany albo za duży, istnieje poprzednia wersja | wypada z indeksu | poprzedni `ProjectFileRecord` trafia do `nextFilesForPrefix`, rośnie `RetainedCount`, jest wpis w `Errors` |
| Plik zablokowany, nie ma poprzedniej wersji | wpis w `Errors` | bez zmian |
| Podkatalogu nie da się wylistować | jego pliki liczą się jako usunięte | wszystkie poprzednie rekordy spod tego katalogu zostają, `RetainedCount` rośnie |
| Katalogu głównego nie da się wylistować | wszystko „usunięte” | `IOException`, manifest bez zmian |
| Plik zniknął między listowaniem a odczytem | nie jest policzony | liczy się jako usunięty |

**Zrób:**

1. Dodaj `RetainedCount` jako ostatni, opcjonalny parametr `ProjectSnapshotReport`.
2. `EnumerateFilesSafely` zwraca także listę nieczytelnych katalogów.
3. `FileNotFoundException` i `DirectoryNotFoundException` przy odczycie traktuj jak plik usunięty, a nie jak błąd odczytu.

**Nie rób:** nie zmieniaj retencji, formatu manifestu ani UI.

**Test rozstrzygający:** `SnapshotFolder_ShouldRetainLastReadableVersion_WhenFileStaysLocked`

- `RetentionCount: 3`, plik `important.txt` z treścią `v1`, pierwszy snapshot,
- otwórz `important.txt` z `FileShare.None` i trzymaj uchwyt,
- 12 razy zmień inny plik i zrób snapshot; za każdym razem `RemovedCount == 0`, `RetainedCount == 1`, a `Errors` zawiera `important.txt`,
- zwolnij uchwyt, odtwórz najnowszą generację, treść to `v1`.

**Drugi test**, tylko na Windows: podkatalog z regułą ACL `Deny ListDirectory` dla bieżącego użytkownika nie zmienia liczby plików w indeksie. Regułę usuń w `finally`.

**Testy w pętli:** projekt `Atlasum.IntegrationTests`, filtr `FullyQualifiedName~ProjectBackupAndAutoSyncTests`.

### Zadanie 2. Prawdziwy stan kopii

**Problem (F-06):** auto-backup pokazuje „Backup completed.” także wtedy, gdy pominął pliki. `RefreshAutoBackupEnginesUnsafe` odrzuca raport i zawsze zwraca `true`. MAUI pokazuje snapshot z błędami jako sukces, a żaden ekran nie wymienia pominiętych plików.

**Przeczytaj i wolno zmienić:**

- `src/Atlasum.Infrastructure.Vault/AutoBackupEngine.cs`
- `src/Atlasum.Infrastructure.Vault/LocalVaultCatalogService.cs`: `RefreshAutoBackupEnginesUnsafe`, `GetAutoBackupStatuses`
- `src/Atlasum.Maui/Vaults.razor`: `RunSnapshot` i karta mapowania
- `src/Atlasum.Web/Pages/Vaults.cshtml`, `Vaults.cshtml.cs`: `OnPostRunSnapshot` i karta mapowania
- `tests/Atlasum.IntegrationTests/ProjectBackupAndAutoSyncTests.cs`, `LocalVaultCatalogServiceTests.cs`

**Zrób:**

1. Callback silnika zwraca `AutoBackupResult(bool Succeeded, IReadOnlyList<string> Problems)` zamiast `bool`.
2. Dodaj `AutoBackupState.Incomplete` i listę `Problems` w `AutoBackupStatus`.
3. `LastSuccessUtc` zmienia się tylko po przebiegu bez problemów.
4. Oba UI pokazują po polsku: „Kopia niekompletna: pominięto N plików”, a pod spodem najwyżej 20 nazw i liczbę pozostałych.
5. MAUI przy `Errors.Count > 0` używa `SetError`, a nie `SetSuccess`.

**Nie rób:** nie zmieniaj czasu debounce ani zasad blokowania sesji.

**Test rozstrzygający:** `AutoBackup_ShouldReportIncompleteAndNameFile_WhenFileIsLocked` w `LocalVaultCatalogServiceTests`. Prawdziwy `LocalVaultCatalogService` w katalogu tymczasowym, mapowanie z `AutoBackupEnabled: true` i `DebounceSeconds: 1`, jeden plik otwarty z `FileShare.None`. Czekaj na stan najwyżej 20 s. Oczekuj `Incomplete`, `LastSuccessUtc == null` i nazwy pliku w `Problems`.

**Istniejący test** `AutoBackupEngine_ShouldCoalesceRapidChangesIgnoreTempAndPauseOnLock` dostosuj wyłącznie do nowego typu wyniku.

**Testy w pętli:** projekt `Atlasum.IntegrationTests`, filtr `FullyQualifiedName~AutoBackup|FullyQualifiedName~LocalVaultCatalogServiceTests`.

**Na końcu dodatkowo** build MAUI, bo zmieniasz `Vaults.razor`:

```powershell
dotnet build src/Atlasum.Maui/Atlasum.Maui.csproj -f net10.0-windows10.0.19041.0 -c Release --nologo -clp:ErrorsOnly
```

### Zadanie 3. Manifest v2 i puste katalogi

**Problem (F-02):** kopia nie zapamiętuje pustych katalogów. Git wymaga katalogu `.git/refs`, który po `git gc` jest pusty, więc odtworzone repozytorium nie działa. Obecny manifest powtarza też pełną listę plików w każdej generacji, co uniemożliwi dłuższą historię w zadaniu 5.

**Przeczytaj i wolno zmienić:**

- `src/Atlasum.Vault/Backup/ProjectBackupContract.cs`
- `src/Atlasum.Infrastructure.Vault/ProjectBackupService.cs`: `ReadManifest`, `SerializeManifest`, `SnapshotFolder`, `RestoreFolder`
- nowy plik `src/Atlasum.Infrastructure.Vault/ProjectBackupManifestCodec.cs`
- `tests/Atlasum.IntegrationTests/ProjectBackupAndAutoSyncTests.cs`

**Zrób:**

1. **Zanim zmienisz kod**, utwórz obecną wersją mały manifest i wklej jego JSON do testu jako stałą. To dowód, że stare sejfy da się odczytać.
2. Oddziel model w pamięci od zapisu. Model zachowuje właściwości `Files` i `History[].Files`, bo korzysta z nich UI.
3. Zapis w wersji 2: `version: 2`, tablica `records` z każdym `ProjectFileRecord` zapisanym raz, a `files` i `history[].files` jako indeksy do tej tablicy.
4. Dodaj `directories` do bieżącego indeksu i do każdej generacji: logiczne ścieżki katalogów, w których bezpośrednio nie leży żaden zapisany plik. Pomiń katalogi wykluczone. Dla nieczytelnego katalogu zachowaj poprzednie wpisy.
5. Zmiana samej listy katalogów tworzy nową generację. Popraw warunek wczesnego wyjścia w `SnapshotFolder`.
6. `RestoreFolder` tworzy katalogi przez `LogicalPathValidator.ResolveSafeDestination`, także gdy nie ma plików.
7. Wersję 1 czytaj jak dotąd, a zapisuj już jako 2. Wersja wyższa niż 2 kończy się `VaultException` z komunikatem o nowszej wersji programu.

Nazwa wpisu `__atlasum_project_manifest_v1` zostaje, bo pod nią szukają manifestu istniejące sejfy.

**Nie rób:** nie zmieniaj formatu samego sejfu, `VaultBinaryCodec` ani `VaultPayloadCodec`.

**Testy rozstrzygające:**

- `RestoreFolder_ShouldRecreateEmptyDirectories`
- `SnapshotFolder_ShouldCreateGeneration_WhenOnlyEmptyDirectoryWasAdded`
- `ReadManifest_ShouldReadVersion1AndUpgradeOnNextSnapshot`, na stałej z punktu 1
- `ReadManifest_ShouldRejectNewerVersion`
- `Manifest_ShouldStoreEachFileRecordOnce`: 200 plików i 10 generacji z jedną zmianą każda; rozmiar JSON najwyżej 2 razy większy niż przy jednej generacji

**Testy w pętli:** projekt `Atlasum.IntegrationTests`, filtr `FullyQualifiedName~ProjectBackupAndAutoSyncTests`.

### Zadanie 4. Sprawne repozytorium git

**Problem (F-02):** wykluczenia działają także wewnątrz `.git`, więc gałąź `feature/bin` znika z kopii bez żadnego błędu. Pliki pack większe niż 16 MiB są pomijane.

**Przeczytaj i wolno zmienić:**

- `src/Atlasum.Infrastructure.Vault/ProjectBackupService.cs`: `IsExcluded`, `SnapshotFolder`
- `tests/Atlasum.IntegrationTests/ProjectBackupAndAutoSyncTests.cs`

**Zrób:**

1. Wzorce bez `/` sprawdzaj tylko dla części ścieżki przed segmentem `.git`. `node_modules/x/.git/...` pozostaje więc wykluczone.
2. Wewnątrz `.git` wykluczaj wyłącznie pliki `*.lock`. Git nie pozwala na gałąź z taką końcówką, a odtworzona blokada uniemożliwiłaby pracę.
3. Dla plików w `.git` limit wynosi 64 MiB, czyli maksimum jednego wpisu w sejfie, a nie `MaxFileSizeBytes` mapowania.
4. Plik większy niż 64 MiB w `.git` daje błąd: „repozytorium git nie będzie kompletne w tej kopii”.

**Nie rób:** nie uruchamiaj `git` z kodu produkcyjnego. Tylko test go używa.

**Test rozstrzygający:** `SnapshotAndRestore_ShouldProduceWorkingGitRepository`

- w katalogu tymczasowym: `git init`, dwa commity, gałęzie `feature/bin` i `feature/ok`, `git gc`,
- snapshot, restore do pustego katalogu, `Errors` puste,
- w odtworzonym katalogu `git fsck --full` kończy się kodem 0, a `git rev-parse HEAD` i `git for-each-ref` dają te same wyniki.

Autora commitów podaj przez `-c user.name=... -c user.email=...`, żeby test nie zależał od konfiguracji komputera.

**Znane ograniczenie, wpisz do raportu:** kopia zrobiona w trakcie operacji git może być niespójna. Rozwiązuje to dopiero migawka VSS w F1.

**Testy w pętli:** projekt `Atlasum.IntegrationTests`, filtr `FullyQualifiedName~ProjectBackupAndAutoSyncTests`.

### Zadanie 5. Retencja w czasie i bezpiecznik

**Problem (F-03):** retencja liczy generacje, a nie czas. Przy domyślnych ustawieniach 10 szybkich zmian w ciągu 200 s usuwa wszystkie starsze wersje. Ransomware zrobiłby to samo.

**Decyzja właściciela, wartości proponowane:**

| Zostaje najnowsza generacja z każdej | Ile takich okresów |
| --- | ---: |
| godziny | 24 |
| doby | 7 |
| tygodnia ISO | 13 |
| miesiąca | 12 |
| roku | 3 |

Liczą się tylko okresy, w których jest jakaś generacja, według UTC. Dodatkowo zawsze zostaje `RetentionCount` najnowszych. Trzynaście tygodni daje 90 dni ochrony wersjom, które istniały na koniec tygodnia.

**Przeczytaj i wolno zmienić:**

- nowy plik `src/Atlasum.Vault/Backup/SnapshotRetentionPolicy.cs`
- `src/Atlasum.Vault/Backup/ProjectBackupContract.cs`
- `src/Atlasum.Infrastructure.Vault/ProjectBackupService.cs`, `ProjectBackupManifestCodec.cs`, `LocalVaultPreviewProvider.cs`, `LocalVaultCatalogService.cs`
- `src/Atlasum.Maui/Vaults.razor`, `src/Atlasum.Web/Pages/Vaults.cshtml`, `Vaults.cshtml.cs`: jeden komunikat i jeden przycisk
- `tests/Atlasum.IntegrationTests/ProjectBackupAndAutoSyncTests.cs`, nowy `tests/Atlasum.Vault.Tests/SnapshotRetentionPolicyTests.cs`

**Zrób:**

1. `SnapshotRetentionPolicy.SelectRetained` to czysta funkcja: lista par generacja i czas, bieżący czas, minimalna liczba najnowszych. Wynik to zbiór generacji do zachowania.
2. `SnapshotFolder` dostaje opcjonalny `TimeProvider`.
3. Gdy nic się nie zmieniło, nie dodawaj generacji i nie uruchamiaj retencji.
4. **Bezpiecznik:** jeśli poprzedni indeks miał co najmniej 20 plików, a zmieniono lub usunięto ponad 30% z nich, zapisz nową generację, ale wstrzymaj usuwanie starych dla tego mapowania. Stan wstrzymania zapisz w manifeście.
5. Wstrzymanie zdejmuje tylko użytkownik, przyciskiem „To moje zmiany, wznów porządkowanie historii”.
6. Pełny sejf kończy się czytelnym błędem. Nigdy nie usuwaj historii po to, żeby zmieścić nową generację.

**Nie rób:** nie dodawaj ekranu ustawień retencji.

**Testy rozstrzygające:**

- `Retention_ShouldKeepPreviousDayVersion_WhenFilesChangeRepeatedly`: 100 plików, snapshot dnia 1, w dniu 2 trzydzieści snapshotów co 20 s, za każdym razem zmienia się te same 20 plików. Generacja z dnia 1 odtwarza 20/20 oryginałów.
- `Retention_ShouldHoldCleanup_WhenMostFilesChangeAtOnce`: 50 plików, `RetentionCount: 3`, 15 snapshotów w tej samej godzinie, za każdym razem zmieniają się wszystkie pliki. Pierwsza generacja nadal istnieje.
- `SelectRetained_ShouldBoundHistory`: snapshot co 6 godzin przez dwa lata, wynik najwyżej 59 generacji plus `RetentionCount`.

Czas w testach zapewnia własna podklasa `TimeProvider`. Nie dodawaj pakietu.

**Testy w pętli:**

- polityka: projekt `Atlasum.Vault.Tests`, filtr `FullyQualifiedName~SnapshotRetentionPolicy`,
- snapshoty: projekt `Atlasum.IntegrationTests`, filtr `FullyQualifiedName~ProjectBackupAndAutoSyncTests`.

Na końcu zbuduj też MAUI dla Windows, jak w zadaniu 2.

### Zadanie 6. Dowiązania katalogów

**Problem (F-08):** kopia wchodzi w junctions. Pętla zamieniła w próbie 1 plik w 64 kopie.

**Przeczytaj i wolno zmienić:**

- `src/Atlasum.Infrastructure.Vault/ProjectBackupService.cs`: `EnumerateFilesSafely`
- `src/Atlasum.Vault/Backup/ProjectBackupContract.cs`: `ProjectSnapshotReport`
- `tests/Atlasum.IntegrationTests/ProjectBackupAndAutoSyncTests.cs`

**Zrób:**

1. Nie wchodź do podkatalogu, którego `DirectoryInfo.LinkTarget` nie jest `null`.
2. Dodaj do raportu listę `SkippedLinks`. Dowiązanie nie jest błędem i nie zmienia stanu na „niekompletna”.
3. Folder źródłowy wskazany przez użytkownika może sam być dowiązaniem.

**Nie rób:** nie sprawdzaj `FileAttributes.ReparsePoint`. Pliki OneDrive na żądanie też są reparse points, więc folder OneDrive mógłby wypaść z kopii.

**Test rozstrzygający:** `SnapshotFolder_ShouldNotFollowDirectoryLinks`. Folder z jednym plikiem i dowiązaniem do samego siebie: `cmd /c mklink /J` na Windows, `Directory.CreateSymbolicLink` w innych systemach. Oczekuj `AddedCount == 1` i jednego wpisu w `SkippedLinks`. Przed usunięciem katalogu testowego usuń dowiązanie.

**Testy w pętli:** projekt `Atlasum.IntegrationTests`, filtr `FullyQualifiedName~ProjectBackupAndAutoSyncTests`.

### Zadanie 7. Host Web: katalog sejfów i filtr hosta

**Problem (F-05, F-10):** katalogu sejfów nie da się ustawić, więc w kontenerze sejfy leżą poza wolumenem `/data` i giną razem z nim. Host przyjmuje dowolny nagłówek `Host`, co umożliwia DNS rebinding.

**Przeczytaj i wolno zmienić:**

- `src/Atlasum.Web/DependencyInjection/AtlasumWebServiceCollectionExtensions.cs`: `AddAtlasumVaultHost`
- `src/Atlasum.Web/Program.cs`, `src/Atlasum.Web/appsettings.json`
- `Dockerfile`
- `README.md`: rozdział „Local Vaults”, `docs/reference/LOCAL_VAULT_UI.md`: ścieżki
- `tests/Atlasum.Web.Tests/WebHostEndpointTests.cs`

**Zrób:**

1. `AddAtlasumVaultHost` przyjmuje `IConfiguration` i czyta `Atlasum:Vault:Directory`. Pusta wartość oznacza dzisiejsze zachowanie.
2. W `Dockerfile` dodaj `Atlasum__Vault__Directory=/data/vaults`.
3. W `appsettings.json` dodaj `"AllowedHosts": "localhost;127.0.0.1;[::1]"`. ASP.NET Core włączy filtr sam.
4. Dodaj do każdej odpowiedzi `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer` i `X-Frame-Options: SAMEORIGIN`. Nie `DENY`, bo podgląd PDF w `Vaults.cshtml` używa `iframe` z tego samego adresu.

**Nie rób:** nie dodawaj logowania, HTTPS ani pełnej polityki CSP.

**Testy rozstrzygające:**

- `Request_ShouldBeRejected_WhenHostHeaderIsForeign`: `Host: evil.example` na `/health` daje 400, `localhost` daje 200.
- `AddAtlasumVaultHost_ShouldUseConfiguredDirectory`: osobny `ServiceCollection` z konfiguracją w pamięci; nowy sejf powstaje we wskazanym katalogu.

**Sprawdzone na kopii:** 400 dla obcego hosta, 200 dla `localhost`, `127.0.0.1` i `[::1]`, sejf we wskazanym katalogu, 8/8 testów Web.

**NOT RUN, dla właściciela:** w Dockerze utwórz sejf, usuń kontener, uruchom go ponownie i sprawdź, czy sejf jest.

**Testy w pętli:** projekt `Atlasum.Web.Tests`, bez filtra.

### Zadanie 8. Bramka Windows, release i CI

**Problem (F-25, F-26, F-29):** skrypt bramki nie uruchamia się, komenda MAUI z `release.yml` nie buduje się na SDK 11, a CI nie działa na Windows.

**Przeczytaj i wolno zmienić:**

- `scripts/validate-windows-gate.ps1`
- `src/Atlasum.Maui/Atlasum.Maui.csproj`: tylko jedna nowa linia
- `.github/workflows/ci.yml`, `.github/workflows/release.yml`
- `docs/security/WINDOWS_VALIDATION_GATE.md`
- `README.md`: tylko tabela stanu i lista komend testów

**Zrób w skrypcie:**

1. `$LASTEXITCODE:` zamień na `${LASTEXITCODE}:`. To błąd składni.
2. `-not $IsWindows` zamień na `$env:OS -ne "Windows_NT"`. Zmienna `$IsWindows` nie istnieje w PowerShell 5.1.
3. Parametr `Invoke-Dotnet` zapisz jako `[Parameter(Mandatory)][string[]]$Arguments`. Z `ValueFromRemainingArguments` PowerShell 5.1 skleja tablicę w jeden napis.
4. Usuń stałe liczby testów. Wymagaj: `total > 0`, `executed == total`, `failed == 0`. Liczby zapisz w raporcie JSON.
5. Dodaj `Atlasum.Web.Tests`.
6. Krok „Fresh package consumer” przebuduj tak:
   - katalog `package-consumer` w `[System.IO.Path]::GetTempPath()`, usuwany po teście; w repozytorium `dotnet add package` dopisuje wersje do `Directory.Packages.props`,
   - na czas kroku `$env:NUGET_PACKAGES` wskazuje podkatalog tego katalogu, a potem wraca do poprzedniej wartości; bez tego NuGet weźmie z globalnego cache pakiet z poprzedniego przebiegu i bramka sprawdzi stary kod,
   - źródła pakietów w pliku `nuget.config` z `<clear />`, katalogiem `packages` i nuget.org, a `dotnet add` i `dotnet restore` bez `--source`; SDK 11 na Windows psuje adres `https://` podany obok ścieżki lokalnej.
7. Usuń `-warnaserror`. Czysty build Web ma dziś 65 ostrzeżeń, a opcja przechodziła tylko na buildach przyrostowych. Liczbę ostrzeżeń zapisz w raporcie.

**Zrób poza skryptem:**

8. W `Atlasum.Maui.csproj`, pod `TargetFrameworks`, dodaj:

```xml
<TargetFrameworks Condition="'$(AtlasumMauiTargetFrameworks)' != ''">$(AtlasumMauiTargetFrameworks)</TargetFrameworks>
```

9. W skrypcie i w obu miejscach `release.yml` zamień `-p:TargetFrameworks=` na `-p:AtlasumMauiTargetFrameworks=`.
10. W `ci.yml` dodaj job `windows-latest`: pięć projektów testowych, `dotnet workload install maui-windows` i build MAUI dla Windows.
11. Zaktualizuj tabelę stanu w `README.md` wynikami z raportu, z datą.

**Nie rób:** nie poprawiaj 65 ostrzeżeń. To osobna praca.

**Test rozstrzygający:** przed zmianą skrypt kończy się błędem składni, po zmianie raportem `PASS`:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/validate-windows-gate.ps1
```

Po przebiegu `Directory.Packages.props` musi pozostać bez zmian.

**Sprawdzone na kopii:** po punktach 1–3, 6–9 i ręcznej podmianie liczb skrypt dał 10/10 kroków `PASS` w PowerShell 5.1, z pustym cache NuGet. Punkty 4, 5 i 10 nie były próbowane.

**NOT RUN, dla właściciela:** wynik CI po wypchnięciu gałęzi.

### Zadanie 9. Szybki start SQLite

**Problem (F-18):** cztery repozytoria przy starcie uruchamiają pełne `integrity_check` i `foreign_key_check`. Przy 1 mln plików jedno z nich startuje od 7 do 15 s.

**Przeczytaj i wolno zmienić:**

- `src/Atlasum.Infrastructure/Persistence/SqliteDatabaseMaintenanceService.cs`: `VerifySchema`
- `src/Atlasum.Infrastructure/Persistence/SqliteSchemaMetadata.cs`: `ValidateExistingDatabase`, `StampWhenComplete`
- `tests/Atlasum.IntegrationTests/SqliteDatabaseMaintenanceServiceTests.cs`

**Zrób:**

1. Dodaj do `VerifySchema` parametr `checkContent`, domyślnie `true`. Wartość `false` pomija tylko `ReadIntegrityErrors` i `ReadForeignKeyErrors`. Kontrola tabel, kolumn i definicji zostaje.
2. `ValidateExistingDatabase` i `StampWhenComplete` przekazują `false`.
3. `Verify`, `Backup`, `Restore` i `MigrateLegacySchema` nadal sprawdzają całą treść.

**Nie rób:** nie zmieniaj schematu, trybu WAL ani numeru wersji bazy.

**Test rozstrzygający:** `Open_ShouldSkipContentCheck_WhileVerifyStillReportsOrphanedRows`. Do gotowej bazy dodaj, przy `PRAGMA foreign_keys=OFF`, wiersz `scan_files` z nieistniejącym `scan_id`. Dziś konstruktor `SqliteScanSessionRepository` rzuca `InvalidDataException`. Po zmianie ma się otworzyć, a `Verify` nadal ma zwrócić `IsValid == false`.

**Sprawdzone na kopii:** 1 mln plików, 15,2 s przed i poniżej 0,1 s po zmianie, 107/107 testów integracyjnych.

**Testy w pętli:** projekt `Atlasum.IntegrationTests`, filtr `FullyQualifiedName~Sqlite`.

### Zadanie 10. Android bez jawnych kopii

**Problem (F-11, F-23):** skan kopiuje cały folder do pamięci aplikacji i nigdy go nie usuwa. Kopie i nieszyfrowany katalog mogą trafić do kopii zapasowej Google. Auto-backup działa na tej martwej kopii, więc nie chroni niczego.

**Przeczytaj i wolno zmienić:**

- `src/Atlasum.Maui/Platforms/Android/MainApplication.cs`, `AndroidFolderTreeMaterializer.cs`
- nowy plik `src/Atlasum.Maui/Platforms/Android/Resources/xml/data_extraction_rules.xml`
- `src/Atlasum.Maui/MauiProgram.cs`, `src/Atlasum.Maui/Vaults.razor`
- `src/Atlasum.Infrastructure.Vault/LocalVaultCatalogService.cs`: `RefreshAutoBackupEnginesUnsafe`
- nowy plik `src/Atlasum.Infrastructure/FileSystem/MaterializedFolderCleaner.cs` i jego test w `tests/Atlasum.IntegrationTests`

**Zrób:**

1. Atrybut aplikacji:

```csharp
[Application(AllowBackup = false, DataExtractionRules = "@xml/data_extraction_rules")]
```

2. Plik reguł z sekcjami `cloud-backup` i `device-transfer`. Każda wyklucza domeny `root`, `file`, `database`, `sharedpref`, `external`, `device_root`, `device_file`, `device_database` i `device_sharedpref` z `path="."`. Sam `allowBackup="false"` [nie blokuje przenoszenia między telefonami](https://developer.android.com/identity/data/autobackup) na Androidzie 12 i nowszym u części producentów.
3. `MaterializedFolderCleaner` jest niezależny od platformy i zostawia tylko wskazany podkatalog albo, bez wskazania, najnowszy.
4. Wywołaj go po udanym skopiowaniu folderu i przy starcie aplikacji na Androidzie. Najnowsza kopia zostaje, bo korzysta z niej weryfikacja duplikatów.
5. Na Androidzie nie uruchamiaj silników auto-backupu. Zamiast formularza mapowania pokaż: „Kopia folderów na telefonie jest wyłączona. Aplikacja widzi tylko jednorazową kopię folderu, więc nie zauważyłaby nowych zmian.”

**Nie rób:** nie przepisuj skanera na strumienie. To praca z fazy F4.

**Test rozstrzygający:** `MaterializedFolderCleaner_ShouldKeepOnlyNewestCopy`: trzy podkatalogi, zostaje jeden. Drugi przypadek: katalog główny nie istnieje, brak wyjątku.

**Testy w pętli:** projekt `Atlasum.IntegrationTests`, filtr `FullyQualifiedName~MaterializedFolderCleaner`.

**Druga kontrola:** zbuduj aplikację i sprawdź scalony manifest.

```powershell
dotnet build src/Atlasum.Maui/Atlasum.Maui.csproj -f net10.0-android -c Debug --nologo -clp:ErrorsOnly
Select-String -Path src/Atlasum.Maui/obj/Debug/net10.0-android/android/AndroidManifest.xml -Pattern 'allowBackup="false"', 'dataExtractionRules'
```

**Sprawdzone na kopii:** build PASS, oba atrybuty są w scalonym manifeście.

**NOT RUN, dla właściciela:** na telefonie `adb shell bmgr backupnow com.atlasum.app` powinno zgłosić, że kopia jest niedozwolona.

### Zadanie 11. Sprzętowe AES-GCM

**Problem (F-13):** sejf szyfruje programową implementacją `AesEngine`, ok. 13 razy wolniejszą niż `System.Security.Cryptography.AesGcm`. Implementacja na tablicach jest też podatniejsza na ataki czasowe.

**Przeczytaj i wolno zmienić:**

- `src/Atlasum.Vault/Internal/VaultCrypto.cs`: `Encrypt`, `Decrypt`
- `tests/Atlasum.Vault.Tests/VaultStoreTests.cs`, nowy `VaultCryptoCompatibilityTests.cs`

**Zrób:**

1. **Zanim zmienisz kod**, utwórz obecną wersją mały sejf z jednym wpisem i zapisz go w teście jako stałą Base64, razem z syntetycznym hasłem.
2. Zamień `GcmBlockCipher` na `AesGcm(key, TagLength)`. Układ zostaje ten sam: szyfrogram, a po nim 16 bajtów znacznika.
3. `AuthenticationTagMismatchException` zamień na `InvalidCipherTextException`, bo tego typu oczekuje `VaultStore` i `VaultSession`. Dane krótsze niż 16 bajtów też dają `InvalidCipherTextException`.
4. Przy błędnym znaczniku wyzeruj bufor wyniku.

BouncyCastle zostaje, bo dostarcza Argon2id.

**Nie rób:** nie zmieniaj formatu, parametrów Argon2id ani `Atlasum.SecureSync`.

**Testy rozstrzygające:**

- `Open_ShouldReadVaultWrittenByPreviousImplementation`, na stałej z punktu 1
- `Encrypt_ShouldMatchBouncyCastleByteForByte`: kilka długości, w tym 0 i 1 bajt
- `Decrypt_ShouldThrowInvalidCipherText_WhenAnyByteChanges`

Te testy przechodzą także przed zmianą, bo pilnują zgodności. To wyjątek od punktu 3 bloku wspólnego. Dowodem zmiany jest szybkość: podaj w raporcie czas drobnego zapisu w sejfie 120 MiB przed i po.

**Sprawdzone na kopii:** stary kod czyta sejf nowego i odwrotnie, 54/54 testów, drobny zapis w sejfie 120 MiB: 3,4 s przed i 2,0 s po.

**Testy w pętli:** projekt `Atlasum.Vault.Tests`, bez filtra.

### Zadanie 12. Szkielet integracji z restic

**Warunek:** ADR 0003 ma status `Accepted`, a restic jest zainstalowany. Instalacja przez właściciela:

```powershell
winget install --id restic.restic --exact
$env:ATLASUM_RESTIC_PATH = (Get-Command restic).Source
```

**Problem (F-04, F-17):** nie ma kopii, którą da się odtworzyć na nowym komputerze i która działa bez otwartego sejfu.

**Przeczytaj:** `docs/adr/0003-vault-storage-engine-two-track-and-crypto-agility.md`, [skrypty](https://restic.readthedocs.io/en/stable/075_scripting.html) i [odtwarzanie](https://restic.readthedocs.io/en/stable/050_restore.html) w dokumentacji restic.

**Wolno utworzyć lub zmienić:**

- `src/Atlasum.Application/Backup/`: port `IBackupEngine` i jego rekordy
- `src/Atlasum.Infrastructure.Restic/`: nowy projekt
- `tests/Atlasum.Restic.Tests/`: nowy projekt, tylko na pakietach już obecnych w `Directory.Packages.props`
- `Atlasum.slnx`

**Zrób:**

1. Port ma trzy operacje: kopia, lista snapshotów, odtworzenie. Repozytorium wskazuje logiczny identyfikator. W kontrakcie nie ma hasła ani położenia repozytorium.
2. Adapter dostaje położenia repozytoriów z opcji hosta, a hasło z interfejsu `IResticPasswordSource` zdefiniowanego w projekcie adaptera.
3. Uruchamiaj proces przez `ProcessStartInfo.ArgumentList`, bez powłoki. Hasło przekaż w zmiennej `RESTIC_PASSWORD` ustawionej tylko dla procesu potomnego. Nie zapisuj środowiska w logach.
4. Czytaj równocześnie `stdout` i `stderr`. Każda linia z `--json` to osobny obiekt. Nieznane pola i typy wiadomości ignoruj.
5. Wynik kopii ustal z kodu wyjścia i wiadomości `summary`:

| Kod | Znaczenie | Wynik |
| --- | --- | --- |
| 0 i jest `snapshot_id` | wszystko odczytane | `Complete` |
| 3 | snapshot powstał, części plików nie odczytano | `Incomplete` z listą `item` z `stderr` |
| 10, 11, 12 | brak repozytorium, blokada, złe hasło | `Failed` z osobnym powodem |
| 130 | przerwane | `Cancelled` |
| każdy inny | błąd, także nieznany kod | `Failed` |

6. Anulowanie kończy całe drzewo procesów.
7. Odtwarzaj przez składnię `<snapshot>:<podkatalog>`. Zanim napiszesz kod, sprawdź poleceniem `restic ls latest`, jaką ścieżkę restic zapisuje dla folderu z dysku `C:`.
8. `--use-fs-snapshot` ma być opcją, domyślnie wyłączoną. Bez uprawnień administratora restic przerywa z nią całą komendę.

**Nie rób:** UI, harmonogramu, `forget`, magazynu haseł, repozytoriów zdalnych, usuwania adapterów chmurowych.

**Testy rozstrzygające**, na prawdziwym programie. Atrybut `ResticFactAttribute` ustawia `Skip`, gdy brakuje `ATLASUM_RESTIC_PATH`:

- `BackupAndRestore_ShouldReturnIdenticalTree`: zwykłe pliki, polskie nazwy, pusty katalog i repozytorium git z gałęzią `feature/bin`. Zgodne są lista ścieżek i SHA-256, a `git fsck --full` kończy się kodem 0.
- `Backup_ShouldReportIncompleteAndNameFile_WhenFileIsLocked`, tylko Windows.
- `Backup_ShouldFailWithWrongPassword`: powód inny niż ogólny błąd.
- `Restore_ShouldWork_WithEmptyCache`: nowy, pusty `RESTIC_CACHE_DIR` udaje inny komputer.

Dodaj jeden test bez programu: parser przyjmuje linie z nieznanym polem i nieznanym `message_type`.

**Testy w pętli:** projekt `Atlasum.Restic.Tests`, bez filtra.

W raporcie podaj wersję restic. Test pominięty to `NOT RUN`, a nie `PASS`.

## 6. Po sesji

1. Uruchom bramkę z zadania 8. Oczekiwany wynik: `PASS`.
2. Wykonaj ręczne próby oznaczone `NOT RUN`: kontener, telefon, CI.
3. Uruchom MAUI na Windows z syntetycznym sejfem: create, open, import, lock, reopen, restore.
4. Zaktualizuj stan G0 i G6 w [REAL_DATA_SECURITY_GATES.md](../security/REAL_DATA_SECURITY_GATES.md): data, commit, komenda, wynik.
5. Zapisz rzeczywiste zużycie credits przy każdym zadaniu. To pierwsze prawdziwe dane do planowania F1.

Bramka G0 otwiera się dopiero wtedy, gdy zadania 1–7 mają dowód. Nawet wtedy `.venv`, `bin` i pliki większe niż limit nadal nie trafiają do kopii, a jedyną kopią ważnych danych nie może być sejf V1.
