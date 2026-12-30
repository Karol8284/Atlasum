# 0003 — Silnik przechowywania: dwa tory i crypto agility

- **Status:** Accepted
- **Date:** 2026-12-30
- **Częściowo zastępuje:** [0001](0001-encrypted-project-backup-and-auto-sync.md) w zakresie formatu kopii i adapterów chmurowych

## Context

Prawdziwe dane potrzebują ochrony teraz, a projekt ma przetrwać dekady. Obecny kod nie spełnia żadnego z tych warunków:

- backup projektów może trwale zgubić pliki (F-01, F-02, F-03),
- kopii z chmury nie da się odczytać na nowym komputerze (F-04),
- sejf ma limit 256 MiB, przepisuje się w całości i nie pozwala wymienić klucza danych (F-09, F-16),
- adaptery chmurowe są niezgodne z prawdziwymi API (F-14).

Dowody są w [audycie](../architecture/AUDIT_2026-12-30.md).

## Decision

### Tor A, teraz

1. **Backup wykonuje restic** jako osobny proces.
2. **Dokumenty wrażliwe trzyma Cryptomator** w formacie 8.
3. **Atlasum jest warstwą nad nimi.** Odpowiada za:
   - sprawdzenie obecności, wersji i sumy kontrolnej silnika,
   - wybór folderów, wykluczeń, harmonogramu i retencji,
   - przechowanie hasła repozytorium w magazynie systemu operacyjnego,
   - próbne odtworzenia i czytelny stan ochrony każdej klasy danych,
   - zatrzymanie retencji przy masowej zmianie plików.
4. **Kontrakt jest wymienny.** `Atlasum.Application` definiuje port `IBackupEngine` bez haseł i kluczy. Implementacja trafia do `Atlasum.Infrastructure.Restic`. Zmiana na Kopia nie dotyka reszty aplikacji.
5. **Format `.vault` V1 jest zamrożony.** Dostaje tylko naprawy błędów i bezpieczeństwa. Czytnik zostaje.
6. **Adaptery S3, Azure, OneDrive i zaszyfrowane obiekty Google Drive zostaną usunięte**, gdy restic przejdzie bramkę G1.

### Tor B, później

