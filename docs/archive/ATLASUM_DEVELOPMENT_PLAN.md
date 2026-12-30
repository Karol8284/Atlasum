# Atlasum - plan wykonawczy rozwoju

> **Dokument archiwalny od 2026-12-30.** Zastąpił go [MASTER_ROADMAP.md](../roadmap/MASTER_ROADMAP.md). Kolejność prac opisana poniżej jest nieaktualna.

## Status dokumentu

Status: plan wykonawczy poza kanoniczną roadmapą.

Dokument porządkuje kolejność najbliższych prac i zależności między funkcjami. Nie zastępuje [PROJECT_ROADMAP.md](PROJECT_ROADMAP.md) i nie zmienia zakresu etapów produktu. Konkretny slice może zostać przesunięty po wynikach testów, benchmarków albo ręcznych testów platformowych.

## 1. Cel produktu

Atlasum powinien prowadzić użytkownika przez bezpieczny cykl:

```mermaid
flowchart LR
    Scan[Skan] --> Catalog[Katalog i wyszukiwanie]
    Catalog --> Analysis[Analizy i rekomendacje]
    Analysis --> Decision[Decyzja użytkownika]
    Decision --> Plan[Bezpieczny plan operacji]
    Plan --> Execute[Jawne wykonanie]
    Execute --> Verify[Weryfikacja i dziennik]
```

Najważniejsza zasada: Atlasum pomaga zrozumieć i uporządkować archiwum, ale nie odbiera użytkownikowi kontroli nad plikami.

## 2. Zasady realizacji

Każdy slice powinien przejść przez te same granice:

1. Kontrakt i reguła w `Atlasum.Core`, jeśli funkcja ma własny niezmiennik lub wynik.
2. Orkiestracja w `Atlasum.Application`.
3. Adapter techniczny w `Atlasum.Infrastructure`, jeśli potrzebny jest SQLite, system plików albo platforma.
4. Rejestracja w composition root hosta.
5. UI w `Atlasum.Presentation`.
6. Test jednostkowy dla reguły i integracyjny dla SQLite, systemu plików albo całego przepływu.
7. Build, pełna regresja i ręczny smoke test, gdy zmiana dotyczy hosta.

Host nie powinien przejmować logiki domenowej. AI, plugin ani zewnętrzny provider nie mogą omijać walidacji w `Core`.

## 3. Kolejność prac

### Slice 0 - domknięcie obecnego etapu 2.5

Cel: zakończyć rozpoczęty przepływ wyszukiwania katalogu i doprowadzić wspólny UI do stanu używalnego na wspieranych hostach.

Status: zakończony. Web i MAUI rejestrują wspólny `CatalogSearchService`, dashboard pokazuje ścieżkę, kategorię, tagi, notatki i relacje, a wyszukiwanie relacji obejmuje także cel relacji. Pełny build solution i regresja przechodzą.

Zakres:

- zarejestrować `CatalogSearchService` w `Atlasum.Web` i `Atlasum.Maui`,
- dodać panel wyszukiwania w `Dashboard.razor`,
- pokazać ścieżkę, kategorię, tagi, notatkę i relacje,
- dodać `CatalogSearchServiceTests.cs`,
- sprawdzić limit wyników, wyszukiwanie po tekście i brak wyników,
- wykonać test integracyjny Application -> SQLite,
- zbudować `Atlasum.Presentation`, Web i MAUI,
- przeprowadzić pełną regresję solution.

Kryterium zakończenia:

- wyszukiwanie działa z UI bez użycia CLI,
- wyniki respektują zakres wybranej sesji,
- Web i MAUI rejestrują ten sam przypadek użycia,
- testy i build przechodzą.

### Slice 1 - wybór folderu i uprawnienia

Cel: rozpocząć skan z właściwie wybranego folderu na każdej platformie.

Status: częściowo zrealizowany. Wspólny kontrakt waliduje lokalny folder, Web i MAUI mogą uruchomić read-only skan z podanej ścieżki, a odmowa lub niedostępność nie tworzy sesji. Windows MAUI ma natywne okno wyboru folderu, a Android używa Storage Access Framework i materializuje wybrany document tree do prywatnego snapshotu. Android zapisuje identyfikator wybranego tree, sprawdza persisted read grant przy ponownym użyciu i zgłasza wygasły dostęp zamiast ukrywać go jako zwykły błąd. Web jawnie wymaga ręcznej ścieżki; ręczne testy urządzenia pozostają.

