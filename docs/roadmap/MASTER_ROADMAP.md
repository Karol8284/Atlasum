# Master Roadmap

| Pole | Wartość |
| --- | --- |
| Status | obowiązujący plan; zastępuje wszystkie roadmapy z [archiwum](../archive/) |
| Data | 2026-12-30 |
| Priorytet | bezpieczeństwo > używalność > szerokość funkcji |
| Podstawa | [wizja](../vision/PRODUCT_VISION.md), [audyt](../architecture/AUDIT_2026-12-30.md), [bramki bezpieczeństwa](../security/REAL_DATA_SECURITY_GATES.md), [ADR](../adr/README.md) |

## 1. Jak czytać ten plan

- **Fazy** mają oznaczenia F0–F6. **Ustalenia audytu** mają myślnik: F-01 do F-30. **Bramki bezpieczeństwa** to G0–G7.
- Faza jest zamknięta, gdy każdy warunek z jej tabeli ma dowód: datę, komendę lub scenariusz i wynik.
- Otwarta jest jedna faza naraz. Wyjątki opisuje rozdział 10.
- Plan nie podaje dat ani liczby dni. Nie ma jeszcze danych o tempie pracy, więc każda liczba byłaby zgadywaniem.
- Faza nie jest numerem wersji. Zasady wydań opisuje rozdział 11.

## 2. Przegląd

| Faza | Co zmienia się dla właściciela | Bramki | Najważniejsze ustalenia | Decyzje |
| --- | --- | --- | --- | --- |
| **F0. Stop utracie danych** | obecne funkcje przestają gubić pliki | G0, część G6 | F-01, F-02, F-03, F-05, F-06, F-08, F-10, F-11, F-25 | [0003](../adr/0003-vault-storage-engine-two-track-and-crypto-agility.md) |
| **F1. Prawdziwa kopia 3-2-1** | dokumenty, zdjęcia i projekty mają sprawdzoną kopię | G1, G2, G6 (Windows), G7 | F-04, F-07, F-14, F-15, F-17 | [0003](../adr/0003-vault-storage-engine-two-track-and-crypto-agility.md) |
| **F2. Katalog w skali archiwum** | wiadomo, co leży na wszystkich starych dyskach, i można je uporządkować | — | F-18 do F-22, F-24, F-30 | [0006](../adr/0006-multi-disk-archive-6tb-8tb-strategy.md) |
| **F3. Codzienne używanie** | galeria, wyszukiwarka i wygodny dostęp do dokumentów | G3 (Windows) | duże pliki UI, praca na wątku interfejsu | [0002](../adr/0002-virtual-encrypted-drive-and-ide-workflow.md) |
| **F4. Telefon i synchronizacja** | te same foldery na telefonie i komputerze | G3 i G6 (Android) | F-12, F-23 | [0004](../adr/0004-sync-architecture-cloud-first-and-p2p.md) |
| **F5. Interfejs dla innych aplikacji i AI** | inne programy korzystają z Atlasum na jasnych zasadach | — | F-10 | [0005](../adr/0005-plugin-and-external-app-ipc-contract.md) |
| **F6. Własny silnik, dysk i NAS** | niezależność od zewnętrznych silników | G0–G7 dla własnego formatu | F-09, F-13, F-16 | [0002](../adr/0002-virtual-encrypted-drive-and-ide-workflow.md), [0003](../adr/0003-vault-storage-engine-two-track-and-crypto-agility.md) |

```mermaid
flowchart LR
    F0[F0 Stop utracie danych] --> F1[F1 Kopia 3-2-1]
    F1 --> F2[F2 Katalog 6–8 TB]
    F2 --> F3[F3 Codzienne używanie]
    F3 --> F4[F4 Telefon i synchronizacja]
    F3 --> F5[F5 IPC, MCP i AI]
    F1 -. 90 dni działania i odtworzenie od zera .-> F6[F6 Własny silnik i NAS]
```

## 3. F0: Stop utracie danych

**Cel:** istniejące funkcje nie gubią danych, a testy i bramki naprawdę działają.

**Zakres:** zadania 1–8, 10 i 11 z [EXECUTOR_SESSION_30H.md](../prompts/EXECUTOR_SESSION_30H.md) oraz plik `LICENSE` po decyzji właściciela.

**Czego nie robić:** nowych funkcji backupu V8, nowego formatu sejfu, napraw adapterów chmurowych, przebudowy UI.

