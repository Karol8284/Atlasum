# Ocena repozytorium

| Pole | Wartość |
| --- | --- |
| Data | 2026-12-30 |
| Podstawa | [audyt kodu](AUDIT_2026-12-30.md), ustalenia F-01 do F-30 |

## 1. Czego używać dziś z prawdziwymi danymi

| Funkcja | Prawdziwe dane dziś | Uzasadnienie |
| --- | --- | --- |
| Skan tylko do odczytu, raporty, katalog | **TAK** | nie zmienia plików; baza katalogu nie jest szyfrowana, więc nazwy plików leżą jawnie |
| Pojedynczy plan operacji na pliku | **TAK, z kopią zapasową** | walidacja, potwierdzenie, dziennik i cofanie są przetestowane |
| Backup i odtworzenie bazy katalogu | **TAK** | dotyczy tylko katalogu, nie plików |
| Widok metadanych Google Drive | **TAK, po własnej próbie** | tylko odczyt; prawdziwe konto NOT RUN |
| Sejf `.vault` | **NIE jako jedyna kopia** | brak testu uruchomieniowego MAUI, audytu i wymiany klucza (F-09) |
| Backup projektów i auto-backup (V7–V8) | **NIE UŻYWAĆ** | potwierdzona utrata danych (F-01, F-02, F-03) |
| Host Web w Dockerze z sejfami | **NIE UŻYWAĆ** | sejfy giną razem z kontenerem (F-05) |
| Zaszyfrowane kopie w Google Drive, OneDrive, Azure i S3 | **NIE UŻYWAĆ** | brak odtworzenia na nowym komputerze i niezgodność z API (F-04, F-14) |
| `SecureSync` | **NIE UŻYWAĆ** | prototyp działający w pamięci |
| Atlasum na Androidzie z prywatnymi folderami | **NIE UŻYWAĆ** | jawne kopie bez sprzątania i systemowy backup do Google (F-11, F-23) |

Do czasu przejścia faz F0 i F1 dane wrażliwe powinny leżeć w Cryptomatorze, a backup powinien robić restic. Oba są dojrzałe i darmowe.

## 2. Klasyfikacja projektów

- **KEEP**: rozwijać w obecnym kształcie.
- **REFACTOR**: zostaje, ale wymaga przebudowy wskazanej części.
- **FREEZE**: tylko poprawki błędów i bezpieczeństwa, bez nowych funkcji.
- **REPLACE OR WRAP**: zastąpić dojrzałym silnikiem albo nim obudować.

### 2.1. `src/`

| Projekt | Decyzja | Dlaczego | Następny krok |
| --- | --- | --- | --- |
| `Atlasum.Core` | **KEEP** | czyste reguły bez zależności, dobre porty | kontrakty zapytań strumieniowych zamiast całej sesji |
| `Atlasum.Application` | **REFACTOR** | 11 serwisów ładuje całą sesję (F-19) | przepisać analizy na zapytania w SQLite |
| `Atlasum.Infrastructure` | **REFACTOR** | wolny start i pełne kopie skanów (F-18, F-20, F-24) | migracja i wspólny pass schematu już wdrożone; szybki skaner pozostaje |
| `Atlasum.Presentation` | **REFACTOR** | `Dashboard.razor` ma 2102 linie | podzielić na strony i komponenty według zadań |
| `Atlasum.Web` | **KEEP** | mały composition root, testy HTTP | filtrowanie hosta, katalog sejfów w konfiguracji |
| `Atlasum.Maui` | **REFACTOR** | praca na wątku UI, model plików na Androidzie | operacje w tle, dostęp do plików przez strumienie |
| `Atlasum.Console` | **REFACTOR** | jeden plik na 1296 linii | po jednej klasie na komendę |
| `Atlasum.Vault` | **FREEZE** | poprawny, ale nieskalowalny format V1 | naprawy bezpieczeństwa; wiedza przechodzi do Toru B |
| `Atlasum.Infrastructure.Vault` | **REFACTOR**, potem **REPLACE OR WRAP** dla backupu | sesje są dobre, backup gubi dane | naprawić F-01, F-02, F-03 i F-06, nie rozbudowywać |
| `Atlasum.SecureSync` | **FREEZE** | wartościowy prototyp bez transportu | wrócić przy decyzji z [ADR 0004](../adr/0004-sync-architecture-cloud-first-and-p2p.md) |
| `Atlasum.Infrastructure.GoogleDrive` | **KEEP** dla metadanych, **REPLACE OR WRAP** dla obiektów | dwie różne odpowiedzialności w jednym projekcie | wydzielić albo usunąć `GoogleDriveEncryptedBlobStore` |
| `Atlasum.Infrastructure.OneDrive` | **REPLACE OR WRAP** | niezgodny z API, nieużywany | restic z rclone |
| `Atlasum.Infrastructure.AzureBlob` | **REPLACE OR WRAP** | niezgodny z SAS, nieużywany | natywny backend restic |
| `Atlasum.Infrastructure.S3` | **REPLACE OR WRAP** | niezgodny z API, nieużywany | natywny backend restic |

