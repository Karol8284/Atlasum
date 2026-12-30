# Atlasum SecureStorage - roadmapa rozszerzająca

> **Dokument archiwalny od 2026-12-30.** Nie jest już planem prac. Rozdziały 5 i 10 pozostają najlepszym zapisem wymagań dla własnego silnika, czyli Toru B z [ADR 0003](../adr/0003-vault-storage-engine-two-track-and-crypto-agility.md).

## 1. Status dokumentu

Status: proponowane rozszerzenie po obecnej roadmapzie.

Dokument nie zastępuje [PROJECT_ROADMAP.md](PROJECT_ROADMAP.md) ani etapów Vault V2-V6. Rozszerza je o prywatny magazyn zaszyfrowanych plików przechowywany w zewnętrznej chmurze, na przykład na Google Drive. `Atlasum.SecureStorage` nie może rozpocząć implementacji produkcyjnej przed ukończeniem warunków Vault V5 oraz Vault V6 opisanych w głównej roadmapie.

Do czasu zakończenia tych bramek prawdziwe, wrażliwe dane powinny pozostawać pod ochroną dojrzałego narzędzia, takiego jak Cryptomator. Plan cztero- lub pięciodniowy opisany poniżej jest spike'em technicznym na danych syntetycznych, a nie deklaracją gotowości do produkcyjnego przechowywania danych.

## 2. Cel produktu

SecureStorage ma dostarczyć użytkownikowi dodatkową, prywatną przestrzeń dyskową:

- plik wybierany lokalnie jest szyfrowany zanim opuści urządzenie,
- Google Drive albo inny dostawca otrzymuje wyłącznie zaszyfrowane, losowo nazwane obiekty,
- oryginalna nazwa, ścieżka, zawartość, typ i struktura manifestu pozostają zaszyfrowane,
- osoba znająca hasło głównego vaulta może otworzyć zwykłą zawartość na nowym, zatwierdzonym urządzeniu,
- dane o podwyższonej poufności mogą znajdować się w osobnej przestrzeni Vault z własnym, niezależnym hasłem,
- edycja odbywa się przez prywatny lokalny obszar roboczy, a do chmury wracają tylko zmienione zaszyfrowane fragmenty,
- przerwanie transferu nie zmienia aktywnej wersji ani nie usuwa oryginału.

Produkt jest początkowo magazynem zaszyfrowanych wersji, a nie wirtualnym systemem plików. Emulacja dysku przez FUSE, Windows Cloud Files lub podobny mechanizm jest osobnym kierunkiem późniejszym, ponieważ istotnie zwiększa złożoność edycji, blokowania, pamięci podręcznej i częściowych zapisów.

## 3. Granica prywatności

### 3.1. Dane chronione przed dostawcą

Dostawca magazynu nie powinien otrzymać w jawnej postaci:

- bajtów plików i dokumentów,
- nazw plików i folderów,
- ścieżek, etykiet oraz notatek,
- miniatur, podglądów i wyników OCR,
- manifestu z listą fragmentów,
- haseł, recovery key, kluczy danych ani materiału KDF,
- informacji wskazujących, która część danych jest przeznaczona do vaulta medycznego lub urzędowego.

### 3.2. Metadane, które pozostają poza zakresem poufności

Google lub inny dostawca nadal może poznać:

- właściciela konta i współpracę klienta z API,
- czas wysyłania i pobierania,
- przybliżony całkowity rozmiar przechowywanych danych,
- liczbę, rozmiary i cykl życia zaszyfrowanych obiektów,
- adres IP i cechy urządzenia wynikające z połączenia.

To nie jest mechanizm anonimowości użytkownika. Program ma chronić treść i nazwy danych, a nie ukrywać fakt korzystania z usługi chmurowej.

### 3.3. Główne zagrożenia

Model zagrożeń przed spike'iem musi obejmować co najmniej:

