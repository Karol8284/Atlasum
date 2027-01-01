# Runbook bramek F1: G1, G2 i G7

## Cel

Ten runbook rozdziela dowody wykonane automatycznie od prób wymagających
ręcznej kontroli właściciela. Wynik syntetyczny nie zmienia stanu bramki G1,
G2 ani G7.

## Statusy dowodów

- **PASS**: komenda lub scenariusz został wykonany i zapisano wynik.
- **FAIL**: wykonany test wykazał niespójność albo utratę odtwarzalności.
- **BLOCKED**: brak wymaganej platformy, medium, konta albo osoby.
- **NOT RUN**: krok nie został rozpoczęty.
- **NO-GO**: co najmniej jeden wymagany dowód jest FAIL/BLOCKED/NOT RUN.

Nie zapisuj hasła, recovery tokena ani zawartości prawdziwego dokumentu w tym
repozytorium, logu, zrzucie ekranu ani raporcie.

## G1 — odtworzenie od zera

Warunek: czysty komputer/profil odzyskuje całe drzewo tylko z repozytorium i
klucza. Potwierdzenie obejmuje SHA-256 wszystkich plików i `git fsck --full`
dla projektów.

### Syntetyczny dowód automatyczny

Z Linux z komendą:

```bash
ATLASUM_RESTIC_PATH=/usr/bin/restic \
DOTNET_ROLL_FORWARD=Major \
dotnet test tests/Atlasum.Restic.Tests/Atlasum.Restic.Tests.csproj \
  -c Release --nologo -clp:ErrorsOnly \
  --logger "console;verbosity=minimal"
```

Bazuje na pustym cache i realnym restic. Włącza:

- restore identycznego drzewa,
- SHA-256,
- `git fsck --full`,
- zgodność HEAD,
- detekcję brakujących i nieoczekiwanych plików,
- różnicę 30% i dokładnie 30%.

Ten dowód jest **PASS tylko dla kodu i testowego drzewa**. Nie otwiera G1.

### Ręczny dowód Windows

1. Przygotuj czysty profil i nowy katalog roboczy poza katalogiem Atlasum.
2. Zainstaluj dokładne wersje `restic` i Atlasa/Atlasum zadeklarowane w raporcie.
3. Nie kopiuj konfiguracji, cache, baz Atlasum ani tokenów na komputer czysty.
4. Odtwórz repozytorium restic z wydrukowanego identyfikatora repozytorium i
   hasła wpisanego bezpośrednio w zabezpieczonym magazynie.
5. Wskaż staging path, nie istniejący katalog aplikacji ani katalog roboczy.
6. Porównaj:
   - listę względnych ścieżek,
   - rozmiary,
   - SHA-256 każdego pliku,
   - pusty katalog,
   - `git fsck --full` i HEAD dla każdego repozytorium git,
   - brak jawnych kopii backupu poza repozytorium.
7. Otwórz odtworzony sejf Cryptomator dopiero z odtworzonego katalogu
   szyfrogramu i sprawdź jeden dokument klasy A.
8. Zapisz tylko metadane bez sekretów:
   - data i strefa,
   - Windows build i wersja,
   - wersje restic i Cryptomator,
   - identyfikator maszyny bez nazwy użytkownika,
   - liczby plików, bajtów i błędów,
   - wynik SHA-256,
   - wynik git.

G1 jest **Go dopiero po PASS wszystkich kroków**. Bez dowodu pozostaje **No-Go**.

## G2 — kopia odporna na laptop

Warunek: przejęcie konta/laptopa nie pozwala usunąć wszystkich kopii albo jedna
kopia leży na odłączonym dysku.

### Scenariusz z odłączanym dyskiem

1. Wykonaj kopię na zewnętrznym dysku oznaczonym medium.
2. Odłącz dysk i odłączyj laptop od sieci.
3. Zaloguj się danymi normalnego użytkownika laptopa.
4. Sprawdź, że dysk nie jest widoczny ani dostępny do kasowania.
5. Potwierdź, że druga kopia offsite/remote pozostaje odczytywalna według
   procedury G7.
6. Zapisz: typ połączenia, model medium, czas odłączenia i wynik.

### Scenariusz repozytorium append-only

1. Użyj konta bez uprawnienia usuwania.
2. Z konta laptopa spróbuj usunąć snapshot albo repozytorium.
3. Ten scenariusz przechodzi tylko wtedy, gdy próba kończy się odmową serwera
   lub repozytorium nie ma uprawnienia kasowania.
4. Zapisz wynik odmowy i konfigurację uprawnień bez sekretów.

G2 pozostaje **No-Go**, dopóki nie ma realnego zapisu PASS jednego scenariusza.

## G7 — odzyskanie bez Atlasum

Warunek: druga osoba odtwarza dane według wydruku.

### Restic

1. Druga osoba otrzymuje wydruk:
   - identyfikator repozytorium,
   - dokumentację poleceń,
   - hasło przekazane osobno,
   - staging directory,
   - krok weryfikacji SHA-256,
   - krok usunięcia stagingu.
2. Osoba nie uruchamia Atlasum.
3. Odtwarza jeden folder z realnego snapshotu.
4. Porównuje listę plików i jeden SHA-256 pełnego drzewa.
5. Zapisuje wersję restic, czas i wynik; nie zapisuje hasła ani danych.

Stan go dla restic jest uzasadniony procedurą i narzędziem odczytu.

### Cryptomator

1. Osoba używa osobnego źródła, bez `Atlasum.Presentation`.
2. Otwiera odtworzone drzewo szyfrogramu w aplikacji Cryptomator.
3. Otwiera jeden syntetyczny dokument i porównuje SHA-256 przed i po.
4. Odmontowuje wolumin i usuwa staging po kontroli.

Hasło i recovery key są przekazywane osobno, poza repozytorium i backupem.

## Bezpiecznik retencji

Automatyczny backup porównuje bieżący snapshot z poprzednim snapshotem tego
źródła. Jeśli dodane, zmienione i usunięte pliki przekroczą 30% baseline,
wynik zawiera problem `Mass-change safeguard held retention`.

Retencja nie jest realizowana na podstawie tego wyniku bez osobnego przejrzenia.
Stan backupu może pozostać kompletny; stan retencji jest osobnym stanem, nie
można ich mylić.

Testy rozstrzygające:

- 40% zmian: `PASS`, retencja wstrzymana,
- dokładnie 30%: `PASS`, retencja nie jest wstrzymana.

## Minimalny zapis raportu

```text
Gate:
Status:
Date UTC:
Platform:
Software versions:
Command or scenario:
Observed files:
Observed bytes:
SHA-256 result:
Git fsck result:
Failure or deviation:
Evidence location:
Secret locations excluded:
Manual observer:
```

Nie dodawaj prawdziwego hasła, recovery tokena, pełnej ścieżki użytkownika ani
treści dokumentu do pola `Evidence location`.
