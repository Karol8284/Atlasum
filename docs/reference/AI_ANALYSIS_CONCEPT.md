# Koncepcja przyszłych analiz AI w Atlasum

> **Status z 2026-12-30: aktualna koncepcja, bez wdrożenia.** Zaplanowana na fazę F5 w [MASTER_ROADMAP.md](../roadmap/MASTER_ROADMAP.md).

## Status dokumentu

Status: koncept do przyszłych analiz.

Ten dokument nie jest częścią kanonicznej roadmapy produktu i nie oznacza rozpoczęcia implementacji. Opisuje możliwy kierunek rozwoju opcjonalnego, lokalnego asystenta do proponowania kategorii, ścieżek i nazw plików oraz folderów.

Założenie nadrzędne: AI może przygotować rekomendację, ale nie jest właścicielem reguł bezpieczeństwa i nigdy nie wykonuje samodzielnie operacji na plikach.

## 1. Cel funkcji

Atlasum może w przyszłości pomagać użytkownikowi odpowiadać na pytania:

- do jakiej logicznej kategorii powinien trafić plik lub grupa plików,
- jaki tytuł lub nazwa byłaby czytelniejsza,
- które pliki prawdopodobnie należą do tego samego wydarzenia, projektu albo obszaru życia,
- jaka docelowa ścieżka byłaby sensowna,
- dlaczego dana propozycja została przedstawiona i jak pewna jest analiza.

Pierwsza wersja powinna działać na metadanych skanu oraz na regułach organizacji. Nie powinna od razu analizować pełnej zawartości wszystkich dokumentów ani uruchamiać modelu przy każdym skanowaniu.

## 2. Zakres pierwszej wersji

### Funkcje przewidziane

- propozycja kategorii katalogowej,
- propozycja tagów,
- propozycja tytułu folderu lub pliku,
- propozycja logicznej ścieżki docelowej,
- przedstawienie kilku alternatyw,
- uzasadnienie oparte na przekazanych danych,
- poziom pewności i status `Certain`, `Suggested` albo `Uncertain`,
- zapis zaakceptowanej rekomendacji jako metadanych katalogowych.

### Poza pierwszą wersją

- automatyczne przenoszenie plików,
- automatyczne usuwanie plików,
- bezpośrednie wykonywanie poleceń systemowych,
- rozpoznawanie osób bez osobnej zgody i analizy ryzyka,
- wysyłanie danych do zewnętrznej chmury jako domyślna ścieżka,
- uczenie modelu na prywatnych danych bez jawnej decyzji użytkownika,
- traktowanie propozycji AI jako dowodu, że plik powinien zostać usunięty.

## 3. Model hybrydowy

Najbezpieczniejszy podział odpowiedzialności wygląda następująco:

```mermaid
flowchart LR
    Scan[Sesja skanu] --> Facts[Fakty i metadane]
    Facts --> Rules[Reguły C#]
    Rules --> Candidates[Dozwolone kategorie i ścieżki]
    Candidates --> Model[Opcjonalny lokalny model AI]
    Model --> Suggestion[Rekomendacja]
    Suggestion --> Validator[Walidacja w Atlasum.Core]
    Validator --> Preview[Podgląd dla użytkownika]
    Preview --> Approval[Jawna akceptacja]
    Approval --> Plan[Plan operacji]
    Plan --> Existing[Istniejący bezpieczny cykl operacji]
```

### Reguły C# odpowiadają za

- fakty odczytane z systemu plików,
- zakres danych przekazanych do analizy,
- listę dozwolonych kategorii i ścieżek,
- walidację ścieżek, nazw i konfliktów,
- ochronę przed wyjściem poza wybrany workspace,
- ostateczną decyzję, czy rekomendacja może zostać pokazana lub zapisana.

### AI odpowiada za

- klasyfikację znaczeniową na podstawie ograniczonego wejścia,
- ranking wcześniej przygotowanych kandydatów,
- propozycję krótkiego tytułu,
- wskazanie możliwych powiązań,
- opis powodów i niepewności.

AI nie powinno otrzymywać uprawnień do zapisu w systemie plików ani samodzielnie budować dowolnych ścieżek absolutnych.

## 4. Przykładowe scenariusze

### 4.1. Tytuł folderu

Dane wejściowe:

```text
folder: Downloads
files: 42
extensions: .pdf, .docx, .xlsx
sample names: PIT_2025.pdf, faktura_04_2025.pdf, umowa_praca.docx
modified range: 2025-01-01 to 2025-12-31
```

Możliwe propozycje:

```text
Dokumenty finansowe 2025
Dokumenty administracyjne 2025
Do uporządkowania - dokumenty 2025
```

Model powinien podać uzasadnienie i zaznaczyć, że propozycja wynika z nazw plików oraz zakresu dat, a nie z pewnej znajomości ich treści.

### 4.2. Kategoria i tagi

```text
source: archive/report_2025.pdf
candidates:
  category-01: Dokumenty/Praca
  category-02: Dokumenty/Podatki
  category-03: Archiwum/Finanse
```

Model wybiera identyfikator kandydata, na przykład `category-02`, oraz może zasugerować tagi `2025` i `podatki`.

### 4.3. Grupa plików

Dla wybranej przez użytkownika grupy AI może zaproponować wspólny tytuł wydarzenia lub projektu. Taka propozycja powinna być traktowana jako opis katalogowy, a nie jako dowód, że pliki fizycznie muszą znaleźć się w jednym folderze.

## 5. Dane przekazywane do modelu

Minimalny profil metadanych może zawierać:

- ścieżkę względną względem sesji skanu,
- nazwę pliku lub folderu,
- rozszerzenie,
- rozmiar,
- datę utworzenia i modyfikacji, jeśli są dostępne,
- nazwę folderu nadrzędnego,
- istniejącą kategorię, tagi i notatkę,
- zagregowane rozszerzenia i daty dla grupy plików,
- ograniczoną listę kandydatów wygenerowanych przez C#.

Domyślnie nie należy przekazywać:

- absolutnej ścieżki systemowej,
- sekretów i danych konfiguracyjnych,
- całej zawartości dokumentu,
- plików binarnych,
- pełnych nazw użytkowników systemu, jeśli nie są potrzebne do analizy.

Analiza krótkiego fragmentu tekstu, OCR albo EXIF może zostać dodana później jako osobny, jawnie włączany poziom prywatności.

## 6. Ograniczenie przez kandydatów

Model nie powinien tworzyć dowolnych ścieżek. Application albo Core powinny przygotować identyfikowane kandydatury:

```text
category-01 -> Projekty/Atlasum
category-02 -> Archiwum/2025
category-03 -> Dokumenty/Podatki
```

Model zwraca `category-03`, a nie dowolny tekst ścieżki. C# rozwiązuje identyfikator do znanej wartości i ponownie ją waliduje.

To ograniczenie zmniejsza ryzyko:

- wygenerowania ścieżki absolutnej,
- użycia `..`,
- literówki w nazwie kategorii,
- utworzenia folderu poza workspace,
- propozycji niezgodnej z polityką użytkownika.

## 7. Przykładowy kontrakt wyniku

To jest szkic kontraktu, a nie gotowa decyzja implementacyjna:

```json
{
  "sourceRelativePath": "inbox/report_2025.pdf",
  "decision": "Suggested",
  "destinationCandidateId": "category-03",
  "suggestedBaseName": "Rozliczenie podatkowe 2025",
  "suggestedTags": ["podatki", "2025"],
  "confidence": 0.87,
  "reason": "Nazwa pliku i kontekst folderu wskazują na dokument podatkowy.",
  "evidence": [
    "Nazwa zawiera report_2025",
    "Format PDF",
    "Plik znajduje się w folderze inbox"
  ],
  "modelId": "local-small-model",
  "policyVersion": "ai-analysis-policy-v1"
}
```

Wynik powinien być traktowany jako dane nieufne. Nawet poprawny JSON nie oznacza, że propozycja jest bezpieczna lub prawdziwa.

## 8. Przykładowe zasady dla modelu

Model powinien otrzymać krótki, wersjonowany kontrakt instrukcji:

1. Korzystaj wyłącznie z przekazanych metadanych.
2. Nie wymyślaj osób, wydarzeń, dat ani zawartości plików.
3. Wybieraj wyłącznie z przekazanych identyfikatorów kandydatów.
4. Nie twórz ścieżek absolutnych.
5. Nie używaj `.` ani `..` jako segmentów ścieżki.
6. Nie zmieniaj rozszerzenia pliku.
7. Jeżeli dane są niewystarczające, zwróć `Uncertain`.
8. Zwróć najwyżej trzy propozycje.
9. Każda propozycja musi mieć uzasadnienie oparte na konkretnych danych wejściowych.
10. Nie zwracaj poleceń systemowych, kodu ani instrukcji wykonania operacji.
11. Nie twierdź, że rekomendacja jest pewna tylko dlatego, że nazwa pliku pasuje do wzorca.
12. Zwróć wyłącznie wynik zgodny ze schematem kontraktu.