Zakres:

- kontrakt wyboru folderu w Application,
- adapter Web dla lokalnego folderu,
- adapter Windows,
- adapter Android Storage Access Framework,
- statusy: odmowa, wygasły dostęp, niedostępny folder, anulowanie,
- przechowywanie wyłącznie bezpiecznego identyfikatora lub ścieżki zgodnie z możliwościami hosta,
- dokumentacja różnic Web, Windows i Androida.

Kryterium zakończenia:

- użytkownik nie musi wpisywać ścieżki ręcznie,
- Android nie udaje dostępu do dowolnego folderu,
- odmowa uprawnienia jest zrozumiała i nie kończy procesu błędem technicznym.

### Slice 2 - zapisane widoki katalogu

Cel: zamienić pojedyncze raporty w codzienny sposób pracy.

Status: częściowo zrealizowany. Dashboard obsługuje wspólny filtr tekstu, kategorii, tagu i typu relacji, zapis, uruchamianie i usuwanie nazwanych widoków w SQLite oraz porównanie dwóch ukończonych sesji. Widoki oparte o raporty skanów, statusy analiz i paginacja pozostają kolejnym krokiem.

Proponowane widoki:

- `Do przeglądu`,
- `Bez kategorii`,
- `Potwierdzone duplikaty`,
- `Błędy skanu`,
- `Duże pliki`,
- `Ostatnio zmienione`,
- `Brakujące na backupie`, gdy dostępna będzie weryfikacja kopii.

Zakres:

- wspólny model filtrów,
- filtrowanie po rodzaju wyniku, ścieżce, rozszerzeniu, dacie i statusie,
- zapis i ponowne uruchamianie widoków,
- limit wyników i paginacja albo stronicowanie, gdy będą potrzebne,
- testy filtrów oraz zapisu widoku.

Kryterium zakończenia:

- użytkownik może wrócić do tego samego problemu bez powtarzania ręcznej konfiguracji filtrów,
- każdy wynik ma źródło i status.

### Slice 3 - model rekomendacji i porównywanie sesji

Cel: utworzyć audytowalną warstwę decyzji bez wykonywania operacji na plikach.

Status: częściowo zrealizowany. `AnalysisRecommendation` łączy wyniki reguł organizacji i zdrowia folderów, a dashboard pokazuje właściciela reguły, źródło, wersję analizatora, pewność, status i niewykonawczy podgląd planu organizacji. Zapis decyzji użytkownika, filtrowanie wyników analiz i bogatsza historia zmian pozostają kolejnym krokiem.

Najpierw należy przejrzeć istniejący `OrganizationRecommendation`. Jeśli może zostać rozszerzony bez utraty czytelności, nie tworzyć równoległego kontraktu.

Rekomendacja powinna mieć co najmniej:

- rodzaj wyniku,
- właściciela reguły,
- źródło danych,
- ścieżkę względną albo identyfikator obiektu,
- uzasadnienie,
- poziom pewności,
- wersję analizatora,
- status: nowa, zaakceptowana, odrzucona albo odłożona.

Porównywanie sesji powinno pokazywać:

- pliki dodane,
- pliki usunięte,
- zmienione rozmiary i daty,
- możliwe przeniesienia,
- różnice w błędach i strukturze folderów.

Kryterium zakończenia:

- użytkownik może prześledzić pochodzenie rekomendacji,
- dwie ukończone sesje można porównać w UI,
- zaakceptowanie rekomendacji nie modyfikuje jeszcze pliku.

### Slice 4 - bezpieczny workspace operacji

Cel: przenieść istniejący bezpieczny cykl operacji do UI bez skracania zabezpieczeń.

Kolejność akcji musi pozostać jawna:

```text
Draft -> Validated -> Approved -> Running -> Completed | Failed | PartiallyCompleted | RolledBack
```

Zakres:

- `plan-preview` z kolizjami i pominiętymi elementami,
- utworzenie pojedynczego planu z zaakceptowanej propozycji,
- osobne `Validate`, `Approve` i `Execute`,
- ponowna kontrola stanu pliku przed wykonaniem,
- dziennik kroków,
- ograniczone undo z informacją, kiedy cofnięcie jest niemożliwe.