- kradzież tokenu Google Drive,
- przejęcie konta magazynu,
- przejęcie odblokowanego urządzenia,
- utratę wszystkich urządzeń,
- utratę hasła i recovery key,
- uszkodzenie, podmianę, usunięcie albo cofnięcie wersji fragmentu,
- przerwanie zapisu manifestu i uruchomienie aplikacji po awarii,
- równoległą edycję tego samego pliku na dwóch urządzeniach,
- jawny plik pozostawiony w cache po edycji,
- jawne nazwy lub treści umieszczone w logach, bazie katalogowej albo miniaturach,
- przywrócenie starej wersji z uprawnieniem dostawcy albo z uszkodzonej synchronizacji.

## 4. Odpowiedzialność warstw

```mermaid
flowchart LR
    User[Użytkownik i edytor] --> UI[Kontrolowany kontrakt Vault]
    UI --> Vault[Atlasum.Vault]
    Vault --> Sync[Atlasum.SecureSync]
    Sync -->     Port[IEncryptedBlobStore]
    Port --> Drive[GoogleDriveBlobStore]
    Port --> Other[Inne magazyny w przyszłości]
    Drive --> Cloud[Google Drive]
```

- `Atlasum.Vault` jest jedynym właścicielem haseł, kluczy, KDF, szyfrowania, manifestu i stanów odblokowania.
- `Atlasum.SecureSync` jest właścicielem wersji, konfliktów, wznowienia transferu, idempotencji i kolejki operacji.
- `IEncryptedBlobStore` przyjmuje i zwraca wyłącznie zaszyfrowane bajty oraz niejawne identyfikatory.
- `GoogleDriveBlobStore` przechowuje zaszyfrowane obiekty i zna token OAuth. Nie zna hasła vaulta, manifestu ani treści.
- `Atlasum.Application` i `Atlasum.Presentation` otrzymują kontrolowany strumień odblokowanej zawartości, a nie materiał klucza, hasło ani wewnętrzną ścieżkę vaulta.
- Cache i obszar roboczy pozostają lokalne, prywatne i regularnie usuwane zgodnie z polityką sesji.

Minimalny port magazynu powinien rozróżniać co najmniej:

```text
PutImmutable(encryptedId, encryptedBytes)
ReadRange(encryptedId, offset, length)
ReadCurrentHead(vaultId)
CompareAndSwapHead(vaultId, expectedVersion, encryptedHead)
DeleteByRetentionPolicy(encryptedId)
```

Nazwa portu i sygnatury pozostają do zatwierdzenia w Vault V3. Ważne jest, aby stan interfejsu nie pozwalał adapterowi Google Drive otrzymać jawnych ścieżek ani kluczy.

### 4.1. Biblioteki i komponenty zewnętrzne

SecureStorage nie implementuje własnego szyfru ani formatu kryptograficznego ad hoc. Vault V3 powinien wybrać utrzymywaną bibliotekę po sprawdzeniu licencji, audytów, wsparcia Android/Windows/Linux i planu aktualizacji. Rozsądnymi kategoriami do oceny są utrzymywany binding do sprawdzonego mechanizmu libsodium lub odpowiedni, dobrze udokumentowany mechanizm .NET z AEAD i bezpieczną obsługą nonce. Dla Drive używany będzie oficjalny klient Google Drive API, a nie własny klient protokołu i odpytywanie nieudokumentowanych endpointów.

Biblioteka może realizować szyfrowanie i KDF, ale decyzje o wygasaniu `head`, konflikcie, zgodności wersji, usuwaniu i odzyskiwaniu pozostają własnością Atlasum.

| Pojęcie | Znaczenie w SecureStorage |
| --- | --- |
| AEAD | Szyfrowanie uwierzytelnione: szyfruje ramkę i jednocześnie wykrywa zmianę jej treści lub danych powiązanych |
| KDF | Funkcja wyprowadzania klucza z hasła, soli i parametrów kosztu; nie jest samym szyfrem pliku |
| CAS | Compare-and-swap: `head` zmienia się tylko wtedy, gdy nadal ma oczekiwaną wersję; w przeciwnym razie powstaje konflikt |
| Idempotencja | Ponowienie tej samej operacji transferu nie tworzy drugiej aktywnej wersji ani nie duplikuje skutku |

