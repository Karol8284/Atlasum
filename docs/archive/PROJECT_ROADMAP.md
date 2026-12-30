# Atlasum - mapa architektury i roadmapa projektu

> **Dokument archiwalny od 2026-12-30.** Zastąpił go [MASTER_ROADMAP.md](../roadmap/MASTER_ROADMAP.md). Zasady architektury i bezpieczeństwa są nadal aktualne, a kolejność i statusy etapów już nie.

## 1. Status dokumentu

Status: plan roboczy z zaimplementowanym fundamentem konsolowym.

Atlasum ma być prywatną, lokalną aplikacją konsolową do inwentaryzacji, analizy i późniejszego porządkowania dużych zbiorów plików. Projekt jest przede wszystkim ćwiczeniem z projektowania i implementowania aplikacji w C#/.NET, ale ma też rozwiązywać praktyczny problem pracy z dyskami zawierającymi setki gigabajtów lub kilka terabajtów danych.

Zakres będzie rozwijany etapami. Nie należy traktować tego dokumentu jako niezmiennej specyfikacji. Każdy etap powinien dostarczyć działający, testowalny fragment aplikacji.

### 1.1. Stan implementacji

Poniższe elementy są obecnie zaimplementowane i objęte testami jednostkowymi lub integracyjnymi:

- read-only skanowanie z obsługą błędów, limitu głębokości, wykluczeń, plików ukrytych oraz punktów reparse,
- historia sesji w SQLite, raporty, porównanie snapshotów i eksport JSON/CSV,
- `Atlasum.Application` z przypadkiem użycia skanowania, ustrukturyzowanym postępem i przekazywaniem anulowania,
- zapis skanów SQLite partiami po ograniczonej liczbie rekordów; niedokończona sesja nie jest widoczna w raportach, ale można ją jawnie wyświetlić i odrzucić,
- prywatny katalog z kategoriami, tagami, notatkami, relacjami, lokalnym wyszukiwaniem i operacjami usuwania metadanych,
- bezpieczne plany operacji, walidacja stanu pliku, jawne zatwierdzenie, dziennik i ograniczone cofanie,
- analizy: kandydaci duplikatów, potwierdzanie przez SHA-256, zdrowie folderów, oś czasu i sygnatury plików,
- inspekcja ZIP, lokalna weryfikacja backupu oraz rekomendacje organizacji i nazw wraz z niewykonawczym previewem proponowanych przeniesień,
- trwałe profile skanowania w SQLite.

Najważniejsze ograniczenia bieżącej wersji:

- anulowany skan jest sprzątany przez działający proces; po nagłej awarii częściowa sesja jest widoczna i może być jawnie odrzucona, ale pełne techniczne wznawianie nie jest jeszcze zaimplementowane,
- raportowanie przechowuje agregaty folderów i błędy w pamięci, więc duże skany nadal wymagają pomiarów pamięci na rzeczywistych danych,
- EXIF, OCR, pełnotekstowe indeksowanie oraz host pluginów Python pozostają opcjonalnymi kolejnymi etapami,
- automatyczne reguły tworzą tylko preview zbioru propozycji i odrzucają kolizje; każda wybrana operacja nadal wymaga oddzielnego, jawnego planu.

### 1.2. Dostępne komendy rozszerzające

```text
atlasum profile save "Rodzina" "D:\Archiwum\Rodzina" --exclude cache --max-depth 8
atlasum scan --profile "Rodzina"
atlasum analyze file-types [scan-id]
atlasum analyze verify-duplicates [scan-id]
atlasum history incomplete [count]
atlasum history discard-incomplete <scan-id> --confirm
atlasum recommend plan-preview [scan-id]
```

`analyze verify-duplicates` wykonuje pełny SHA-256 wyłącznie dla kandydatów o jednakowym rozmiarze i rozszerzeniu. Domyślnie pomija pliki większe niż 512 MB, aby jawnie uruchomiona analiza nie zamieniła się przypadkowo w wielogodzinne hashowanie dużego archiwum.

## 2. Główne decyzje

- Atlasum jest jednym produktem, jednym solution i jedną bazą reguł biznesowych. Wspólny interfejs Razor będzie uruchamiany przez lokalny `Atlasum.Web` oraz natywny `Atlasum.Maui`; nie będą to osobne produkty o rozchodzących się funkcjach.
- Konsola pozostaje interfejsem diagnostycznym i automatyzacyjnym. Główny UI będzie współdzielony przez hosty `Web` i `MAUI`, zamiast powstawać osobno dla każdego urządzenia.
- Aplikacja będzie działać lokalnie i offline.
- Rdzeń będzie napisany w C#/.NET.
- Python będzie opcjonalnym mechanizmem wtyczek, a nie wymaganiem aplikacji.
- Architektura będzie modułowym monolitem: jeden proces, ale wyraźnie oddzielone moduły.
- Skanowanie będzie początkowo tylko do odczytu.
- Aplikacja nie będzie automatycznie przenosić ani usuwać plików bez osobnego planu i jawnego zatwierdzenia.
- `Atlasum.Web` będzie nasłuchiwał wyłącznie na `localhost`. Jest lokalnym sposobem używania Atlasum w przeglądarce, także na Linuxie; publiczne REST API, hosting internetowy, React i samodzielny Blazor WebAssembly nie są obecnie potrzebne.
- SQLite będzie preferowanym lokalnym magazynem, gdy pojawi się potrzeba przechowywania historii skanów.
- Moduły opcjonalne muszą dać się wyłączyć bez blokowania podstawowego skanowania i raportowania.
- Integracja z Pythonem będzie realizowana domyślnie przez osobny proces, a nie przez osadzanie interpretera w rdzeniu C#.
- Operacje Git i publikowanie projektu nie są częścią działania aplikacji ani procesu pracy nad tym planem.
- WPF nie jest planowany. `Atlasum.Maui` jest równorzędnym hostem produktu opartym o MAUI Blazor Hybrid: początkowo dla Windows i Androida, później dla iOS oraz macOS po zapewnieniu środowiska macOS do budowania i podpisywania aplikacji.
- Natywny Linux nie jest celem MAUI. Na Linuxie Atlasum będzie używany jako lokalny `Atlasum.Web` otwierany w przeglądarce; nie obiecujemy natywnego klienta Linux, dopóki nie wybierzemy osobnego, uzasadnionego technologicznie hosta.
- Współdzielony UI i reguły nie oznaczają automatycznej synchronizacji danych między urządzeniami. Każdy host może mieć lokalny stan do czasu osobnego, późniejszego programu `Atlasum.SecureSync`.
- Planowany `Atlasum.Vault` będzie osobnym modułem bezpieczeństwa. Nie może współdzielić kluczy, haseł ani zapisu zaszyfrowanych danych z modułami katalogu i mediów bez jawnego kontraktu.
- Szyfrowana synchronizacja telefonu, komputera i ewentualnego własnego serwera będzie osobnym, końcowym programem `Atlasum.SecureSync`. Nie rozpocznie się przed niezależną walidacją `Atlasum.Vault` i nie jest zakresem obecnej implementacji.
- Model warstw będzie wzorowany na sprawdzonym układzie `Domain/Core -> Application -> Infrastructure -> host`, ale zostanie dopasowany do lokalnego produktu zamiast kopiować webowy starter wraz z jego niepotrzebnymi zależnościami.

## 3. Mapa architektury

```mermaid
flowchart TB
  Console[Atlasum.Console<br/>komendy i prezentacja] --> Application[Atlasum.Application<br/>przypadki uzycia]
  Web[Atlasum.Web<br/>Blazor Web App localhost] --> Presentation[Atlasum.Presentation<br/>wspolny interfejs Razor]
  Maui[Atlasum.Maui<br/>MAUI Blazor Hybrid] --> Presentation
  Presentation --> Application
  Web -. composition root .-> Infrastructure[Atlasum.Infrastructure<br/>SQLite i adaptery]
  Maui -. composition root .-> Infrastructure
  Application --> Inventory[Inventory<br/>skanowanie i fakty]
  Application --> Reports[Reporting<br/>raporty i zapytania]
  Application --> Analysis[Analysis<br/>analizy opcjonalne]
  Application --> Organization[Organization<br/>rekomendacje]
  Application --> Operations[File Operations<br/>zatwierdzone zmiany]

  Contracts[Module Contracts<br/>stabilne kontrakty] -. używa .-> Inventory
  Contracts -. używa .-> Reports
  Contracts -. używa .-> Analysis
  Contracts -. używa .-> Organization
  Contracts -. używa .-> Operations

  Inventory --> FileSystem[File System Adapter<br/>System.IO]
  Inventory --> Store[Storage Port]
  Reports --> Store
  Analysis --> Store
  Organization --> Store
  Operations --> FileSystem

  Store --> SQLite[SQLite Adapter<br/>przyszły etap]
  Analysis -. opcjonalnie .-> Plugins[Python Plugin Host]
  Plugins -. lokalne procesy .-> Python[Python i lokalne modele]

  Vault[Atlasum.Vault - przyszly, osobny modul] -. kontrolowany dostep do odblokowanych danych .-> Application
  SecureSync[Atlasum.SecureSync - etap koncowy] -. szyfrowana synchronizacja po zatwierdzonym parowaniu .-> Vault
```

`Atlasum.Web` i `Atlasum.Maui` są różnymi sposobami uruchomienia jednego produktu, a nie dwoma niezależnymi aplikacjami. `Atlasum.Presentation` będzie właścicielem przenośnych stron, layoutów i komponentów Razor. Każdy host zachowuje jedynie composition root, cykl życia oraz adaptery wymagane przez swoją platformę. Żaden host nie powinien zawierać właściwej logiki skanowania ani reguł organizacji. Pierwszy przypadek użycia przeniesiony do `Atlasum.Application` to `ScanWorkspace`; kolejne będą wydzielane tylko wtedy, gdy usuną rzeczywistą logikę orkiestracji z hosta.

### 3.1. Model warstw wzorowany na starterze ASP.NET/React