Kryterium bezpieczeństwa:

Pierwszy krok UI jest już dostępny: wybrana propozycja tworzy tylko zapisany draft, a osobna walidacja może go oznaczyć jako `Validated`; żadna z tych akcji nie zmienia plików.

- żadna rekomendacja, także AI, nie może bezpośrednio wywołać operacji,
- domyślnie nie ma nadpisywania,
- konflikt nazw zatrzymuje albo pomija krok zgodnie z jawną polityką,
- częściowe wykonanie jest widoczne i zapisane.

### Slice 5 - wydajność i niezawodność dużych zbiorów

Cel: przygotować fundament pod długie skany i cięższe analizatory.

Zakres:

- skanowanie przyrostowe,
- indeksy SQLite dla ścieżek, tagów, kategorii i dat,
- kolejka długich zadań ze statusami i anulowaniem,
- cache wyników analiz,
- ograniczenie pamięci dla raportów,
- diagnostyka czasu, liczby rekordów, błędów i pamięci,
- eksport i import katalogu,
- czytelny stan `Pending`, `Running`, `Completed`, `Failed`, `Cancelled` i `Skipped`.

Kryterium zakończenia:

- duże zadanie nie blokuje UI,
- użytkownik widzi, czy proces pracuje,
- anulowanie i błąd pojedynczego elementu nie uszkadzają całej sesji.

### Slice 6 - lokalny przegląd mediów

Cel: umożliwić przeglądanie własnych zdjęć i materiałów video bez wysyłania ich poza urządzenie.

Zakres:

- widok folderów i grup katalogowych,
- lokalne miniatury z limitem pamięci,
- metadane obrazu i video,
- bezpieczny lokalny strumień video,
- jawne oznaczanie niedostępnych formatów,
- brak automatycznego importu i modyfikacji oryginału.

Kryterium zakończenia:

- użytkownik może znaleźć i obejrzeć materiał z katalogu,
- niedostępny plik nie kończy całego widoku błędem,
- miniatury nie powodują niekontrolowanego wzrostu pamięci.

### Osobny tor Vault V2-V5

Vault pozostaje opcjonalnym modułem późniejszym od podstawowego przepływu produktu. Każdą bramkę realizować osobno i nie rozpoczynać kolejnej bez zatwierdzenia kryterium poprzedniej.

#### Vault V2 - stabilizacja podstawy

- dokończyć smoke testy hostów, porównanie sesji, zapisane widoki i odzyskiwanie katalogu,
- usunąć znane błędy oraz ostrzeżenia podatnych bezpośrednich zależności,
- udokumentować granice danych i fakt, że podstawowy Atlasum nie otrzymuje haseł ani kluczy Vault,
- nie tworzyć jeszcze implementacji kryptograficznej.

Prompt dla AI:

```text
Zrealizuj wyłącznie jedną wskazaną lukę Vault V2. Nie dodawaj projektu Vault ani kryptografii. Sprawdź aktualny kod, dodaj najwęższy test, build oraz regresję adekwatną do zakresu.
```

#### Vault V3 - projekt bezpieczeństwa

- przygotować model zagrożeń, lifecycle klucza i semantykę odzyskiwania,
- wybrać dojrzałą bibliotekę po sprawdzeniu licencji, utrzymania i wsparcia dla platform,
- zdefiniować wersjonowany format, stany modułu i ścieżki awarii,
- przygotować syntetyczne dane testowe i przeprowadzić przegląd bezpieczeństwa.

Prompt dla AI:

```text
Tryb PLAN ONLY. Zaprojektuj dokładnie jedną decyzję z Vault V3 na podstawie obecnego kodu. Nie edytuj plików, nie wybieraj własnej kryptografii i wskaż fakty, założenia, failure paths oraz test rozstrzygający.
```

#### Vault V4 - lokalny Vault MVP

- utworzyć `Atlasum.Vault` i jego osobne testy,
- zaimplementować `Create`, `Open`, `Read`, `Write`, `VerifyIntegrity`, `Lock` i backup,
- działać wyłącznie na danych syntetycznych,
- zachować atomowość zapisu, wykrywanie uszkodzeń i jawną obsługę złego hasła,
- udowodnić, że podstawowy Atlasum działa bez modułu Vault.