## 5. Organizacja zaszyfrowanych danych

### 5.1. Zasada zapisu

Szyfrowanie nie powinno działać bezpośrednio na pliku przesyłanym przez klienta Google Drive. Przepływ jest następujący:

1. użytkownik wybiera plik lub folder lokalnie,
2. Vault dzieli wejście na uwierzytelnione ramki kryptograficzne,
3. każda ramka otrzymuje unikalny nonce oraz powiązane dane, takie jak identyfikator vaulta, pliku, wersji i numer ramki,
4. ramki są pakowane do niezmiennych zaszyfrowanych obiektów,
5. po zakończeniu uploadu Vault weryfikuje hash i rozmiar wszystkich obiektów,
6. dopiero poprawnie zweryfikowana wersja zaszyfrowanego manifestu staje się nowym `head`,
7. oryginalny plik pozostaje lokalnie do momentu jawnej, późniejszej decyzji użytkownika.

Przerwane kroki nie mogą publikować nowego `head`. Narzędzie może ponowić transfer na podstawie skrótów obiektów, ale nie może cicho zastąpić aktywnej wersji ani usunąć poprzedniej.

### 5.2. 4 MiB jako ramka, nie koniecznie osobny plik w chmurze

4 MiB jest rozsądnym kandydatem na jednostkę szyfrowania i integralności. Nie oznacza to automatycznie jednego pliku Google Drive na 4 MiB. Taka organizacja przy 5 TB wymagałaby ponad miliona obiektów i utrudniła listowanie, limitowanie zapytań oraz odtwarzanie.

| Wariant | Plusy | Koszt i ryzyko |
| --- | --- | --- |
| Jeden zaszyfrowany kontener | Najprostsza implementacja i najmniejsza liczba obiektów | Mała zmiana wymaga ponownego transferu dużej części danych; słaba granica wznowienia |
| Osobny obiekt na 4 MiB | Prosty wznowiony transfer i precyzyjna integralność | Przy 5 TB ponad milion obiektów, koszt listowania i większy ruch metadanych |
| Pakiety 32-64 MiB z ramkami 4 MiB | Ogranicza liczbę obiektów oraz pozwala weryfikować i ponawiać mniejsze zakresy | Bardziej złożony indeks, mapowanie zakresów i garbage collection |

Rekomendowany wariant początkowy to trzeci model:

- ramka kryptograficzna: 4 MiB,
- pakiet transportowy: 32-64 MiB,
- zakres w pakiecie zapisany w zaszyfrowanym manifeście,
- odczyt zakresu pakietu bez pobierania całego archiwum,
- ponowny upload wyłącznie pakietów zawierających zmianę.

Ostateczny rozmiar wymaga testu wydajności i limitów API. Sam podział na części nie zwiększa siły szyfru; korzyści to wznowienie, kontrola integralności, granica pamięci i ograniczenie ponownego transferu.

### 5.3. Formaty i wersje

Każdy trwały element musi mieć jawnie wersjonowany format:

- nagłówek vaulta,
- parametry KDF zapisane razem z zaszyfrowanym zawinięciem klucza,
- manifest pliku i wersji,
- ramka zaszyfrowana,
- pakiet transportowy,
- rekord vaulta podrzędnego,
- zaszyfrowany `head`.

Zmiana biblioteki nie może zmieniać interpretacji istniejących bajtów bez wersji i planu migracji. Pliki bez obsługiwanej wersji powinny otrzymać stan jawnego błędu, a nie być interpretowane metodą założoną w bieżącym kodzie.

## 6. Hasła, odzyskiwanie i vaulty podrzędne

### 6.1. Vault główny

