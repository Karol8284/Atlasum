# 0007 — Rejestr lokalizacji i bezpieczny UX zarządzania magazynami

- **Status:** Proposed
- **Date:** 2027-01-01

## Context

Atlasum przechodzi od skanowania jednego, stałego katalogu `.vault` do zarządzania
repozytoriami restic, sejfami Cryptomator i źródłami katalogu na wielu dyskach.
Ręczny test obecnego widoku `/vaults` pokazał, że sztywna ścieżka i wybieranie
pojedynczych plików nie obsługują zbiorów wielkości 70 GB i 15 000+ plików.

Zasady P0 pozostają obowiązkowe:

- `Atlasum.Application` i `Atlasum.Presentation` nie przyjmują haseł, kluczy,
  recovery tokenów ani fizycznych ścieżek sejfów;
- skanowanie jest read-only;
- `.vault` V1 jest zamrożony;
- backup projektów z `.vault` zostanie wycofany po przejściu G1, a nie
  rozbudowany o nowe funkcje zarządzania lokalizacjami.

Nowy UX musi wspierać kopie 3-2-1, w tym lokalizacje na dysku zewnętrznym, ale
nazwa wpisu ani nazwa zewnętrznego folderu nie jest mechanizmem kryptograficznym.

## Decision

### 1. Zakres

Te wymagania dotyczą:

- repozytoriów restic w F1,
- sejfów Cryptomator w F1/F3,
- wielu katalogów źródłowych w F2/F3,
- hostów `Atlasum.Web` i `Atlasum.Maui`.

Nie rozszerzają formatu, limitu plików, wewnętrznej struktury ani przepływów
backupowych zamrożonego `.vault` V1.

### 2. Rejestr lokalizacji jest własnością hosta

`Atlasum.Infrastructure` albo host utrzymuje rejestr lokalnych lokalizacji.
Współdzielone warstwy nie przyjmują fizycznych ścieżek ani sekretów sejfu.
Do modelowania kopii restic mogą używać identyfikatora repozytorium, neutralnej
etykiety lokalizacji oraz zwyczajnych ścieżek źródłowych/staging/restore; są to
zasoby operacji kopii, a nie fizyczne ścieżki wewnętrznego sejfu.
Współdzielone warstwy używają dla lokalizacji sejfu wyłącznie:

- nieprzenośnego identyfikatora lokalizacji,
- etykiety użytkownika,
- typu lokalizacji,
- stanu dostępności i ochrony,
- trybu otwarcia.

Kontrakt lokalizacji sejfu nie zawiera fizycznej ścieżki, wybranego pliku ani
sekretu. Operacje z `Application` i `Presentation` przekazują identyfikator;
hostowa implementacja rozwiązuje go do zwalidowanej, kanonicznej ścieżki dopiero
na granicy systemu plików. Istniejące kontrakty źródła i stagingu restic
pozostają jawnymi ścieżkami operacyjnymi, bo nie reprezentują wewnętrznego
sejfu ani nie zawierają jego sekretu.

Pełna ścieżka jest renderowana w hostowym ekranie wyłącznie jako wartość
do odczytu. Nie jest odsyłana w następnej komendzie jako dowolny ciąg ścieżki,
nie trafia do logów ani telemetrii i nie należy do współdzielonego modelu Razor.

### 3. Odepnij i usuń to różne operacje

- **„Odepnij / ukryj z listy”** ustawia wpis jako ukryty. Zachowuje jego
  identyfikator, mapowanie hosta, powiązania, harmonogramy i udział w ocenie 3-2-1.
  Nie kasuje, nie przenosi i nie zmienia danych na dysku. Wstrzymanie lub
  przebazowanie aktywnej kopii jest osobną decyzją użytkownika.
- **„Usuń trwale z dysku”** jest osobną, niebezpieczną operacją hosta. Przed nią
  UI pokazuje pełną ścieżkę, typ obiektu, liczbę powiązanych źródeł i kopii oraz
  konsekwencje dla oceny 3-2-1. Wymagane jest twarde potwierdzenie, a po jego
  zatwierdzeniu host waliduje aktualny stan lokalizacji jeszcze raz.

Wpis jest usuwany dopiero po świadomym usunięciu albo migracji wszystkich
powiązań. Nie istnieje jedna akcja, która łączy ukrycie wpisu z usuwaniem danych.

### 4. Lokalizacja docelowa jest wybierana, nie narzucona

Okno tworzenia repozytorium lub eksportu może zaproponować domyślny katalog
hosta, na przykład `...\Atlasum\Vaults\Backups`, ale użytkownik może wskazać
inny folder lub dysk zewnętrzny. Domyślna ścieżka nie może być warunkiem
kontraktu `Application`.