Atlasum przejmuje z istniejących starterów dyscyplinę granic zależności, testów i kompozycji aplikacji. Nie przejmuje automatycznie technologii wymaganych przez publiczną aplikację webową, takich jak PostgreSQL, JWT, odświeżane tokeny, e-mail 2FA, Docker Compose czy osobny frontend React.

| Rola w starterze | Odpowiednik w Atlasum | Odpowiedzialność |
| --- | --- | --- |
| `Domain` | `Atlasum.Core` | Reguły, modele, polityki, porty i typy należące do domeny archiwum. `Core` nie może zależeć od ASP.NET Core, SQLite, `System.IO` ani UI. |
| `Application` | `Atlasum.Application` | Przypadki użycia, request/result, orkiestracja portów, anulowanie i ograniczenia workflow. |
| `Infrastructure` | `Atlasum.Infrastructure` | Adaptery SQLite i systemu plików oraz ich szczegóły techniczne. |
| `API` / host webowy | `Atlasum.Web` | Lokalny host ASP.NET Core, konfiguracja DI, obsługa błędów i health endpoint. Daje interfejs w przeglądarce na Windows, Linuxie i macOS. |
| współdzielona prezentacja | `Atlasum.Presentation` | Razor Class Library z przenośnymi stronami, layoutami i komponentami. To celowy właściciel UI, a nie ogólny projekt `Shared`. |
| host natywny | `Atlasum.Maui` | MAUI Blazor Hybrid uruchamiający ten sam UI i use case'y na Windows i Androidzie; iOS oraz macOS są późniejszymi targetami wymagającymi macOS do builda. |

`Atlasum.Core` jest obecnie pragmatycznym połączeniem reguł domenowych i portów, a nie formalnym projektem DDD o nazwie `Domain`. Nie należy go teraz masowo przemianowywać. W kolejnych slice'ach nowe reguły i interfejsy trafiają do właściciela domeny w `Core`, a orkiestracja między nimi do `Application`.

Docelowy kierunek zależności:

```text
Atlasum.Core                  -> brak zależności projektowych
Atlasum.Application           -> Atlasum.Core
Atlasum.Infrastructure        -> Atlasum.Core
Atlasum.Presentation          -> Atlasum.Application
Atlasum.Console               -> Atlasum.Application + Atlasum.Infrastructure
Atlasum.Web                   -> Atlasum.Presentation + Atlasum.Infrastructure
Atlasum.Maui                  -> Atlasum.Presentation + Atlasum.Infrastructure + adaptery wymagane przez host
tests/*                       -> tylko projekty testowane w danym zakresie
```

Obecna konsola nadal odwołuje się do części usług z `Core`. Ten dług techniczny będzie redukowany przy wydzielaniu kolejnych przypadków użycia dla współdzielonego UI, a nie przez jednorazową refaktoryzację całego solution.

Nie tworzymy ogólnego projektu `Shared`. Kontrakty, które należą do katalogu, skanowania lub operacji, zostają przy swoim właścicielu. `Atlasum.Presentation` jest świadomie nazwanym projektem współdzielonego UI i nie może stać się miejscem na przypadkowe klasy ani logikę domenową.

### 3.2. Standard profesjonalnego slice'a

Każda nowa funkcja powinna spełniać poniższy minimalny kontrakt jakości:

- jeden jawny przypadek użycia w `Application`, gdy host musi orkiestrwać więcej niż jedną regułę lub adapter,
- walidacja i niezmienniki w `Core`, a implementacja SQLite/systemu plików wyłącznie w `Infrastructure`,
- host (`Console`, `Web`, `MAUI`) tylko mapuje wejście, wywołuje use case i prezentuje wynik; różnice platformowe ukrywa za adapterem,
- konfiguracja przez standardowy .NET configuration i bez sekretów w repozytorium,
- uporządkowane logowanie przez `ILogger`, globalna obsługa nieoczekiwanych błędów oraz lokalny health endpoint w `Atlasum.Web`,
- test jednostkowy dla reguły lub use case'u oraz test integracyjny tam, gdzie kontrakt wymaga SQLite albo systemu plików,
- bez dodawania MediatR, CQRS, DTO i kolejnych abstrakcji tylko dla nazwy wzorca; wprowadzamy je dopiero, gdy usuwają realną złożoność.

### 3.3. Reguły niezależności modułów

Moduł powinien być traktowany jak osobny klocek, który można dodać, wyłączyć, wymienić albo usunąć bez przebudowy całej aplikacji.

Każdy moduł powinien mieć jasno określone:

- publiczny kontrakt, czyli operacje i dane udostępniane innym modułom,
- wejście i wyjście,
- właściciela reguł oraz danych,
- konfigurację,
- zależności wymagane i opcjonalne,
- sposób raportowania błędów,
- własne testy,
- wersję kontraktu lub formatu wyników.

Obowiązują następujące zasady:

- moduł nie korzysta z klas wewnętrznych innego modułu,
- moduły nie zapisują bezpośrednio do tabel należących do innych modułów,
- moduły podstawowe nie mogą zależeć od Pythona, AI ani interfejsu graficznego,
- opcjonalny moduł może zwrócić status `Unavailable` albo `Skipped`, ale nie powinien przerywać skanowania,
- komunikacja między modułami odbywa się przez kontrakt, zapytanie albo wynik analizy,
- wspólne typy powinny być nieliczne; `Shared` nie może stać się miejscem na wszystkie klasy projektu,
- na początku należy używać bezpośrednich kontraktów zamiast budować globalny event bus.

Właściciel danych powinien być jednoznaczny:

- `Inventory` jest właścicielem faktów odczytanych z systemu plików,
- `Persistence` odpowiada za sposób zapisu, ale nie za znaczenie domenowe faktów,
- moduł analityczny jest właścicielem własnych wyników pochodnych,
- `Organization` jest właścicielem rekomendacji i planów,
- `FileOperations` jest właścicielem dziennika wykonanych zmian.

Usunięcie modułu nie powinno usuwać faktów inwentaryzacji. Wyniki opcjonalnej analizy mogą pozostać w bazie jako dane historyczne albo zostać oznaczone jako pochodzące z nieaktywnego modułu. Każdy wynik analizy powinien mieć co najmniej `ModuleId`, wersję modułu, `ScanId` i czas utworzenia.

## 4. Model odpowiedzialności

Przepływ danych powinien wyglądać następująco:

```text
System plików
    -> inwentaryzacja faktów
    -> raporty i projekcje danych
    -> dodatkowe analizy
    -> rekomendacje
    -> plan operacji
    -> wykonanie po zatwierdzeniu
```

### Fakty

Fakty to dane odczytane z systemu plików, na przykład ścieżka, rozmiar i data modyfikacji. Moduł inwentaryzacji powinien zbierać fakty, ale nie decydować jeszcze, czy plik jest wartościowy, stary albo niepotrzebny.

### Analizy

Analiza korzysta z faktów i dodaje informacje pochodne, na przykład wykryty duplikat, typ treści, tag EXIF albo wynik lokalnego modelu AI. Analiza nie powinna zmieniać oryginalnych faktów.

### Rekomendacje

Rekomendacja mówi, co można zrobić i dlaczego. Powinna zawierać źródło decyzji, poziom pewności oraz przewidywany wpływ. Rekomendacja nie jest jeszcze poleceniem przeniesienia pliku.

### Operacje

Operacja wykonuje wcześniej zatwierdzony plan. Musi obsługiwać konflikty nazw, błędy uprawnień, częściowe wykonanie i dziennik zmian.

## 5. Moduły

### 5.1. `Console`

Odpowiada za:

- odczyt komendy i argumentów,
- walidację podstawowych parametrów wejściowych,
- uruchomienie przypadku użycia,
- formatowanie wyniku tekstowego,
- kod wyjścia procesu.

Nie powinien odczytywać plików bezpośrednio ani wykonywać zapytań do SQLite.

Przykładowe komendy:

```text
atlasum scan "D:\Dane"
atlasum report summary --scan <scan-id>
atlasum report extensions --scan <scan-id>
atlasum report largest-files --scan <scan-id>
atlasum report folders --scan <scan-id>
atlasum export --scan <scan-id> --format json
```

Nazwy komend są propozycją i mogą się zmienić. Najważniejsze jest utrzymanie prostego podziału: komenda uruchamia przypadek użycia, a nie zawiera jego implementacji.

### 5.2. `Inventory`

To podstawowy moduł aplikacji. Odpowiada za rekurencyjne przejście po folderach i zebranie metadanych.

Dane pojedynczego pliku mogą obejmować:

- ścieżkę głównego skanowanego folderu,
- ścieżkę względną pliku,
- nazwę i rozszerzenie,
- rozmiar w bajtach jako `long`,
- `CreatedTimeUtc`,
- `LastWriteTimeUtc`,
- opcjonalnie `LastAccessTimeUtc`,
- atrybuty pliku,
- informację o dowiązaniu lub punkcie reparse,
- status odczytu metadanych.

Moduł powinien również rejestrować błędy, ale pojedynczy niedostępny plik nie powinien przerywać całego skanowania.

### 5.3. `Reporting`

Odpowiada za odczytywanie i agregowanie zebranych faktów.

Raporty pierwszej generacji:

- całkowita liczba plików,
- całkowity rozmiar,
- liczba plików i rozmiar według rozszerzeń,
- największe pliki,
- największe foldery,
- liczba pustych folderów,
- rozkład danych według dat,
- liczba błędów,
- głębokość folderów,
- pliki ukryte i systemowe.

Wartości folderów powinny być traktowane jako dane pochodne. Źródłem prawdy pozostają rekordy plików, dzięki czemu raporty można przeliczyć ponownie.

### 5.4. `Persistence`

Moduł lub adapter odpowiedzialny za trwałe przechowywanie danych.

W pierwszej wersji można wyświetlać raport bez bazy. Gdy potrzebna będzie historia, rekomendowany jest SQLite z tabelami reprezentującymi między innymi:

- sesję skanowania,
- skanowany root folder,
- rekordy plików,
- foldery,
- błędy skanowania,
- wyniki analiz.