Vault główny odblokowuje zwykłe notatki, zdjęcia i projekty. Hasło użytkownika jest wejściem do zatwierdzonego mechanizmu `Argon2id` albo równoważnie zweryfikowanego KDF; nie jest bezpośrednim kluczem szyfrującym.

Minimalny model odzyskiwania:

- oddzielny recovery key generowany przy utworzeniu,
- recovery key nieprzechowywany w Google Drive w jawnej ani możliwej do wyprowadzenia z szyfrogramów postaci,
- test, w którym recovery key odtwarza syntetyczny vault na czystym urządzeniu,
- jawny komunikat, że utrata hasła oraz recovery key oznacza trwałą utratę danych,
- rotacja hasła przez ponowne owinięcie klucza głównego, bez konieczności szyfrowania od nowa całego magazynu.

### 6.2. Vaulty podrzędne

Vault podrzędny, na przykład `Medyczny` albo `Dokumenty urzędowe`, posiada:

- losowy klucz główny niezależny od klucza vaulta rodzica,
- osobny KDF i osobne hasło lub recovery key,
- osobny manifest i osobne zasady blokowania,
- losowy identyfikator widoczny dla dostawcy chmury jako obiekt bez znaczenia.

Hasło vaulta głównego może odsłonić zaszyfrowany wpis rejestracyjny, ale nie może deterministycznie odtworzyć klucza vaulta podrzędnego. Dla użytkownika oznacza to, że osoba znająca hasło główne widzi istnienie zablokowanej przestrzeni, lecz nie jej zawartość.

### 6.3. Dostęp z wielu urządzeń

Model MVP powinien zachować prostą obietnicę: osoba z hasłem vaulta i poprawnie dodanym urządzeniem może otworzyć dane bez centralnego serwera użytkowników.

Osobne tożsamości urządzeń z Vault V6 pozostają wymagane do bezpiecznej synchronizacji, cofania zaufania i ograniczania dalszych zmian. Hasło jest jednak nadal częścią procesu odzyskiwania dostępu. Cofnięcie urządzeniu zaufania nie usuwa kopii, które urządzenie już wcześniej odszyfrowało; ograniczenie to musi być widoczne w interfejsie.

Dostęp wymaga dwóch niezależnych elementów: możliwości odczytania zaszyfrowanego repozytorium od dostawcy oraz hasła lub recovery key. Samo hasło nie daje dostępu do konta Google, a token Drive bez hasła nie odszyfrowuje danych.

Vault V3 musi wybrać model udostępniania:

| Model | Zastosowanie | Koszt |
| --- | --- | --- |
| Jedno konto dostawcy, jedno hasło vaulta, zatwierdzone urządzenia | Najprostszy MVP dla użytkownika i zaufanych urządzeń | Wszystkie osoby widzą ten sam poziom vaulta; cofnięcie dostępu wymaga rotacji klucza |
| Własne konto lub repozytorium dostawcy dla każdego urządzenia i ten sam zaszyfrowany zestaw | Ułatwia odseparowanie tokenów OAuth | Wymaga jawnego duplikowania albo synchronizacji między repozytoriami |
| Koperty klucza dla poszczególnych urządzeń lub osób | Precyzyjne dodawanie i odbieranie dostępu | Bardziej złożony lifecycle klucza, migracja i odzyskiwanie |

Pierwszy model jest rekomendowanym MVP. Trzeci model może być późniejszym rozszerzeniem, ale nie powinien być budowany na samym backendzie kont użytkownika, ponieważ taki backend zwiększa powierzchnię ataku i nie jest potrzebny do ochrony treści.

## 7. Przepływ edycji

```mermaid
sequenceDiagram
    participant U as Użytkownik
    participant V as Atlasum.Vault
    participant S as Atlasum.SecureSync
    participant D as Google Drive
    participant E as Edytor

    U->>V: Odblokuj vault hasłem
    U->>V: Otwórz plik
    V->>S: Pobierz zaszyfrowane pakiety
    S->>D: Range read szyfrogramów
    V->>V: Zweryfikuj i odszyfruj lokalnie
    V->>E: Udostępnij prywatną kopię
    E->>V: Zapisz zmianę
    V->>V: Zaszyfruj zmienione fragmenty
    V->>S: Zatwierdź nową wersję
    S->>D: Upload niezmiennych pakietów
    S->>D: CAS zaszyfrowanego head
```

