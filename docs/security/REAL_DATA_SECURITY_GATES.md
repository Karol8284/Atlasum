# Bramki bezpieczeństwa dla prawdziwych danych

| Pole | Wartość |
| --- | --- |
| Status | obowiązuje od 2026-12-30 |
| Pytanie, na które odpowiada | kiedy wolno powierzyć Atlasum prawdziwe dane i jak je chronić przez dekady |
| Dowody | [audyt kodu](../architecture/AUDIT_2026-12-30.md), [projekt V3](VAULT_V3_SECURITY_DESIGN.md) |

## 1. Klasy danych

| Klasa | Przykłady | Wymagana ochrona | Kopie |
| --- | --- | --- | --- |
| **A. Wrażliwe i niezastąpione** | dokumenty medyczne, urzędowe, finansowe | szyfrowanie sprawdzonym silnikiem, osobne hasło, bramki G1–G5 | 3-2-1, w tym jedna offline |
| **B. Niezastąpione** | zdjęcia i filmy rodziny, własne projekty | szyfrowana kopia poza domem | 3-2-1 |
| **C. Do odtworzenia** | instalatory, pobrane pliki, artefakty builda | brak | jedna kopia albo żadna |

Podział na klasy obniża koszt. Do chmury nie musi trafić całe 6–8 TB, a tylko klasy A i B po usunięciu duplikatów.

## 2. Bramki Go / No-Go

Bramka jest otwarta tylko z dowodem: datą, komendą lub scenariuszem i wynikiem. Brak dowodu oznacza No-Go.

| Bramka | Warunek Go | Test rozstrzygający | Stan |
| --- | --- | --- | --- |
| **G0. Brak znanej utraty danych** | F-01, F-02, F-03, F-05, F-06 i F-08 naprawione | testy z zadań 1–7 w [EXECUTOR_SESSION_30H.md](../prompts/EXECUTOR_SESSION_30H.md) | **Go — 2026-12-30**; `d751473`; pięć projektów testowych Release: 238 PASS, 1 Windows-only SKIP |
| **G1. Odtworzenie od zera** | dane wracają na czysty komputer tylko z kopii i klucza | usunięcie katalogu aplikacji i manifestów, restore, porównanie SHA-256 całego drzewa oraz `git fsck` | **No-Go** |
| **G2. Kopia odporna na tę samą maszynę** | przejęcie komputera nie pozwala usunąć wszystkich kopii | próba skasowania kopii danymi logowania z laptopa kończy się odmową albo istnieje kopia offline | **No-Go** |
| **G3. Uruchomienie na docelowych platformach** | scenariusz create, open, import, lock, reopen, restore na Windows i Androidzie | zapisany przebieg ręczny z wersją systemu | **NOT RUN** |
| **G4. Wymiana klucza** | wyciek hasła lub DEK da się zamknąć nowym kluczem | stara kopia i stare hasło nie odszyfrowują treści zapisanej po rotacji | **No-Go** (F-09) |
| **G5. Niezależny przegląd** | przegląd wykonany przez osobę spoza projektu, z raportem w repozytorium | raport z zakresem, wersją i listą ustaleń | **No-Go** |
| **G6. Powierzchnia lokalna** | host odrzuca obcy nagłówek `Host`, brak jawnych kopii i systemowego backupu na Androidzie | test HTTP i kontrola scalonego manifestu | **Go — 2026-12-30**; `ae5a9da`; CI `52864453650`: Web host tests, Android Debug i merged manifest PASS |
| **G7. Odzyskanie bez Atlasum** | istnieje niezależne narzędzie i instrukcja | druga osoba odtwarza dane według wydruku | **No-Go** dla `.vault`; **Go** dla Cryptomatora i restic |

F1 ma wspólny runbook dla G1/G2/G7: [F1_GATE_RUNBOOK.md](F1_GATE_RUNBOOK.md).
Syntetyczne testy restic nie otwierają G1 ani G2. Stan tych bramek zmienia
tylko ręczny dowód z datą, platformą i wynikiem opisanym w runbooku.

Procedura dla dokumentów klasy A: [CRYPTOMATOR_CLASS_A_PROCEDURE.md](CRYPTOMATOR_CLASS_A_PROCEDURE.md).

### Które bramki dotyczą czego

| Droga | Wymagane bramki | Komentarz |
| --- | --- | --- |
| **Tor A**: restic i Cryptomator pod kontrolą Atlasum | G0, G1, G2, G6, G7 | kryptografię zapewnia dojrzały silnik; Cryptomator ma publiczny audyt, restic tylko nieformalną recenzję |
| **Tor B**: własny format | wszystkie G0–G7 | klasa A nie trafia do własnego formatu przed G5 |
| Obecny `.vault` V1 | wszystkie G0–G7 | nie planuje się przechodzenia przez G5; format jest zamrożony |

