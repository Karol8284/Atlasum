# 0006 — Archiwum 6–8 TB na wielu dyskach

- **Status:** Proposed
- **Date:** 2026-12-30

## Context

Właściciel ma realnie 6–10+ TB danych rozłożonych na kilku fizycznych dyskach (część prawie pełna) i chce połączyć je w spójny widok, uporządkować zawartość oraz mieć prosty dostęp bez utraty niezależności pojedynczego dysku.

Pomiary na szybkim laptopie z NVMe, dane syntetyczne ([audyt](../architecture/AUDIT_2026-12-30.md), rozdział 9):

| Operacja | 2 mln plików |
| --- | ---: |
| Zapis skanu | 98 s |
| Rozmiar bazy na jeden skan | 910 MiB |
| Start czterech repozytoriów SQLite | ok. 68 s |
| Jedna analiza | 10,9 s i 565 MiB RAM |

Na starszym komputerze z dyskami talerzowymi będzie wolniej. Dodatkowo:

- dysk nie ma trwałej tożsamości, więc po zmianie litery katalog go nie rozpozna,
- duplikaty są szukane tylko w obrębie jednego skanu (F-21),
- plan operacji obejmuje jeden plik w jednym folderze (F-22).

Założenie: 1–3 mln plików. Prawdziwa liczba będzie znana po pierwszym skanie.

## Decision

### 1. Atlasum nie łączy dysków samo

| System starszego PC | Rozwiązanie | Uwagi |
| --- | --- | --- |
| Windows | StableBit DrivePool i SnapRAID | DrivePool jest płatny |
| Linux | mergerfs i SnapRAID | bezpłatne, wymaga znajomości Linuksa |
| Dowolny, na początek | osobne dyski bez łączenia | Atlasum i tak pokazuje je w jednym katalogu |