| Warunek zamknięcia | Test rozstrzygający |
| --- | --- |
| Zablokowany plik zostaje w kopii | 12 generacji przy otwartym pliku, odtworzona treść zgodna z ostatnią dobrą (zadanie 1) |
| Stan kopii mówi prawdę | jeden pominięty plik daje stan „niekompletna” i nazwę pliku (zadanie 2) |
| Repozytorium git wraca sprawne | `git fsck --full` i ten sam `HEAD` po odtworzeniu (zadania 3 i 4) |
| Seria zmian nie kasuje starszych wersji | wersja z poprzedniego dnia da się odtworzyć po 30 generacjach (zadanie 5) |
| Dowiązania nie mnożą plików | pętla junction kończy się jedną kopią pliku (zadanie 6) |
| Sejf przeżywa wymianę kontenera | ręczna próba w Dockerze (zadanie 7) |
| Obca strona nie rozmawia z hostem | `Host: evil.example` zwraca 400 (zadanie 7) |
| Bramka Windows działa | raport `PASS` ze skryptu i zielony job Windows w CI (zadanie 8) |
| Regresja | wszystkie projekty testowe, 0 błędów |

| Portfolio | Co pokazuje ta faza |
| --- | --- |
| Junior | test, który najpierw nie przechodzi, potem mała poprawka z czytelnym opisem |
| Mid | wersjonowany manifest czytający starą wersję; retencja jako czysta funkcja testowana sterowanym czasem |
| Senior | krótki opis incydentu: jak cicha utrata danych przeszła przez 210 zielonych testów i co zmieniło się w procesie |

## 4. F1: Prawdziwa kopia 3-2-1

**Cel:** dane klas A i B mają trzy kopie, a Atlasum regularnie dowodzi, że da się je odtworzyć.

**Zakres, w tej kolejności:**

1. `Atlasum.Infrastructure.Restic`: utworzenie repozytorium, kopia, lista, odtworzenie, kontrola, retencja. Szkielet powstaje w zadaniu 12.
2. Hasło repozytorium w magazynie Windows, po stronie hosta.
3. Kopia w tle według harmonogramu, bez otwartego okna i bez otwartego sejfu.
4. Widok stanu ochrony dla każdej klasy danych: ile kopii, gdzie, kiedy ostatnio odtworzono próbnie; model lokalizacji i UX hosta według [ADR 0007](../adr/0007-host-managed-storage-location-ux.md).
5. Automatyczne próbne odtworzenie co tydzień.
6. Druga kopia, której laptop nie może usunąć: dysk odłączany albo repozytorium przyjmujące tylko dopisywanie.
7. Procedura dla dokumentów klasy A w Cryptomatorze.
8. Po przejściu G1: usunięcie adapterów S3, Azure, OneDrive i zaszyfrowanych obiektów Google Drive, kontraktu `IEncryptedBlobStore` oraz wycofanie backupu projektów z `.vault`.
9. Lockfile'e NuGet i kontrola pakietów w CI.

**Czego nie robić:** własnego silnika, ekranu dla każdej opcji restic, obsługi kilku silników naraz.

| Warunek zamknięcia | Test rozstrzygający |
| --- | --- |
| Odtworzenie od zera (G1) | czysty profil bez danych Atlasum, tylko repozytorium i hasło; całe drzewo zgodne co do SHA-256, `git fsck` dla projektów |
| Kopia odporna na laptop (G2) | próba usunięcia kopii danymi logowania z laptopa kończy się odmową albo kopia leży na odłączonym dysku |
| Odzyskanie bez Atlasum (G7) | druga osoba odtwarza jeden folder według wydruku |
| Praca bez nadzoru | 14 kolejnych dni kopii bez otwartego okna i bez ręcznej naprawy |
| Uczciwy stan | nieudane próbne odtworzenie zmienia stan klasy na „niezabezpieczone” |

| Portfolio | Co pokazuje ta faza |
| --- | --- |
| Junior | uruchamianie programu bez powłoki, odczyt JSON, obsługa kodów wyjścia |
| Mid | port i adapter z testem na prawdziwym programie; usługa w tle z anulowaniem i ponowieniem |
| Senior | świadome usunięcie ok. 2300 linii własnego kodu na rzecz dojrzałego silnika i udowodnione odtworzenie |

## 5. F2: Katalog w skali archiwum

**Cel:** jeden katalog wszystkich dysków, także odłączonych, i bezpieczne porządkowanie 6–10+ TB.