Każda sesja powinna mieć własny identyfikator. Dzięki temu można porównywać skany wykonane w różnych momentach.

### 5.5. `Export`

Odpowiada za zapis wyników do formatów przydatnych poza aplikacją:

- JSON dla pełnych danych,
- CSV dla arkuszy kalkulacyjnych,
- tekst lub tabelę konsolową dla szybkiego podglądu.

Eksport nie powinien wpływać na dane źródłowe.

### 5.6. `DuplicateDetection`

Moduł opcjonalny, który powinien działać dopiero po stabilizacji inwentaryzacji.

Kolejność wykrywania kandydatów:

1. ten sam rozmiar,
2. to samo rozszerzenie,
3. częściowy hash,
4. pełny hash tylko dla małej grupy kandydatów.

Nie należy domyślnie hashować wszystkich plików na wieloterabajtowych dyskach.

### 5.7. `ContentAnalysis`

Moduł analizy zawartości. Może dodawać informacje o typie treści, ale nie powinien zmieniać pliku.

Możliwe funkcje:

- rozpoznanie rzeczywistego typu pliku,
- odczyt EXIF zdjęć,
- wymiary i czas trwania multimediów,
- OCR dokumentów i obrazów,
- analiza lokalnym modelem AI,
- rozpoznanie języka dokumentu.

Każda analiza powinna być uruchamiana osobno, ponieważ może być droga czasowo i pamięciowo.

### 5.8. `PythonPlugins`

Python powinien działać jako opcjonalny proces lokalny. Rdzeń C# musi działać bez zainstalowanego Pythona. Warto używać Pythona tylko tam, gdzie daje konkretną przewagę: gotową bibliotekę, lokalny model albo analizę trudną do utrzymania w C#.

Proponowany kontrakt:

```text
C# -> JSON lub JSON Lines przez stdin -> Python
Python -> JSON lub JSON Lines przez stdout -> C#
```

Kontrakt powinien mieć wersję i obsługiwać:

- identyfikator pliku lub zadania,
- wejściowe metadane,
- wynik analizy,
- błąd pluginu,
- timeout,
- anulowanie,
- niepoprawną odpowiedź.

Wtyczka nie powinna otrzymywać całej ścieżki dysku, jeśli do analizy wystarczy ścieżka konkretnego pliku. Modele AI, biblioteki i dane muszą być lokalne, aby zachować tryb offline.

Rekomendowany model uruchamiania:

Technicznie C# może uruchomić interpreter przez `System.Diagnostics.Process` i `ProcessStartInfo`. Aplikacja powinna przekierować standardowe wejście, wyjście i błędy, ustawić `UseShellExecute = false`, przekazywać dane jako JSON Lines oraz nie budować komend przez sklejanie niezweryfikowanych ścieżek.

1. C# wybiera pliki na podstawie metadanych i wysyła małą partię zadań.
2. Python przetwarza partię i zwraca wyniki jako JSON Lines.
3. C# waliduje odpowiedź i zapisuje ją jako osobne anotacje.
4. Błąd jednego elementu nie kończy całego zadania.
5. Po przekroczeniu timeoutu proces może zostać zakończony, a zadanie oznaczone jako nieukończone.

Nie należy uruchamiać nowego procesu Pythona dla każdego pliku. Dla wielu plików należy używać jednego procesu długo działającego albo większych partii danych.

Wtyczki powinny być odkrywane przez prosty manifest zawierający identyfikator, wersję protokołu, wymagane środowisko oraz obsługiwane typy analiz. Brak środowiska Pythona powinien wyłączyć tylko dany plugin.

### 5.8.1. Ocena wariantów integracji z Pythonem

| Wariant | Zalety | Koszt i ryzyko | Ocena |
| --- | --- | --- | --- |
| C# bez Pythona | Najprostsze wdrożenie, jeden runtime, łatwe testy | Mniej gotowych bibliotek do OCR, obrazu i AI | Wymagany fundament |
| Python jako osobny proces | Izolacja, łatwa wymiana pluginu, dostęp do ekosystemu Pythona | Kontrakt JSON, procesy, środowisko i obsługa błędów | Rekomendowany później |
| Osadzony interpreter Pythona | Bezpośrednie wywołania z C# | Trudniejsze wdrożenie, zależność od wersji runtime, gorsza izolacja | Nie na początek |

Wniosek: nie rezygnować z Pythona jako idei, ale nie uzależniać od niego podstawowej aplikacji. Najpierw zbudować skanowanie i raporty w C#, a następnie dodać jeden mały plugin testowy, na przykład odczyt EXIF. Dopiero po sprawdzeniu tego kontraktu warto dodawać OCR, multimedia albo lokalne modele AI.

Samo uruchomienie procesu Pythona nie blokuje mu dostępu do internetu. Tryb offline oznacza, że Atlasum nie wykonuje operacji sieciowych i korzysta z lokalnych danych, ale ścisłe wymuszenie braku sieci dla niezaufanego pluginu wymaga dodatkowej polityki systemu operacyjnego, na przykład reguł zapory. W pierwszej wersji pluginy należy traktować jako lokalny, zaufany kod użytkownika.

### 5.9. `Organization`

Moduł odpowiedzialny za rekomendacje, nie za natychmiastowe wykonywanie zmian.

Przykładowe rekomendacje:

- rozdzielenie różnych typów treści mieszających się w jednym folderze,
- wykrycie folderów z bardzo dużą liczbą elementów,
- zaproponowanie grupowania zdjęć według daty lub tematu,
- wskazanie duplikatów,
- wskazanie bardzo starych i nieużywanych plików,
- wykrycie niespójnych nazw,
- zaproponowanie archiwum.

Każda rekomendacja powinna zawierać:

- opis problemu,
- proponowaną zmianę,
- listę plików lub folderów,
- uzasadnienie,
- poziom pewności,
- przewidywany rozmiar operacji.

### 5.10. `FileOperations`

Najpóźniejszy moduł. Odpowiada za wykonanie zatwierdzonego planu.

Wymagane zabezpieczenia:

- tryb podglądu,
- jawne zatwierdzenie,
- wykrywanie konfliktów nazw,
- brak nadpisywania domyślnie,
- dziennik każdej operacji,
- obsługa częściowego wykonania,
- możliwość cofnięcia, jeśli operacja jest odwracalna.

### 5.11. Moduły pomocnicze o wysokiej wartości

Poniższe moduły nie są tak widoczne jak raportowanie, ale będą ważne dla stabilności aplikacji.

#### `ScanProfiles`

Przechowuje profile skanowania: foldery wykluczone, maksymalną głębokość, obsługę plików ukrytych, dowiązań i punktów reparse oraz limit czasu. Dzięki temu zasady skanowania nie będą rozsiane po kodzie konsoli.

#### `Diagnostics`

Zbiera ustrukturyzowane logi, czas trwania etapów, liczbę przetworzonych elementów, błędy i statystyki pamięci. Jest szczególnie ważny przy wielogodzinnych skanach, gdy użytkownik musi wiedzieć, czy proces nadal działa.

#### `Jobs`

Obsługuje długie i opcjonalne zadania, takie jak hashowanie, OCR i analiza pluginem. Powinien znać status `Pending`, `Running`, `Completed`, `Failed`, `Cancelled` i `Skipped`, ale nie musi od razu być pełnym systemem kolejkowym.

#### `SnapshotDiff`

Porównuje dwie sesje skanowania i pokazuje pliki dodane, usunięte, zmienione oraz przeniesione. Może zostać początkowo zaimplementowany jako część `Reporting`, a wydzielony dopiero po ustabilizowaniu zapytań.

#### `SafetyPolicy`

Definiuje reguły bezpieczeństwa operacji: tryb read-only, katalogi chronione, zakaz nadpisywania, wymagane potwierdzenia i dozwolone typy operacji. Warto zaplanować ten kontrakt przed modułem `FileOperations`, nawet jeśli sama implementacja powstanie później.

#### `CatalogSearch`

Udostępnia wyszukiwanie po ścieżce, rozszerzeniu, rozmiarze, datach, tagach i wynikach analiz. Na początku może być częścią `Reporting`; osobny moduł będzie uzasadniony, gdy zapytań i filtrów będzie dużo.

#### `PersonalCatalog`

Prywatny katalog jest warstwą znaczenia nad faktyczną strukturą folderów. Pozwala opisać plik lub folder bez wymuszania natychmiastowego przenoszenia go na dysku.

Katalog powinien wspierać:

- hierarchiczne obszary życia, na przykład `Rodzina`, `Praca`, `Projekty`, `Przyjaciele`, `Wyjazdy`, `Archiwum` i `Do uporządkowania`,
- tagi wielokrotne, na przykład osoby, rok, miejsce, wydarzenie i projekt,
- krótkie notatki użytkownika oraz status organizacji,
- relacje pomiędzy elementami, na przykład zdjęcia należące do tego samego wyjazdu albo dokumenty projektu,
- reguły prywatności dla wybranych kategorii, na przykład ukrywanie nazw lub podglądów podczas zwykłego raportowania.

Kategoria i tag nie powinny być wyprowadzane wyłącznie ze ścieżki. Jeden plik może należeć jednocześnie do `Rodzina`, `2026` i `Wyjazd - Islandia`, nawet jeżeli fizycznie pozostaje w jednym folderze. To oddziela wygodne wyszukiwanie od kosztownych, ryzykownych reorganizacji.

#### `WorkspaceOperations`

Moduł wykonuje zmiany w prywatnym archiwum, lecz nigdy nie przyjmuje dowolnej operacji bez planu. Odpowiada za:

- tworzenie folderów,
- zmianę nazwy pliku lub folderu,
- przenoszenie i kopiowanie elementów,
- wysłanie pliku do Kosza systemowego zamiast trwałego usunięcia,
- przywracanie operacji z dziennika, gdy jest bezpieczne.