7. **Własny silnik powstaje jako eksperyment** do czasu przejścia wszystkich bramek G0–G7.
8. **Najpierw sprawdzamy [Unified Vault Format](https://github.com/encryption-alliance/unified-vault-format).** Własny format powstanie tylko wtedy, gdy UVF nie zapewni potrzebnych funkcji, na przykład historii wersji i deduplikacji.
9. **Wymienność algorytmów, rotacja i niezależny czytnik** obowiązują od pierwszej wersji formatu, zgodnie z rozdziałem 5 w [REAL_DATA_SECURITY_GATES.md](../security/REAL_DATA_SECURITY_GATES.md).

Warunki rozpoczęcia Toru B:

- Tor A chroni prawdziwe dane od co najmniej 90 dni,
- odtworzenie od zera zostało wykonane,
- istnieje osoba lub firma, która zgodzi się wykonać przegląd.

## Wybór silnika

| Silnik | Odtworzenie bez lokalnej bazy | Zablokowane pliki na Windows | Google Drive i OneDrive | Przegląd kryptografii | Decyzja |
| --- | --- | --- | --- | --- | --- |
| **restic** 0.20 | tak | tak, przez VSS | tak, przez rclone | nieformalny, 2017 | **backup** |
| **Kopia** 0.23.1 | tak | tak | tak, przez rclone | nie znaleziono | alternatywa |
| **Cryptomator** 1.20 | tak | nie dotyczy | folder klienta chmury | publiczny audyt Cure53 | **dokumenty** |
| rclone crypt | tak | nie | tak | nie znaleziono | tylko transport |
| UvfLib.Core | tak | nie dotyczy | zależne od aplikacji | brak | obserwować; najwyżej narzędzie odczytu |
| Atlasum `.vault` V1 | nie z chmury | nie | nie | brak | zamrożony |

Dlaczego restic, a nie Kopia: ma prostszy, dobrze opisany format repozytorium, większą społeczność i wygodne wyniki JSON do sterowania z .NET. Ostatnie wydanie Kopia usuwa rzadki błąd grożący utratą danych, co przemawia za ostrożnością. Kopia ma lepsze GUI, ale rolę GUI przejmuje Atlasum.

## Klucz do backupu bez udziału użytkownika

| Wariant | Zaleta | Wada |
| --- | --- | --- |
| Hasło wpisywane przy każdej sesji | nic nie leży na dysku | backup nie działa bez człowieka, jak dziś (F-17) |
| **Hasło w magazynie systemu (DPAPI, Credential Manager)** | działa w tle | dostęp ma każdy program na tym samym koncie |
| Szyfrowanie kluczem publicznym | laptop może tylko dopisywać | restic tego nie obsługuje |

Wybieramy magazyn systemu. Ryzyko przejęcia konta zmniejszamy kopią, której laptop nie może usunąć: dyskiem odłączanym albo repozytorium przyjmującym wyłącznie dopisywanie.

Hasło obsługuje tylko warstwa hosta i infrastruktury. `Application` i `Presentation` nadal nie widzą sekretów.

## Wymagania dla Toru B

- strumieniowy zapis i odczyt, pamięć niezależna od rozmiaru danych,
- podział na chunki według treści i deduplikacja,
- niezmienne pakiety, atomowa zmiana wskaźnika bieżącej wersji,
- osobny klucz na obiekt, epoki kluczy, uwierzytelniony nagłówek z identyfikatorami algorytmów,
- szyfrowanie sprzętowe przez `System.Security.Cryptography`,
- specyfikacja, wektory testowe i czytnik w innym języku.

Gotowe wymagania i testy awarii zawiera [archiwalna roadmapa SecureStorage](../archive/SECURE_STORAGE_ROADMAP.md), rozdziały 5 i 10.

## Alternatives considered

1. **Rozwijać `.vault` do formatu z chunkami.** Najwięcej nauki, ale prawdziwe dane czekałyby bez ochrony. Ta praca przechodzi do Toru B.
2. **Użyć UvfLib.Core jako silnika już teraz.** Dałoby natywną integrację w .NET. Biblioteka jest młoda, mało używana i bez audytu, więc nie spełnia warunku dojrzałości.
3. **Napisać własny czytnik i zapis formatu 8.** Format jest prosty i opisany, ale to znowu własna kryptografia bez przeglądu. Możliwy kierunek dla samego odczytu awaryjnego.
4. **Zrezygnować z własnego silnika na zawsze.** Najtańsze. Odrzucone, bo właściciel świadomie chce Toru B jako kierunku rozwoju.

## Consequences & risks

- **Korzyść:** ochrona prawdziwych danych nie czeka na własną kryptografię.
- **Korzyść:** ok. 2300 linii adapterów chmurowych można usunąć zamiast naprawiać.
- **Koszt:** zależność od zewnętrznego programu, jego wersji i formatu wyjścia. Test kontraktowy uruchamia prawdziwy plik wykonywalny.
- **Koszt:** migawka VSS wymaga [uprawnień administratora lub operatora kopii](https://github.com/restic/restic/blob/master/internal/fs/vss_windows.go), a bez nich restic przerywa całą komendę. Atlasum włącza ją więc tylko w zadaniu z takimi uprawnieniami. W pozostałych przypadkach plik zablokowany przez inny program jest zgłaszany, a kopia dostaje stan „niekompletna”.
- **Ryzyko:** wymiana klucza głównego w restic oznacza skopiowanie danych do nowego repozytorium, a nie samą zmianę hasła.
- **Ryzyko:** restic nie ma oficjalnej aplikacji na Androida. Telefon obejmuje [ADR 0004](0004-sync-architecture-cloud-first-and-p2p.md).

## Review conditions

- restic zmieni format w sposób niezgodny wstecz albo straci opiekunów.
- UVF osiągnie stabilną wersję z co najmniej dwiema niezależnymi implementacjami.
- Próbne odtworzenie z restic nie powiedzie się z przyczyn leżących po stronie silnika.