Instrukcje modelu są warstwą jakości, ale nie warstwą bezpieczeństwa. Bezpieczeństwo musi być egzekwowane ponownie w C#.

## 9. Walidacja w `Atlasum.Core`

Walidator powinien sprawdzać każdą rekomendację niezależnie od tego, czy pochodzi z reguł C#, modelu lokalnego czy innego pluginu.

### Walidacja źródła

- ścieżka źródłowa jest względna,
- ścieżka nie zawiera segmentu `..`,
- plik istnieje w wybranej sesji skanu,
- rekomendacja dotyczy właściwego workspace,
- źródło nie jest puste.

### Walidacja celu

- identyfikator kandydata istnieje,
- kandydat pochodzi z dozwolonej listy,
- ścieżka docelowa jest względna,
- ścieżka nie wychodzi poza workspace,
- nie występuje konflikt z inną rekomendacją,
- propozycja nie jest operacją typu no-op.

### Walidacja nazwy

- nazwa nie zawiera niedozwolonych znaków platformy,
- nazwa nie jest pusta,
- długość mieści się w limicie,
- rozszerzenie pozostało niezmienione, jeśli rekomendacja dotyczy nazwy pliku,
- nazwa nie koliduje z istniejącym elementem,
- wynik przechodzi przez istniejącą politykę nazewnictwa.

### Walidacja jakości

- `confidence` mieści się w zakresie od `0` do `1`,
- uzasadnienie istnieje dla propozycji oznaczonej jako sugerowana,
- wynik nie zawiera nieoczekiwanych pól wymagających wykonania,
- liczba propozycji nie przekracza limitu,
- wersja polityki i modelu jest zapisana.

Walidator powinien zwracać powód odrzucenia, a nie tylko wartość `false`. Dzięki temu użytkownik oraz testy mogą rozróżnić błąd ścieżki, konflikt nazwy, brak źródła i niepewność modelu.

## 10. Proponowany podział architektoniczny

### `Atlasum.Core`

- kontrakty rekomendacji,
- polityki bezpieczeństwa,
- walidacja ścieżek i nazw,
- rozstrzyganie konfliktów,
- statusy walidacji,
- brak zależności od konkretnego modelu AI.

### `Atlasum.Application`

- uruchamianie analizy na żądanie użytkownika,
- przygotowanie metadanych i kandydatów,
- limity liczby plików i długości wejścia,
- anulowanie, timeout i status zadania,
- zapis zaakceptowanych adnotacji,
- przekazanie rekomendacji do podglądu.

### `Atlasum.Infrastructure`

- adapter lokalnego runtime modelu,
- ładowanie i zwalnianie modelu,
- konfiguracja urządzenia,
- cache wyników,
- diagnostyka czasu i zużycia pamięci.

### `Atlasum.Presentation`

- przycisk uruchomienia analizy,
- podgląd propozycji i alternatyw,
- pokazanie dowodów oraz poziomu pewności,
- akceptacja, odrzucenie albo korekta propozycji,
- komunikat o niedostępności modelu.

### Hosty

`Atlasum.Web` i `Atlasum.Maui` powinny tylko zarejestrować odpowiedni adapter. Nie powinny znać promptu, formatu modelu ani zasad walidacji.

## 11. Trzy profile modeli AI

Docelowo Atlasum może oferować trzy profile jakości. Profil opisuje wymagania i zachowanie, a nie konkretną markę modelu. Dzięki temu można wymienić model bez zmiany kontraktu aplikacji.

Wartości są orientacyjne i muszą zostać potwierdzone benchmarkami na rzeczywistych urządzeniach. Opóźnienie powinno być mierzone osobno dla zimnego uruchomienia modelu i kolejnego zadania, gdy model pozostaje już załadowany.