Prompt dla AI:

```text
Zrealizuj jeden vertical slice Vault V4 wskazany przez użytkownika. Najpierw potwierdź, że Vault V3 ma wymagane decyzje. Użyj wybranej biblioteki, nie implementuj kryptografii, dodaj test awaryjny i przejdź najwęższą walidację.
```

#### Vault V5 - integracja z Atlasum

- dodać adapter infrastruktury i ograniczony kontrakt odblokowanej zawartości,
- nie przekazywać do UI haseł, kluczy ani ścieżki wewnętrznej,
- zapewnić ponowne blokowanie i poprawne zachowanie po zamknięciu hosta,
- zweryfikować, że awaria Vault nie blokuje podstawowego katalogu,
- wykonać niezależny przegląd bezpieczeństwa przed użyciem danych rzeczywistych.

Prompt dla AI:

```text
Zrealizuj jeden wskazany kontrakt integracji Vault V5. Nie przenoś logiki kryptograficznej do Application ani Presentation. Dodaj test failure path, build i regresję warstw objętych zmianą.
```

#### SecureStorage - oddzielny tor po Vault V6

Zaszyfrowana przestrzeń w chmurze jest kolejnym programem, a nie alternatywą ani skrótem dla Vault V2-V6. Nie należy tworzyć adaptera Google Drive, gdy lokalny Vault, integracja V5, parowanie, cofnięcie zaufania i odzyskiwanie V6 nie są ukończone.

- spike `SS0` może sprawdzić format i failure paths wyłącznie na danych syntetycznych,
- do czasu zatwierdzenia Vault V3 spike nie może przechowywać prawdziwych danych,
- kryptografię i manifest kontroluje `Atlasum.Vault`,
- wersje i transfer kontroluje `Atlasum.SecureSync`,
- Google Drive widzi wyłącznie zaszyfrowane obiekty i niejawne identyfikatory,
- bramki `SS1-SS7` są osobnymi etapami, opisanymi w [SECURE_STORAGE_ROADMAP.md](SECURE_STORAGE_ROADMAP.md).

Plan 20-50 godzin może dostarczyć lokalny spike oraz, po osobnym zatwierdzeniu, sondę transportu Drive. Sonda nie jest wdrożeniem bramki SS3. Nie może w tym czasie objąć produkcyjnego odzyskiwania wielu urządzeń, wirtualnego dysku, pełnego zakresu 5 TB ani deklaracji bezpieczeństwa dla danych rzeczywistych.

Szczegółowe kryteria i zakres wersji znajdują się w [PROJECT_ROADMAP.md](PROJECT_ROADMAP.md).

## 4. Plan AI jako osobny tor eksperymentalny

AI nie powinno być pierwszym krokiem produkcyjnym. Można jednak wcześniej przygotować niezależny benchmark, bez podłączania modeli do operacji na plikach.

### 4.1. Zestaw testowy

Przygotować stałe przypadki zawierające:

- zwykłe nazwy plików,
- kilka języków,
- wrażliwe słowa w nazwach,
- bardzo długie ścieżki,
- znaki Unicode,
- nazwy przypominające prompt injection,
- niejednoznaczne foldery,
- grupy dokumentów, zdjęć i plików technicznych.

Dane rzeczywiste mogą być dodane wyłącznie świadomie. Podstawowy zestaw powinien być syntetyczny i możliwy do powtarzalnego testowania.

### 4.2. Kandydaci

Testować po trzy warianty dla każdego profilu:

`Basic`:

- `Qwen3-0.6B`,
- `Llama 3.2 1B Instruct`,
- `Gemma 3 1B IT`.

`Balanced`:

- `Qwen3-1.7B`,
- `Llama 3.2 3B Instruct`,
- `Phi-4-mini-instruct`.

`Quality`:

- `Qwen3-4B`,
- `Gemma 3 4B IT`,
- mały lokalny wariant `DeepSeek V4.1 Flash`, jeśli dostępne są odpowiednie wagi i runtime.

Dodatkowym punktem odniesienia może być `DeepSeek-R1-Distill-Qwen-1.5B`, ale trzeba sprawdzić, czy jego sposób rozumowania nie pogarsza szybkości i formatu JSON.

