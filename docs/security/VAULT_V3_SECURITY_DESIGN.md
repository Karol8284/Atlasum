# Vault V3 - projekt bezpieczeństwa

> **Status z 2026-12-30: obowiązuje jako wymagania, wdrożony częściowo.** Brakuje wymiany klucza danych oraz operacji `ChangePassword`, `RotateRecovery` i `CompromiseRotation` ([F-09](../architecture/AUDIT_2026-12-30.md)). Wspomniany poniżej niezależny review nie ma raportu w repozytorium (F-28), więc bramka G5 z [REAL_DATA_SECURITY_GATES.md](REAL_DATA_SECURITY_GATES.md) pozostaje zamknięta.

Status: **PASS (2026-12-23)** - zakończona decyzja projektowa, bez implementacji `Atlasum.Vault`, bez kryptografii produkcyjnej i bez używania prawdziwych danych. Niezależny security review nie pozostawił otwartego ustalenia `CRITICAL` ani `HIGH`.

Data decyzji: 2026-12-23.

## Cel i zakres

Vault V3 definiuje, co lokalny Vault musi chronić i jak musi zachowywać się przy błędzie, zanim V4 zapisze pierwszy syntetyczny zaszyfrowany bajt. V3 nie tworzy projektu `Atlasum.Vault`, nie wybiera UI, nie integruje Vault z katalogiem i nie obejmuje synchronizacji urządzeń z V6.

Zakres V3 kończy się po zatwierdzeniu:

1. modelu zagrożeń i granicy zaufania,
2. semantyki odzyskiwania,
3. lifecycle'u kluczy,
4. biblioteki i profilu kryptograficznego,
5. formatu i polityki kompatybilności,
6. atomowego protokołu commit/restore,
7. maszyny stanów,
8. syntetycznej macierzy testów awaryjnych,
9. kryterium niezależnego przeglądu bezpieczeństwa.

## Decyzje obowiązujące V4

1. Vault działa jako osobny, opcjonalny moduł lokalny. `Atlasum.Core`, `Application`, `Presentation`, Web i MAUI nie otrzymują hasła, recovery tokena ani kluczy.
2. Pliki katalogu Atlasum i Vault pozostają oddzielnymi magazynami. Backup katalogu nie jest backupem Vault.
3. Vault jest projektowany dla offline encryption-at-rest. Otwarte Vault nie chroni przed procesem lub malware działającym z uprawnieniami bieżącego użytkownika i dostępem do pamięci procesu.
4. V4 używa biblioteki `BouncyCastle.Cryptography` w dokładnie przypiętej wersji `2.7.0` oraz wyłącznie zatwierdzonych w tym dokumencie profili Argon2id i AES-256-GCM.
5. Odzyskanie po utracie hasła jest możliwe tylko przy użyciu poprawnego recovery tokena wygenerowanego podczas tworzenia Vault. Bez hasła i recovery tokena dane są nieodzyskiwalne.
6. Recovery token jest samodzielną możliwością dostępu równoważną drugiemu master secret. Kradzież tokenu razem z kopią Vault oznacza utratę poufności; to jawne ograniczenie, nie błąd do ukrycia w UI.
7. Wszystkie metadane wrażliwe, takie jak nazwy obiektów i ścieżki wewnętrzne, są chronione kryptograficznie. Jawnie pozostają tylko dane techniczne niezbędne do bezpiecznego sparsowania.
8. Aktywny Vault używa wyłącznej blokady zapisu. Dwa procesy nie mogą wykonywać Create, Write, Rotate, Recover ani Restore na tym samym Vault.
9. Operacja kończy się powodzeniem dopiero po utworzeniu kompletnie zweryfikowanej nowej generacji, wytrwałym commitcie i aktualizacji wskaźnika aktywnej generacji.
10. Niezgodność, uszkodzenie, manipulacja, niedostępny provider i nieobsługiwana wersja są fail-closed. Automatyczna naprawa ani fallback do słabszego algorytmu są zabronione.
11. Poprawny recovery token uruchamia wyłącznie `Recover`, które musi ustanowić nowy komplet sekretów. Token nie jest zwykłym sposobem przejścia do `Open`.

## Zasoby chronione

| Zasób | Klasyfikacja | Lokalizacja dozwolona |
| --- | --- | --- |
| Jawna zawartość obiektów | Poufna | Tylko kontrolowany strumień w procesie Vault po `Open` |
| Hasło | Secret procesu | Tylko krótko podczas wyprowadzenia KEK; brak logów i persystencji |
| Recovery token | Secret użytkownika | Prezentowany jednorazowo; przechowywany niezależnie przez użytkownika |
| Data Encryption Key | Klucz procesu Vault | Tylko pamięć procesu w stanie `Open`; nie w UI, logach ani temp |
| Zaszyfrowane DEK/wrappers | Dane kryptograficzne | Authenticated envelope Vault |
| Nazwy, ścieżki i manifest obiektów | Wrażliwe metadane | Zaszyfrowany payload |
| Wskaźnik generacji, magic, wersje i parametry KDF | Metadane techniczne | Jawny, ograniczony i uwierzytelniony envelope |
| Backup Vault | Poufne i wymagające backupu | Osobny, zaszyfrowany artefakt, nigdy katalog SQLite |

