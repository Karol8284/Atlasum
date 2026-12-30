# 0005 — Interfejs dla innych aplikacji: IPC i MCP

- **Status:** Proposed
- **Date:** 2026-12-30

## Context

Właściciel chce, aby inne programy mogły poprosić Atlasum o plik, zapis lub odszyfrowanie. Przykłady to własne narzędzia, skrypty i asystenci AI.

Taki interfejs jest nową powierzchnią ataku na najbardziej wrażliwe dane. Fakty z [audytu](../architecture/AUDIT_2026-12-30.md):

- host Web przyjmuje dowolny nagłówek `Host` i nie ma uwierzytelniania (F-10),
- plan operacji na plikach ma już walidację, zatwierdzenie i dziennik,
- `Application` nie przyjmuje sekretów i nie zna ścieżek sejfu.

Asystent AI czyta treść plików, a treść może zawierać polecenia podsunięte przez kogoś innego (prompt injection). Interfejs nie może więc ufać temu, że żądanie wyraża wolę użytkownika.

## Decision

1. **Jeden lokalny broker w procesie Atlasum.** Wszystkie integracje przechodzą przez te same reguły.
2. **Transport bez portu sieciowego:** Named Pipe na Windows, Unix Domain Socket na Linuksie, kontrakt gRPC `atlasum.ipc.v1`. Potok przyjmuje tylko połączenia z tego samego konta (`CurrentUserOnly`).
3. **MCP jako osobny, cienki proces** `atlasum-mcp` uruchamiany przez standardowe wejście i wyjście. Tłumaczy narzędzia MCP na wywołania IPC i nie ma własnych uprawnień.
4. **Domyślnie wszystko jest zabronione.** Klient musi zostać zarejestrowany i dostać konkretne uprawnienia.
5. **Klient nie wykonuje zmian w plikach użytkownika.** Może utworzyć szkic planu. Zatwierdza i uruchamia go człowiek w interfejsie Atlasum.

### Uprawnienia

Uprawnienie to zasób, czasownik, termin ważności i limit. Przykład: „odczyt z sejfu `Projekty`, prefiks `atlasum/`, do końca dnia, najwyżej 200 MiB”.

| Operacja | Ryzyko | Zasada |
| --- | --- | --- |
| Wyszukanie w katalogu, metadane | nazwy plików mogą być wrażliwe | uprawnienie na wskazane dyski lub foldery |
| Odczyt zwykłego pliku | średnie | uprawnienie na folder |
| Odczyt z sejfu | wysokie | sejf otwiera człowiek; uprawnienie na prefiks; termin najwyżej 24 godziny |
| Odczyt danych klasy A | krytyczne | potwierdzenie każdego pliku w Atlasum; niedostępne przez MCP |
| Zapis do sejfu | wysokie | zawsze nowa wersja, nigdy nadpisanie; limit rozmiaru |
| Zmiana, przeniesienie, usunięcie pliku | wysokie | tylko szkic planu |
| Zatwierdzenie i wykonanie planu | krytyczne | niedostępne przez IPC |
| Hasła, klucze, recovery, fizyczne ścieżki sejfu | krytyczne | nie istnieją w kontrakcie |

### Rejestracja klienta

1. Program prosi o rejestrację i podaje nazwę oraz oczekiwane uprawnienia.
2. Atlasum pokazuje okno ze ścieżką programu i jego podpisem, jeśli go ma.
3. Użytkownik przyznaje zakres. Domyślny termin to 30 dni.
4. Klient dostaje losowy token. Atlasum przechowuje tylko jego skrót.
5. Lista klientów pozwala cofnąć dostęp jednym kliknięciem, ze skutkiem natychmiastowym.

### Zamknięcie przy wątpliwości

Wywołanie kończy się odmową, gdy:

- token jest nieznany, wygasły lub cofnięty,
- sejf jest zamknięty; broker nie prosi klienta o hasło,
- ścieżka po normalizacji wychodzi poza przyznany zakres,
- przekroczono limit rozmiaru lub liczby żądań,
- nie udało się zapisać wpisu w dzienniku.

### Dziennik

Tabela tylko do dopisywania: czas, klient, operacja, zasób, wynik, liczba bajtów. Bez treści, tokenów i sekretów. Użytkownik widzi ją w Atlasum i może wyeksportować.

## Kontrakt, wersja pierwsza

| Metoda | Wejście | Wynik |
| --- | --- | --- |
| `Hello` | wersja klienta | wersja serwera, przyznane uprawnienia |
| `SearchCatalog` | zapytanie, limit | lista metadanych z identyfikatorami |
| `OpenRead` | identyfikator, zakres bajtów | strumień |
| `PutVersion` | cel, strumień, skrót, klucz idempotencji | identyfikator wersji |
| `CreatePlanDraft` | lista operacji, uzasadnienie | identyfikator szkicu |
| `GetPlanStatus` | identyfikator | stan i dziennik |

Klient posługuje się identyfikatorami z katalogu, a nie dowolnymi ścieżkami. Pierwsze wdrożenie zawiera tylko `Hello`, `SearchCatalog` i `OpenRead` dla zwykłych plików.

## Alternatives considered

1. **HTTP na localhost.** Najłatwiejsze dla klientów, ale dostępne dla każdej strony w przeglądarce, jeśli zawiedzie filtr hosta. Odrzucone dla operacji na danych.
2. **Sam MCP bez IPC.** Dobry dla asystentów, niewygodny dla zwykłych programów. Reguły bezpieczeństwa rozjechałyby się z resztą aplikacji.
3. **Biblioteka .NET ładowana do obcego procesu.** Przenosi klucze do cudzej pamięci i omija dziennik.
4. **COM.** Naturalny na Windows, ale obcy dla Linuksa i trudniejszy w utrzymaniu.

## Consequences & risks

- **Korzyść:** jedna ścieżka autoryzacji dla programów, skryptów i AI.
- **Ograniczenie:** inny program na tym samym koncie może ukraść token klienta. Chronią tylko wąskie zakresy, krótkie terminy i dziennik. Pełnej izolacji w obrębie jednego konta Windows nie ma.
- **Ryzyko prompt injection:** asystent może poprosić o plik wskazany w podsuniętej treści. Dlatego MCP nie widzi klasy A, a każda zmiana wymaga człowieka.
- **Ryzyko potoku:** prawo tworzenia kolejnych instancji potoku ma wyłącznie serwer. [Dokumentacja Microsoft](https://learn.microsoft.com/en-us/aspnet/core/grpc/interprocess-namedpipes) ostrzega przed nadaniem go klientom.
- **Koszt:** kontrakt wymaga wersjonowania i testów zgodności.

## Testy rozstrzygające

- Klient bez rejestracji, z cofniętym i z wygasłym tokenem dostaje odmowę.
- Ścieżka z `..`, dowiązanie i identyfikator spoza zakresu dają odmowę.
- Awaria zapisu dziennika blokuje odczyt.
- Klient nie ma metody, która zatwierdza lub wykonuje plan.
- Zamknięcie sejfu przerywa trwający strumień.

## Review conditions

- Pojawi się pierwszy zewnętrzny klient spoza właściciela.
- Atlasum zacznie działać jako usługa dla wielu kont albo na NAS.
- Specyfikacja MCP zmieni model autoryzacji.
