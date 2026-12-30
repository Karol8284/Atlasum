# Atlasum — roadmapa utwardzenia inżynieryjnego i gotowości wykonawczej

> **Dokument archiwalny od 2026-12-30.** Większość etapów wykonano: CI, CPM i testy Web istnieją. Skrypt bramki Windows nie działa ([F-25](../architecture/AUDIT_2026-12-30.md)). Naprawia go zadanie 8 z [EXECUTOR_SESSION_30H.md](../prompts/EXECUTOR_SESSION_30H.md).

## 1. Status i relacja do pozostałych dokumentów

- **Status:** `READY FOR EXECUTION` (utworzono `2026-12-29`).
- **Docelowa linia wersji:** etapy `E1`–`E5` stanowią tor **`V7`**. Bieżący release **`v6.0.0`** (Wariant A: hosty `Web`, `Console`, `MAUI` z `Atlasum.SecureSync` nadal jako *design preview*) jest przygotowywany przez `Dockerfile`, poprawkę [release.yml](../../.github/workflows/release.yml) i porządek w [README.md](../../README.md).
- **Rola dokumentu:** lista konkretnych, niezależnych etapów technicznych do wykonania przed wejściem w kolejne duże funkcje produktowe (Media Vault / Cloud Storage).
- **Relacja do istniejących planów:** nie zastępuje [PROJECT_ROADMAP.md](PROJECT_ROADMAP.md), [ATLASUM_DEVELOPMENT_PLAN.md](ATLASUM_DEVELOPMENT_PLAN.md) ani [MEDIA_VAULT_CLOUD_ROADMAP.md](MEDIA_VAULT_CLOUD_ROADMAP.md). Domyka luki w CI, konfiguracji .NET, testach hosta Web, dokumentacji i bramce Windows.
- **Zasada wykonania:** realizować po jednym etapie naraz, w małych odwracalnych krokach, z walidacją przed przejściem do kolejnego etapu. Operacje Git wykonuje wyłącznie użytkownik.

```mermaid
flowchart LR
    E0["E0: Bramka Windows V2<br/>i baseline testów"] --> E1["E1: CI na PR / push"]
    E1 --> E2["E2: Centralna konfiguracja .NET<br/>(props, CPM, editorconfig)"]
    E2 --> E3["E3: Dokumentacja, instrukcje AI<br/>i pliki repo (SECURITY/ADR)"]
    E3 --> E4["E4: Testy hosta Web<br/>i porządek w DI"]
    E4 --> M0["Kolejny etap produktowy:<br/>Media Vault M0 -> M1"]
```

---

## 2. Etapy do wykonania

### Etap E0 — Domknięcie bramki Windows (`V2`) i baseline na maszynie lokalnej

**Cel:** uzyskać twardy, powtarzalny dowód działania builda, testów i natywnego hosta Windows zamiast otwartego statusu `BLOCKED / NOT RUN`.

**Zakres:**
- uruchomić [validate-windows-gate.ps1](../../scripts/validate-windows-gate.ps1) na natywnym środowisku Windows,
- sprawdzić wynik wszystkich kroków z wygenerowanego `windows-validation-report.json` (`Core`, `Integration`, `Vault`, `SecureSync`, `Web/Console` Release, `MAUI Windows`, pack + consumer smoke `Vault` i `SecureSync`),
- uruchomić natywne okno `Atlasum.Maui` na Windows i wykonać ręczny smoke test podstawowego scenariusza (start aplikacji, dashboard, wybór folderu, read-only skan),
- zapisać wyniki i dowody (wersja `.NET SDK`, build Windows, wersja workloadu MAUI, SHA-256 pakietów) w [VAULT_V2_BOUNDARY.md](../security/VAULT_V2_BOUNDARY.md).

**Komendy weryfikacyjne:**
```powershell
dotnet --version
pwsh -NoProfile -File .\scripts\validate-windows-gate.ps1
```

**Kryterium zakończenia (DoD):**
- raport z `validate-windows-gate.ps1` ma status `PASS` (albo jawnie udokumentowane blokery środowiskowe),
- ręczny smoke test `Atlasum.Maui` na Windows jest wykonany i opisany w [VAULT_V2_BOUNDARY.md](../security/VAULT_V2_BOUNDARY.md),
- status Androida pozostaje jawnie oznaczony jako `NOT RUN` / `BLOCKED`, dopóki nie zostanie wykonany na emulatorze lub urządzeniu.