## Model zagrożeń

### Granice zaufania

```mermaid
flowchart LR
  User[Uzytkownik i haslo/token] --> Vault[Atlasum.Vault]
  Vault --> Encrypted[Zaszyfrowany Vault na dysku]
  Vault --> Backup[Zaszyfrowany backup Vault]
  Catalog[Atlasum katalog i UI] -. brak secretow i kluczy .-> Vault
  Host[Atlasum Web/Console/Maui] -. kontrolowany kontrakt dopiero V5 .-> Vault
  Device[Pamiec i proces OS] --> Vault
```

### Scenariusze atakujących

| ID | Sytuacja | Gwarancja V3/V4 | Ograniczenie |
| --- | --- | --- | --- |
| T1 | Kradzież wyłączonego urządzenia lub kopii pliku Vault | Jawna zawartość i wrażliwe metadane pozostają zaszyfrowane bez poprawnego hasła/tokena | Parametry i rozmiar artefaktu mogą ujawnić metadane techniczne |
| T2 | Kradzież backupu wraz z urządzeniem | Backup jest osobnym zaszyfrowanym artefaktem i nie daje dostępu bez sekretu obejmującego tę wersję | Stare backupy nadal wymagają starych tokenów/wersji formatu |
| T3 | Błąd użytkownika: hasło utracone | Dostęp tylko przy poprawnym recovery tokenie | Bez tokena dane są nieodzyskiwalne |
| T4 | Token odzyskiwania skradziony, Vault nadal zabezpieczony | Sam token nie jest przechowywany ani wysyłany przez Vault | Token + kopia Vault wystarcza do odczytu |
| T5 | Malware/przejmujący proces z uprawnieniami użytkownika, Vault `Locked` | Brak DEK w pamięci; plik pozostaje zaszyfrowany | Proces może przechwycić wpisywane później hasło/token |
| T6 | Malware lub debugger z dostępem do procesu, Vault `Open` | Vault ogranicza czas i zakres stanów `Open` oraz nie przekazuje kluczy do UI | Nie można obiecać poufności wobec odczytu pamięci procesu |
| T7 | Administrator lub pełna kompromitacja systemu podczas `Open` | Logi i temp nie mogą zwiększać ryzyka | Pełna poufność jest poza modelem ochrony |
| T8 | Przerwanie zapisu, awaria zasilania, proces zabity | Poprzednia zweryfikowana generacja pozostaje aktywna albo wynik jest jawnie `Corrupted`/`Unavailable` | Nie wolno cicho używać częściowego stanu |
| T9 | Bitflip, substitucja, truncation, downgrade albo rollback pliku | Uwierzytelnienie envelope/payload wykrywa manipulację; nowszy major format jest odrzucany | Pełne zastąpienie Vault razem z jego lokalnym wskaźnikiem starszą poprawną kopią nie jest kryptograficznie wykrywalne |
| T10 | Równoległe hosty i procesy | Wyłączna blokada odrzuca drugi writer i blokuje równoległe mutacje | Lock musi być również bezpieczny dla przypadkowej awarii procesu |
| T11 | Podmiana zależności lub provider | Dokładna wersja i audyt dependencji; brak fallbacku do niezatwierdzonego mechanizmu | Supply-chain hosta operacyjnego pozostaje poza Vault |
| T12 | Reparse point, symlink, path traversal i pliki tymczasowe | Vault zapisuje wyłącznie w zatwierdzonym katalogu i odrzuca przekierowania granic | Windows/Android/Linux muszą mieć testy adapterów |

## Jawna granica gwarancji

Vault nie może obiecać ochrony przed:

- malware przechwytującym wpisywane hasło lub recovery token,
- debuggerem lub procesem administratora odczytującym pamięć otwartego procesu,
- pełną kopią stanu sprzed rotacji wraz ze starym sekretem,
- podmianą całego urządzenia i współpracującego OS,
- analizą czasu, rozmiaru generacji i wzorców dostępu przy zaszyfrowanym magazynie.

Te ograniczenia muszą znajdować się w dokumentacji użytkownika i nie mogą być przedstawione jako gwarancje szyfrowania całego urządzenia.

## Semantyka odzyskiwania

### Tworzenie

1. Użytkownik podaje nowe hasło.
2. Vault generuje recovery token o entropii 256 bitów z kryptograficznego RNG .NET.
3. Vault generuje Data Encryption Key (DEK) o długości 256 bitów, `data_epoch` 1 oraz niezależne początkowe identyfikatory i epoki dla wrapperów hasła i recovery tokena.
4. Argon2id wyprowadza osobno password KEK oraz recovery KEK.
5. DEK jest niezależnie zawijany w dwóch AEAD wrappers. Sama wartość DEK nigdy nie jest zapisywana jawnie.
6. Recovery token jest prezentowany jednorazowo wraz z jednoznacznym ostrzeżeniem, że token jest równoważny dodatkowej opcji dostępu. Nie jest zapisywany w Vault, katalogu, logach ani schowku hosta.
7. Pierwsza ukończona generacja musi zostać zweryfikowana przed wskazaniem `Locked`.