| Profil | Cel | Orientacyjny model | Urządzenie docelowe | Limit zadania |
| --- | --- | --- | --- | --- |
| `Basic` | szybka, lekka sugestia | 0,5-1,5B, Q4 lub Q5 | słabszy telefon, CPU | 10-20 elementów, najwyżej 3 propozycje |
| `Balanced` | domyślna jakość i koszt | 1,5-3B, Q4 | laptop z RTX 3050, mocniejszy telefon po benchmarku | 20-50 elementów, najwyżej 3 propozycje |
| `Quality` | najlepsza jakość w małym budżecie | 2-4B albo mały wariant DeepSeek, Q4 lub Q5 | mocniejszy laptop; telefon tylko po benchmarku | 30-60 elementów, najwyżej 3 propozycje |

### Kandydaci modeli do benchmarku

Poniższe nazwy są propozycją pierwszej listy testowej. Należy wybierać warianty `Instruct` albo `IT`, a nie surowe modele `Base`. Dokładny plik lokalny, format, quantyzacja i licencja wymagają sprawdzenia przed użyciem.

#### `Basic`

1. `Qwen3-0.6B` w wariancie instruktażowym,
2. `Llama 3.2 1B Instruct`,
3. `Gemma 3 1B IT`.

To kandydaci do telefonu, słabszego CPU i szybkich propozycji. Ich zadaniem nie powinno być długie rozumowanie, tylko wybór kandydata, krótki tytuł i poprawny JSON.

#### `Balanced`

1. `Qwen3-1.7B` w wariancie instruktażowym,
2. `Llama 3.2 3B Instruct`,
3. `Phi-4-mini-instruct`.

To pierwsza grupa do sprawdzenia na laptopie z RTX 3050 4 GB. `Qwen3-1.7B` może być interesujący, jeśli jakość okaże się wyższa niż sugerowałaby liczba parametrów.

#### `Quality`

1. `Qwen3-4B` w wariancie instruktażowym,
2. `Gemma 3 4B IT`,
3. `DeepSeek V4.1 Flash` w małym, lokalnym wariancie, jeśli taki checkpoint i runtime będą faktycznie dostępne.

Trzecia pozycja jest warunkowa i nie oznacza, że pełny DeepSeek V4.1 Flash nadaje się do lokalnego uruchomienia. Jako znany punkt porównania można dodatkowo sprawdzić `DeepSeek-R1-Distill-Qwen-1.5B`, ale trzeba zmierzyć, czy dodatkowe rozumowanie nie pogorszy czasu odpowiedzi i formatu JSON. Jeżeli ten wariant okaże się zbyt wolny, nie powinien trafić do szybkiego profilu `Quality` tylko dlatego, że należy do rodziny DeepSeek.

Model wygrywający profil powinien być wybrany na podstawie jakości rekomendacji, odsetka poprawnych odpowiedzi JSON, czasu zimnego i ciepłego uruchomienia, zużycia pamięci oraz temperatury. Sama nazwa modelu ani deklarowana liczba parametrów nie rozstrzyga wyboru.

### Oczekiwania wydajnościowe

To nie są gwarancje, ale kryteria, które warto sprawdzić w benchmarku:

- `Basic`: odpowiedź po rozgrzaniu modelu w kilku sekundach,
- `Balanced`: odpowiedź po rozgrzaniu modelu zwykle poniżej kilkunastu sekund,
- `Quality`: dłuższa odpowiedź jest akceptowalna, ale interfejs musi pokazywać progres i pozwalać na anulowanie.

Jeżeli zimne ładowanie modelu trwa długo, aplikacja nie powinna udawać, że analiza się zawiesiła. Powinna pokazać osobny stan `LoadingModel`, a potem `Analyzing`.

### Dobór profilu

- telefon klasy Nothing Phone 2: domyślnie `Basic`; `Balanced` albo mały `Quality` tylko po pomiarach temperatury, pamięci i czasu odpowiedzi,
- laptop z RTX 3050 4 GB VRAM: domyślnie `Balanced`, z krótkim kontekstem i małą partią danych,
- laptop z RTX 3050 6 GB VRAM: `Balanced` jako bezpieczny domyślny profil, `Quality` jako opcja,
- brak odpowiedniego GPU: `Basic` albo `Balanced` na CPU, tylko jeśli benchmark potwierdzi akceptowalny czas,
- niska bateria, wysoka temperatura lub brak pamięci: fallback do reguł C#.

Sama nazwa GPU, telefonu albo modelu nie wystarcza do doboru profilu. Adapter powinien sprawdzić dostępne zasoby i wykonać krótki test możliwości.