**Poza zakresem:** konfiguracja Android SDK / emulatora (chyba że środowisko jest już dostępne lokalnie).

---

### Etap E1 — Automatyzacja CI dla `push` i `pull_request`

**Cel:** wyłapywać regresje, błędy kompilacji i podatności paczek automatycznie przy każdej zmianie, a nie dopiero przy tagowaniu release'u w [release.yml](../../.github/workflows/release.yml).

**Zakres:**
- dodać `.github/workflows/ci.yml` wyzwalany na `push` do `main` oraz `pull_request` do `main`,
- uruchamiać w nim:
  - `dotnet test` w `Release` dla wszystkich 4 projektów testowych (`Core.Tests`, `IntegrationTests`, `Vault.Tests`, `SecureSync.Tests`),
  - `dotnet build -c Release` dla `Atlasum.Web` i `Atlasum.Console`,
  - audyt podatności zależności (`dotnet list ... package --vulnerable --include-transitive`) dla całego solution lub kluczowych projektów (`Web`, `Console`, `Vault`, `SecureSync`, `Infrastructure`, `Infrastructure.GoogleDrive`),
- ustawić `concurrency` (anulowanie nieaktualnych przebiegów dla tego samego PR) i jawne minimalne `permissions: contents: read`.

**Pliki dotknięte:**
- nowy plik: `.github/workflows/ci.yml`.

**Kryterium zakończenia (DoD):**
- workflow przechodzi lokalną walidację składni YAML oraz zielony przebieg na GitHub Actions po wysłaniu gałęzi/PR przez użytkownika,
- nie modyfikuje ani nie dubluje logiki publikacji z [release.yml](../../.github/workflows/release.yml).

**Ryzyka:** pełny build `Atlasum.Maui` w każdym PR wydłuża czas CI i zużycie minut Windows runnera — lepiej pozostawić go w `release.yml` lub jako opcjonalny job na żądanie / harmonogram.

---

### Etap E2 — Centralna konfiguracja .NET i higiena builda

**Cel:** usunąć duplikację ustawień i wersji paczek między 15 plikami `.csproj` oraz ujednolicić analizę statyczną.

**Zakres:**
- dodać `global.json` przypinający linię SDK `10.0.x` (z `rollForward: latestFeature` lub `latestMinor` dopasowanym do środowiska),
- dodać `Directory.Build.props` w katalogu głównym ze wspólnymi właściwościami:
  - `Nullable=enable`,
  - `ImplicitUsings=enable`,
  - `AnalysisLevel=latest-recommended`,
  - `EnforceCodeStyleInBuild=true` (ostrożnie, bez generowania masowej refaktoryzacji),
- dodać `Directory.Packages.props` (Central Package Management: `ManagePackageVersionsCentrally=true`) i przenieść wersje paczek z `.csproj` do jednego miejsca (m.in. `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`, `coverlet.collector`, `BouncyCastle.Cryptography`, `Microsoft.Data.Sqlite.Core`, `SQLitePCLRaw.bundle_e_sqlite3`, `Google.Apis.Drive.v3`, paczki MAUI/Razor),
- dodać `.editorconfig` spójny z oficjalnymi konwencjami C#/.NET (wcięcia, końce linii, nazewnictwo pól `_camelCase`, `PascalCase`, reguły nullability).

**Pliki dotknięte:**
- nowe: `global.json`, `Directory.Build.props`, `Directory.Packages.props`, `.editorconfig`,
- zmodyfikowane: pliki `.csproj` w `src/` i `tests/` (usunięcie atrybutów `Version="..."` po włączeniu CPM oraz redundantnych właściwości przeniesionych do `Directory.Build.props`).

**Komendy weryfikacyjne:**
```powershell
dotnet restore Atlasum.slnx
dotnet build src/Atlasum.Web/Atlasum.Web.csproj -c Release
dotnet build src/Atlasum.Console/Atlasum.Console.csproj -c Release
dotnet test tests/Atlasum.Core.Tests/Atlasum.Core.Tests.csproj -c Release
dotnet test tests/Atlasum.IntegrationTests/Atlasum.IntegrationTests.csproj -c Release
dotnet test tests/Atlasum.Vault.Tests/Atlasum.Vault.Tests.csproj -c Release
dotnet test tests/Atlasum.SecureSync.Tests/Atlasum.SecureSync.Tests.csproj -c Release
```