### Utrata hasła

`Recover` przyjmuje recovery token wyłącznie w granicy `Atlasum.Vault`. Po prawidłowym uwierzytelnieniu:

1. Vault odtwarza DEK w pamięci.
2. Wymaga natychmiastowego ustawienia nowego hasła.
3. Tworzy nowy password wrapper.
4. Generuje nowy recovery token i tworzy nowy recovery wrapper.
5. Zwiększa epokę odpowiedniego wrappera; `data_epoch` pozostaje bez zmian, ponieważ odzyskiwanie zmienia wyłącznie wrappery.
6. Commituje kompletną nową generację.
7. Unieważnia stary recovery wrapper w aktywnym Vault.
8. Po sukcesie prezentuje nowy token i przechodzi do `Locked`.

Jeżeli ten proces zakończy się awarią przed commitem, nowe hasło/token nie są uznane za aktywne, a poprzednia generacja pozostaje używalna starym sekretem. Jeżeli użytkownik nie zakończy ustawienia nowego hasła/tokena, DEK nie pozostaje w pamięci ani w tempie.

### Kradzież recovery tokena

- Aktualny token należy rotować przez zalogowanie poprawnym hasłem.
- Rotacja aktywnego Vault usuwa stary wrapper z nowej generacji.
- Stara generacja lub wcześniejszy backup może nadal zostać otwarty starym tokenem, jeżeli artefakt i token istnieją. To jest jawna właściwość offline backupu.
- Gwarancja cofnięcia dostępu do wszystkich wcześniej skopiowanych backupów nie istnieje bez zewnętrznego, niezależnego mechanizmu odwołania; V3 jej nie obiecuje.

### Utrata hasła i tokena

Dane są nieodzyskiwalne. Vault nie posiada backdoora, hasła administratora, zdalnego escrow ani kopi klucza poza wrapperami. Próba odzyskiwania musi pozostać niepowodzeniem `Locked`, bez mutacji.

## Lifecycle kluczy

| Operacja | Precondition | Efekt | Failure path |
| --- | --- | --- | --- |
| Create | `Closed`, brak aktywnego Vault, wyłączna blokada | Tworzy DEK, hasło wrapper, token wrapper i generację 1 | Brak aktywnej zmiany; temp usuwany dopiero po zweryfikowaniu, że nie jest używany |
| Open | `Locked`, poprawne hasło, zgodny format | Odtwarza DEK tylko w pamięci | Złe hasło pozostaje `Locked`; manipulacja mapuje do `Corrupted` |
| Write | `Open`, wyłączna blokada, prawidłowa integralność | Tworzy następną zweryfikowaną generację danych | Stara generacja pozostaje aktywna |
| VerifyIntegrity | `Locked` dla kontroli strukturalnej albo `Open` dla kontroli kryptograficznej, brak writerów | Weryfikuje odpowiedni poziom i jawnie raportuje jego nazwę | Brak auto-repair; brak DEK nie jest przedstawiany jako pełna weryfikacja |
| ChangePassword | `Open` poprawnym hasłem, wyłączna blokada | Nowy password wrapper; DEK nie musi się zmieniać przy zmianie samego hasła | Stara generacja pozostaje używalna starym hasłem |
| RotateRecovery | `Open`, poprawne hasło | Generuje nowy token i zamienia recovery wrapper w nowej generacji | Stary token nadal otwiera stare backupy |
| CompromiseRotation | `Open` poprawnym hasłem, potwierdzone ryzyko ujawnienia DEK | Tworzy nowy DEK, reencryptuje każdy obiekt, tworzy nowy password wrapper oraz nowy recovery token/wrapper, a następnie kompletną generację | Nie dotyczy wcześniejszych kopii; wymaga jawnego ostrzeżenia i prezentacji nowego tokena |
| Lock | `Open` | Zatrzymuje nowe strumienie, usuwa najlepszą możliwą referencję do DEK, przechodzi do `Locked` | GC .NET nie daje gwarancji natychmiastowego wyzerowania kopii pamięci |
| Recover | `Locked`, poprawny token, wyłączna blokada | Pełny nowy password wrapper i nowy recovery wrapper | Stara generacja pozostaje aktywna do commit |
| Backup | `Locked` pod strukturalnym snapshotem albo `Open` pod kryptograficznym snapshotem | Publikuje kompletny zaszyfrowany artefakt z jawnym poziomem weryfikacji | Brak publikacji częściowego backupu |
| Restore | `Closed` albo `Corrupted`, jawne potwierdzenie, strukturalnie zweryfikowany backup | Atomowo publikuje kompletny Vault i przechodzi do `Locked`; kryptograficzne potwierdzenie wymaga hasła/tokena przy kolejnym Verify/Open/Recover | Istniejący aktywny Vault nie jest tracony przed commit |

