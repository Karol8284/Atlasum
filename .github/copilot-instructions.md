# Copilot Instructions — Atlasum

## 1. Zakres i stack projektu
Atlasum to aplikacja local-first do inwentaryzacji, analizy i bezpiecznego porządkowania dużych zbiorów plików.

- **Stack:** C# / .NET 10, ASP.NET Core (Blazor / Razor Pages), Razor Class Library (`Atlasum.Presentation`), MAUI Blazor Hybrid (`Atlasum.Maui` — Windows/Android), SQLite (`Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlite3`), `BouncyCastle.Cryptography` (`Atlasum.Vault`, `Atlasum.SecureSync`), Docker.
- **Nie zakładaj** Reacta, TypeScripta, PostgreSQL ani publicznego REST API — te technologie nie należą do tego repozytorium.
- **Architektura:** modułowy monolit (`Core` → `Application` → `Infrastructure` + izolowane adaptery `Infrastructure.Vault`, `Infrastructure.GoogleDrive`, `Infrastructure.OneDrive`, `Infrastructure.AzureBlob`, `Infrastructure.S3` → `Presentation` → hosty `Web`, `Console`, `Maui`).

## 2. Priorytety (P0 > P1 > P2)

### P0 — Zasady bezwzględne
- **Bezpieczeństwo danych:** skanowanie jest wyłącznie read-only; każda zmiana na plikach wymaga jawnego planu operacji, walidacji i potwierdzenia użytkownika.
- **Granica `Vault` i `SecureSync`:** `Atlasum.Application` i `Atlasum.Presentation` nie mogą przyjmować haseł, kluczy, recovery tokenów ani fizycznych ścieżek Vault.
- **SQLite na Windowsie:** wszystkie bezpośrednie połączenia `SqliteConnection` (również w testach!) muszą używać `Pooling=False`, aby unikać `IOException` przy usuwaniu plików `.db`.
- **Docker / sieć:** `Atlasum.Web` domyślnie nasłuchuje wyłącznie na `localhost` (`Atlasum:Web:BindAnyInterface=false`). W Dockerze publikuj port wyłącznie na `127.0.0.1:5278:5278`.
- **Sekrety:** nigdy nie zapisuj sekretów, tokenów ani danych wrażliwych w repozytorium; używaj User Secrets lub zmiennych środowiskowych.
- **Git:** nie wykonuj `commit`, `push`, zmiany/tworzenia branchy, `merge`, `rebase`, `reset`, `stash` ani tagów bez wyraźnej prośby użytkownika.
- **Walidacja:** przed zakończeniem zadania uruchom adekwatny build i testy. Nie myl buildu Linux/Docker z dowodem runtime na Windows/Android MAUI.

### P1 — Jakość i konfiguracja
- **CPM:** wersje paczek NuGet są zarządzane centralnie w `Directory.Packages.props` — nie dodawaj atrybutu `Version="..."` w plikach `.csproj`.
- **Minimalny zakres:** wprowadzaj najmniejsze spójne zmiany bez zbędnych abstrakcji i nowych zależności bez uzasadnienia.
- **Rozdzielaj fakty od założeń:** raportuj dokładne komendy i wyniki (`PASS` / `FAIL` / `BLOCKED` / `NOT RUN` / `NI / not evaluated`).

### P2 — Styl pracy i dokumentacja
- Język odpowiedzi: polski (nazwy techniczne, identyfikatory i komentarze XML `///` w kodzie: angielski).
- Przy złożonych zmianach wyjaśniaj granice odpowiedzialności, ryzyka, failure paths i test rozstrzygający.
- Istotne decyzje architektoniczne zapisuj w `docs/adr/` zgodnie z szablonem w `docs/adr/README.md`.