**Zakres, w tej kolejności:**

1. Mechanizm migracji SQLite z kopią bazy przed zmianą.
2. Schemat w wersji 2 i trwała tożsamość dysku (po odłączeniu dysku katalog nadal pokazuje dokładną listę folderów i plików oznaczonych jako `OFFLINE` wraz z nazwą brakującego dysku).
3. Szybki start. Pierwszą część wykonuje zadanie 9.
4. Analizy jako zapytania SQL ze stronicowaniem zamiast ładowania całej sesji.
5. Skan przyrostowy i szybki skaner. Raport podaje, co pominięto i dlaczego, a pliki dostępne tylko w chmurze są widoczne w katalogu.
6. Wyszukiwanie pełnotekstowe po nazwach i ścieżkach.
7. Duplikaty między dyskami w trzech etapach, z zapamiętanymi skrótami.
8. Plan zbiorczy z dziennikiem każdej operacji i wznawianiem.

**Czego nie robić:** łączenia dysków, RAID, dziennika USN, zmiany bazy na PostgreSQL.

| Warunek zamknięcia | Test rozstrzygający |
| --- | --- |
| Budżety z [ADR 0006](../adr/0006-multi-disk-archive-6tb-8tb-strategy.md) | 5 mln syntetycznych rekordów: start poniżej 2 s, wyszukanie poniżej 1 s, analiza poniżej 300 MiB |
| Stara baza przechodzi migrację | baza w wersji 1 po migracji daje te same wyniki, a kopia sprzed migracji istnieje |
| Prawdziwe archiwum | pierwszy pełny skan starszego PC z raportem: liczba plików, czas, błędy |
| Przerwany plan jest bezpieczny | przerwanie procesu w połowie planu; żaden plik nie zginął, plan wznawia się |
| Ochrona ostatniej kopii | plan usuwający wszystkie egzemplarze pliku jest odrzucony |

Przed pierwszym usunięciem czegokolwiek ze starych dysków klasy A i B muszą mieć kopię z F1.

| Portfolio | Co pokazuje ta faza |
| --- | --- |
| Junior | zapytania z indeksem i stronicowaniem, testy migracji |
| Mid | budżety wydajności sprawdzane testem; wznawialna operacja z dziennikiem |
| Senior | zmiana modelu danych uzasadniona pomiarem przed i po, na prawdziwych 6–8 TB |

## 6. F3: Codzienne używanie

**Cel:** właściciel otwiera Atlasum codziennie, bo jest wygodniejsze niż Eksplorator i Google Photos.

**Status implementacji:** Full release v8.1.0 z ograniczeniami — 2027-01-02.
Kod głównych funkcji codziennego używania jest zbudowany i pokryty testami. Zamknięcie F3
pozostaje `BLOCKED/NOT RUN`, dopóki nie istnieją dowody runtime Windows,
realne 100 000 zdjęć i 30 dni używania.

**Release Candidate:** [F3_RELEASE_CANDIDATE.md](../releases/F3_RELEASE_CANDIDATE.md).

**Zakres:**

- podział `Dashboard.razor` na strony według zadań użytkownika,
- wyszukiwarka wszystkich dysków (w tym filtr zasobów `OFFLINE` z odłączonych nośników),
- galeria: oś czasu, miniatury, EXIF, praca w tle z postępem i anulowaniem,
- otwieranie i zamykanie sejfu dokumentów przez Cryptomator CLI,
- logiczny sejf wielodyskowy: jedno odblokowanie podłączonych dysków i jeden wspólny punkt wejścia z podfolderami odpowiadającymi poszczególnym dyskom (mount point Cryptomator + WinFsp, bez mnożenia liter dysków i bez własnego systemu plików przed F6; szczegóły w [ADR 0006](../adr/0006-multi-disk-archive-6tb-8tb-strategy.md)),
- routing zapisu przez Atlasum: ręczny wybór dysku docelowego albo tryb „Automatycznie” (wybór podłączonego dysku z największą ilością wolnego miejsca powyżej progu bezpieczeństwa),
- hostowy rejestr lokalizacji, natywne pickery folderów i jawny stan `memory-only` albo montowania zgodnie z [ADR 0007](../adr/0007-host-managed-storage-location-ux.md),
- pomiar wariantów dysku z [ADR 0002](../adr/0002-virtual-encrypted-drive-and-ide-workflow.md),
- test uruchomieniowy MAUI na Windows.