Rotacja samego hasła albo recovery tokena zmienia tylko odpowiedni wrapper i katalog wrapperów, nie aktualne ciphertexty. Zwykły `Write` zachowuje oba istniejące wrappery i nie wymaga dostępu do drugiego KEK. Rotacja po podejrzeniu ujawnienia DEK wymaga `CompromiseRotation` z pełnym reencryptem i utworzeniem obu nowych wrapperów; użytkownik nie musi podawać starego recovery tokena, ale musi zachować nowy wygenerowany token.

## Decyzja biblioteki i profilu kryptograficznego

### Wybór

V4 użyje:

- pakietu `BouncyCastle.Cryptography` w wersji `2.7.0`;
- `netstandard2.0`/`net6.0` zgodnej powierzchni biblioteki w aplikacjach `net10.0`;
- Argon2id do KDF hasła i recovery tokena;
- AES-256-GCM do szyfrowania obiektów i wrappers;
- `System.Security.Cryptography.RandomNumberGenerator` do losowych kluczy, soli i nonce;
- `SHA-256` wyłącznie do identyfikatorów/integralności pomocniczej, nie do KDF.

Wybór minimalizuje liczbę komponentów i nie opiera Androida/Windows/Linuxa na natywnym bindingu specyficznym dla platformy. Licencja pakietu jest MIT. Zatwierdzenie V3 opiera się na oficjalnym wydaniu NuGet `2.7.0` i repozytorium Bouncy Castle; V4 musi ponownie sprawdzić advisory i wygenerować build każdej wspieranej platformy.

V4 nie może:

- implementować własnego AEAD lub Argon2,
- mieszać profili kryptograficznych tego samego major formatu bez wersjonowanego `suite_id`,
- używać ECB, CBC bez AEAD, MD5/SHA-1, statycznego nonce ani osadzonego klucza,
- dokładać alternatywnej biblioteki jako fallback.

### Profil `vault-aes256gcm-argon2id-v1`

| Element | Zatwierdzony profil V1 |
| --- | --- |
| Master DEK | 256 bitów z CSPRNG |
| AEAD | AES-GCM, klucz 256 bitów, tag 128 bitów |
| KDF | Argon2id, sól co najmniej 128 bitów, memory 64 MiB, iterations 3, parallelism 1 |
| Password encoding | Unicode NFC, UTF-8 |
| Password policy | Minimum 20 znaków Unicode i co najmniej 12 różnych znaków albo wygenerowany sekret co najmniej 128-bitowej entropii; brak max krótszego niż 1024 bajty UTF-8 |
| Recovery token | 256 bitów, zakodowany bez dwuznaczności, nie jest logowany ani przechowywany |
| Nonce danych | 96 bitów: 64-bitowy losowy prefiks generacji i 32-bitowy monotoniczny numer chunku; wyczerpanie licznika blokuje dalszy zapis |
| Nonce wrapperów | 96 bitów z CSPRNG; każdy wrapper używa innego nonce i innej losowej soli KDF |
| Nonce `wrapper_catalog_tag` | 96 bitów z CSPRNG; każda nowa generacja i aktualizacja katalogu wymaga nowego nonce w ramach tego DEK |
| AAD | Kanoniczne, długościowo zakodowane metadane techniczne; każda warstwa ma osobny, jawnie wersjonowany zestaw AAD |
| Overwrite limit | Brak zaufania do bezpiecznego kasowania SSD; sukces rotacji oznacza brak starych aktywnych wrappers, nie fizyczne wymazanie bloków |

Parser odrzuca profile KDF poza zakresem `memory 32 MiB..1 GiB`, `iterations 2..10`, `parallelism 1..4` oraz wartości przekraczające limit platformowy uzgodniony przed alokacją. Odrzucenie następuje jako błąd formatu, nie jako automatyczne obniżenie parametrów.

Parametry 64 MiB/3/1 są poziomem bazowym V1, nie ceną szyfrowania bloku. V4 musi benchmarkować Windows i urządzenia Androida przed zamrożeniem wydania. Zwiększenie parametrów bez zmiany major formatu wymaga nowego `kdf_profile_id`, migracji opcjonalnej i odczytu starszego profilu. Obniżenie wymaga świadomej decyzji bezpieczeństwa i nie może być automatycznym fallbackem.

### Supply chain i aktualizacje

1. `PackageReference` musi przypinać dokładną wersję, nie zakres.
2. Lockfile NuGet jest generowany i przeglądany razem ze zmianą biblioteki.
3. Przed V4 mierzone są licencja, podatności, podpis artefaktów, wsparcie targetów i wsparcie release `2.7.x`.
4. Aktualizacja patch/minor wymaga regresji formatu, testu wszystkich platform oraz audytu dependency diff.
5. Algorytmy w starym envelope pozostają odczytywalne przez zatwierdzony reader; nowe generacje mogą używać nowszego `suite_id`.
6. Brak zgodnej biblioteki kończy się stanem `Unavailable`; nigdy wyborem prostszego mechanizmu.

Źródła weryfikujące decyzję biblioteczną w dniu 2026-12-23:

- NuGet: <https://www.nuget.org/packages/BouncyCastle.Cryptography/2.7.0>
- Oficjalne repozytorium: <https://github.com/bcgit/bc-csharp>
- Licencja MIT: <https://github.com/bcgit/bc-csharp/blob/master/LICENSE.md>