Przegląd zrobiony przez model AI nie spełnia G5. Może poprzedzać przegląd człowieka.

## 3. Model zagrożeń

| Zagrożenie | Ochrona docelowa | Czego nie obiecujemy |
| --- | --- | --- |
| Awaria dysku | 3-2-1 i próbne odtworzenia | odzyskania zmian od ostatniej kopii |
| Ransomware na laptopie | historia oparta na czasie, wykrycie masowej zmiany, kopia offline lub niezmienna | powstrzymania samego ataku |
| Kradzież laptopa lub dysku | BitLocker albo VeraCrypt na dysku, Cryptomator dla klasy A | ochrony odblokowanego urządzenia |
| Ciekawy lub przejęty dostawca chmury | wyłącznie szyfrogram, także nazw | ukrycia rozmiarów, liczby obiektów i godzin |
| Złośliwa strona w przeglądarce | filtr nagłówka `Host`, antiforgery, brak CORS | ochrony przed złośliwym rozszerzeniem |
| Inny program na tym samym koncie | uprawnienia per klient w IPC, sejf domyślnie zamknięty | izolacji od procesu z tymi samymi prawami |
| Cicha zmiana bitów na starym dysku | skróty w katalogu i okresowe porównanie | naprawy bez drugiej kopii |
| Zapomniane hasło | klucz odzyskiwania na papierze, w innym miejscu | jakiegokolwiek obejścia |
| Śmierć lub niedostępność właściciela | instrukcja dla rodziny i zdeponowany klucz | automatycznego przekazania dostępu |
| Złamanie algorytmu w przyszłości | wymienność algorytmów i ponowne szyfrowanie | ochrony kopii, które ktoś skopiował wcześniej |

Złośliwe oprogramowanie z uprawnieniami użytkownika przy otwartym sejfie pozostaje poza ochroną. To świadome ograniczenie z projektu V3.

## 4. Zasada 3-2-1

Trzy kopie, dwa różne nośniki, jedna poza domem. Dla właściciela oznacza to dziś:

| Kopia | Gdzie | Narzędzie |
| --- | --- | --- |
| 1. Robocza | laptop i starszy PC | zwykłe pliki, dysk C: z BitLockerem |
| 2. Lokalna | zewnętrzny dysk podłączany tylko na czas kopii | restic |
| 3. Zdalna | chmura, tylko klasy A i B | restic, w razie potrzeby przez rclone |

Reguły:

- Dysk zewnętrzny jest odłączony poza czasem kopii. To najprostsza ochrona przed ransomware.
- SnapRAID, RAID i synchronizacja nie liczą się jako kopia.
- Hasło repozytorium restic jest inne niż hasło sejfu i ma papierową kopię.
- Stan „zabezpieczone” pojawia się w Atlasum dopiero po udanym próbnym odtworzeniu.

**Retencja**: 7 dziennych, 5 tygodniowych, 12 miesięcznych i 3 roczne. Ostatnia dobra wersja pliku nie może zniknąć wcześniej niż po 90 dniach, niezależnie od liczby zmian. W restic zapewnia to opcja `--keep-within 90d`. Zamrożony format `.vault` V1 daje słabszą gwarancję: 90 dni dla wersji, które istniały na koniec tygodnia. Wartości są propozycją do zatwierdzenia.

**Bezpiecznik**: gdy jedna kopia zmienia lub usuwa ponad 30% plików, retencja się zatrzymuje, a użytkownik dostaje pytanie.

## 5. Crypto agility

Ten rozdział jest projektem dla Toru B. Dla Toru A wymiana algorytmu oznacza przejście na nową wersję silnika albo skopiowanie danych do nowego repozytorium.

### 5.1. Każdy obiekt opisuje, czym go zaszyfrowano

| Pole nagłówka | Przykładowa wartość | Rola |
| --- | --- | --- |
| `format_version` | 2 | układ pól |
| `kdf_id` i parametry | `argon2id-v1`, pamięć, iteracje, lanes | wyprowadzenie klucza z hasła |
| `wrap_id` | `aes256-gcm-wrap-v1`, `x25519-mlkem768-v1` | owinięcie klucza |
| `aead_id` | `aes256-gcm-chunked-v1` | szyfrowanie treści |
| `hash_id` | `sha256` | identyfikatory i integralność |
| `key_epoch` | 7 | która generacja klucza |

Zasady:

- Nagłówek jest w całości uwierzytelniony. Zmiana identyfikatora algorytmu musi unieważniać odczyt.
- Czytnik ma listę dozwolonych zestawów. Nieznany lub wycofany zestaw kończy się błędem, nigdy przejściem na słabszy.
- Identyfikator opisuje cały zestaw, a nie dowolną kombinację elementów.
- Konstrukcja wiąże szyfrogram z kluczem (key commitment), bo sam AES-GCM tego nie gwarantuje.

