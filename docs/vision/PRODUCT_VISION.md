# Wizja produktu Atlasum

| Pole | Wartość |
| --- | --- |
| Status | obowiązująca wizja; decyzje techniczne zapadają w [ADR](../adr/README.md) |
| Data | 2026-12-30 |
| Horyzont | 30–50 lat użytkowania i rozwoju |
| Podstawa | dwa wywiady z właścicielem i [audyt kodu](../architecture/AUDIT_2026-12-30.md) |

## 1. Po co istnieje Atlasum

Atlasum pomaga jednej osobie i jej rodzinie odzyskać kontrolę nad własnymi plikami. Ma odpowiadać na trzy pytania: co mam i gdzie to leży, czy przetrwa awarię, i czy nikt niepowołany tego nie przeczyta.

Kolejność celów jest ustalona:

1. narzędzie, którego właściciel naprawdę używa na co dzień,
2. główny projekt portfolio, który rośnie razem z właścicielem od poziomu Junior do Senior,
3. ewentualny szeroki rynek, dopiero gdy produkt sprawdzi się w punktach 1 i 2.

## 2. Dla kogo

**Pierwszy użytkownik to właściciel.** Ma 6–8 TB zdjęć, filmów, dokumentów i projektów rozrzuconych po starych dyskach, starszy komputer z kilkoma dyskami, laptop z Windows do programowania i telefon z Androidem. Część danych jest wrażliwa: medyczna, urzędowa, finansowa i rodzinna.

**Drugi krąg to rodzina.** Potrzebuje przeglądać zdjęcia i nie musi rozumieć szyfrowania.

**Trzeci krąg, w przyszłości,** to osoby techniczne, które chcą otwartego narzędzia zamiast abonamentu w chmurze.

Atlasum nie jest projektowane dla firm z wieloma użytkownikami, rolami i zgodnością regulacyjną.

## 3. Osiem filarów

Każda z 11 zgłoszonych potrzeb należy do jednego filaru. Kolumna „faza” odsyła do [MASTER_ROADMAP.md](../roadmap/MASTER_ROADMAP.md).

| Filar | Potrzeby właściciela | Stan dziś | Faza |
| --- | --- | --- | --- |
| 1. Wiem, co mam | chaos na dyskach, wiele dysków w starym PC | działa dla jednego folderu, nie skaluje się | F2 |
| 2. Porządek bez ryzyka | duplikaty, półautomatyczne porządkowanie | plan dla jednego pliku naraz | F2 |
| 3. Nic nie ginie | strach przed utratą danych, backup projektów i programów | prototyp z błędami utraty danych | F0, F1 |
| 4. Prywatność | dokumenty wrażliwe | sejf w wersji preview | F1, F6 |
| 5. Prywatna galeria | zdjęcia i filmy bez Google Photos | podgląd pojedynczych plików z sejfu | F3 |
| 6. Te same dane wszędzie | telefon i komputer | brak synchronizacji | F4 |
| 7. Praca na zaszyfrowanym obszarze | dysk z literą pod IDE | brak; częściowo daje to BitLocker | F3 |
| 8. Platforma dla innych aplikacji | wtyczka lub usługa, opcjonalne AI | brak | F5 |

### Filar 1. Wiem, co mam

Obietnica: podłączam dowolny dysk, także za pięć lat, i Atlasum mówi, co na nim jest, nawet gdy dysk leży w szufladzie.

Miara: wyszukanie pliku po nazwie wśród wszystkich znanych dysków, także odłączonych, w czasie poniżej sekundy przy 5 mln plików.

### Filar 2. Porządek bez ryzyka

Obietnica: Atlasum proponuje, co usunąć lub przenieść, pokazuje skutki przed wykonaniem i potrafi to cofnąć.

Miara: ani jeden plik nie zostaje zmieniony bez planu, potwierdzenia i wpisu w dzienniku.

### Filar 3. Nic nie ginie

Obietnica: każda ważna klasa danych ma kopie według zasady 3-2-1, a Atlasum regularnie udowadnia, że da się je odtworzyć.

Miara: ostatnie udane próbne odtworzenie nie jest starsze niż 90 dni. Sam udany backup nie jest miarą.

### Filar 4. Prywatność

Obietnica: dostawca chmury, znalazca dysku i złodziej laptopa widzą wyłącznie szyfrogram.

Miara: dane klasy A leżą tylko w silniku, który przeszedł [bramki bezpieczeństwa](../security/REAL_DATA_SECURITY_GATES.md).

### Filar 5. Prywatna galeria

Obietnica: rodzina ogląda zdjęcia na osi czasu, a oryginały nie opuszczają własnych dysków w jawnej postaci.

Miara: płynne przewijanie 100 000 zdjęć na laptopie dzięki lokalnym miniaturom.

### Filar 6. Te same dane wszędzie

Obietnica: telefon jest pełnoprawnym urządzeniem, które wysyła i odbiera zmiany według wybranego harmonogramu, a konflikt nigdy nie kasuje cichaczem żadnej wersji.

Miara: test dwóch urządzeń edytujących ten sam plik kończy się dwiema zachowanymi wersjami i czytelnym komunikatem.

### Filar 7. Praca na zaszyfrowanym obszarze

Obietnica: projekty i dokumenty można trzymać w obszarze z własną literą dysku, który da się zamknąć jednym ruchem.

