# 0004 — Synchronizacja: najpierw chmura, potem P2P

- **Status:** Proposed
- **Date:** 2026-12-30

## Context

Właściciel ustalił kolejność:

1. chmury publiczne jako magazyn zaszyfrowanych obiektów,
2. bezpośrednia synchronizacja Windows i Androida z wybieranym harmonogramem,
3. w przyszłości własny serwer lub NAS.

Telefon ma być pełnoprawnym urządzeniem, a nie tylko podglądem.

Stan faktyczny:

- `Atlasum.SecureSync` jest poprawnym prototypem protokołu bez sieci, trwałych kluczy i hosta. Jego manifest ujawnia transportowi skrót treści (F-12).
- Android kopiuje dziś cały wybrany folder do pamięci aplikacji (F-23).
- Android 15 i nowsze ograniczają usługi pierwszego planu typu `dataSync` do [6 godzin na dobę](https://developer.android.com/develop/background-work/services/fgs/timeout), jeśli użytkownik nie otwiera aplikacji.
- Dostęp do wszystkich plików w Google Play wymaga [zgody i uzasadnienia](https://support.google.com/googleplay/android-developer/answer/10467955). Kopie zapasowe i szyfrowanie folderów są na liście dozwolonych zastosowań.
- [Oficjalna aplikacja Syncthing na Androida](https://github.com/syncthing/syncthing-android) została zarchiwizowana w grudniu 2024. Utrzymywany jest [fork społeczności](https://github.com/researchxxl/syncthing-android).
- Od 2027 r. Google [rozszerza na cały świat](https://developer.android.com/developer-verification) weryfikację twórców aplikacji, także spoza sklepu. Dla aplikacji hobbystycznych przewidziano konto z limitem 20 urządzeń.

## Decision

1. **Backup i synchronizacja to osobne funkcje.** Synchronizacja przenosi też usunięcia i uszkodzenia, więc nigdy nie jest pokazywana jako kopia.
2. **Priorytet 1, chmura jako magazyn szyfrogramu:**
   - kopie z historią: repozytorium restic ([ADR 0003](0003-vault-storage-engine-two-track-and-crypto-agility.md)),
   - dokumenty używane na wielu urządzeniach: sejf Cryptomator w folderze klienta chmury, otwierany na telefonie aplikacją Cryptomator.
3. **Priorytet 2, P2P: Syncthing jako osobny proces.** Atlasum konfiguruje go i pokazuje stan przez jego lokalne REST API.
4. **`SecureSync` pozostaje zamrożony.** Własny transport wraca dopiero wtedy, gdy Syncthing okaże się niewystarczający z konkretnego, opisanego powodu.
5. **Przyszły NAS** pełni dwie role: węzeł Syncthing w trybie zaszyfrowanym i serwer repozytorium restic przyjmujący tylko dopisywanie. Hasła nigdy na nim nie leżą.

### Harmonogram

| Tryb | Zachowanie | Domyślnie dla |
| --- | --- | --- |
| Od razu | folder aktywny przez cały czas, zmiany po kilku sekundach | małe foldery na laptopie |
| Co godzinę | folder wznawiany raz na godzinę do pełnej zgodności | dokumenty |
| Raz dziennie | wznowienie o wybranej porze, po zakończeniu pauza | zdjęcia, telefon |
| Ręcznie | tylko przycisk | duże archiwa |

Warunki dodatkowe na telefonie: Wi-Fi, ładowanie, poziom baterii. Tryby działają przez wznawianie i pauzowanie folderu w Syncthing.

### Reguły bezpieczeństwa danych

- **Konflikt zachowuje obie wersje.** Atlasum pokazuje je i czeka na decyzję. Nie wybiera nowszej po cichu.
- **Usunięcie jest odwracalne.** Wersjonowanie plików w Syncthing jest włączone dla każdego folderu z klasy A i B.
- **Nowe urządzenie dołącza w dwóch krokach:** wymiana identyfikatora i potwierdzenie na obu ekranach.
- **Folder `.git` nie jest synchronizowany.** Do współpracy między komputerami służy git, a do ochrony backup.
- **Pierwsza synchronizacja dużego folderu** wymaga istniejącej kopii w restic.

### Rola telefonu

| Etap | Co potrafi telefon | Czym |
| --- | --- | --- |
| F1 | otwiera zaszyfrowane dokumenty | Cryptomator na Androida |
| F4 | wysyła zdjęcia i odbiera foldery według harmonogramu | fork Syncthing |
| F4 | pokazuje stan ochrony i galerię | aplikacja Atlasum |
| później | jedna aplikacja zamiast trzech | własny proces w tle na WorkManager i MediaStore, po osobnym ADR |

Telefon jest w ten sposób pełnym urządzeniem synchronizacji już w F4. Integracja w jednej aplikacji jest wygodą, a nie warunkiem.

## Alternatives considered

1. **Dokończyć `SecureSync` z własnym transportem.** Wymaga wykrywania urządzeń, przechodzenia przez NAT, trwałych kluczy, testów na prawdziwych sieciach i przeglądu kryptografii. Syncthing ma to gotowe.
2. **Tylko chmura.** Prostsze, ale przesyła duże filmy przez internet między urządzeniami leżącymi obok siebie.
3. **Immich dla zdjęć z telefonu.** Bardzo dobre dla rodziny, wymaga działającego serwera. Do rozważenia razem z NAS.
4. **Własna usługa synchronizacji w aplikacji Atlasum od początku.** Limity pracy w tle na Androidzie i polityka sklepu czynią z tego osobny, duży projekt.

## Consequences & risks

- **Korzyść:** pełna synchronizacja bez własnego protokołu sieciowego.
- **Koszt:** na telefonie działają przejściowo trzy aplikacje.
- **Ryzyko:** fork Androida ma niewielu opiekunów i zmieniał właściciela. Plan B to zdjęcia przez klienta chmury z zaszyfrowanym sejfem.
- **Ryzyko:** REST API Syncthing wymaga klucza. Leży on w magazynie systemu, nie w konfiguracji Atlasum.
- **Ryzyko:** tryb zaszyfrowanych, niezaufanych urządzeń wymaga osobnego testu odtworzenia, zanim zostanie użyty na NAS.

## Review conditions

- Fork Syncthing na Androida straci opiekuna.
- Pomiar pokaże, że synchronizacja opróżnia baterię telefonu lub gubi pliki.
- Pojawi się realna potrzeba, której Syncthing nie spełnia, na przykład synchronizacja wybranych obiektów z sejfu Toru B.