## Format Vault V1

### Struktura logiczna

```text
VaultGeneration
  Envelope
    magic
    format_major
    format_minor
    vault_id
    generation
    password_wrapper_epoch
    recovery_wrapper_epoch
    data_epoch
    suite_id
    wrapper_catalog
    wrapper_catalog_tag
    password_wrapper
    recovery_wrapper
  Manifest
    encrypted object descriptors
    nonce
    authentication tag
  Chunks
    encrypted object data
    per-chunk nonce
    per-chunk authentication tag
```

Jawny parser może odczytać wyłącznie magic, ograniczoną wersję, długości, identyfikatory suite oraz deskryptory wrappers. Nie może ujawnić ani logować plaintextowych nazw obiektów, ścieżek, notatek ani zawartości.

### Uwierzytelnienie envelope

Wszystkie istotne pola envelope są chronione przez warstwę właściwą dla ich użycia. Pola katalogu i aktywnej generacji wchodzą do AAD tagu katalogu, pola danego wrappera do AAD tego wrappera, a pola obiektu do AAD payloadu. Zbiór pól formatu V1 obejmuje:

- `format_major` i `format_minor`,
- `vault_id`,
- `generation`,
- `password_wrapper_epoch`,
- `recovery_wrapper_epoch`,
- `data_epoch`,
- `suite_id`,
- kompletna, uporządkowana lista wrapper IDs,
- parametry i identyfikatory KDF,
- liczba, długości i identyfikatory elementów payload.

Każdy wrapper szyfruje ten sam DEK, ale używa własnego KEK, soli, nonce, `wrapper_id` i epoki właściwej dla danego sekretu. Jego AAD obejmuje `vault_id`, `data_epoch`, `suite_id`, typ wrappera, `wrapper_id`, epokę tego wrappera, parametry KDF i stałe pola formatu. AAD wrappera nie obejmuje `generation`, dzięki czemu zwykły `Write` może zachować oba wrappery bez dostępu do drugiego KEK.

Jawny `wrapper_catalog` wymienia aktywne ID, typy, epoki, sole, parametry, nonce, długości i SHA-256 każdego kompletnego kanonicznie zakodowanego wrapper blob. Zapis obejmuje digest z wrapper nonce, ciphertext, tagiem i wszystkimi jego serializowanymi polami, nie sam deskryptor logiczny.

Całościowa integralność katalogu jest potwierdzana `wrapper_catalog_tag` — AES-GCM tagiem utworzonym DEK nad kanonicznym katalogiem z tymi digestami. Tag używa nonce katalogu i jako AAD obejmuje `vault_id`, `generation`, `suite_id`, `data_epoch`, epoki wrapperów oraz identyfikatory, kolejność i pełne digesty wpisów katalogu. V4 odzyskuje DEK przez wybrany sekret, sprawdza digesty wszystkich wrapper blobs, a następnie weryfikuje `wrapper_catalog_tag`. Dopiero po wszystkich kontrolach `Open`, `Recover` albo pełny `VerifyIntegrity` może zakończyć się powodzeniem. Tak zmiana nawet nieaktywnego wrappera powoduje `Corrupted`, a nie cichą utratę ścieżki odzyskiwania.

Zmiana hasła tworzy nowy password wrapper, usuwa stary z katalogu, pozostawia identyczny bytes-for-bytes recovery wrapper i przelicza jego digest oraz `wrapper_catalog_tag`. Rotacja recovery tokena działa symetrycznie. `Open` przez hasło nie może przepuścić uszkodzonego recovery wrappera; `Recover` przez token nie może przepuścić uszkodzonego password wrappera. Duplikaty wrapper IDs, nieznane pola krytyczne, zbyt duże długości i wersja z parsera błędu są odrzucane przed alokacją payloadu.

Payload przechowuje zaszyfrowany manifest nazw i obiektów. Każdy chunk ma unikalny nonce i jako AAD `vault_id`, `data_epoch`, ID obiektu, numer chunku oraz końcowy indeks. Epoki wrapperów i `generation` należą do envelope i nie są używane jako AAD niezmiennych chunków. Zmiana hasła lub recovery tokena zwiększa epokę odpowiedniego wrappera, ale zachowuje `data_epoch` i nie unieważnia ciphertextów. Tylko `CompromiseRotation` tworzy nowy DEK, zwiększa `data_epoch` i reencryptuje wszystkie chunki.

### Poziomy weryfikacji

| Poziom | Dostępny stan | Potwierdza | Nie potwierdza |
| --- | --- | --- | --- |
| Strukturalny | `Locked`, `Open`, `Corrupted`, `Unavailable` | Magic, wersje, długości, referencje, duplicate fields, kompletny snapshot i wymagane pliki | AES-GCM tagów chunków ani wrapperów; nie jest dowodem odporności na celową modyfikację |
| Kryptograficzny | Wyłącznie `Open` lub operacja jawnie przyjmująca hasło/token | Wszystkie wrappery używane w operacji, tagi manifestu i każdego wymaganego chunku | Użyteczności starego backupu po rotacji |

