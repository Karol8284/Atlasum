# Vault V2 - granica produktu i kryterium przejścia

> **Status z 2026-12-30: granica obowiązuje, wyniki walidacji są historyczne.** Nowsze wyniki zawiera [audyt](../architecture/AUDIT_2026-12-30.md).

## Cel

Ta bramka stabilizuje podstawowy Atlasum przed rozpoczęciem projektowania Vault V3. Nie tworzy modułu `Atlasum.Vault`, nie zapisuje zaszyfrowanych danych, nie wybiera algorytmu i nie definiuje lifecycle'u klucza.

## Właściciele danych

| Obszar | Właściciel | Stan w V2 |
| --- | --- | --- |
| Sesje skanów, pliki, błędy | `Atlasum.Core` i `Atlasum.Infrastructure.Persistence` | Zaimplementowane w SQLite |
| Kategorie, tagi, notatki, relacje, zapisane widoki | `Atlasum.Core.Catalog` i repozytorium SQLite | Zaimplementowane |
| Profile skanowania | `Atlasum.Core.ScanProfiles` i repozytorium SQLite | Zaimplementowane |
| Plany operacji i dziennik | `Atlasum.Core.Operations` i repozytorium SQLite | Zaimplementowane |
| Backup i odzyskiwanie bazy katalogu | `SqliteDatabaseMaintenanceService` | Zaimplementowane, tylko lokalna baza Atlasum |
| Hasła, klucze, tokeny odzyskiwania i zaszyfrowana zawartość | Przyszły `Atlasum.Vault` | Nie istnieją w V2 i nie należą do podstawowego Atlasum |

Podstawowy Atlasum nie otrzymuje materiału hasła ani klucza Vault. `Application`, `Presentation`, Web i MAUI nie mogą przyjmować wartości hasła, klucza ani tokenu odzyskiwania. W V5 ewentualna integracja może zwrócić wyłącznie kontrolowany zakres odblokowanej zawartości, a kryptografia pozostanie w `Atlasum.Vault`.

## Kierunek odzyskiwania

V2 rozpoznaje dwa niezależne rodzaje odzyskiwania:

1. **Katalog Atlasum:** backup całej lokalnej bazy SQLite obejmującej historie skanów, katalog, widoki, profile i plany.
2. **Przyszły Vault:** osobny backup i osobna semantyka odzyskiwania. Nie są definiowane ani implementowane w V2.

Backup bazy katalogu:

```text
atlasum [--database <active-db>] database backup <output-db>
atlasum database verify <backup-db>
atlasum [--database <active-db>] database restore <backup-db> --confirm
```

Przed odzyskaniem należy zamknąć wszystkie hosty Atlasum używające aktywnej bazy. Przywracanie:

- odrzuca brakujący, uszkodzony, obcy albo niezgodny wersją plik SQLite,
- przy otwarciu bazy schematu 1 tworzy kopię `*.before-schema-1-*.db`, wykonuje
  migrację do schematu 2 w transakcji i zapisuje dowód migracji w
  `schema_migrations`,
- równoległe hosty są serializowane przez `.schema-migration.lock`, aby powstała
  dokładnie jedna kopia i jedna migracja,
- przed weryfikacją i kopią migracja rezerwuje zapis SQLite do końca transakcji;
  kopia jest weryfikowana w pliku tymczasowym i publikowana bez nadpisywania,
- wymaga pełnego minimalnego schematu Atlasum,
- dla poprawnej bazy używa natywnego mechanizmu SQLite backup, który respektuje zapis i sidecary SQLite,
- przy fizycznie uszkodzonej bazie najpierw tworzy i weryfikuje tymczasową kopię oraz wymaga braku sidecarów `-wal`, `-shm` i `-journal`,
- atomowo zastępuje uszkodzoną bazę dopiero po przygotowaniu pełnej, zweryfikowanej kopii,
- nie modyfikuje plików objętych skanowaniem.

Backup katalogu nie jest szyfrowany i nie należy go traktować jako backup Vault. Sposób zabezpieczenia kopii katalogu zależy od polityki przechowywania lokalnego urządzenia; V2 nie przesądza tej polityki.

## Granica kontraktu