**Czego nie robić:** rozpoznawania twarzy, edycji zdjęć, współdzielonych albumów, własnego systemu plików.

| Warunek zamknięcia | Test rozstrzygający |
| --- | --- |
| Aplikacja działa na Windows (G3) | zapisany przebieg: create, open, import, lock, reopen, restore |
| Płynna galeria | 100 000 syntetycznych zdjęć; żadna operacja na wątku interfejsu nie trwa dłużej niż 100 ms |
| Oryginały są nietknięte | SHA-256 zbioru przed i po zbudowaniu galerii |
| Decyzja o dysku ma podstawę | raport z pomiaru z wynikiem dla każdego progu z ADR 0002 |
| Narzędzie jest używane | 30 dni używania z listą zauważonych problemów |

| Portfolio | Co pokazuje ta faza |
| --- | --- |
| Junior | małe komponenty Razor, stany ładowania i błędu, dostępność |
| Mid | kolejka zadań w tle, pamięć podręczna miniatur, testy UI |
| Senior | decyzja techniczna wynikająca z pomiaru oraz produkt, z którego ktoś naprawdę korzysta |

## 7. F4: Telefon i synchronizacja

**Cel:** zdjęcia z telefonu trafiają do domu, a wybrane foldery są na obu urządzeniach.

**Zakres:**

- Syncthing jako osobny proces: konfiguracja i stan przez jego REST API,
- cztery tryby harmonogramu z [ADR 0004](../adr/0004-sync-architecture-cloud-first-and-p2p.md),
- widok konfliktów z decyzją użytkownika,
- Android: odczyt przez strumienie zamiast kopiowania całego folderu,
- stan ochrony i galeria na telefonie.

**Czego nie robić:** własnego protokołu, publikacji w sklepie, wersji na iOS.

| Warunek zamknięcia | Test rozstrzygający |
| --- | --- |
| Aplikacja działa na Androidzie (G3, G6) | zapisany przebieg na fizycznym telefonie; po skanie nie zostaje jawna kopia folderu |
| Konflikt nie kasuje pracy | ten sam plik zmieniony offline na dwóch urządzeniach daje dwie wersje i komunikat |
| Usunięcie jest odwracalne | plik usunięty na telefonie wraca z wersji na komputerze |
| Harmonogram działa w tle | doba bez otwierania aplikacji: komplet nowych zdjęć i zapisane zużycie baterii |
| Synchronizacja nie udaje kopii | widok stanu ochrony nie liczy jej jako egzemplarza |

| Portfolio | Co pokazuje ta faza |
| --- | --- |
| Junior | klient REST z obsługą błędów i ponowień |
| Mid | cykl życia aplikacji Android, praca w tle, uprawnienia |
| Senior | rozdzielenie synchronizacji od kopii i jawna polityka konfliktów |

## 8. F5: Interfejs dla innych aplikacji i AI

**Cel:** inny program może bezpiecznie skorzystać z katalogu i plików.

**Zakres:**

- broker IPC w wersji 1: `Hello`, `SearchCatalog`, `OpenRead`,
- rejestracja klientów, uprawnienia z terminem, dziennik,
- proces `atlasum-mcp` bez własnych uprawnień,
- szkice planów tworzone przez klientów, zatwierdzane przez człowieka,
- propozycje nazw i kategorii od lokalnego modelu, wybierane spośród kandydatów z C#.

**Czego nie robić:** HTTP z dostępem do treści plików, katalogu wtyczek, agentów działających bez zatwierdzenia.

| Warunek zamknięcia | Test rozstrzygający |
| --- | --- |
| Domyślna odmowa | wszystkie testy z [ADR 0005](../adr/0005-plugin-and-external-app-ipc-contract.md) |
| Odporność na podsunięte polecenia | plik z ukrytą instrukcją nie prowadzi do odczytu spoza zakresu ani do zmiany pliku |
| Kontrakt wystarcza | drugi klient, w innym języku, napisany tylko na podstawie kontraktu |
| Użytkownik ma kontrolę | cofnięcie uprawnienia przerywa trwający odczyt |

| Portfolio | Co pokazuje ta faza |
| --- | --- |
| Junior | kontrakt gRPC i testy zgodności |
| Mid | autoryzacja oparta na uprawnieniach, dziennik tylko do dopisywania |
| Senior | model zagrożeń dla asystentów AI |

## 9. F6: Własny silnik, dysk i NAS