**Kryterium zakończenia (DoD):**
- wszystkie projekty budują się i przechodzą testy bez nowych ostrzeżeń,
- żadna wersja paczki NuGet nie jest duplikowana między `.csproj`,
- `Atlasum.Maui` nadal kompiluje się poprawnie z `Directory.Packages.props` (zweryfikować kompatybilność paczek MAUI z CPM).

**Ryzyka:** włączenie `TreatWarningsAsErrors` od razu może zatrzymać build na istniejących ostrzeżeniach — najpierw wyczyścić ostrzeżenia lub włączyć `TreatWarningsAsErrors` dopiero jako osobny krok po sprawdzeniu liczby warningów.

---

### Etap E3 — Spójność dokumentacji, instrukcji AI i plików repozytorium

**Cel:** usunąć sprzeczności między dokumentacją a aktualnym stanem repozytorium oraz uporządkować strukturę decyzji architektonicznych.

**Zakres:**
- zaktualizować [README.md](../../README.md):
  - usunąć sprzeczność między sekcją `Current status` (*"Web/MAUI UI and catalog integration are not implemented"*) a sekcjami `/drive` i `/vaults`,
  - dodać `Atlasum.Infrastructure.GoogleDrive` do tabeli `Hosts` (lub rozdzielić tabelę na `Hosts` i `Modules / Libraries`),
  - zaktualizować tabelę wyników testów po Etapie E0,
- zaktualizować [.github/copilot-instructions.md](../../.github/copilot-instructions.md):
  - zastąpić pozostałości ze startera webowego (`React`, `TypeScript`, `PostgreSQL`) rzeczywistym stackiem Atlasum (`C#/.NET 10`, `Blazor / Razor Class Library`, `MAUI Blazor Hybrid`, `SQLite`, `Vault`),
  - usunąć martwy link `../doc/AI_ASSISTED_DEVELOPMENT_WORKFLOW.md`,
- dodać brakujące pliki repozytorium:
  - `SECURITY.md` (polityka zgłaszania luk i przypomnienie o statusie technical preview dla `Vault`/`SecureSync`),
  - `LICENSE` (po decyzji użytkownika co do typu licencji — np. prywatna / MIT / brak publikacji),
  - `docs/adr/README.md` + szablon krótkiego ADR-a dla przyszłych decyzji, bez przepisywania całej historii [PROJECT_ROADMAP.md](PROJECT_ROADMAP.md).

**Pliki dotknięte:**
- `README.md`,
- `.github/copilot-instructions.md`,
- nowe: `SECURITY.md`, `docs/adr/README.md` (opcjonalnie `LICENSE` po potwierdzeniu użytkownika).

**Kryterium zakończenia (DoD):**
- brak wewnętrznych sprzeczności w `README.md` i brak martwych linków w `.github/copilot-instructions.md`,
- wszystkie projekty z `Atlasum.slnx` są odzwierciedlone w `README.md`.

---

### Etap E4 — Testy hosta Web (`Atlasum.Web.Tests`) i porządkowanie Composition Root

**Cel:** pokryć testami integracyjnymi HTTP zachowanie samego hosta `Atlasum.Web` (endpointy i zabezpieczenia OAuth) oraz uprościć utrzymanie rosnącego `Program.cs`.

**Fakt wyjściowy:** obecne `tests/Atlasum.IntegrationTests` testują usługi `Application`, `Console`, `SQLite`, `GoogleDriveProvider` i `LocalVaultCatalogService`, ale nie testują warstwy HTTP hosta `Atlasum.Web`.