W V2 nie istnieje jeszcze kontrakt uruchomieniowy między Atlasum a Vault. Dozwolona jest wyłącznie zależność dokumentacyjna: przyszły moduł musi pozostawać opcjonalny, a podstawowy katalog musi działać bez niego.

Zakazane przejścia do V3:

- dodanie projektu `Atlasum.Vault`,
- hasła, klucze lub tokeny w komendach, DTO, komponentach albo logach,
- wybór kryptografii,
- zapisywanie rzeczywistych, wrażliwych danych w testach,
- powiązanie tabel katalogowych z formatem Vault.

## Smoke testy hostów wymagane do zamknięcia V2

Każdy wynik należy zapisać z datą, systemem, wersją builda, wykonywanym scenariuszem i statusem `PASS`, `FAIL`, `BLOCKED` albo `NOT RUN`.

### Web

1. Uruchomić lokalny Web i potwierdzić `/health`.
2. Wskazać folder syntetyczny z minimum trzema plikami.
3. Wykonać read-only skan, porównać rozmiary i ostatnie modyfikacje plików przed i po.
4. Odszukać plik, zapisać i ponownie zastosować widok.
5. Porównać dwie ukończone sesje.
6. Utworzyć, zweryfikować i odtworzyć backup bazy w osobnej lokalizacji.
7. Uruchomić ponownie Web i potwierdzić odtworzenie katalogu.

### Windows MAUI

1. Wybrać folder natywnym pickerem.
2. Powtórzyć scenariusz Web od skanu do przywrócenia katalogu.
3. Potwierdzić zrozumiały wynik dla odmowy dostępu i niedostępnego folderu.
4. Potwierdzić brak modyfikacji plików podczas skanów read-only.

### Android MAUI

1. Wybrać folder przez Storage Access Framework.
2. Potwierdzić, że skan korzysta z prywatnego snapshotu, a nie udaje dostępu do dowolnego folderu.
3. Zamknąć aplikację i ponownie użyć persisted read grant.
4. Po usunięciu lub odwołaniu uprawnienia potwierdzić wynik `ExpiredAccess`.
5. Powtórzyć wyszukiwanie, zapisany widok, porównanie i odzyskiwanie katalogu.
6. Potwierdzić brak modyfikacji oryginalnych plików w document tree.

## Dowody automatyczne V2

Automatyczne testy obejmują zapis i ponowne odtworzenie widoków, porównanie sesji, integralność backupu, odtworzenie historii i katalogu oraz odrzucenie uszkodzonego backupu na aktualnie testowanym hoście Linux/.NET. Przenośność Windows i Android wymaga osobnych testów na tych hostach; ręczne testy pozostają osobnym warunkiem zamknięcia bramki i nie mogą zostać zastąpione samym buildem.

## Raport walidacji release V2

Najnowsza walidacja automatyczna: 2026-12-24 na Ubuntu 24.04, .NET SDK 11.0.101, dla projektów `net10.0`. Status builda nie jest dowodem uruchomienia hosta MAUI ani testu platformowego.