Backup i restore publikują poziom użytej kontroli. Twierdzenie „backup zweryfikowany kryptograficznie” wymaga `Open` albo jawnego podania poprawnego sekretu do kontroli. Backup utworzony w `Locked` może być opisany tylko jako kompletny i zweryfikowany strukturalnie; przed użyciem jego zawartości musi przejść kontrolę kryptograficzną.

### Kompatybilność i rollback

- `format_major` większy niż wspierany: `Unavailable`, brak mutacji i jednoznaczny komunikat „format requires a newer Atlasum”.
- Nieobsługiwany `suite_id`: `Unavailable`, bez fallbacku.
- Mniejszy `format_minor`: reader V1 może go odczytać tylko, gdy pole minor znajduje się w jawnie wspieranym zakresie.
- Większy `format_minor`: odrzucenie, jeżeli bezpieczna obsługa nie jest udowodniona; nie wolno zgadywać nowych pól.
- Ostatni trwale zatwierdzony head podaje aktywną generację. Finalna generacja nowo utworzona po crashu, ale niewskazana przez head, jest osierocona i może być bezpiecznie usunięta dopiero po ponownej weryfikacji starego head.
- Jeśli istniejący head ma pełną integralność, ale generacja, na którą wskazuje, nie jest dostępna albo nie pasuje do jego uwierzytelnionego identyfikatora, wynik to `Corrupted`.
- Starszy, kompletny backup z poprawnym historycznym tokenem pozostaje artefaktem historycznym. System nie może wykryć pełnego zastąpienia Vault i lokalnego head kompletnym starszym snapshotem — to jawne ograniczenie.
- Zła wersja nigdy nie jest interpretowana jako inny, starszy format.

## Atomowy zapis i odzyskiwanie po awarii

Każdy mutujący przebieg używa tego samego protokołu:

1. Pobierz wyłączną blokadę Vault.
2. Odczytaj i zweryfikuj head oraz aktywną generację.
3. Zbuduj nową generację pod tymczasową nazwą w tym samym katalogu i filesystemie.
4. Ogranicz rozmiary i liczbę chunków podczas czytania; anulowanie zatrzymuje proces przed commitem.
5. Zapisz kompletnie pliki na nośniku przez API analogiczne do `Flush(flushToDisk: true)`.
6. Wykonaj poziom weryfikacji wymagany przez operację; mutacje z dostępem do DEK wymagają pełnej weryfikacji kryptograficznej, bez użycia danych źródłowych jako dowodu.
7. Atomowo zmień nazwę na finalną `generation-N`.
8. Zapisz trwały stan katalogu.
9. Atomowo zastąp head nową referencją.
10. Ponownie zapisz trwały stan katalogu i zweryfikuj odczyt wskazanej generacji.
11. Dopiero wtedy zgłoś sukces.
12. Zwolnij blokadę i usuń wyłącznie osierocone tempy o potwierdzonej, unikalnej nazwie.

### Awaria w każdym punkcie

| Punkt awarii | Oczekiwany wynik przy następnym starcie |
| --- | --- |
| Przed finalną nazwą generacji | Stary head używalny; temp nie jest używane |
| Po nazwie, przed head | Stary head używalny; nowa generacja jest osierocona i niewybierana |
| Podczas atomowej aktualizacji head | Albo stary, albo nowy kompletny head; brak parsowania częściowej referencji |
| Po head, przed flush katalogu | Restart wybiera stary lub nowy kompletny head; nowy stan wymagający potwierdzenia jest weryfikowany |
| Po sukcesie, przy sprzątaniu temp | Aktywna generacja ma priorytet; temp nie wpływa na dostępność |
| Podczas rotacji/Recover | Tylko cała nowa generacja może stać się aktywna; sekrety z obu stron nie łączą się w mieszanym envelope |
| Podczas Backup/Restore | Publikacja wyłącznie po zadeklarowanym poziomie weryfikacji; istniejący Vault pozostaje nienaruszony do atomowego zastąpienia |

Nie wykonuje się automatycznego rollbacku po wykryciu `Corrupted`. Użytkownik wybiera poprawny backup, a V4 tworzy i weryfikuje nową aktywną kopię.

## Maszyna stanów

```mermaid
stateDiagram-v2
  [*] --> Closed
  Closed --> Locked: Select / Create completed
  Closed --> Unavailable: storage/provider unsupported
  Locked --> Open: correct password
  Locked --> Locked: wrong secret
  Locked --> Corrupted: integrity failure
  Locked --> Unavailable: permission/provider failure
  Open --> Locked: Lock / host shutdown
  Open --> Corrupted: post-open integrity failure
  Open --> Unavailable: storage/provider failure
  Unavailable --> Closed: user closes selection
  Unavailable --> Locked: environment repaired and integrity rechecked
  Corrupted --> Locked: only explicit restore from verified backup
  Corrupted --> Closed: close without mutation
```