**Zakres:**
- dodać projekt testowy `tests/Atlasum.Web.Tests/Atlasum.Web.Tests.csproj` (z `Microsoft.AspNetCore.Mvc.Testing`) i podpiąć go do `Atlasum.slnx` oraz `ci.yml`,
- napisać skoncentrowane testy zachowania hosta Web:
  - `GET /health` zwraca `200 OK` i `Healthy`,
  - `GET /drive/connect` bez konfiguracji przekierowuje do `/drive?oauth=not-configured` i ustawia `Cache-Control: no-store`,
  - `GET /drive/callback` odrzuca brakujący lub niezgodny parametr `state` / cookie (`/drive?oauth=invalid`), usuwa cookie stanu i ustawia `Cache-Control: no-store`,
  - `GET /drive/callback?error=access_denied` przekierowuje do `/drive?oauth=denied`,
- wydzielić z [Program.cs](../../src/Atlasum.Web/Program.cs) czytelne metody rozszerzające DI w `src/Atlasum.Web/DependencyInjection/` (lub per obszar: `Persistence`, `Scanning`, `GoogleDrive`, `Vault`), bez zmiany zachowania runtime ani dokładania zbędnych abstrakcji.

**Pliki dotknięte:**
- nowy projekt: `tests/Atlasum.Web.Tests/`,
- zmodyfikowane: `Atlasum.slnx`, `.github/workflows/ci.yml`, `src/Atlasum.Web/Program.cs` (+ metody rozszerzające DI).

**Komendy weryfikacyjne:**
```powershell
dotnet test tests/Atlasum.Web.Tests/Atlasum.Web.Tests.csproj -c Release
dotnet build src/Atlasum.Web/Atlasum.Web.csproj -c Release
```

**Kryterium zakończenia (DoD):**
- wszystkie testy w `Atlasum.Web.Tests` przechodzą (`PASS`),
- pełna regresja pozostałych 4 projektów testowych przechodzi (`PASS`),
- `Program.cs` jest krótki, czytelny i nie zawiera żadnych zmian kontraktów endpointów.

---

### Etap E5 — Przejście do kolejnego etapu produktowego (`Media Vault M0 -> M1`)

**Cel:** rozpocząć właściwy rozwój produktowy na ustabilizowanym, automatycznie testowanym fundamencie.

**Warunek wejścia:** ukończone etapy `E0`–`E4`.

**Zakres:** realizacja Fazy `M0` (kontrakt `MediaObject`, allow-list sygnatur, limity rozmiaru/pamięci, domyślny stan `Locked`) oraz Fazy `M1` (lokalny intake plików do Vault bez providerów chmurowych) ściśle według [MEDIA_VAULT_CLOUD_ROADMAP.md](MEDIA_VAULT_CLOUD_ROADMAP.md).

---

## 3. Tablica postępu

| Etap | Nazwa | Priorytet | Status | Uwagi / dowód |
| --- | --- | --- | --- | --- |
| `E0` | Bramka Windows (`V2`) i baseline testowy | Wysoki | `PARTIAL / BLOCKED` | Release `v6.0.0` (`Web`+`Console`) opublikowany; natywny smoke MAUI Windows/Android nadal `NOT RUN` |
| `E1` | Workflow CI (`push` / `pull_request`) — **V7** | Wysoki | `DONE` (lokalnie) | Dodano `.github/workflows/ci.yml` (wszystkie 5 projektów testowych, build `Web`/`Console`, audyt podatności) |
| `E2` | Centralna konfiguracja .NET (`props`, CPM, `.editorconfig`) — **V7** | Wysoki | `DONE` (lokalnie) | Dodano `global.json`, `Directory.Build.props`, `Directory.Packages.props`, `.editorconfig`; usunięto duplikaty `Version` z 10 `.csproj` |
| `E3` | Spójność `README.md`, `copilot-instructions.md`, `SECURITY.md`, `docs/adr/` — **V7** | Średni | `DONE` (lokalnie) | Zaktualizowano `README.md` i `.github/copilot-instructions.md`, dodano `SECURITY.md` i `docs/adr/README.md` (opcjonalny `LICENSE` do decyzji) |
| `E4` | Testy hosta Web (`Atlasum.Web.Tests`) i podział DI — **V7** | Średni | `DONE` (lokalnie) | Dodano `tests/Atlasum.Web.Tests` (5 testów HTTP) i `AtlasumWebServiceCollectionExtensions` |
| `E5` | Start produktu: Media Vault `M0` → `M1` — **V7** | Produktowy | `DONE` na `origin/main` | Scalone M0–M8 w `v6.0.0`; kolejne kroki to natywne testy platformowe i niezależny security review |