Adapterów chmurowych nie warto naprawiać. Poprawienie czterech klientów, podpisów, ponowień i odtwarzania kosztuje więcej niż uruchomienie restic, który ma to gotowe.

### 2.2. `tests/`

| Projekt | Decyzja | Uwagi |
| --- | --- | --- |
| `Atlasum.Core.Tests` | **KEEP** | szybkie testy reguł |
| `Atlasum.IntegrationTests` | **KEEP**, z podziałem | miesza SQLite, konsolę, sejf i chmurę; wydzielić testy sejfu i backupu |
| `Atlasum.Vault.Tests` | **KEEP** | dodać wektory zgodności formatu V1 |
| `Atlasum.SecureSync.Tests` | **FREEZE** | razem z projektem |
| `Atlasum.Web.Tests` | **KEEP** | najszybsza droga do dowodów o bezpieczeństwie hosta |

Brakuje trzech rodzajów testów: odtworzenia po awarii od początku do końca, zachowania przy błędach dysku oraz wydajności z progiem liczbowym.

## 3. Mocne strony dla portfolio

| Poziom | Co już to pokazuje | Czego brakuje do przekonania recenzenta |
| --- | --- | --- |
| **Junior** | czysty podział projektów, 210 testów, CPM, analizatory, czytelne nazwy | licencja, aktualny README, zrzuty ekranu |
| **Mid** | plan operacji z walidacją, zatwierdzeniem, dziennikiem i cofaniem; OAuth z PKCE; testy HTTP; atomowy zapis z wstrzykiwaniem awarii | testy na granicy z prawdziwym systemem, migracje schematu, CI na Windows |
| **Senior** | model zagrożeń V3, jawne granice sekretów, ADR z odrzuconymi opcjami | dowód odtworzenia, pomiary jako kryterium decyzji, świadome wycofanie własnego kodu na rzecz dojrzałego |

Najsilniejsza historia do opowiedzenia na rozmowie jest już w repozytorium. Autor sprawdził własny backup, udowodnił testem cichą utratę danych, naprawił ją i zdecydował, których części nie pisać samemu.

Co osłabia odbiór dziś:

- osiem dużych wersji w trzy miesiące sugeruje szerokość bez głębi,
- status `DONE` przy niedokończonych funkcjach podważa wiarygodność pozostałych dowodów,
- adaptery z testami na atrapach, które przepuściły błędy znane z dokumentacji,
- commit z tagiem `v8.0.0` przy pakiecie sejfu w wersji `4.0.0-technical-preview.1` i aplikacji w wersji `1.0`.

## 4. Dług techniczny według kosztu zwłoki

| Dług | Ustalenia | Co się stanie, jeśli poczeka |
| --- | --- | --- |
| Backup gubi dane | F-01, F-02, F-03, F-06, F-08 | realna, cicha strata przy codziennym użyciu |
| Sejfy w kontenerze | F-05 | utrata przy pierwszym restarcie |
| Otwarty nagłówek `Host` | F-10 | złośliwa strona może rozmawiać z lokalnym hostem |
| Niedziałające bramki | F-25, F-26, F-29 | regresje na Windows wyjdą dopiero u użytkownika |
| Brak migracji schematu SQLite | częściowo naprawione | wersja 1 tworzy zweryfikowaną kopię przed transakcyjną migracją do wersji 2; pełny model skali F2 pozostaje następnym etapem |
| Wolny start i pełne ładowanie sesji | F-18, F-19 | aplikacja stanie się bezużyteczna po pierwszym skanie całego archiwum |
| Duże pliki UI i konsoli | rozdział 4 audytu | coraz droższe zmiany i konflikty przy pracy z AI |

## 5. Granice, których nie wolno naruszyć

1. `Application` i `Presentation` nie przyjmują haseł, kluczy, tokenów ani fizycznych ścieżek sejfu.
2. Skan i źródło backupu są tylko do odczytu.
3. Zmiana pliku użytkownika przechodzi przez plan, walidację i potwierdzenie.
4. Połączenia SQLite używają `Pooling=False`.
5. Host Web nasłuchuje na `localhost`; w Dockerze port jest wystawiony wyłącznie na `127.0.0.1`.
6. Format V1 sejfu musi pozostać odczytywalny do czasu gotowego narzędzia migracji.