Nazwa zewnętrznego folderu repozytorium, sejfu lub pliku eksportu jest wybierana
przez użytkownika. UI nie wymusza słów `vault`, `backup`, timestampu ani
wewnętrznej nazwy silnika. Nie zmienia to układu plików restic, katalogu
Cryptomator ani struktury eksportu i nie jest obiecywane jako ochrona tożsamości.

### 5. Standardowym źródłem jest cały folder

F1/F2/F3 używają wyboru katalogów i wielu korzeni źródłowych. Ręczny wybór
pojedynczych plików pozostaje opcją drugorzędną, nie głównym przepływem dla
dużych kopii. Host przekazuje adapterowi restic, Cryptomator albo katalogu
kanoniczną ścieżkę lub platformowy uchwyt/strumień korzenia. Adapter nie kopiuje
całego drzewa do pamięci i nie przechodzi przez limit 16 MiB zamrożonego `.vault`.

UI pokazuje nazwę folderu, postęp, liczbę przetworzonych plików i bajtów,
pominięcia, błędy oraz możliwość anulowania tam, gdzie zezwala na to operacja.

### 6. Picker jest zdolnością hosta

Głównym elementem wyboru jest jeden przycisk **„Wybierz folder”**. Pole tekstowe
ze ścieżką nie jest wymaganym etapem i może występować jedynie jako read-only
podgląd albo narzędzie diagnostyczne.

- **MAUI Windows:** natywny picker folderu, po którym host rejestruje kanoniczną
  ścieżkę i zwraca do współdzielonego UI identyfikator oraz nazwę.
- **MAUI Android:** natywny picker oparty na Storage Access Framework zwraca
  trwały uchwyt drzewa, nie obiecując fizycznej ścieżki POSIX. Host zachowuje
  uchwyt i uprawnienie; UI pokazuje nazwę dostawcy oraz platformowy identyfikator
  lokalizacji i jawnie oznacza brak ścieżki fizycznej. Gdy uprawnienia nie da się
  utrzymać, host nie rejestruje ponownie używanej lokalizacji. Może wykonać
  jednorazową operację na strumieniach, ale nie obiecuje trwałej kopii 3-2-1.
- **Web na localhost:** hostowy, jawnie włączony mechanizm wyboru folderu jest
  dopuszczalny tylko wtedy, gdy gwarantuje właściwość lokalnego procesu i
  lokalnego połączenia.
- **Web zdalny lub w przeglądarce bez tej zdolności:** brak własnego okna
  systemowego. UI oferuje wybór pliku/„Zapisz jako...” dla obsługiwanych eksportów
  albo pokazuje, że trzeba skonfigurować lokalizację po stronie hosta.

Duże zbiory w Web nie używają `webkitdirectory`, ponieważ ten mechanizm oznacza
enumerację i przekazanie zawartości przez przeglądarkę, a nie wskazanie lokalnego
katalogu serwera.

Tymczasowa, aplikacyjnie utworzona kopia drzewa wybranego przez SAF jest materiałem
roboczym przeglądania, a nie oryginalną lokalizacją źródłową. Nie może być
rejestrowana jako druga kopia ani jako zastępstwo repozytorium restic.
Niniejsza decyzja nie deklaruje oficjalnego wykonania restic na Androidzie.

### 7. Widok odróżnia zaszyfrowaną lokalizację od plaintextu

Ekran hosta pokazuje pełny fizyczny opis lokalizacji tam, gdzie platforma go
udostępnia, także w stanie zamkniętym. Na Androidzie pokazuje nazwę dostawcy
i trwały uchwyt SAF oraz informację „ścieżka fizyczna niedostępna”; nie
przedstawia ścieżki katalogu roboczego aplikacji jako lokalizacji użytkownika.
Jeśli lokalizacja jest otwarta, stan zachowuje opis źródła szyfrogramu i
dodatkowo jawnie wskazuje:

- **memory-only:** zaszyfrowany plik lub katalog pozostaje na dysku, a
  odszyfrowane dane istnieją wyłącznie w pamięci i nie mają ścieżki montowania;
- **mounted:** plik lub katalog jest zamontowany pod konkretną ścieżką albo
  literą dysku, a UI pokazuje tę ścieżkę jako lokalizację plaintextu;
- **repozytorium restic:** repozytorium samo pozostaje zaszyfrowane; każda jawna
  lokalizacja odtworzenia jest osobnym celem staging/destination, nie otwartym
  repozytorium;
