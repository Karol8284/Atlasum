# Atlasum F3 — Release Candidate

- **Data:** 2027-01-02
- **Bazowy tag:** `v8.0.0`
- **Sugerowany następny tag:** `v8.1.0`
- **Status:** `FULL RELEASE v8.1.0 — Z JAWNYMI OGRANICZENIAMI`
- **Publikacja:** przygotowana do wykonania po autoryzacji GitHub CLI
- **Branch:** `feature/vault-explicit-registration`

## Zakres F3 w tym RC

- osobne strony Dashboard, Search, Gallery, Locations i Cryptomator,
- wyszukiwarka adnotacji z filtrem `All`, `ONLINE` i `OFFLINE`,
- galeria z paginacją 100 elementów, miniaturami, EXIF i cache,
- worker miniatur z postępem, anulowaniem i atomowym cache,
- hostowy rejestr lokalizacji i ukrywanie wpisów bez usuwania folderu,
- rejestr i status dysków `ONLINE/OFFLINE`,
- routing zapisu ręczny i automatyczny z limitem wolnego miejsca,
- model logicznego vaulta wielodyskowego i wspólny mount root,
- Cryptomator CLI 0.7.1 z detekcją WinFsp,
- syntetyczny `create -> unlock -> mount -> write -> verify -> lock`.

## Zautomatyzowana walidacja

Wyniki z 2027-01-02:

| Sprawdzenie | Wynik |
| --- | --- |
| Core tests | PASS, 22/22 |
| Integration tests | PASS, 176/176 |
| Vault tests | PASS, 67/67 |
| SecureSync tests | PASS, 19/19 |
| Web tests | PASS, 18/18 |
| Web Release build | PASS, 0 błędów i 0 warningów |
| Console Release build | PASS, 0 błędów i 0 warningów |
| MAUI Windows Release build | PASS, 0 błędów i 0 warningów |
| Windows MAUI gate | PASS w buildzie; runtime NIE ZAMKNIĘTY |
| Cryptomator CLI + WinFsp detection | PASS |
| Syntetyczny WinFsp smoke | PASS |
| `git diff --check` | PASS |

Pełny Windows gate:
[windows-validation-report.json](../../.validation/windows-20270102-173350/windows-validation-report.json)

## Znane ograniczenia

- Android workload nie jest zainstalowany; Android gate pozostaje `BLOCKED`.
- Rzeczywisty runtime MAUI Windows nie był zamknięty ręcznym scenariuszem
  `create, open, import, lock, reopen, restore`.
- Nie wykonano testu na 100 000 rzeczywistych zdjęciach ani pomiaru potwierdzającego
  limit 100 ms na wątek interfejsu.
- Nie wykonano pełnego SHA-256 realnego zbioru przed i po budowaniu galerii.
- Pomiar Cryptomator/WinFsp nie został porównany z VHDX, VeraCrypt i NTFS
  na jednej kopii repozytorium.
- 30 dni codziennego używania nie zostały wykonane.
- G1, G2, G4 i G5 pozostają No-Go lub NOT RUN.
- Bramka G3 pozostaje `NOT RUN`, mimo syntetycznego PASS WinFsp.

## Warunki pełnego release

Nie publikować jako pełną wersję F3 bez:

1. ręcznego smoke MAUI Windows,
2. ręcznego smoke Cryptomator/WinFsp na syntetycznych i docelowych danych,
3. pomiaru 100 000 rzeczywistych mediów,
4. listy błędów i problemów z co najmniej 30 dni używania,
5. jawnego podjęcia decyzji o numerze tagu i typie wydania.

Ten release nie jest testem odtwarzania danych, backupem 3-2-1 ani zamknięciem
produkcjynych gate G1/G2. Użytkownik musi traktować go jako wersję z
udokumentowanymi ograniczeniami, nie jako pełne potwierdzenie odporności danych.