Miara: build i operacje git w tym obszarze mieszczą się w progach zapisanych w [ADR 0002](../adr/0002-virtual-encrypted-drive-and-ide-workflow.md).

### Filar 8. Platforma dla innych aplikacji

Obietnica: inny program może poprosić Atlasum o plik, zapis lub odszyfrowanie, a użytkownik decyduje, komu i na co pozwala.

Miara: każde wywołanie ma tożsamość klienta, zakres uprawnień i wpis w dzienniku. Domyślnie wszystko jest zabronione.

AI należy do tego filaru. Może proponować nazwy i kategorie spośród kandydatów przygotowanych przez C#. Nie wykonuje operacji na plikach.

## 4. Co wygrywa przy konflikcie

1. Bezpieczeństwo i poprawność danych.
2. Możliwość odzyskania danych bez Atlasum.
3. Codzienna używalność.
4. Szerokość funkcji.
5. Tempo rozwoju.

Praktyczny test: jeśli funkcja utrudnia odzyskanie danych albo osłabia ich ochronę, nie wchodzi, nawet gdy jest gotowa.

## 5. Sprzeczności nazwane wprost

| Napięcie | Rozstrzygnięcie |
| --- | --- |
| Wizja „wszystko w jednym” a jedna osoba w zespole | Atlasum jest warstwą, która łączy dojrzałe silniki i dba o bezpieczeństwo. Własny kod powstaje tam, gdzie nie ma dobrego gotowego rozwiązania: katalog, plan operacji, widok 3-2-1. |
| Pełne szyfrowanie a szybki build w IDE | Osobne profile dla kodu i dla dokumentów ([ADR 0002](../adr/0002-virtual-encrypted-drive-and-ide-workflow.md)). |
| Własny sejf a prawdziwe dane już teraz | Teraz dojrzałe silniki, własny format dopiero po audycie ([ADR 0003](../adr/0003-vault-storage-engine-two-track-and-crypto-agility.md)). |
| Bezobsługowy backup a brak hasła na dysku | Klucz backupu jest osobny od hasła do sejfu i chroniony przez system operacyjny. Kopia ma być odporna na usunięcie z tej samej maszyny. |
| Synchronizacja a backup | To dwie różne rzeczy. Synchronizacja przenosi także usunięcia, więc nie zastępuje kopii z historią. |
| Portfolio pełne funkcji a jakość | O wartości portfolio decyduje domknięty, udowodniony przepływ. Licznik wersji nie robi wrażenia na dobrym recenzencie. |

## 6. Czego Atlasum nie będzie robić

- **Nie wymyśla szyfrów ani protokołów kryptograficznych.** Składa standardowe elementy według opisanego formatu.
- **Nie pisze sterownika jądra, systemu plików RAID ani własnego poolingu dysków.**
- **Nie usuwa i nie przenosi plików bez planu i potwierdzenia.** Dotyczy to również AI, wtyczek i automatyzacji.
- **Nie kasuje oryginału po wysłaniu kopii.**
- **Nie trzyma danych użytkownika na serwerach autora** i nie wymaga konta.
- **Nie obiecuje ochrony przed złośliwym oprogramowaniem działającym na odblokowanym urządzeniu.**
- **Nie jest edytorem dokumentów, komunikatorem ani dyskiem firmowym.**
- **Nie zamyka danych.** Nie wprowadza formatu, którego nie da się odczytać innym, opisanym narzędziem.

## 7. Zasady długowieczności

Projekt na 30–50 lat przeżyje kilka wersji .NET, kilku dostawców chmury i prawdopodobnie część dzisiejszych algorytmów. Stąd poniższe reguły.

1. **Zwykłe pliki są źródłem prawdy.** Katalog, miniatury i indeksy można odtworzyć z plików.
2. **Każdy trwały format ma wersję, specyfikację i wektory testowe** w repozytorium.
3. **Dane da się odzyskać bez Atlasum.** Dla każdego formatu istnieje niezależne narzędzie albo druga implementacja czytnika.
4. **Algorytm jest daną, a nie stałą w kodzie.** Zaszyfrowany obiekt mówi, czym go zaszyfrowano. Szczegóły opisują [bramki bezpieczeństwa](../security/REAL_DATA_SECURITY_GATES.md).
5. **Stare czytniki zostają.** Można przestać zapisywać stary format, ale nie wolno przestać go czytać bez narzędzia migracji.
6. **Dostawcy są wymienni.** Chmura to magazyn zaszyfrowanych obiektów. Zmiana dostawcy nie wymaga odszyfrowania danych na serwerze.
7. **Zależności są nieliczne i przypięte.** Każda ma powód, licencję i plan wyjścia.
8. **Platforma jest na bieżąco.** Projekt przechodzi na kolejne wydania LTS platformy .NET. .NET 10 ma wsparcie do listopada 2028.
9. **Odzyskiwanie jest ćwiczone.** Raz w roku odtworzenie na czystym komputerze, tylko z kopii i klucza odzyskiwania.
10. **Wiedza nie jest w jednej głowie.** Decyzje są w ADR, a instrukcja odzyskania danych jest wydrukowana i zrozumiała dla rodziny.

## 8. Kiedy wrócić do tej wizji

- Pierwszy skan pokaże zupełnie inną skalę niż 1–3 mln plików.
- Dojrzałe narzędzie zacznie pokrywać większość filarów lepiej niż Atlasum.
- Pojawią się użytkownicy spoza rodziny.
- Zmieni się model licencji albo decyzja o komercjalizacji.