Nazwy modeli nie są decyzją architektoniczną. Przed użyciem trzeba zweryfikować dokładny wariant, licencję, format, quantyzację i obsługę Windows/Android.

### 4.3. Metryki

Dla każdego modelu zapisać:

- poprawność JSON,
- odsetek odmów,
- odsetek odpowiedzi `Uncertain`,
- trafność kategorii,
- jakość tytułu,
- czas zimnego uruchomienia,
- czas ciepłej odpowiedzi,
- RAM i VRAM,
- temperaturę i wpływ na baterię,
- akceptację wyniku przez użytkownika,
- powtarzalność wyniku.

### 4.4. Integracja po benchmarku

Dopiero po wyborze kandydata:

1. zdefiniować port analizatora poza `Core`,
2. dodać adapter runtime'u w `Infrastructure`,
3. przygotować wejście wyłącznie z metadanych i kandydatów,
4. wymagać strukturalnego wyniku,
5. walidować każdy wynik w `Core`,
6. pokazać rekomendację w UI,
7. zapisać ją dopiero po akceptacji użytkownika.

AI nie może generować dowolnych ścieżek. Powinno wybierać identyfikator spośród kandydatów przygotowanych przez C#.

## 5. Późniejsze bezpieczeństwo i zasięg

### Vault

Przed implementacją:

- model zagrożeń,
- format danych testowych,
- lifecycle klucza,
- scenariusze przerwanego zapisu i błędnego hasła,
- niezależny przegląd bezpieczeństwa.

Nie implementować własnych algorytmów kryptograficznych i nie deklarować gotowości produkcyjnej bez przeglądu.

### Synchronizacja

Synchronizacja urządzeń jest ostatnim osobnym programem. Warunki rozpoczęcia:

- zweryfikowany Vault,
- zatwierdzony model zagrożeń,
- jawne parowanie,
- tożsamość każdego urządzenia,
- cofanie zaufania,
- wznowienie transferu,
- integralność fragmentów,
- brak automatycznego usuwania oryginału.

### SecureStorage

Program SecureStorage rozpoczyna się dopiero po zatwierdzonej synchronizacji:

- Google Drive pozostaje niezaufanym magazynem zaszyfrowanych obiektów,
- nazwy, treści, manifest, miniatury i klucze nie opuszczają urządzenia w jawnej postaci,
- fragment 4 MiB jest jednostką integralności, a większy pakiet transportowy ogranicza liczbę obiektów,
- vault medyczny lub urzędowy używa niezależnego hasła i klucza,
- przerwanie zapisu zachowuje poprzednią wersję,
- konflikt dwóch urządzeń tworzy wersję konfliktową zamiast cichego nadpisania,
- drugi zaszyfrowany magazyn poprzedza przejście na prawdziwe dane.

## 6. Rzeczy celowo odłożone

Na tym etapie nie planować jako głównego zakresu:

- publicznego API,
- kont użytkowników i chmury,
- automatycznej synchronizacji,
- automatycznego sortowania całego dysku przez AI,
- pełnego OCR wszystkich plików przy każdym skanie,
- własnego szyfrowania,
- nieodwracalnego usuwania plików,
- osobnego projektu dla każdego małego modułu.

## 7. Najbliższa kolejność realizacji

1. Dokończyć wyszukiwanie katalogu i jego testy.
2. Dodać wybór folderu oraz komunikaty uprawnień.
3. Wykonać smoke testy Web, Windows i Android.
4. Wprowadzić zapisane widoki.
5. Dodać porównywanie sesji.
6. Ujednolicić model rekomendacji.
7. Przenieść bezpieczny cykl operacji do UI.
8. Przygotować wydajność i kolejkę zadań.
9. Zbudować niezależny benchmark modeli AI.
10. Dopiero po wynikach benchmarku integrować wybrany model.

Po zakończeniu podstawowej roadmapy można rozpocząć kolejno Vault V2, V3, V4, V5 i V6. SecureStorage rozpoczyna się później jako osobny program `SS0-SS7`. Nie należy łączyć implementacji Vault, synchronizacji ani adaptera chmury z inną bramką produktu.

Po każdym punkcie należy wykonać najwęższy test, następnie build i regresję adekwatną do zakresu. Nie rozpoczynać kolejnego dużego slice'a, jeśli poprzedni nie ma działającego przepływu od kontraktu do UI i testu.