Operacja powinna przejść cykl `Draft -> Validated -> Approved -> Running -> Completed | Failed | PartiallyCompleted | RolledBack`. Plan zawiera źródło, cel, oczekiwany stan źródła, strategię konfliktu i uzasadnienie. Przed wykonaniem aplikacja ponownie sprawdza, czy plik nie został zmieniony od czasu utworzenia planu.

Przenoszenie między woluminami powinno działać jako `copy -> verify -> delete source`; usunięcie źródła jest dozwolone dopiero po poprawnej weryfikacji kopii. Domyślną strategią konfliktu nazw jest przerwanie operacji, nigdy nadpisanie.

#### `OperationJournal` i `Undo`

`OperationJournal` jest właścicielem historii wykonania. Każdy krok zapisuje co najmniej identyfikator planu, czas, źródło, cel, wynik, błąd oraz dane potrzebne do bezpiecznego cofnięcia. `Undo` może odwrócić wyłącznie operację zapisaną w dzienniku i tylko wtedy, gdy element docelowy nie został później zmieniony.

#### `RulesEngine`

Silnik reguł tworzy propozycje organizacji na podstawie metadanych, tagów i kategorii. Przykłady:

- zdjęcia z datą wykonania przenieś do struktury `Wyjazdy/<rok>/<wydarzenie>`,
- dokumenty projektu oznacz tagiem projektu i zaproponuj folder docelowy,
- pliki z folderu `Pobrane` starsze niż określony czas oznacz do przeglądu,
- rozpoznaj foldery mieszające dokumenty prywatne, materiały pracy i pliki tymczasowe.

Reguła może generować tylko rekomendację albo projekt planu. Wykonanie zawsze wymaga osobnego zatwierdzenia użytkownika.

#### `NamingPolicy`

Definiuje czytelne, wersjonowane schematy nazw, na przykład datę, wydarzenie, osobę i numer sekwencyjny. Moduł musi udostępniać podgląd zmian, wykrywać niedozwolone znaki i konflikty oraz zachować możliwość cofnięcia zbiorczej zmiany nazw.

#### `FolderHealth`

Analizuje jakość struktury archiwum: puste foldery, nadmierną głębokość, bardzo długie ścieżki, foldery z tysiącami elementów, mieszane typy treści, pliki tymczasowe oraz podejrzane pozostałości po instalatorach i pobraniach. Wynik jest raportem lub rekomendacją, nie automatycznym czyszczeniem.

#### `ArchiveIntelligence`

Pozwala bez wypakowywania przeglądać zawartość archiwów ZIP i podobnych formatów, wykrywać zagnieżdżone archiwa, potencjalne duplikaty oraz pliki o niezgodnym rozszerzeniu. Należy dodać limity głębokości i rozmiaru, aby chronić aplikację przed archiwami typu zip bomb.

#### `ContentTimeline`

Buduje osobistą oś czasu na podstawie dat plików, EXIF, nazw i ręcznie dodanych wydarzeń. Ułatwia odnalezienie materiałów z konkretnego okresu, wyjazdu, projektu lub spotkania. Daty pochodzące z systemu plików muszą być oznaczone jako mniej wiarygodne niż data EXIF lub data podana ręcznie.

#### `RelationshipGraph`

Przechowuje świadomie utworzone relacje pomiędzy plikami, folderami, osobami, wydarzeniami i projektami. Przykład: album zdjęć, bilety, dokumenty rezerwacji i notatki mogą tworzyć jedno wydarzenie `Wyjazd - Islandia 2026`. Moduł powinien pozostać lokalny i prosty; nie wymaga osobnej grafowej bazy danych na początku.

#### `ContentAnalysis` rozszerzony

Poza techniczną klasyfikacją może oferować lokalne analizatory: EXIF, OCR, czas trwania nagrań, wymiary obrazów, rozpoznawanie twarzy lub osób oraz wyszukiwanie pełnotekstowe dokumentów. Analizatory o wyższym ryzyku prywatności, zwłaszcza rozpoznawanie osób, powinny być domyślnie wyłączone, działać wyłącznie lokalnie i mieć możliwość usunięcia swoich wyników.

#### `BackupVerification`

Nie tworzy jeszcze kompletnego systemu backupów, ale sprawdza czy prywatne, ważne dane są obecne na wskazanych lokalizacjach zapasowych. Może porównywać listy plików i selektywne hashe, wskazywać brakujące elementy oraz datę ostatniej udanej weryfikacji. Nigdy nie usuwa danych z kopii zapasowej automatycznie.

Nie każdy z tych modułów musi od razu stać się osobnym projektem. Najpierw powinien powstać jako wyraźna odpowiedzialność i kontrakt, a dopiero później jako osobny assembly, jeżeli niezależność przyniesie rzeczywistą wartość.

## 6. Proponowana struktura solution

Na początku nie należy tworzyć osobnego projektu dla każdego modułu. Rozsądny start:

```text
Atlasum.slnx
src/
  Atlasum.Application/
  Atlasum.Console/
  Atlasum.Core/
  Atlasum.Infrastructure/
  Atlasum.Presentation/    # współdzielone strony i komponenty Razor
  Atlasum.Web/             # lokalny host webowy
  Atlasum.Web.Tests/       # testy hosta webowego po ich uzasadnieniu
  Atlasum.Maui/            # natywny host produktu: Windows i Android najpierw
  Atlasum.Vault/           # późniejszy, oddzielny moduł bezpieczeństwa
  Atlasum.SecureStorage/  # późniejszy program magazynu zaszyfrowanych obiektów
tests/
  Atlasum.Core.Tests/
  Atlasum.IntegrationTests/
docs/
  PROJECT_ROADMAP.md
```

W `Atlasum.Core` można początkowo umieścić moduły jako osobne foldery i przestrzenie nazw. Gdy granica danego modułu będzie stabilna, można przenieść go do osobnego projektu, na przykład `Atlasum.Modules.Inventory`.

To jest ważna zasada: osobny projekt nie tworzy automatycznie dobrej architektury. Najpierw trzeba ustalić odpowiedzialność i kontrakt, a dopiero potem fizycznie rozdzielać assembly.

## 7. Roadmapa produktu (2026)

Ta sekcja jest kanoniczną kolejnością dalszej pracy. Każdy etap powinien zmieścić się w jednym spójnym vertical slice'ie i być użyteczny samodzielnie.

### Bramki jakości dla każdego etapu

Etap można uznać za zakończony dopiero po przejściu adekwatnej bramki jakości:

- test jednostkowy dla nowej reguły lub kontraktu,
- test integracyjny dla SQLite, systemu plików albo pełnego przepływu host -> `Application` -> adapter,
- build projektów dotkniętych zmianą oraz pełna regresja solution, gdy zmiana wpływa na wspólne zachowanie,
- ręczny smoke test Web, Windows lub Androida, gdy zmiana dotyczy hosta albo uprawnień platformowych,
- pomiar limitów czasu, pamięci i anulowania dla długich analiz,
- aktualizacja dokumentacji różnic hostów i decyzji bezpieczeństwa.

Nie należy rozpoczynać kolejnego dużego slice'a na podstawie samej kompilacji. Każdy etap powinien mieć działający przepływ od kontraktu do UI albo, w przypadku toru eksperymentalnego, powtarzalny raport z testu.

### Etap 1 - fundament wielohostowy i wspólna prezentacja

Cel: stworzyć jeden interfejs Atlasum używany przez lokalną przeglądarkę oraz aplikację natywną, bez duplikowania reguł domenowych i ekranów.

Status: częściowo zrealizowany. `Atlasum.Web`, lokalny dashboard i endpoint health istnieją; dashboard, layout i wspólne style są już własnością `Atlasum.Presentation`. Host `Atlasum.Maui` korzysta z tej biblioteki i buduje się dla Windows oraz Androida; pozostaje ręczny smoke test natywnego okna Windows oraz Androida na emulatorze lub urządzeniu.

Zakres:

- `Atlasum.Presentation` jako Razor Class Library, która staje się właścicielem dashboardu, layoutu i przyszłych przenośnych komponentów,
- `Atlasum.Web` jako ASP.NET Core Blazor Web App z `Interactive Server`, nasłuchujący tylko na `localhost`,
- `Atlasum.Maui` jako MAUI Blazor Hybrid, z Windows i Androidem jako pierwszymi targetami uruchomieniowymi,
- osobne composition roots korzystające z istniejących `Atlasum.Application`, `Core` i `Infrastructure`,
- standardowa konfiguracja .NET, `ILogger`, globalna obsługa błędów i lokalny health endpoint dla hosta webowego,
- ten sam dashboard ostatniego skanu, historii sesji i profili w obu hostach,
- brak endpointów publicznego API oraz brak wykonywania operacji na plikach z pierwszego ekranu,
- jawne rozdzielenie lokalnego magazynu hosta od przyszłej synchronizacji między urządzeniami.

Kryterium zakończenia: użytkownik może otworzyć ten sam dashboard lokalnie w przeglądarce i w natywnym hoście Windows; Android przechodzi smoke test na emulatorze lub urządzeniu. Konsola nadal działa bez zmiany zachowania.

### Etap 2 - interaktywny skan i katalog

Cel: umożliwić codzienną pracę z archiwum w lokalnym UI.

Status: rozpoczęty. Dashboard może uruchomić read-only skan z istniejącego profilu, prezentuje ograniczony progres i pozwala anulować działający skan. Pokazuje też niedokończone sesje oraz wymaga osobnego potwierdzenia przed usunięciem ich częściowych danych. Użytkownik może wybrać ukończoną sesję z historii i zobaczyć ograniczony raport rozszerzeń, największych plików oraz błędów, a także ograniczony przegląd kandydatów duplikatów, sygnatur plików, zdrowia folderów i osi czasu modyfikacji. Z raportu największych plików może też przypisać kategorię, notatkę i tagi oraz dodać lub usunąć relację do innego pliku widocznego w tym samym raporcie; Application dopuszcza zapis wyłącznie dla ścieżek należących do wybranej sesji. Kandydaci są wyłącznie wskazówką opartą na rozmiarze i rozszerzeniu; po osobnym potwierdzeniu UI może odczytać SHA-256 dla najwyżej 20 grup, z limitem 512 MB na plik, ale nie oferuje operacji na plikach. Analiza sygnatur jest jawnie wywoływana, ograniczona do 1 000 plików i odczytuje najwyżej 16 bajtów z każdego z nich. Pozostałe elementy etapu będą rozwijane w osobnych slice'ach.

