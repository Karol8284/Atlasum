# Atlasum Windows validation gate

> **Status z 2026-12-30:** poprawki skryptu są w gałęzi zadania 8, ale natywna bramka Windows pozostaje `NOT RUN`. Bieżące środowisko jest Linux bez `powershell` i `pwsh`; wynik Windows/CI trzeba potwierdzić po uruchomieniu na Windows.

## Cel

Ten gate dostarcza jeden powtarzalny test natywnego środowiska Windows. Build na Linux nie jest dowodem dla WinUI XAML, MAUI, ścieżek, blokad plików, NuGet package consumption ani runtime hosta Console.

## Wymagania

- Windows 10/11,
- .NET SDK 10,
- workload `maui-windows`,
- dostęp do NuGet.org do restore BouncyCastle,
- Windows PowerShell 5.1 lub PowerShell 7 (`pwsh`).

## Uruchomienie

Z głównego katalogu repozytorium:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\validate-windows-gate.ps1
```

Alternatywnie w PowerShell 7:

```powershell
pwsh -NoProfile -File .\scripts\validate-windows-gate.ps1
```

Skrypt zapisuje pod `.validation/windows-<timestamp>/`:

- log każdego kroku,
- strukturalne TRX z licznikami testów,
- liczbę testów total/executed/passed/failed,
- liczbę ostrzeżeń z każdego builda,
- `.nupkg` i `.snupkg`,
- świeży projekt konsumenta package API i osobny pusty cache NuGet w katalogu tymczasowym; katalog konsumenta jest usuwany po smoke,
- `windows-validation-report.json`.

Normalne `bin/obj` projektów pozostają w standardowych, ignorowanych katalogach repozytorium. Dane syntetyczne konsumenta są w tymczasowym katalogu użytkownika i są usuwane po smoke.

## Zakres

| Obszar | Dowód |
| --- | --- |
| Core, Integration, Vault, SecureSync, Web | Pięć pełnych zestawów; liczniki z TRX, gate wymaga `total > 0`, `executed == total`, `failed == 0` |
| Web/Console | Release build; liczba ostrzeżeń raportowana, ostrzeżenia nie są traktowane jako błędy |
| MAUI Windows | natywny XAML/WinUI build |
| Cryptomator + WinFsp | detekcja CLI i dostępnego mountera, a na Windows także gotowość runtime |
| Vault package | pack i świeży package consumer |
| SecureSync package | pack i świeży public wire pairing consumer |

Status końcowy:

- `PASS`: wszystkie kroki zakończone,
- `FAIL`: co najmniej jeden wykonany krok nie przeszedł,
- `BLOCKED`: brak natywnego Windows lub workloadu/artefaktu.

## Nie obejmuje

Gate nie zastępuje:

- manualnego smoke natywnego okna Windows,
- Android SDK/emulatora/urządzenia,
- testu Web login/auth, którego obecny projekt nie posiada,
- użycia rzeczywistych, wrażliwych danych,
- testu produkcyjnego OS key store, serwera sync ani mobile background.

Po uruchomieniu do raportu walidacji dodać:

```text
dotnet --version
Windows build
MAUI workload version
status każdego kroku z JSON
SHA-256 wygenerowanych pakietów
czas i identyfikator maszyny
```