### 5.2. Hierarchia kluczy

```mermaid
flowchart TD
    H[Hasło] --> K1[KEK z KDF]
    R[Klucz odzyskiwania] --> K2[KEK odzyskiwania]
    D[Klucz urządzenia] --> K3[KEK urządzenia]
    K1 --> M[Klucz główny]
    K2 --> M
    K3 --> M
    M --> E1[Klucz epoki 1, tylko odczyt]
    M --> E2[Klucz epoki 2, bieżący]
    E2 --> F1[Klucz obiektu]
    F1 --> C[Chunki z numerem i powiązaniem z nagłówkiem]
```

### 5.3. Trzy rodzaje rotacji

| Zdarzenie | Co się zmienia | Co trzeba zaszyfrować od nowa |
| --- | --- | --- |
| Zmiana hasła | wrapper hasła | nic |
| Podejrzenie wycieku klucza | nowa epoka, nowy klucz główny, wszystkie wrappery | nowe obiekty od razu, stare w tle, od klasy A |
| Wycofanie algorytmu | nowy zestaw i nowa epoka | wszystko, z możliwością przerwania i wznowienia |

Rotacja jest bezstratna, gdy spełnia cztery warunki:

1. Stary obiekt zostaje do czasu zweryfikowania nowego.
2. Postęp jest zapisany i można go wznowić.
3. Oba zestawy są czytelne przez cały czas migracji.
4. Na końcu powstaje raport z liczbą obiektów i porównaniem skrótów treści.

### 5.4. Gotowość na komputery kwantowe

| Element | Ryzyko | Decyzja |
| --- | --- | --- |
| AES-256, Argon2id, SHA-256 | niskie; atak kwantowy zmniejsza margines, ale go nie znosi | bez zmian |
| X25519 przy parowaniu i udostępnianiu kluczy | wysokie w długim terminie, bo dziś przechwycony szyfrogram można złamać później | hybryda X25519 z ML-KEM-768 |
| Ed25519 w manifestach | średnie; podpis chroni teraźniejszość, a nie archiwum | dodać ML-DSA, gdy API przestanie być eksperymentalne |

Sejf otwierany samym hasłem nie używa kryptografii asymetrycznej, więc nie potrzebuje migracji post-quantum. Potrzebuje jej synchronizacja i udostępnianie.

Stan w .NET 10 na maszynie właściciela: `MLKem` i `MLDsa` są dostępne, `SlhDsa` nie. `MLDsa`, `SlhDsa` i `CompositeMLDsa` są oznaczone jako [eksperymentalne](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-10/libraries). Kod musi sprawdzać `IsSupported`, a dane klasy A nie mogą zależeć wyłącznie od algorytmu eksperymentalnego. Dostępność na Androidzie nie była sprawdzona (NI).

### 5.5. Niezależne narzędzie odzysku

Własny format nie może przyjąć prawdziwych danych, dopóki nie istnieją:

1. specyfikacja bajt po bajcie w repozytorium,
2. wektory testowe: poprawne, uszkodzone i z każdej wspieranej wersji,
3. czytnik napisany w innym języku niż C#, z minimalną liczbą zależności i samym odczytem,
4. test CI, w którym czytnik otwiera sejfy utworzone przez Atlasum,
5. wydruk instrukcji odzyskania razem z kluczem.

## 6. Próbne odtworzenie

| Rodzaj | Częstotliwość | Przebieg |
| --- | --- | --- |
| Automatyczne | co tydzień | losowe 50 plików z każdej kopii, porównanie skrótów |
| Pełne dla jednego folderu | co kwartał | odtworzenie do pustego katalogu, porównanie drzewa, `git fsck` dla projektów |
| Od zera | raz w roku i po zmianie silnika | czysty komputer, tylko kopia i klucz z papieru |

Nieudana próba cofa stan danych do „niezabezpieczone”.

## 7. Co zrobić dziś, bez pisania kodu

1. Przenieść dokumenty klasy A do Cryptomatora. Jest już zainstalowany.
2. Włączyć BitLocker na dysku D:, jeśli leżą na nim dane klasy A lub B. Klucz odzyskiwania zapisać poza komputerem.
3. Zrobić pierwszą kopię projektów programem restic na dysk zewnętrzny i odtworzyć ją do pustego folderu.
4. Nie włączać auto-backupu V8 dla `C:\Private Space`. Jeśli jest już włączony, sprawdzić w sejfie, czy są tam wszystkie ważne pliki, i nie usuwać źródła.
5. Wydrukować klucze odzyskiwania i trzymać je w innym miejscu niż komputer.