Zakres:

- uruchamianie skanu z profilu, widoczny progres i anulowanie,
- prezentacja błędów oraz niedokończonych sesji wraz z jawną decyzją o ich odrzuceniu,
- przegląd raportów, duplikatów i sygnatur plików,
- edycja kategorii, tagów, notatek i relacji katalogu,
- testy integracyjne dla przepływu współdzielony UI -> `Application` -> SQLite.

Kryterium zakończenia: użytkownik może wykonać i przeanalizować skan oraz opisać wybrane materiały bez użycia CLI w hoście Windows. Wybór folderu, uprawnienia i różnice platformowe są domykane w etapie 2.5.

### Etap 2.5 - domknięcie katalogu i kontraktów hostów

Cel: zakończyć codzienny przepływ lokalnego UI przed rozpoczęciem operacji zmieniających pliki.

Status: częściowo zrealizowany. Wspólny dashboard obsługuje wyszukiwanie i zapisane widoki adnotacji oraz read-only skan folderu z walidacją ścieżki. Windows MAUI ma natywny picker, Android używa Storage Access Framework i prywatnego snapshotu oraz potrafi ponownie zweryfikować zapisany persisted read grant, a Web jawnie wymaga ręcznej ścieżki. Pozostają ręczne testy platformowe.

Zakres:

- test integracyjny i pełna regresja dla każdego nowego raportu dashboardu,
- ręczny smoke test wspólnego scenariusza na Windows oraz Androidzie,
- port wyboru folderu w `Application` i osobne adaptery Web, Windows oraz Androida,
- jawne komunikaty o odmowie uprawnienia, wygasłym dostępie i niedostępnym pliku,
- przegląd oraz wyszukiwanie istniejących adnotacji katalogowych,
- dokumentacja różnic hostów i ich ograniczeń.

Kryterium zakończenia: użytkownik może rozpocząć skan z właściwie wybranego folderu, wrócić do zapisanych adnotacji i zrozumieć ograniczenia dostępu na każdym wspieranym hoście.

### Etap 2.6 - decyzje i rekomendacje bez operacji

Cel: zamienić wiele pojedynczych wyników analizy w zrozumiały, audytowalny materiał do decyzji użytkownika.

Status: częściowo zrealizowany. Obecna wersja zapisuje filtry tekstu, kategorii, tagu i typu relacji oraz porównuje dwie ukończone sesje po ścieżkach i błędach. Wspólny kontrakt `AnalysisRecommendation` łączy wyniki reguł organizacji i zdrowia folderów, a dashboard pokazuje ich pochodzenie, pewność, status i ograniczony podgląd planu bez modyfikacji plików. Zapis decyzji, filtrowanie wyników analiz i bogatsza historia zmian pozostają kolejnym krokiem.

Zakres:

- wspólny model `Finding` i `Recommendation` z właścicielem, źródłem, uzasadnieniem oraz poziomem pewności,
- zapisane widoki, na przykład `Do przeglądu`, `Potwierdzone duplikaty` i `Błędy skanu`,
- porównanie dwóch ukończonych sesji w UI,
- filtrowanie wyników według rodzaju, ścieżki, rozszerzenia i daty,
- brak automatycznego wykonywania rekomendacji oraz brak planu operacji w tym etapie.

Kryterium zakończenia: użytkownik potrafi prześledzić pochodzenie każdej rekomendacji i wybrać materiał do przyszłego planu bez modyfikowania plików.

### Tor eksperymentalny AI - benchmark lokalnych analizatorów

Cel: sprawdzić przydatność małych modeli lokalnych bez uzależniania podstawowego produktu od konkretnego modelu, runtime'u ani dostawcy.

Tor może rozpocząć się po ustabilizowaniu kontraktów etapu 2.6 i działa równolegle do dalszych prac. Nie jest osobnym etapem produkcyjnym i nie daje modelowi prawa do wykonywania operacji na plikach.

Zakres:

- przygotowanie powtarzalnego, przede wszystkim syntetycznego zestawu metadanych,
- test trzech kandydatów dla profilu `Basic`, trzech dla `Balanced` i trzech dla `Quality`,
- porównanie małych modeli rodzin Qwen, Llama, Gemma, Phi oraz warunkowego małego wariantu DeepSeek,
- użycie tych samych promptów, kandydatów, limitów, quantyzacji i formatu JSON,
- pomiar poprawności JSON, odmów, trafności kategorii, jakości tytułów, czasu zimnego i ciepłego startu, pamięci, temperatury oraz powtarzalności,
- test odporności na wrażliwe nazwy, Unicode, długie ścieżki i tekst przypominający prompt injection,
- raport z wynikami i decyzją, czy którykolwiek model zasługuje na dalszą integrację.

Ograniczenia:

- brak automatycznego przenoszenia, usuwania i wykonywania poleceń,
- brak wysyłania danych do zewnętrznego API jako domyślnej ścieżki,
- użycie rzeczywistych prywatnych danych tylko po świadomej zgodzie,
- wynik benchmarku nie zmienia jeszcze zachowania produkcyjnego hostów.

Kryterium zakończenia: istnieje powtarzalny raport pokazujący jakość i koszt każdego kandydata oraz wiadomo, czy dalsza integracja ma sens. Wybrany model może zostać wprowadzony dopiero w etapie 7 jako opcjonalny analizator, po przejściu walidacji w `Atlasum.Core`.

### Etap 3 - bezpieczny workspace operacji

Cel: przenieść do UI świadome podejmowanie decyzji bez osłabienia istniejących zabezpieczeń.

Status: zrealizowany dla pojedynczego planu operacji. Dashboard pokazuje niewykonawczy podgląd planu organizacji, pozwala utworzyć pojedynczy draft, jawnie go zwalidować, zatwierdzić i wykonać, a także prezentuje dziennik oraz bezpieczne undo. Przepływ został sprawdzony testami Application i Core oraz browser smoke testem od skanu do rollbacku.

Poza zakresem tego etapu pozostają operacje batchowe, masowe wykonywanie rekomendacji oraz pełna semantyka częściowego wykonania. Każda wybrana propozycja nadal przechodzi osobny cykl planu.

Zakres:

- widok `plan-preview` z kolizjami i elementami pominiętymi,
- utworzenie pojedynczego planu z wybranej propozycji,
- osobne akcje validate, approve i execute z widocznym potwierdzeniem,
- dziennik i undo prezentowane razem z ograniczeniami cofania,
- bez automatycznego masowego wykonywania rekomendacji.

Kryterium zakończenia: UI nie daje krótszej ścieżki do zmiany pliku niż obecny bezpieczny cykl planu.

### Etap 4 - lokalny przegląd mediów

Cel: uczynić archiwum wygodnym do przeglądania bez wysyłania danych poza urządzenie.

Zakres:

- widok folderów, zdjęć i materiałów video dla zwykłych lokalnych plików,
- miniatury i metadane tworzone lokalnie, z limitami pamięci i rozmiaru,
- odtwarzanie video przez bezpiecznie ograniczony lokalny endpoint lub strumień,
- jawne oznaczenie niedostępnych formatów i brak automatycznego importu danych.

Kryterium zakończenia: użytkownik może znaleźć i obejrzeć własne zdjęcie lub video na podstawie katalogu, bez modyfikacji oryginału.

### Etap 5 - utwardzenie platform i zasięgu produktu

Cel: rozszerzyć jeden produkt Atlasum na kolejne platformy bez rozchodzenia się UI, zachowania i reguł bezpieczeństwa.

Zakres:

- utwardzenie hostów Windows i Android oraz testy różnic wynikających z uprawnień, cyklu życia i magazynu urządzenia,
- iOS oraz macOS jako dodatkowe targety MAUI po zapewnieniu komputera Mac do budowania, podpisywania i testowania,
- instalowalny, lokalny host `Atlasum.Web` na Linuxie jako oficjalna ścieżka Linux, bez deklarowania natywnego MAUI dla tej platformy,
- testy zachowania hosta tylko tam, gdzie różni się ono od wspólnego UI i use case'ów.

Kryterium zakończenia: wspólny scenariusz katalogowania działa zgodnie na Windows, Androidzie i lokalnym Web UI; różnice platformowe są udokumentowane oraz ograniczone do adapterów.

### Etap 6 - Vault jako osobny moduł bezpieczeństwa

Cel: przygotować opcjonalny `Atlasum.Vault` jako osobny moduł w tym samym solution i repozytorium, bez uzależniania od niego podstawowego Atlasum. Moduł odpowiada za poufność oraz kontrolę dostępu; Atlasum nadal odpowiada za katalog, analizy, backup i bezpieczne operacje.

Praca jest podzielona na bramki V2-V5. AI lub człowiek może realizować tylko jedną bramkę naraz i nie może przejść dalej bez spełnienia jej kryterium zakończenia.

#### Vault V2 - stabilizacja granicy produktu

Cel: zakończyć podstawę, na której Vault może zostać dodany bez refaktoryzacji istniejących funkcji.

Status: część Web/CLI jest gotowa do release technicznego. SQLite korzysta ze współdzielonego providera wieloplatformowego, testy trwałości, widoków, porównania, migracji i odzyskiwania katalogu przechodzą, a zależności bezpośrednie nie mają zgłoszonych ostrzeżeń. Ręczny smoke test Web został wykonany i zapisany wraz z dowodami build/test/publish w [VAULT_V2_BOUNDARY.md](../security/VAULT_V2_BOUNDARY.md). Bramka produktu pozostaje otwarta do czasu wykonania i zapisania ręcznych smoke testów Windows i Android.

Zakres:

- domknąć ręczne smoke testy Web, Windows i Androida,
- domknąć zapisane widoki i porównanie sesji,
- usunąć znane błędy oraz ostrzeżenia podatności w bezpośrednich zależnościach,
- zweryfikować backup, odzyskiwanie katalogu i brak modyfikacji plików przez read-only skany,
- opisać kontrakt granicy `Vault`: podstawowy Atlasum nie otrzymuje haseł ani kluczy,
- nie tworzyć jeszcze kodu szyfrującego.

Kryterium przejścia:

- regresja i build całego solution przechodzą,
- ręczny scenariusz podstawowy przechodzi na wspieranych hostach,
- granice danych Atlasum/Vault są udokumentowane,
- decyzja o rozpoczęciu Vault zawiera zatwierdzony model właścicieli danych i kierunek odzyskiwania.

#### Vault V3 - projekt bezpieczeństwa

Cel: zaprojektować Vault przed zapisaniem pierwszego produkcyjnego bajtu zaszyfrowanych danych.

Status: zrealizowane i zamknięte 2026-12-23. Decyzje V3 są zapisane w [VAULT_V3_SECURITY_DESIGN.md](../security/VAULT_V3_SECURITY_DESIGN.md). Dokument domyka model zagrożeń, jawne ograniczenie ochrony otwartego procesu, semantykę hasła i recovery tokena, lifecycle kluczy, profil `BouncyCastle.Cryptography 2.7.0`, uwierzytelniony format V1, atomowy commit, stany i macierz testów S1-S22. Niezależny security review zakończył się `PASS`, bez otwartych ustaleń `CRITICAL`/`HIGH`. Wdrożenie nadal należy do osobnej bramki V4.

Zakres:

- model zagrożeń obejmujący przejęcie urządzenia, utratę hasła, kradzież tokenu odzyskiwania, przerwany zapis i uszkodzenie vaulta,
- lifecycle klucza: utworzenie, odblokowanie, rotacja, blokowanie i odzyskanie,
- wybór profesjonalnej, utrzymywanej biblioteki lub sprawdzonego mechanizmu .NET zamiast własnej kryptografii,
- wersjonowany format metadanych i plan kompatybilności,
- definicja stanów `Closed`, `Open`, `Locked`, `Corrupted` i `Unavailable`,
- syntetyczny zestaw plików oraz testy graniczne i awaryjne,
- niezależny przegląd projektu.

Po tej bramce dozwolony jest spike techniczny na danych syntetycznych. Nie jest dozwolone przechowywanie prawdziwych, wrażliwych danych.

Kryterium przejścia:

- istnieje udokumentowany model zagrożeń i ścieżki awarii,
- odzyskanie danych po utracie hasła lub klucza ma świadomie wybraną semantykę,
- format i biblioteka mają wersję oraz plan aktualizacji,
- przegląd bezpieczeństwa nie wykazał otwartej blokady o wysokim ryzyku.

#### Vault V4 - lokalny Vault MVP

Cel: utworzyć minimalny, testowalny vault pojedynczego urządzenia bez UI integrującego katalog.

Status: zaimplementowany 2026-12-23 na danych syntetycznych. `Atlasum.Vault` i osobne testy zawierają `Create`, `Open`, `Read`, `Write`, `VerifyIntegrity`, `Lock`, `Backup` i `Recover`, format V1 z `BouncyCastle.Cryptography 2.7.0`, atomową publikację, wyłączną blokadę i jawne stany błędów. Lokalny suite Vault przechodzi 13/13, a niezależny security review zakończył się bez otwartych `CRITICAL`/`HIGH`. Szczegóły: [VAULT_V4_IMPLEMENTATION.md](../security/VAULT_V4_IMPLEMENTATION.md). Runtime Windows i Android pozostaje platformowym dowodem wymaganym przed wydaniem produktu; V5 nadal nie jest rozpoczęte.

Minimalny kontrakt:

```text
Open -> Read / Write / VerifyIntegrity -> Lock
Create -> GetStatus -> Backup
```

Zakres:

- projekt `Atlasum.Vault` z własnymi testami,
- tworzenie, odczyt, zapis, blokowanie i ponowne odblokowanie,
- szyfrowanie całego pliku lub kontrolowanego zakresu przez zatwierdzoną bibliotekę,
- atomowy i weryfikowalny zapis bez automatycznego usuwania oryginału,
- wykrywanie uszkodzenia i nieprawidłowego hasła,
- backup vaulta jako zaszyfrowanego artefaktu,
- zerowanie lub możliwie krótki czas życia jawnych sekretów w pamięci,
- brak prawdziwych danych użytkownika w testach i artefaktach.

Kryterium przejścia:

- testy jednostkowe i integracyjne przechodzą na danych syntetycznych,
- przerwany zapis nie pozostawia cicho uszkodzonego aktywnego vaulta,
- złe hasło i uszkodzone metadane dają jawny wynik błędu,
- podstawowy Atlasum działa identycznie przy wyłączonym `Atlasum.Vault`.

#### Vault V5 - kontrolowana integracja z Atlasum

Cel: udostępnić odblokowane dane Vault wyłącznie przez jawny, ograniczony kontrakt prezentacji.

Status: techniczny preview zaimplementowany 2026-12-24 dla hosta Console. `Application` otrzymuje wyłącznie kontrakt listowania/streamu bez hasła, klucza, sekretu i ścieżki fizycznej; osobny projekt `Atlasum.Infrastructure.Vault` utrzymuje `VaultSession`, synchronizuje unieważnienie streamów i blokuje sesję przy wyjściu. Console pobiera hasło bez echo i wykonuje `vault preview`. Testy Core 22/22, Integration 64/64 oraz Vault 14/14 przechodzą, a niezależny security review V5 zakończył się `PASS`. Web/MAUI UI, synchronizacja i V6 pozostają poza zakresem. Szczegóły: [VAULT_V5_INTEGRATION.md](../security/VAULT_V5_INTEGRATION.md).

Zakres:

- adapter w `Atlasum.Infrastructure` bez przenoszenia logiki kryptograficznej poza `Atlasum.Vault`,
- katalogowanie i podgląd tylko po jawnym odblokowaniu,
- kontrolowany strumień do przeglądu mediów zamiast przekazywania ścieżki i hasła do UI,
- automatyczne ponowne blokowanie zgodnie z polityką sesji,
- bezpieczeństwo przy błędzie pośredniego procesu i zamknięciu hosta,
- testy, że `Atlasum.Application`, `Presentation`, Web i MAUI nie otrzymują materiału klucza,
- niezależny przegląd integracji przed użyciem prawdziwych danych.

Kryterium przejścia:

- użytkownik może odblokować vault, przeglądać dozwoloną zawartość i ponownie go zablokować,
- wyłączenie, awaria albo brak Vault nie blokuje skanowania i katalogu zwykłych plików,
- nie istnieje bezpośrednie połączenie tabel katalogowych z wewnętrznym formatem Vault,
- audytowalne logi nie zawierają haseł, kluczy, jawnych nazw z wrażliwych obiektów ani zawartości.

Do czasu przejścia V5 wrażliwe dane powinny pozostawać pod ochroną BitLockera lub innego dojrzałego narzędzia, takiego jak Cryptomator. Ten program nie obejmuje telefonu, serwera, automatycznej synchronizacji ani parowania urządzeń.

### Etap 7 - opcjonalne analizatory i automatyzacja

Cel: rozwijać ekosystem dopiero po ustabilizowaniu przepływu UI, mediów i bezpieczeństwa.

Możliwe kierunki:

- EXIF, OCR, pełnotekstowe indeksowanie i lokalne pluginy Python,
- harmonogram lokalnych skanów i weryfikacji backupu,
- pełniejsze batch plans po zaprojektowaniu osobnego agregatu oraz semantyki częściowego błędu,
- opcjonalna integracja zwycięskiego modelu z benchmarku AI do propozycji kategorii, tagów, tytułów i ścieżek na podstawie metadanych,
- walidacja każdego wyniku AI w `Atlasum.Core`, z wersją modelu, polityki i źródłem rekomendacji,
- lokalne modele AI jako opcjonalni analizatorzy, nigdy jako właściciel reguł organizacji.

### Etap 8 - Vault V6, końcowy i osobny program: szyfrowana synchronizacja urządzeń

Cel: umożliwić użytkownikowi dobrowolną synchronizację danych z wybranego folderu telefonu do własnego komputera lub własnego serwera, przy zachowaniu szyfrowania end-to-end (E2EE). E2EE oznacza tutaj, że zwykły serwer transportowy i magazyn danych nie otrzymują ani jawnej treści plików, ani kluczy pozwalających je odszyfrować.

Warunek rozpoczęcia: bramka Vault V5 musi zostać ukończona, `Atlasum.Vault` musi przejść niezależny przegląd bezpieczeństwa, a osobna decyzja architektoniczna musi zatwierdzić model zagrożeń. Ten etap zakłada istnienie mobilnego hosta `Atlasum.Maui`, ale nie rozpoczyna teraz implementacji synchronizacji, hostingu ani usługi serwerowej.

Status 2026-12-24: V6 design preview został zaimplementowany jako osobny, transport-neutralny projekt `Atlasum.SecureSync` na danych syntetycznych. Zawiera wzajemnie uwierzytelniony pairing OOB z Ed25519/X25519 i identity-bound HMAC proofs, trust/revoke, X25519+HKDF recipient envelope, AES-GCM chunków, podpis manifestu, idempotentny resume, concurrent-safe conflict detection i in-memory transport. Testy przechodzą 15/15, a review nie wykazało otwartych blokad implementacyjnych w zakresie spike. Produkcyjny etap pozostaje jawnie otwarty: brak OS key store, monotonic head, authorization servera, zaszyfrowanego manifestu, mobile hosta, transportu i recovery po utracie wszystkich urządzeń. Szczegóły: [VAULT_V6_SECURE_SYNC_DESIGN.md](../security/VAULT_V6_SECURE_SYNC_DESIGN.md).

Zakres projektowania przed pierwszym kodem produkcyjnym:

- model zagrożeń obejmujący utratę lub kradzież urządzenia, przejęty komputer, niezaufaną sieć, nieuczciwy lub przejęty własny serwer, wyciek metadanych, utratę wszystkich urządzeń i odzyskanie dostępu,
- jawne parowanie urządzeń przez akceptację użytkownika oraz bezpieczny kanał poza zwykłym wykryciem urządzenia, na przykład kod QR lub jednorazowy kod potwierdzający,
- osobna tożsamość kryptograficzna każdego urządzenia, klucze prywatne przechowywane w bezpiecznym magazynie systemu operacyjnego oraz proces dodawania, cofania zaufania, wymiany i odzyskania urządzeń,
- hierarchia kluczy, w której klucze danych są udostępniane wyłącznie zatwierdzonym urządzeniom; komputer lub serwer nie może odtworzyć danych tylko dlatego, że przechowuje zaszyfrowane bloki,
- standardowe, utrzymywane prymitywy i protokoły kryptograficzne po osobnym przeglądzie; bez własnego algorytmu, własnego formatu szyfrowania ani "szybkiego" rozwiązania kryptograficznego,
- transfer plików w zaszyfrowanych, weryfikowalnych fragmentach z możliwością wznowienia, wykrywaniem konfliktów, idempotencją i pełną kontrolą integralności,
- semantyka folderu źródłowego telefonu: najpierw kopia do vaulta, szyfrowanie i weryfikacja, a usunięcie oryginału tylko jako osobna, jawna decyzja użytkownika po potwierdzeniu poprawnej kopii,
- ograniczenia platform mobilnych, takie jak uprawnienia do folderów, praca w tle, bateria, blokady systemowe i brak dostępu do wszystkich danych aplikacji innych producentów,
- testy symulujące brak sieci, przerwany transfer, utratę urządzenia, cofnięcie zaufania, błędne parowanie, uszkodzony blok, konflikt wersji oraz próbę odczytu danych przez sam serwer,
- niezależny przegląd architektury kryptograficznej i testy bezpieczeństwa przed użyciem prawdziwych, wrażliwych danych.

Poza zakresem teraz:

- aplikacja mobilna, backend synchronizacji, API publiczne, relay server i hosting,
- automatyczne parowanie urządzeń na podstawie samej obecności w sieci,
- automatyczne usuwanie lub "konwertowanie" oryginalnych danych użytkownika,
- deklaracja, że rozwiązanie jest gotowe do ochrony danych produkcyjnych.

Kryterium zakończenia: użytkownik świadomie paruje urządzenia, może cofnąć ich zaufanie, a dane pozostają możliwe do odszyfrowania wyłącznie na aktualnie zatwierdzonych urządzeniach; transfer pozostaje odporny na przerwanie i nie prowadzi do cichej utraty oryginałów.

### Etap 9 - SecureStorage jako oddzielne rozszerzenie magazynu

Cel: wykorzystać chmurę, na przykład Google Drive, jako dodatkową pojemność dla zaszyfrowanych obiektów Atlasum, bez przekazywania dostawcy haseł, kluczy, treści, nazw ani manifestu.

Status: propozycja kolejnego programu po Vault V6. Etap nie zastępuje ani nie przyspiesza Vault V2-V6. Spike 20-50 godzin może powstać dopiero w ramach zatwierdzonego projektu bezpieczeństwa Vault V3 i wyłącznie na danych syntetycznych.

Warunek rozpoczęcia: Vault V5 działa w kontrolowanym zakresie, Vault V6 przeszedł niezależny przegląd, a semantyka parowania, cofania zaufania, wersji i odzyskiwania jest zatwierdzona.

Kolejne bramki:

1. `SS0` - spike formatu, modelu zagrożeń i testów awarii na danych syntetycznych.
2. `SS1` - wersjonowany lokalny magazyn z ramkami 4 MiB i większymi pakietami transportowymi.
3. `SS2` - prywatny obszar roboczy, pobieranie na żądanie i bezpieczna edycja.
4. `SS3` - adapter Google Drive przyjmujący wyłącznie szyfrogramy, z wznowieniem i atomową publikacją wersji.
5. `SS4` - niezależne vaulty podrzędne, na przykład medyczny lub urzędowy.
6. `SS5` - wielourządzeniowe wersje, konflikty, dodawanie urządzeń i cofanie zaufania.
7. `SS6` - drugi zaszyfrowany backup, naprawa i migracja między dostawcami.
8. `SS7` - opcjonalny wirtualny dysk dopiero po pomiarze realnej potrzeby.

Poza zakresem MVP pozostają wirtualny dysk, publiczny backend, konta użytkowników, automatyczne usuwanie oryginałów, jawne miniatury oraz deklaracja gotowości po samym spike'ie. Kompletna decyzja znajduje się w [SECURE_STORAGE_ROADMAP.md](SECURE_STORAGE_ROADMAP.md).

Kryterium zakończenia programu: użytkownik może utworzyć, odtworzyć i edytować dane na zaufanym urządzeniu po odblokowaniu hasłem, dostawca posiada wyłącznie szyfrogramy i niejawne identyfikatory, przerwany transfer zachowuje poprzednią wersję, a konflikt wielu urządzeń nie prowadzi do cichej utraty zmian. Gotowość do prawdziwych danych wymaga niezależnego przeglądu bezpieczeństwa i drugiej kopii zaszyfrowanego backupu.

### Etap UI - Google Drive metadata-only

Cel: dodać zewnętrzne źródło Drive do lokalnego Web UI bez pobierania zawartości, modyfikacji plików i łączenia z Vault/SecureSync.

Status: zaimplementowany read-only slice 2026-12-24. Web używa OAuth PKCE i `drive.metadata.readonly`, osobnego adaptera `Atlasum.Infrastructure.GoogleDrive`, tokenów process-local oraz strony `/drive` do przeglądania folderów i indeksowania metadanych. Konsola i bazowy Infrastructure nie referencjonują Google SDK; MAUI nie ładuje adaptera OAuth. Testy PKCE/scope/paginacji/depth/limit/cancel/branch error przechodzą 7/7, browser smoke unconfigured/configured UI przechodzi bez błędów, a pełna regresja wynosi 122/122. Live OAuth pozostaje `NOT RUN` bez dostarczonego Google OAuth clienta i konta testowego.

Poza zakresem:

- pobieranie lub upload zawartości,
- dwukierunkowa synchronizacja,
- zapis tokena na dysku,
- Vault/SecureSync jako backend Drive,
- MAUI/mobile Drive i shared-drive permission UX.

### Etap UI - lokalne sejfy niezależne od Drive

Cel: umożliwić użytkownikowi tworzenie i zarządzanie lokalnymi `.vault` bez podłączania Google Drive i bez przenoszenia sekretów do wspólnego `Application`/`Presentation`.

Status: zaimplementowany Web-host slice 2026-12-24. Strona `/vaults` obsługuje create, list/verify, open, lock, backup i recovery; sesja jest powiązana z losowym browser cookie, wygasa po 15 minutach, a host czyści wszystkie sesje przy shutdown. `Presentation` widzi jedynie capability link, natomiast formularz sekretów pozostaje w Razor Pages `Atlasum.Web`. 5/5 testów lifecycle, pełna regresja i browser create/open/backup/lock przechodzą. Dodawanie treści, UI media i Drive jako backup pozostają poza zakresem.

### Program mediów Vault + storage provider

Cel: dodać lokalny intake i preview zdjęć/PDF/filmów, a następnie opcjonalny transport zaszyfrowanych blobów do Google Drive, OneDrive, Azure Blob i AWS S3.

Status: zaprojektowany jako osobny program M0-M8. Pełny plan, kolejność bramek, kryteria testów, provider-neutral contract i ograniczenia bezpieczeństwa znajdują się w [MEDIA_VAULT_CLOUD_ROADMAP.md](MEDIA_VAULT_CLOUD_ROADMAP.md).

Warunek kolejności: M0 lokalny kontrakt → M1 intake → M2 preview → M3 provider-neutral storage → dopiero potem providerzy M4-M7 i wielourządzeniowość M8. Nie wolno zaczynać implementacji Drive/OneDrive/Azure/S3 od uploadu jawnej zawartości ani pomijać lokalnego preview.

## 8. Kierunki po pełnej roadmapie

Poniższe kierunki nie są zobowiązaniem produktowym. Należy je rozważać dopiero po spełnieniu kryteriów wcześniejszych etapów i po pomiarze rzeczywistych potrzeb użytkownika.

### Współdzielony model wyników analizy

W miarę przybywania analizatorów warto skonsolidować ich prezentację wokół jednego kontraktu wyniku. Każdy wynik powinien zawierać identyfikator źródłowej sesji, klasyfikację, uzasadnienie, ograniczenia analizy, poziom pewności oraz jawnie określone następne kroki. To zmniejszy liczbę specjalnych paneli dashboardu i przygotuje projekt do zapisanych widoków.

### Jakość danych i obserwowalność lokalna

Warto dodać lokalne, opcjonalne metryki czasu skanu, liczby błędów według typu, zużycia pamięci oraz wydajności SQLite. Dane diagnostyczne nie powinny opuszczać urządzenia bez osobnego eksportu użytkownika.

### Dostępność i ergonomia pracy

Przed dalszym zwiększaniem zakresu funkcjonalnego należy przeprowadzić audyt obsługi klawiaturą, fokusów, komunikatów `aria-live`, kontrastu oraz układów dla małych ekranów. Dla narzędzia używanego cyklicznie dużą wartość mają skróty, szybkie filtry i pamiętanie ostatniego kontekstu pracy.

### Import i interoperacyjność

Po ustabilizowaniu katalogu można rozważyć import i eksport adnotacji w wersjonowanym formacie JSON, bez importowania ani przenoszenia plików. Każdy import wymaga podglądu zmian, walidacji ścieżek i jawnego potwierdzenia.

### Lokalna automatyzacja ostrożna

Harmonogram skanów, kontrola backupu oraz powiadomienia o zmianach mogą zwiększyć użyteczność, ale powinny pozostać lokalne, ograniczone zasobowo i zawsze prezentować wynik jako wskazówkę. Nie należy automatyzować kasowania, przenoszenia ani modyfikowania oryginałów.