- **Cryptomator:** ścieżka źródłowego katalogu szyfrogramu i opcjonalna ścieżka
  montowania są różnymi informacjami. Restic wykonuje backup katalogu
  szyfrogramu, nigdy plaintext mount point.

### 8. Wymagania akceptacyjne

1. Dodanie lokalizacji działa dla dowolnej poprawnej nazwy i dowolnego dysku
   wskazanego przez host; UI nie dopisuje `vault`, `backup` ani timestampu.
2. Odepnij/ukryj pozostawia listę plików i skróty SHA-256 lokalizacji bez zmian.
   Zachowuje też identyfikator, mapowanie, aktywne powiązania i ocenę 3-2-1.
3. Usuń trwale jest niedostępne bez pełnego opisu lokalizacji, opisu wpływu na
   kopie oraz kolejnego potwierdzenia po sprawdzeniu stanu lokalizacji.
4. Przepływ 70 GB i 15 000+ plików wybiera korzeń folderu, a nie pojedyncze
   pliki przez kontrolę formularza.
5. Współdzielone kontrakty F1/F3 związane z sejfem nie zawierają fizycznej
   ścieżki ani sekretu jako parametru właściwości. Oddzielne kontrakty źródła i
   stagingu restic mogą zawierać ścieżki operacyjne, ale nie ścieżki wewnętrznego
   sejfu ani tokenów odzyskiwania.
6. Zamknięta lokalizacja wyświetla ścieżkę albo uchwyt szyfrogramu; otwarta nadal
   wyświetla tę samą lokalizację źródłową i dodatkowo właściwy stan
   `memory-only` albo mount path.
7. Web nie zawiera `webkitdirectory` dla wielkich zbiorów, a zdalny Web nie
   udaje natywnego picker folderu systemu hosta.
8. Cryptomator backupuje katalog szyfrogramu, a nie punkt montowania.
9. Wystarczający przepływ testowy nie wymaga rozszerzenia lub odblokowania limitu
   `.vault` V1.

## Alternatives considered

1. **Przekazywać surowe ścieżki do `Presentation`.** Odrzucone, bo narusza
   granicę P0 i pozwala ponownie wykorzystać tekst ścieżki jako polecenie hosta.
2. **Utrzymywać jedną stałą ścieżkę.** Odrzucone, bo uniemożliwia dysk odłączany
   i brak kopii 3-2-1.
3. **Używać `webkitdirectory` dla Web.** Odrzucone, bo skaluje się przez
   upload/enumerację w przeglądarce i nie wybiera lokalnego katalogu procesu
   serwera.
4. **Nadać nieopisowe nazwy plikom jako ukrycie.** Odrzucone; nie jest
   zamiennikiem szyfrowania i utrudnia odzyskanie oraz audyt.
5. **Rozbudować `.vault` V1.** Odrzucone zgodnie z [ADR 0003](0003-vault-storage-engine-two-track-and-crypto-agility.md).

## Consequences & risks

- **Korzyść:** jeden model UX obsługuje restic, Cryptomator i przyszłe dyski,
  bez rozszerzania zamrożonego formatu.
- **Korzyść:** identyfikator, nie ścieżka, jest bezpieczną jednością przekazywaną
  między warstwami.
- **Koszt:** host musi przechowywać rejestr mapujący identyfikatory na lokalne
  ścieżki oraz rozpoznać dyski niedostępne, przeniesione lub duplikujące.
- **Koszt:** część UI będzie hostowa, a nie w pełni współdzielona przez
  `Atlasum.Presentation`.
- **Ograniczenie:** Android SAF nie obiecuje fizycznej ścieżki, a restic nie ma
  oficjalnej aplikacji na Androida. Wymaganie pełnej ścieżki dotyczy systemów
  udostępniających ją hostowi.
- **Ryzyko:** użytkownik nadal może wybrać drugi folder na tym samym fizycznym
  medium. Ocena 3-2-1 musi opierać się na identyfikatorze medium, nie samym
  wyglądzie ścieżki.
- **Ryzyko:** usunięcie lokalizacji z rejestru może być mylone z usunięciem
  danych. Tekst, położenie i styl obu akcji muszą pozostawać jawnie rozdzielone.

## Review conditions

Decyzja wymaga ponownego przeglądu, gdy:

- Web host przestaje być domyślnie lokalny,
- pojawia się inny silnik obsługujący lokalizację inaczej niż katalog/katalog
  szyfrogramu,
- standardową funkcją MAUI staje się stabilny folder picker na wszystkich
  docelowych platformach,
- przejście G1 uruchamia usunięcie adapterów i backupu `.vault` V1,
- wybrana granica host/Presentation nie da się pokryć testem architektonicznym.