| Stan | Dozwolone operacje | Sekrety w pamięci | Persistent mutation |
| --- | --- | --- | --- |
| `Closed` | Select, Create, close, status | Brak | Tylko Create po utworzeniu poprawnego Vault |
| `Locked` | Open hasłem, Recover tokenem, Verify, Backup, status, close | Hasło lub token tylko podczas pojedynczej, jawnej operacji | Backup nie zmienia Vault |
| `Open` | Read, Write, Rotate, Lock, Verify, Backup | DEK do czasu Lock lub końca procesu | Tylko jawne Write/Rotate/Recover przez commit protocol |
| `Corrupted` | Status, Verify jako diagnostyka bez naprawy, Close, jawny Restore | Brak | Tylko Restore potwierdzone przez użytkownika |
| `Unavailable` | Status, retry, Close | Brak | Brak |

Mapowanie błędów:

- błąd parsera, schematu, długości albo odwołania -> `Corrupted`, wynik `IntegrityFailed`;
- błąd tagu pojedynczego wrappera przy `Open` albo `Recover` -> `Locked`, ogólny wynik `CredentialOrWrapperRejected`; bez dodatkowego dowodu AES-GCM nie rozróżnia błędnego sekretu od manipulacji wrappera;
- błąd digesta wrapper blob, `wrapper_catalog_tag`, manifestu lub chunku po poprawnym odzyskaniu DEK -> `Corrupted`, wynik `IntegrityFailed`;
- nieobsługiwana przyszła wersja/provider -> `Unavailable`, wynik `Unsupported`;
- brak pliku, storage albo prawa -> `Unavailable`, wynik `StorageUnavailable`;
- błąd samego procesu lub anulowania -> stan operacyjny powraca do ostatniego potwierdzonego stanu, bez cichego fallbacku.

UI użytkownika może rozróżniać błąd parsera/struktury od kolejnego wpisania sekretu. Nie może przedstawiać `CredentialOrWrapperRejected` jako pewności, że hasło jest złe albo wrapper uszkodzony. Szczegóły techniczne, wartości parsera, ścieżki i błędy kryptograficzne nie trafiają do logów.

## Bezpieczne zarządzanie sekretem w procesie

V4:

- nie przekazuje hasła, tokena ani DEK poza `Atlasum.Vault`;
- ogranicza czas przechowywania jawnego sekretu do operacji KDF;
- kasuje tablice bajtów w `finally` w oparciu o mechanizmy .NET `CryptographicOperations.ZeroMemory`;
- przechowuje DEK tylko na czas `Open`;
- zamyka strumienie przy `Lock`, anulowaniu i zamknięciu hosta;
- nie serializuje sekretów ani diagnostyki uwierzytelnienia;
- nie zapisuje unencrypted tempów, crash snapshotów ani thumbnaili Vault;
- egzekwuje policy hasła zdefiniowaną w profilu i ogranicza wielkość hasła/tokena wejściowego oraz payloadu przed KDF/alokacją;
- nie twierdzi, że managed memory jest kryptograficznie wyzerowana gwarantowanie; udowodnienie zerowania kopii runtime/OS nie jest w kryterium V4.

## Syntetyczna macierz testów V4

Poniższy zestaw jest obowiązkiem V4 wynikającym z V3. Każdy test używa wyłącznie generowanych danych i nie zawiera prawdziwych ścieżek, notatek, kluczy ani treści użytkownika.

| ID | Scenariusz | Oczekiwany wynik |
| --- | --- | --- |
| S1 | Create z trzema syntetycznymi obiektami, restart, Open hasłem | Obiekty i manifest identyczne; brak utraty generacji |
| S2 | Utrata hasła, poprawny recovery token | Nowe hasło i token; epoki obu wrapperów zwiększone, `data_epoch` zachowany; stara generacja niedostępna jako aktywna |
| S3 | Złe hasło i zły token | `Locked`, `CredentialOrWrapperRejected`, brak mutacji i brak fałszywego rozróżnienia po tagu wrappera |
| S4 | Brak hasła i tokena | Jawne `UnrecoverableWithoutCredential`, bez backdoora |
| S5 | Bitflip envelope, wrapper catalog, manifestu, wrappera i każdego rodzaju chunku | Błąd parsera/struktury -> `Corrupted`; błąd użytego wrappera przed odzyskaniem DEK -> `CredentialOrWrapperRejected`; błąd digestu nieaktywnego wrappera, tagu katalogu lub chunku po odzyskaniu DEK -> `Corrupted` |
| S6 | Truncation, duplikat pola, nieznane krytyczne pole, zbyt duża długość | Fail przed nieograniczoną alokacją |
| S7 | Substitucja chunku, wrappera i metadanych z innego Vault/generacji | AEAD/AAD odrzuca |
| S8 | Podmiana head lub generacji bez zgodnej drugiej strony | `Corrupted`, brak wyboru niespójnego stanu; pełne zastąpienie całego snapshotu pozostaje udokumentowanym ograniczeniem |
| S9 | Otwieranie future major/minor/suite | `Unavailable`, brak fallbacku i mutacji |
| S10 | Kill awarii przed i po każdym kroku commit | Stara albo nowa kompletna generacja, zgodnie z tabelą atomowości |
| S11 | Kill podczas Create, ChangePassword, RotateRecovery i CompromiseRotation | Brak aktywnego mieszanego envelope |
| S12 | Kill podczas Backup i Restore | Backup nigdy niepublikowany częściowo; stary Vault zachowany do commit |
| S13 | Dwa procesy lub dwa hosty | Drugi writer jawnie odrzucony; brak współbieżnej zmiany |
| S14 | Odmowa dostępu i niedostępny storage/provider | `Unavailable`, poprawny status i brak uszkodzenia |
| S15 | Reparse point/symlink/path traversal w katalogu Vault | Odrzucenie bez zapisu poza root |
| S16 | Skradziony stary token po RotateRecovery | Nie otwiera nowej aktywnej generacji; nadal może otworzyć zachowany stary backup |
| S17 | Zmienione/wyczerpane losowanie nonce | Brak reuse nonce; operacja odrzucana fail-closed |
| S18 | Restart ze stanu `Open` | Nowy proces wraca do `Locked` |
| S19 | `Lock`, wyjątek, anulowanie i shutdown | Sekrety usunięte z jawnych struktur; otwarte strumienie zamknięte |
| S20 | Logi, stderr, temp, crash artifacts i error messages | Brak hasła, tokena, DEK, nazw wrażliwych i plaintextowych fragmentów |
| S21 | Test cross-platform: Windows, Linux/Console, Android | Build, KDF, chunk encryption, restart i lock na każdym wspieranym hoście |
| S22 | Duży syntetyczny plik i anulowanie | Limit pamięci, streaming, brak częściowego success |