| Obszar | Status | Dowód |
| --- | --- | --- |
| Testy Core | PASS | Uruchomiono ponownie 2026-12-24: `DOTNET_ROLL_FORWARD=Major dotnet test tests/Atlasum.Core.Tests/Atlasum.Core.Tests.csproj -c Release --nologo` — 22/22 |
| Testy integracyjne | PASS | Uruchomiono ponownie 2026-12-24: `DOTNET_ROLL_FORWARD=Major dotnet test tests/Atlasum.IntegrationTests/Atlasum.IntegrationTests.csproj -c Release --nologo` — 64/64 |
| Testy Vault | PASS | `DOTNET_ROLL_FORWARD=Major dotnet test tests/Atlasum.Vault.Tests/Atlasum.Vault.Tests.csproj -c Release --nologo` — 14/14 |
| Testy SecureSync | PASS | `DOTNET_ROLL_FORWARD=Major dotnet test tests/Atlasum.SecureSync.Tests/Atlasum.SecureSync.Tests.csproj -c Release --nologo` — 15/15 |
| Pełna regresja .NET | PASS | Łącznie 115/115 testów na Linuxie; wynik nie zastępuje runtime Windows/Android |
| Build Web i Console | PASS | Uruchomiono ponownie 2026-12-24: `dotnet build src/Atlasum.Web/Atlasum.Web.csproj -c Release --nologo` oraz analogiczny build Console — 0 błędów i ostrzeżeń |
| Publish Web i Console | PASS | `dotnet publish src/Atlasum.Web/Atlasum.Web.csproj -c Release -r linux-x64 --self-contained false -o /tmp/atlasum-v2-publish-20261223/web --nologo` oraz `dotnet publish src/Atlasum.Console/Atlasum.Console.csproj -c Release -r linux-x64 --self-contained false -o /tmp/atlasum-v2-publish-20261223/console --nologo` — archiwa utworzono lokalnie; nie opublikowano ich jako GitHub Release |
| Web health po publish | PASS | Uruchomiono `DOTNET_ROLL_FORWARD=Major dotnet /tmp/atlasum-v2-publish-20261223/web/Atlasum.Web.dll --urls http://127.0.0.1:5088`; `curl http://127.0.0.1:5278/health` zwrócił HTTP 200 i `Healthy` |
| Audyt NuGet runtime | PASS | `dotnet list ... package --vulnerable --include-transitive` dla Infrastructure, Presentation, Console i Web — brak podatnych pakietów |
| Web read-only scan i UI | PASS | W lokalnym hoście wykonano dwa skany syntetycznego folderu: 3, a następnie 4 pliki; porównanie wykazało `delta.txt` |
| Web katalog i widoki | PASS | Zapisano kategorię, tag i notatkę, wyszukano rekord, zapisano i ponownie uruchomiono widok `Release V2` |
| Web niezmienność skanu | PASS | `diff` manifestów `path|size|mtime` przed i po pierwszym skanie nie wykazał różnic |
| Web backup/recovery | PASS | Utworzono i zweryfikowano backup, uszkodzono aktywną kopię, wykonano `database restore --confirm`; po restarcie zachowały się dwie sesje, widok i adnotacje, a `/health` zwrócił `Healthy` |
| Full solution | BLOCKED | Linux nie może wykonać Windows XAML compiler; `dotnet build Atlasum.slnx --nologo` przechodzi do targetu Windows i kończy się `NETSDK1100` bez `EnableWindowsTargeting` |
| Windows MAUI | BLOCKED | Próba 2026-12-24: `DOTNET_ROLL_FORWARD=Major dotnet build src/Atlasum.Maui/Atlasum.Maui.csproj -f net10.0-windows10.0.19041.0 -c Release -p:EnableWindowsTargeting=true --nologo` kończy się `Exec format error` dla Windows `XamlCompiler.exe`; brak hosta Windows. Windows smoke test: NOT RUN |
| Android MAUI | BLOCKED | Próba 2026-12-24: `DOTNET_ROLL_FORWARD=Major dotnet build src/Atlasum.Maui/Atlasum.Maui.csproj -f net10.0-android -c Release -p:EnableWindowsTargeting=true -p:TargetFrameworks=net10.0-android --nologo` kończy się `XA5300` — brak Android SDK. Nazwy `aka.ms`, `dl.google.com` i `developer.android.com` nadal nie rozwiązują się przez DNS; brak `adb`, emulatora i urządzenia. Android smoke test: NOT RUN |
| GitHub Actions release validation | BLOCKED | Workflow dispatch z 2026-12-24 utworzył run `51634091623`, ale runner nie wystartował: GitHub zgłosił nieudaną płatność albo niewystarczający Actions spending limit. Czerwony wynik nie oznacza błędu kodu ani zakończenia testów |
| Granica V2 | PASS | V2 wprowadza wieloplatformowy provider SQLite, schemat/migrację i recovery; projekty Vault/SecureSync oraz ich kryptografia zostały później dodane w oddzielnych, jawnie oznaczonych bramkach V3-V6 |

Na podstawie tego raportu V2 jest przygotowane do release technicznego Web/CLI, ale bramka produktu pozostaje otwarta. Można ją zamknąć dopiero po smoke testach Windows i Android na właściwych hostach.