Jeżeli `head` zmienił się od rozpoczęcia edycji, aplikacja nie wykonuje cichego merge ani nadpisania. Tworzy gałąź konfliktową, pokazuje obie wersje i pozwala użytkownikowi zachować, porównać albo świadomie połączyć rezultat.

## 8. Kolejne bramki SecureStorage

### SS0 - projekt bezpieczeństwa i spike 20-50 godzin

Warunek rozpoczęcia: Vault V3 ma zaakceptowany model zagrożeń, wybór mechanizmu kryptograficznego i semantykę odzyskiwania.

Zakres:

- udokumentować threat model opisany w tym dokumencie,
- porównać format pojedynczego kontenera, wielu obiektów oraz pakietów transportowych,
- zdefiniować testowe wektory i dwa syntetyczne vaulty z osobnymi hasłami,
- zbudować jedynie lokalny adapter `IEncryptedBlobStore` oparty o katalog tymczasowy albo pamięć,
- zweryfikować przerwanie, błędne hasło, uszkodzenie fragmentu i odzyskanie z recovery key,
- uruchomić opcjonalną sondę klienta Drive wyłącznie na sztucznych danych po osobnym zatwierdzeniu; sonda testuje transport i nie jest implementacją bramki SS3.

Kryterium zakończenia:

- żadne prawdziwe dane nie trafiły do testów ani chmury,
- spike przechodzi testy awarii,
- istnieje raport rozmiaru, liczby obiektów i kosztu transferu,
- wynik zawiera decyzję stop/go, ale nie deklaruje bezpieczeństwa produkcyjnego.

### SS1 - lokalny format magazynu i integralność

Warunek rozpoczęcia: ukończony Vault V4.

Zakres:

- wersjonowane nagłówki, manifest, ramki i pakiety,
- niezależne klucze plików,
- zapis nowej wersji bez modyfikacji poprzedniej,
- wykrycie brakującego, podmienionego, starego lub przestawionego fragmentu,
- atomowy lokalny `head` i test uszkodzonych metadanych.

Kryterium zakończenia: odtworzenie, zapis i odzyskiwanie działają na danych syntetycznych po nagłej awarii procesu.

### SS2 - kontrolowany obszar roboczy i edycja

Warunek rozpoczęcia: ukończony Vault V5.

Zakres:

- pobieranie na żądanie,
- prywatny katalog roboczy na każdym hoście,
- kontrolowany strumień do podglądu,
- ograniczenie liczby jawnych kopii i czyszczenie po blokowaniu lub zamknięciu hosta,
- jawny przepływ konfliktu przy zapisie zmienionego pliku,
- brak haseł i treści w logach, SQLite katalogu oraz cache miniatur.

Kryterium zakończenia: wyłączenie Vault, proces edytora lub hosta nie pozostawia aktywnej kopii uwierzytelnionej jako aktualna bez pełnego sprawdzenia.

### SS3 - adapter Google Drive

Warunek rozpoczęcia: ukończony Vault V6 wraz z jego kontrolami parowania, cofania zaufania i transferu.

Zakres:

- oficjalny klient Google Drive API,
- minimalny zakres OAuth ograniczony do zasobów tworzonych przez aplikację,
- token przechowywany w magazynie systemowym, a nie w SQLite lub pliku projektu,
- zaszyfrowany, własny obszar aplikacji bez jawnych nazw,
- wznowienie uploadu, `Range` download, limity ponowień i backoff,
- atomowa albo warunkowa publikacja zaszyfrowanego `head`; brak tej semantyki jest błędem adaptera, nie fallbackiem do zwykłego nadpisania,
- test na syntetycznych plikach, w tym dokładnie 0 B, 4 MiB i kilka pakietów.