## 9. Historyczna roadmapa konsolowa

### Etap 0 - fundament projektu

Cel: stworzyć pustą, poprawnie uruchamianą aplikację konsolową.

Zakres:

- solution i projekt konsolowy,
- podstawowa komenda `help`,
- kod wyjścia procesu,
- minimalna konfiguracja,
- pierwszy test uruchomienia.

Kryterium zakończenia: aplikacja buduje się, uruchamia i poprawnie reaguje na nieznaną komendę.

### Etap 1 - read-only inventory

Cel: uzyskać wiarygodny obraz zawartości folderu.

Zakres:

- skanowanie rekurencyjne,
- metadane plików,
- zliczanie folderów i plików,
- sumowanie rozmiarów,
- obsługa niedostępnych plików,
- anulowanie przez `CancellationToken`,
- pasek lub komunikat postępu.

Testy:

- pusty folder,
- jeden plik,
- zagnieżdżone foldery,
- plik bez rozszerzenia,
- duży rozmiar,
- niedostępna ścieżka,
- błąd pojedynczego pliku,
- anulowanie skanowania.

### Etap 2 - raporty i zapytania

Cel: umożliwić praktyczne korzystanie z wyników bez przeglądania surowej listy.

Zakres:

- raport podsumowania,
- grupowanie po rozszerzeniach,
- największe pliki,
- największe foldery,
- raport błędów,
- filtrowanie po ścieżce, rozszerzeniu i zakresie dat,
- eksport JSON i CSV.

Kryterium zakończenia: użytkownik może odpowiedzieć z konsoli, co zajmuje miejsce i gdzie się znajduje.

### Etap 3 - trwała historia skanów

Cel: zachować wyniki i porównywać skany.

Zakres:

- SQLite,
- identyfikator sesji,
- zapis partiami,
- indeksy dla ścieżki, rozszerzenia, rozmiaru i dat,
- raport różnic między skanami,
- wersjonowanie schematu.

Decyzja dotycząca bezpośredniego SQL albo ORM powinna zostać podjęta po pomiarze prostego zapisu dużej liczby rekordów. Nie należy przyjmować PostgreSQL tylko dlatego, że jest popularny w aplikacjach webowych.

### Etap 4 - odporność i duże zbiory

Cel: przygotować aplikację do wieloterabajtowych dysków.

Zakres:

- strumieniowe przetwarzanie,
- zapis partiami,
- wznowienie przerwanego skanowania,
- profile wykluczeń,
- obsługa dowiązań i punktów reparse,
- pomiary czasu i pamięci,
- ograniczenie równoległości,
- osobne logowanie błędów.

Pierwszy skan nie powinien czytać zawartości każdego pliku. Metadane są tanie, a hashowanie i analiza treści mogą wielokrotnie zwiększyć czas pracy.

### Etap 5 - duplikaty i klasyfikacja techniczna

Cel: znaleźć oczywiste możliwości odzyskania miejsca.

Zakres:

- kandydaci na duplikaty,
- hashowanie etapowe,
- rozpoznanie rzeczywistego typu pliku,
- oznaczanie plików nietypowych,
- wykrywanie błędnych rozszerzeń.

### Etap 6 - lokalne analyzery i Python

Cel: rozszerzyć aplikację bez rozbudowywania rdzenia C#.

Zakres:

- kontrakt pluginu,
- host procesu Python,
- wersjonowanie kontraktu,
- timeout i anulowanie,
- limit danych wejściowych,
- wynik analizy jako osobna anotacja,
- przykładowy prosty plugin testowy.

Pierwszy plugin nie powinien od razu używać AI. Lepszy będzie prosty plugin, który pokazuje poprawną komunikację i obsługę błędów.

### Etap 7 - prywatny katalog i inteligentne wyszukiwanie

Cel: odnajdywać dane według ich znaczenia, a nie wyłącznie obecnej lokalizacji na dysku.

Zakres:

- `PersonalCatalog` z hierarchicznymi obszarami życia,
- tagi, notatki i status organizacji,
- wyszukiwanie po kategoriach, tagach, nazwie, datach i metadanych,
- zapisane widoki, na przykład `Do uporządkowania`, `Rodzina`, `Projekty aktywne` i `Wyjazdy`,
- ręczne łączenie elementów z wydarzeniem lub projektem,
- lokalne indeksowanie pełnotekstowe jako opcjonalne zadanie.

Pierwsza wersja katalogu powinna pozwalać na ręczne oznaczanie małej liczby plików i folderów. Automatyczne tagowanie należy dodać dopiero po sprawdzeniu, czy przyjęta taksonomia naprawdę odpowiada prywatnym sposobom pracy użytkownika.

### Etap 8 - rekomendacje i reguły organizacji

Cel: przejść od raportowania do pomocy w podejmowaniu decyzji.

Zakres:

- reguły deterministyczne,
- ranking rekomendacji,
- uzasadnienie rekomendacji,
- poziom pewności,
- plan zmian bez ich wykonywania,
- eksport planu do JSON.

Do tego etapu należą `RulesEngine`, `NamingPolicy`, `FolderHealth`, `ContentTimeline` i `RelationshipGraph`. Każdy wynik automatycznej analizy musi pokazywać źródło i poziom pewności, aby użytkownik mógł rozstrzygnąć, czy regułę zastosować.

AI można dodać później jako jeden z analizatorów, a nie jako właściciela całej logiki aplikacji.

### Etap 9 - bezpieczne operacje

Cel: wykonać zatwierdzony plan bez utraty danych.

Zakres:

- `WorkspaceOperations` i niezmienny plan operacji,
- preview oraz jawne zatwierdzenie,
- tworzenie folderów, zmiana nazwy, przenoszenie i kopiowanie,
- kopiowanie oraz weryfikacja przed usunięciem źródła przy zmianie woluminu,
- konflikty nazw i brak nadpisywania domyślnie,
- przenoszenie do Kosza zamiast trwałego usuwania,
- `OperationJournal`, częściowe wykonanie i raport błędów,
- bezpieczne cofanie tylko operacji zapisanych przez Atlasum.

Ten etap powinien powstać dopiero wtedy, gdy raporty i rekomendacje będą wiarygodne.

### Etap 10 - archiwum zaawansowane

Cel: wspierać długoterminowe utrzymanie rozbudowanego prywatnego archiwum.

Zakres:

- `ArchiveIntelligence`,
- `BackupVerification`,
- zaawansowane analizatory treści uruchamiane lokalnie,
- reguły retencji wyłącznie jako rekomendacje,
- harmonogram lokalnych skanów i weryfikacji,
- dashboard zdrowia archiwum: błędy, braki kopii, duplikaty, elementy nieprzypisane i pliki do przeglądu.

### Etap 11 - opcjonalny interfejs desktopowy

Cel: ułatwić przeglądanie danych bez zmiany rdzenia.

Możliwe technologie:

- WPF lub WinUI dla aplikacji skoncentrowanej na Windows,
- Avalonia, jeżeli ważna będzie przenośność.

Interfejs powinien korzystać z tych samych przypadków użycia co konsola. Nie należy przenosić logiki do kodu widoków.

## 9. Wymagania techniczne dla dużej ilości danych

- Używać `Directory.EnumerateFiles` lub równoważnej enumeracji strumieniowej.
- Nie przechowywać wszystkich rekordów plików w pamięci naraz.
- Rozmiary przechowywać jako `long`.
- Zapisywać dane partiami.
- Nie zakładać, że daty utworzenia i ostatniego dostępu są równie wiarygodne na każdym systemie plików.
- Preferować `LastWriteTimeUtc` jako podstawową datę modyfikacji.
- Nie traktować bieżącego skanu jako idealnego snapshotu, ponieważ pliki mogą zmieniać się w trakcie pracy.
- Domyślnie nie przechodzić przez dowiązania mogące powodować pętle.
- Wykluczać katalog magazynu Atlasum, jeśli znajduje się wewnątrz skanowanego folderu.
- Zapisywać błędy zamiast przerywać cały proces.
- Dodawać hashowanie i analizę treści dopiero jako osobne, uruchamiane opcjonalnie etapy.

## 10. Strategia pracy z pomocą AI

Każda większa funkcja powinna być realizowana jako mały vertical slice:

1. Opis problemu i zachowania.
2. Sprawdzenie aktualnego kodu.
3. Wybór jednej małej granicy modułu.
4. Test rozstrzygający.
5. Implementacja.
6. Build i testy.
7. Krótki przegląd odpowiedzialności i ryzyk.

AI może przygotowywać boilerplate, testy pomocnicze i powtarzalny kod. Reguły domenowe, granice modułów oraz decyzje dotyczące bezpieczeństwa danych powinny być każdorazowo zrozumiane i zaakceptowane przed przejściem dalej.

## 11. Poza zakresem początkowym

- publikowanie w GitHub,
- operacje Git wykonywane automatycznie,
- publiczna aplikacja webowa i publiczne API; lokalny `Atlasum.Web` na `localhost` jest częścią roadmapy,
- synchronizacja z chmurą,
- wysyłanie plików lub metadanych do internetu,
- PostgreSQL jako wymaganie uruchomieniowe,
- automatyczne usuwanie plików,
- automatyczne przenoszenie bez planu i zatwierdzenia,
- obowiązkowe modele AI,
- WPF jako host UI.

## 12. Kryterium pierwszego działającego wydania

Pierwsza wersja będzie wystarczająco dobra, gdy:

- przyjmie ścieżkę folderu z konsoli,
- przeskanuje wszystkie dostępne podfoldery,
- pokaże liczbę plików i sumę rozmiarów,
- pokaże największe pliki i foldery,
- pogrupuje dane według rozszerzeń,
- zapisze błędy niedostępnych elementów,
- da się przerwać bez uszkodzenia danych,
- nie zmieni żadnego pliku użytkownika,
- posiada testy dla najważniejszych przypadków.

Dopiero ten punkt powinien być podstawą do projektowania duplikatów, pluginów Python, AI i automatycznej organizacji.