Do S1-S22 dochodzą testy interoperacyjne wrapperów: `Write -> restart -> Open hasłem -> Recover tokenem`, `ChangePassword -> restart -> Recover`, `RotateRecovery -> restart -> Open hasłem`, `CompromiseRotation -> nowy token -> restart`, podmiana pełnego nieaktywnego wrapper blob przy zachowaniu deskryptora oraz rollback tylko jednej wersji wrappera przy tagu katalogu z bieżącej generacji. Każdy wariant musi zakończyć się dokładnym stanem zdefiniowanym powyżej.

Kryterium każdego testu: jawny status, brak nadpisania ostatniej poprawnej generacji, brak secrets w artefaktach i dowód uruchomienia na docelowej platformie. Sam build nie zalicza testu runtime.

## Review V3

Niezależny reviewer musi sprawdzić:

- model T1-T12 i granice gwarancji,
- semantykę recovery i stare backupy,
- key lifecycle i rozróżnienie rewrap/reencrypt,
- uwierzytelnienie całego envelope,
- anti-rollback i jawne ograniczenie pełnego snapshotu,
- protokół atomowego commit dla każdej operacji,
- wybór i aktualizację `BouncyCastle.Cryptography 2.7.0`,
- wsparcie platform i brak fallbacku,
- maszynę stanów oraz mapowanie błędów,
- S1-S22 i brak prawdziwych danych.

Bramka V3 nie przechodzi, jeżeli pozostaje otwarte ustalenie o poziomie `HIGH` lub `CRITICAL`, nieznana semantyka odzyskiwania albo niewypełniony test platformy wymagany przez V4. Pozostałe uwagi `MEDIUM` muszą być jawnie zaakceptowane, przypisane do V4 albo zamknięte.

Wynik niezależnego review z 2026-12-23: **PASS**. Zamknięto wszystkie ustalenia projektowe dotyczące modelu atakującego, recovery tokena, epok i rotacji wrapperów, pełnego commitmentu wrapper blobs, poziomów weryfikacji, atomowości, stanów i testów. Nie ma otwartych ustaleń `HIGH` ani `CRITICAL`.

Jawnie zaakceptowane ograniczenia przekazywane do V4/V5:

- pełny rollback urządzenia wraz z lokalnym head i starszym snapshotem nie jest wykrywalny bez zewnętrznego monotonic anchor;
- backup/restore w stanie `Locked` daje pewność strukturalną, a pełną kryptograficzną wymaga sekretu;
- testy runtime i macierz platform S1-S22 należą do implementacji V4;
- ochrony przed odczytem pamięci otwartego procesu i gwarantowanego wyzerowania managed memory nie ma w tym modelu.

## Kryterium przejścia V3 -> V4

| Kryterium | Stan projektu V3 |
| --- | --- |
| Udokumentowany model zagrożeń i ścieżki awarii | Zaprojektowany w T1-T12 |
| Świadoma semantyka utraty hasła/klucza/tokena | Recovery token 256-bitowy, jawny brak odzyskania bez obu sekretów |
| Format i biblioteka mają wersję | BouncyCastle `2.7.0`, format V1, `suite_id` i profile KDF |
| Authenticated envelope i anti-rollback | Zdefiniowane wraz z jawnym ograniczeniem pełnego snapshotu |
| Atomic create/write/rotate/recover/backup/restore | Zdefiniowany wspólny protokół commit |
| Syntetyczne testy graniczne | Macierz S1-S22 |
| Niezależny przegląd projektu | PASS 2026-12-23; brak otwartych `CRITICAL`/`HIGH` |

V3 jest zakończone. V4 może wykonać spike wyłącznie na danych syntetycznych i dokładnie według tych decyzji.