We wszystkich wariantach każdy dysk pozostaje zwykłym, czytelnym dyskiem. SnapRAID nadaje się do rzadko zmienianych filmów i zdjęć, a nie do projektów i baz danych. [Nie zastępuje kopii](https://www.snapraid.it/faq).

Zaczynamy bez łączenia. Potrzebę poolingu ocenimy po uporządkowaniu danych, bo ich ilość się zmieni.

### 2. Dysk ma tożsamość

Katalog zapisuje dysk pod trwałym identyfikatorem: identyfikator woluminu z systemu, numer seryjny, rozmiar i nazwa nadana przez użytkownika. Ścieżki plików są względne wobec dysku. Dysk odłączony pozostaje widoczny i przeszukiwalny.

Stan implementacji F2: schemat 2 zapisuje `storage_volumes` oraz opcjonalne
powiązanie `scan_sessions.storage_volume_id`. Host Windows rozpoznaje wolumin
przez numer seryjny `GetVolumeInformation`; pojemność jest metadanymi, a nie
częścią identyfikatora. Linux, Android i przypadki bez
stabilnego identyfikatora pozostawiają powiązanie jako `NULL`, zamiast
wynajdywać nietrwały identyfikator. Dalszy etap doda parsery specyficzne dla
tych platform i rozstrzyganie kolizji dysków sklonowanych.

### 3. Schemat SQLite w wersji 2

- klucze całkowite zamiast GUID w każdym wierszu, czas jako liczba,
- jeden bieżący stan dysku i osobny dziennik zmian zamiast pełnej kopii przy każdym skanie,
- tabela skrótów powiązana z rozmiarem i datą modyfikacji,
- indeks pełnotekstowy FTS5 dla nazw i ścieżek,
- migracje krok po kroku z kopią bazy przed zmianą.

### 4. Szybki start, zapytania zamiast ładowania

- Przy starcie sprawdzana jest tylko tożsamość i wersja bazy, raz dla wszystkich repozytoriów. Pełna kontrola integralności działa na żądanie i przed kopią bazy.
- Analizy są zapytaniami SQL z limitem i stronicowaniem. Żaden serwis nie ładuje całego skanu.

Stan implementacji F2: wszystkie repozytoria używają wspólnego initializera,
który wykonuje migrację, DDL i kontrolę schematu raz na ścieżkę procesu.
Przywrócenie bazy unieważnia ten cache przed kolejnym użyciem. Pełne
`integrity_check` nadal działa tylko w operacji maintenance.

Pierwsze użycia paginacji obejmują analizę sygnatur plików i adnotacje
katalogu: podgląd korzysta z lekkiego `ScanSessionSummary`, stałego LIMIT/OFFSET
oraz punktowego wyszukania ścieżki, bez materiałizacji pełnej sesji.

### 5. Skan przyrostowy

Kolejny skan porównuje rozmiar i datę, a zapisuje tylko różnice. Skaner czyta metadane jednym przebiegiem `FileSystemEnumerable`, co w pomiarze było ok. 5 razy szybsze. Dziennik USN i odczyt MFT to późniejsze optymalizacje, bo wymagają uprawnień administratora.

Stan implementacji F2: schemat 3 przechowuje `base_scan_id` i łańcuch delt
`scan_files`: kolejne sesje zapisują tylko dodane lub zmienione pliki oraz
tombstony usunięć. Odczyty odtwarzają pełny stan sesji z ostatniej zmiany dla
każdej ścieżki; pierwsza sesja pozostaje pełnym punktem bazowym. Migracja z
wersji 2 jest transakcyjna i tworzy kopię przed zmianą. `LocalFileSystemScanner`
odczytuje atrybuty, rozmiar i czasy z `FileSystemEnumerable`, bez osobnego
odpytania systemu o każdy plik. Sesja z błędem odczytu nie publikuje tombstone’ów:
brak wpisu przy niepełnym skanie zachowuje poprzedni stan zamiast interpretować
nieznany obszar jako usunięcie.
Przy nakładających się skanach baza delty jest wybierana w transakcji
zakończenia, z najnowszej ukończonej sesji dla tego samego katalogu i woluminu.
Wybór pomija sesje mające ukończonego następcę, aby jednakowe lub odwrócone
czasy zakończenia nie cofały bazy w istniejącym łańcuchu.
Przy wielu historycznych gałęziach końcówki są porządkowane według maksymalnego
czasu w swoim łańcuchu, następnie jego długości. Rozszerzenie wybranej gałęzi
zachowuje lub zwiększa ten czas i zwiększa długość, więc nie oddaje pierwszeństwa
starszej gałęzi nawet po cofnięciu zegara.
Pełny skan nadal usuwa brakujące pliki; skan z błędami zachowuje również stan
opublikowany przez skan zakończony w międzyczasie.

### 6. Duplikaty w trzech etapach

1. Ten sam rozmiar, na wszystkich znanych dyskach.
2. Skrót pierwszych i ostatnich 64 KiB.
3. Pełny skrót tylko dla pozostałych par.

Skróty są zapamiętywane. Rozszerzenie nie jest warunkiem. Twarde dowiązania nie liczą się jako odzyskane miejsce. Użytkownik wskazuje folder referencyjny, z którego nic nie jest usuwane.

Etapy są konieczne, bo pełne odczytanie 8 TB przy 150 MB/s to ok. 15 godzin ciągłej pracy dysku.

### 7. Plan zbiorczy

- Plan zawiera wiele operacji i wiele katalogów głównych, a dziennik prowadzi stan każdej z nich.
- Przerwany plan można wznowić. Status `Running` po awarii jest wykrywany przy starcie.
- Przeniesienie między dyskami przebiega w kolejności: kopia, wymuszenie zapisu na nośnik, ponowny odczyt i porównanie skrótu, dopiero potem usunięcie źródła do Kosza.
- Plan nie może usunąć ostatniej znanej kopii pliku.

### 8. Logiczny sejf wielodyskowy, wspólny punkt wejścia i routing zapisu (F3)

- **Brak jednego kontenera rozlanego po wielu dyskach:** każdy dysk przechowuje własny, samodzielny magazyn/sejf (np. Cryptomator lub restic). Awaria lub odłączenie jednego dysku nie blokuje pozostałych i nie niszczy reszty archiwum.
- **Jeden punkt wejścia z podfolderami = dyskami:** zamiast mnożyć litery dysków w Windows (np. `V:`, `W:`, `X:`, `Y:`) i bez pisania własnego systemu plików przed F6 ([ADR 0002](0002-virtual-encrypted-drive-and-ide-workflow.md)), Atlasum utrzymuje jeden katalog główny (mount point lub jedną literę dysku), a każdy podłączony dysk montuje się w nim jako podfolder pod swoją stałą nazwą (np. `HDD-5.5TB`, `HDD-3.63TB`, `Przenosny-2TB`).
- **Jedno odblokowanie i widok `OFFLINE`:** w Atlasum użytkownik odblokowuje podłączone dyski należące do logicznego sejfu wspólnie i przeszukuje cały katalog w jednym miejscu. Po odłączeniu dysku jego podfolder nie jest zamontowany, ale katalog SQLite nadal pokazuje dokładnie, do jakich folderów i plików brakuje dostępu (`OFFLINE` + nazwa dysku).
- **Wybór dysku przy zapisie:** dodając dane przez Atlasum użytkownik może wskazać konkretny dysk albo wybrać tryb „Automatycznie” — wtedy Atlasum wybiera podłączony dysk z największą ilością wolnego miejsca powyżej progu bezpieczeństwa (omijając dyski zapełnione pod korek).
- **Dowolna nazwa folderu na dysku:** Atlasum pozwala nadać własną, neutralną nazwę folderowi docelowemu repozytorium/sejfu bez narzucania w nazwie słów `vault` ani `backup`.

## Budżety

| Miara | Cel przy 5 mln plików |
| --- | --- |
| Start aplikacji | poniżej 2 s |
| Wyszukanie po nazwie | poniżej 1 s |
| Pamięć podczas analizy | poniżej 300 MiB |
| Skan bez zmian na dysku talerzowym | do ustalenia po pierwszym pomiarze na starszym PC |

## Kolejność porządkowania starych dysków

1. Odczytać stan SMART każdego dysku. Dysk z błędami kopiować w pierwszej kolejności.
2. Zeskanować dysk tylko do odczytu i nadać mu nazwę.
3. **Skopiować klasy A i B na zdrowy dysk oraz do restic, zanim cokolwiek zostanie usunięte.**
4. Znaleźć duplikaty na wszystkich dyskach.
5. Zatwierdzić plan zbiorczy małymi partiami.
6. Dopiero na uporządkowanym zbiorze włączyć SnapRAID i ewentualny pooling.
7. Stary dysk odłożyć na 90 dni, zanim zostanie wyczyszczony.

## Alternatives considered

1. **Własny pooling lub parzystość.** Błąd oznacza utratę całego archiwum, a gotowe narzędzia istnieją.
2. **Storage Spaces.** Wbudowane w Windows, ale pojedynczy dysk przestaje być samodzielnie czytelny.
3. **PostgreSQL zamiast SQLite.** Nie rozwiązuje problemu: wąskim gardłem jest sposób użycia, a nie silnik. Komplikuje instalację.
4. **Zostawić obecny schemat i tylko dodać indeksy.** Nie usuwa pełnych kopii skanów ani braku tożsamości dysku.

## Consequences & risks

- **Korzyść:** jeden katalog wszystkich dysków, także leżących w szufladzie.
- **Koszt:** migracja istniejących baz. Obecny kod odrzuca bazę o innej wersji, więc mechanizm migracji musi powstać pierwszy.
- **Ryzyko:** stary dysk może ulec awarii podczas intensywnego czytania. Dlatego kopia wyprzedza analizę duplikatów.
- **Ryzyko:** dwa dyski sklonowane sektor po sektorze mają ten sam identyfikator woluminu. Rozstrzyga numer seryjny i pytanie do użytkownika.

## Review conditions

- Pierwszy skan pokaże więcej niż 5 mln plików.
- Budżet startu lub pamięci nie zostanie osiągnięty po zmianie schematu.
- Starszy komputer dostanie rolę stałego serwera NAS.