### Mały wariant DeepSeek jako profil `Quality`

Właściwy pomysł to nie wybierać największego modelu, tylko znaleźć mały wariant DeepSeek, który najlepiej radzi sobie z konkretnymi zadaniami Atlasum: wyborem kategorii, propozycją ścieżki i tworzeniem krótkiego tytułu. `Quality` oznacza więc najlepszy wynik benchmarku w ustalonym budżecie pamięci i czasu, a nie największą liczbę parametrów.

`DeepSeek V4.1 Flash` może być punktem odniesienia z wcześniejszych dyskusji, ale nie należy zakładać, że pełny wariant jest mały albo dostępny lokalnie. Do lokalnego profilu trzeba szukać rzeczywistego wariantu `small`, `distill` albo `instruct`, dla którego są dostępne wagi, quantyzacja i runtime Windows/Android. Dokładna nazwa oraz dostępność wymagają sprawdzenia w aktualnej dokumentacji modelu.

Kandydat do małego profilu DeepSeek powinien spełniać większość tych warunków:

- lokalne wagi możliwe do uruchomienia bez API,
- format obsługiwany przez wybrany runtime na danej platformie,
- quantyzacja Q4 albo Q5,
- krótki kontekst wystarczający dla metadanych, na przykład 2K-8K tokenów,
- mały limit odpowiedzi, ponieważ Atlasum potrzebuje krótkich rekomendacji,
- poprawne zwracanie ustrukturyzowanego JSON,
- akceptowalny czas odpowiedzi po załadowaniu modelu,
- jakość lepsza od profilu `Balanced` na przygotowanym zestawie testowym.

Nie należy oceniać modelu wyłącznie po liczbie aktywnych parametrów. W modelach MoE mniejsza liczba parametrów używanych przy obliczeniu nie musi oznaczać małego zapotrzebowania na pamięć, ponieważ wagi modelu nadal mogą zajmować dużo miejsca.

Jeśli mały wariant DeepSeek nie będzie dostępny jako lokalny model Androida, można zachować go jako kandydata tylko dla laptopa. Atlasum nie powinno uzależniać trybu offline od konkretnej rodziny modeli.

Konfiguracja powinna identyfikować model i runtime niezależnie:

```text
Profile: Balanced
ModelId: <konkretna wersja modelu>
Runtime: <lokalny runtime albo provider API>
Quantization: Q4
MaxInputItems: 40
MaxOutputTokens: 256
```

### Brak modelu lokalnego

Atlasum nadal powinno działać z samymi regułami C#. Funkcja AI jest opcjonalnym rozszerzeniem, a nie warunkiem skanowania, raportowania ani katalogowania.

## 12. Ochrona zasobów

Analiza powinna być wykonywana wyłącznie po jawnej akcji użytkownika albo przez osobno skonfigurowane zadanie.

Minimalne limity:

- maksymalna liczba plików w jednym zadaniu,
- maksymalna długość metadanych wejściowych,
- maksymalna liczba propozycji,
- limit czasu,
- `CancellationToken`,
- limit pamięci ustalony przez adapter,
- brak równoległego ładowania kilku dużych modeli,
- zwolnienie modelu po okresie bezczynności,
- cache oparty na identyfikatorze sesji, wersji polityki, modelu i danych wejściowych.

Przykładowy pierwszy profil może analizować tylko zaznaczony folder albo maksymalnie kilkadziesiąt plików. Dopiero benchmarki powinny decydować o zwiększeniu limitu.

## 13. Etapowanie konceptu

To jest propozycja kolejności eksperymentów, a nie rozszerzenie głównej roadmapy.

### Eksperyment A: baseline bez AI

- reguły C# tworzą kandydatów,
- `NamingPolicy` generuje proste propozycje,
- walidator sprawdza ścieżki, nazwy i konflikty,
- wyniki są mierzone jako punkt odniesienia.

### Eksperyment B: tytuły i kategorie

- te same dane wejściowe są analizowane kolejno przez profile `Basic`, `Balanced` i `Quality`,
- każdy profil używa tego samego kontraktu i listy kandydatów,
- lokalny model analizuje wyłącznie metadane,
- wybiera kategorię z listy kandydatów,
- proponuje najwyżej trzy tytuły,
- wyniki są porównywane pod względem czasu, pamięci, temperatury i jakości,
- użytkownik akceptuje wynik bez żadnej operacji na plikach.