Kryterium zakończenia: token Drive ani kontrola konta chmurowego nie pozwalają odszyfrować treści, nazw albo manifestu; brak sieci i przerwanie transferu pozostawiają aktywną poprzednią wersję.

### SS4 - niezależne vaulty podrzędne

Zakres:

- tworzenie, odblokowanie, blokowanie i odzyskiwanie osobnego vaulta,
- niezależny KDF, hasło i recovery key,
- zaszyfrowany rekord rejestracyjny w rodzicu,
- brak materiału klucza dziecka w Vault rodzica,
- test, że hasło główne otwiera zwykłe dane, ale nie otwiera vaulta medycznego.

Kryterium zakończenia: odblokowanie rodzica nie tworzy jawnego ani możliwego do ponownego użycia klucza dziecka, a wszystkie stany vaulta podrzędnego są jawne.

### SS5 - wielourządzeniowe wersje i konflikty

Warunek rozpoczęcia: mechanizmy Vault V6 działają i mają niezależny przegląd bezpieczeństwa.

Zakres:

- dodanie urządzenia za pomocą hasła i jawnie zatwierdzonego kanału,
- własna tożsamość urządzenia,
- cofnięcie zaufania i ponowne dopuszczenie urządzenia,
- wersja bazowa, optymistyczna współbieżność i gałęzie konfliktowe,
- odzyskanie z nowego, czystego profilu,
- test dwóch urządzeń modyfikujących ten sam plik.

Kryterium zakończenia: żadna z równoległych ścieżek cicho nie traci zmian ani nie przywraca starej wersji po wykryciu konfliktu.

### SS6 - trwałość, kopia zapasowa i wiele magazynów

Zakres:

- weryfikacja integralności całego vaulta w tle przy jawnej sesji,
- retencja wersji, kosz i garbage collection bez usuwania jedynej poprawnej kopii,
- drugi, zaszyfrowany backup zgodny z zasadą wielu lokalizacji,
- adapter S3, Nextcloud, własny serwer albo lokalny NAS po stabilizacji portu,
- migracja danych między dostawcami bez odszyfrowania na serwerze,
- ograniczenie redundancji do świadomie wybranych polityk.

Kryterium zakończenia: użytkownik może odtworzyć dane po utracie jednego dostawcy, a raport nie ujawnia nazw ani zawartości.

### SS7 - opcjonalny wirtualny dysk

Warunek rozpoczęcia: SS1-SS6 są stabilne, a pomiary pokazują potrzebę UX systemu plików.

Zakres:

- adapter platformowy dla Windows, a dopiero później Linux, Android i macOS,
- jawne stany cache, częściowych zapisów i plików tymczasowych edytora,
- blokady i konflikty plików otwieranych przez programy zewnętrzne,
- test sesji OS, uśpienia, utraty dysku i ponownego logowania.

Wirtualny dysk nie należy do MVP SecureStorage. Dubluje część odpowiedzialności systemu operacyjnego, ale przenosi na Atlasum trudne przypadki częściowego zapisu i współbieżności.

## 9. Plan spike'a na 4-5 dni i 20-50 godzin

| Dzień | Rezultat |
| --- | --- |
| 1 | Threat model, decyzje własności kluczy, format SS0, lista syntetycznych przypadków |
| 2 | Lokalny `IEncryptedBlobStore`, ramka 4 MiB, pakiet i test błędnego hasła |
| 3 | Manifest, atomowe wersje, test uszkodzenia i przerwania zapisu |
| 4 | Opcjonalna sonda transportu Drive na syntetycznych danych; bez wdrażania SS3 |
| 5 | Recovery na czystym profilu, konflikt, kontrola logów i raport stop/go |

Rozkład pracy:

- 40% - format, implementacja adapterów i orkiestracja,
- 30% - testy graniczne i failure paths,
- 20% - przegląd bezpieczeństwa oraz logów,
- 10% - dokumentacja procesu odzyskiwania i decyzji stop/go.