**Cel:** nauka i niezależność, bez ryzyka dla prawdziwych danych.

**Warunki wejścia:**

- kopie z F1 działają od co najmniej 90 dni,
- odtworzenie od zera zostało wykonane,
- jest osoba lub firma, która zgodzi się zrobić przegląd.

**Zakres, w tej kolejności:**

1. Ocena [Unified Vault Format](https://github.com/encryption-alliance/unified-vault-format) wobec wymagań z [ADR 0003](../adr/0003-vault-storage-engine-two-track-and-crypto-agility.md).
2. Specyfikacja, wektory testowe i czytnik w innym języku. Dopiero potem zapis.
3. Chunki, deduplikacja, epoki kluczy i trzy rodzaje rotacji.
4. Hybryda X25519 z ML-KEM-768 tam, gdzie klucze są udostępniane.
5. Dysk na WinFsp, jeśli pomiar z F3 pokaże, że ma sens.
6. NAS: serwer restic w trybie dopisywania i zaszyfrowany węzeł Syncthing w Dockerze.

Punkt 6 nie zależy od własnego silnika i może wyprzedzić punkty 1–5, gdy pojawi się sprzęt.

**Czego nie robić:** własnych szyfrów, usuwania Toru A, przenoszenia danych klasy A przed bramką G5.

| Warunek zamknięcia | Test rozstrzygający |
| --- | --- |
| Wszystkie bramki G0–G7 | dowody w [REAL_DATA_SECURITY_GATES.md](../security/REAL_DATA_SECURITY_GATES.md) |
| Odporność na awarię | przerwanie procesu w każdym kroku zapisu zostawia poprzednią albo nową wersję |
| Odporność parsera | fuzzing bez awarii i bez niekontrolowanego użycia pamięci |
| Droga powrotna | migracja z restic i z powrotem bez różnic SHA-256 |

| Portfolio | Co pokazuje ta faza |
| --- | --- |
| Junior | czytnik napisany według specyfikacji i wektorów |
| Mid | wersjonowany format binarny, fuzzing, testy awarii |
| Senior | projekt przechowywania z rotacją kluczy i zewnętrznym przeglądem |

## 10. Co wolno robić równolegle

| Praca | Kiedy | Dlaczego nie szkodzi |
| --- | --- | --- |
| Kroki bez kodu z rozdziału 7 w [REAL_DATA_SECURITY_GATES.md](../security/REAL_DATA_SECURITY_GATES.md) | od dziś | chronią dane, zanim powstanie kod |
| Pierwszy skan starszego PC obecną wersją | od dziś | tylko odczyt; daje przybliżoną liczbę plików dla F2, bo pomija ukryte i część plików OneDrive (F-30) |
| Zadanie 9, szybki start SQLite | razem z F0 | mała, odizolowana zmiana |
| Poprawki dokumentacji i licencji | zawsze | nie dotykają danych |

Każda inna praca z późniejszej fazy czeka, nawet gdy wydaje się szybka. Dotychczasowe osiem wersji w trzy miesiące pokazało, czym kończy się otwieranie wielu frontów.

## 11. Wydania

- Dotychczasowe tagi V4–V8 zostają w historii.
- Kolejne wydanie dostaje numer po ostatnim tagu, zgodnie z SemVer. Numer główny rośnie tylko przy niezgodnej zmianie formatu lub kontraktu.
- Opis wydania zawiera sekcję „Znane ograniczenia” i listę bramek ze stanem.
- Status `DONE` w dokumentach wymaga dowodu z datą. Bez dowodu obowiązuje `NOT RUN`.

## 12. Ryzyka planu

| Ryzyko | Sygnał ostrzegawczy | Reakcja |
| --- | --- | --- |
| Powrót do szerokości | otwarte dwie fazy lub nowy projekt w `src/` bez ADR | zamknąć jedną, zanim ruszy druga |
| Integracja z restic zawodzi na Windows | test kontraktowy niestabilny przez tydzień | sprawdzić Kopia za tym samym portem |
| Prawdziwa liczba plików znacznie powyżej 5 mln | wynik pierwszego skanu | poprawić budżety w ADR 0006 przed zmianą schematu |
| Utrata motywacji przy pracy bez widocznych efektów | F1 lub F2 stoi | wyciąć mały, widoczny fragment, np. ekran stanu ochrony |
| Jedna osoba zna cały system | brak wydruku i instrukcji | bramka G7 przed końcem F1 |