### Eksperyment C: rekomendacje grupowe

- model analizuje małą, wybraną grupę,
- proponuje wspólny tytuł, wydarzenie albo projekt,
- wynik trafia do katalogu jako relacja lub adnotacja.

### Eksperyment D: ograniczone źródła treści

- opcjonalny fragment tekstu albo wynik OCR,
- jawny poziom prywatności,
- osobne limity i testy,
- możliwość wyłączenia i usunięcia wyników.

### Eksperyment E: integracja z planem operacji

- zaakceptowana rekomendacja tworzy tylko plan-preview,
- nie omija walidacji istniejących operacji,
- wykonanie pozostaje osobnym, jawnym krokiem.

## 14. Testowanie

### Testy jednostkowe `Core`

- odrzucenie ścieżki absolutnej,
- odrzucenie `..`,
- odrzucenie nieznanego identyfikatora kandydata,
- odrzucenie konfliktu nazw,
- odrzucenie zmiany rozszerzenia,
- odrzucenie rekomendacji dla pliku spoza sesji,
- poprawne sortowanie po poziomie pewności,
- jawne raportowanie przyczyny odrzucenia.

### Testy kontraktu modelu

- poprawny JSON,
- brakujące pole,
- nieprawidłowy typ danych,
- nieznane pola wymagające odrzucenia lub bezpiecznego zignorowania,
- nieprawidłowy zakres `confidence`,
- zbyt duża liczba propozycji,
- odpowiedź zawierająca ścieżkę absolutną,
- timeout i anulowanie.

### Testy jakości

- stałe zestawy metadanych z oczekiwanymi kategoriami,
- porównanie wyników modelu z baseline'em reguł C#,
- pomiar odsetka rekomendacji zaakceptowanych przez użytkownika,
- pomiar odsetka wyników odrzuconych przez walidator,
- osobne testy na laptopie i telefonie.

### Kryterium bezpieczeństwa

Żaden wynik modelu nie może doprowadzić do zmiany pliku bez przejścia przez istniejący cykl planu, walidacji, akceptacji i wykonania.

## 15. Ryzyka i decyzje do podjęcia później

### Ryzyko: halucynacje nazw i wydarzeń

Ograniczenie: wymagać dowodów, dopuszczać status `Uncertain`, nie przedstawiać przypuszczeń jako faktów.

### Ryzyko: przeciążenie telefonu

Ograniczenie: mały model, małe partie, analiza na żądanie, timeout, anulowanie i możliwość wyłączenia AI.

### Ryzyko: wynik modelu omija reguły

Ograniczenie: model zwraca identyfikatory kandydatów, a `Core` waliduje wynik niezależnie.

### Ryzyko: uzależnienie od konkretnego runtime'u

Ograniczenie: port aplikacyjny dla analizatora oraz adapter infrastruktury. Model i runtime nie powinny być częścią kontraktu domenowego.

### Ryzyko: niejasna prywatność

Ograniczenie: profile prywatności, lokalne przetwarzanie jako domyślne, jawne włączenie analizy treści i zapisywanie źródła danych.

### Decyzje odłożone

- konkretny runtime modeli,
- konkretny format modelu,
- dokładny model bazowy dla Windows i Androida,
- sposób dystrybucji plików modeli,
- możliwość korzystania z GPU,
- polityka aktualizacji modeli,
- czy wyniki AI będą trwałymi adnotacjami, czy osobnymi wynikami analiz.

## 16. Rekomendacja końcowa

Najmniejszy sensowny pierwszy eksperyment to lokalny analizator, który dla wybranego folderu:

1. wybiera profil `Basic`, `Balanced` albo `Quality`,
2. otrzymuje ograniczone metadane,
3. wybiera kategorię z listy przygotowanej przez C#,
4. proponuje najwyżej trzy tytuły,
5. zwraca uzasadnienie i poziom pewności,
6. przechodzi walidację w `Atlasum.Core`,
7. pokazuje wynik w podglądzie,
8. zapisuje dopiero po akceptacji użytkownika.

Taki zakres jest wystarczająco użyteczny, aby sprawdzić wartość AI, a jednocześnie nie uzależnia podstawowego Atlasum od ciężkiego modelu, chmury ani ryzykownych automatycznych operacji.