AI może pomagać w kontraktach, boilerplate'cie, testach i raporcie awarii. Nie może samodzielnie zatwierdzać formatu kryptograficznego, semantyki odzyskiwania ani gotowości do prawdziwych danych. Jeden znaczny slice powinien być realizowany na jednej gałęzi i jednym modelu kontekstu; po zmianie wymagań przegląd planu odbywa się ponownie.

## 10. Obowiązkowe testy i ścieżki błędów

Zestaw syntetyczny powinien obejmować:

- pusty plik,
- plik mniejszy od 4 MiB,
- dokładnie 4 MiB,
- plik większy niż kilka ram,
- długi i wielojęzyczny identyfikator,
- identyczne nazwy w różnych folderach,
- katalog z tysiącem małych plików,
- jeden duży plik reprezentujący materiał wideo,
- dwa osobne vaulty o tych samych nazwach plików.

Testy rozstrzygające:

- podmiana pojedynczego bajtu jest wykrywana,
- ponowne użycie nonce kończy się błędem testu, a nie zapisaniem danych,
- przestawienie lub powtórzenie ramki jest wykrywane,
- złe hasło nie tworzy częściowo odblokowanego vaulta,
- przerwanie uploadu zachowuje poprzedni `head`,
- restart procesu sprząta stan bez usunięcia aktywnej wersji,
- brak internetu jest stanem wznawialnym,
- token Drive bez klucza i hasła nie odszyfrowuje danych,
- hasło rodzica bez hasła dziecka nie otwiera vaulta podrzędnego,
- dwie równoległe zmiany tworzą konflikt, a nie ciche nadpisanie,
- logi, lokalny katalog i Google Drive nie zawierają jawnych nazw ani treści.

## 11. Zakres konieczny teraz, później i poza programem

### Konieczne teraz

- doprecyzowanie Vault V3,
- model zagrożeń, odzyskiwania i niezależnych kluczy,
- wersjonowany format danych,
- spike na danych syntetycznych,
- test najpierw lokalnego odczytu i awarii.

### Rozsądne usprawnienia później

- adapter Google Drive,
- kontrolowany obszar roboczy,
- vaulty podrzędne,
- wielourządzeniowe konflikty,
- drugi magazyn zapasowy.

### Poza zakresem MVP

- montowany dysk jako domyślne UI,
- publiczny serwer Atlasum,
- publiczne API lub konta użytkowników,
- synchronizacja w tle na wszystkich platformach bez osobnych testów,
- OCR, indeksowanie i generowanie miniatur z zaszyfrowanej treści,
- automatyczne usuwanie oryginałów,
- udostępnianie Google Drive tokenu umożliwiającego odczyt plików poza folderem aplikacji,
- deklaracja, że projekt po spike'ie nadaje się do danych produkcyjnych.

## 12. Kryterium przejścia do danych rzeczywistych

Prawdziwe dane mogą zostać rozważone dopiero, gdy:

- Vault V5 i Vault V6 mają spełnione kryteria oraz niezależny przegląd,
- format danych ma wersję, migrację i narzędzie odzyskiwania,
- odzyskanie na czystym urządzeniu zostało wykonane ręcznie,
- testy uszkodzenia, konfliktu, przerwania i cofnięcia zaufania przechodzą,
- przegląd bezpieczeństwa nie wskazuje otwartej blokady o wysokim ryzyku,
- operator wie, jak odzyskać dane z wyeksportowanego zaszyfrowanego repozytorium i recovery key bez aktywnego konta Drive ani zwykłego UI,
- istnieje drugi, zaszyfrowany backup,
- użytkownik świadomie zatwierdzi pierwsze użycie prawdziwych danych.

Do tego czasu SecureStorage pozostaje programem badawczo-rozwojowym i nie może zastępować działającego backupu ani stabilnego Cryptomatora.
