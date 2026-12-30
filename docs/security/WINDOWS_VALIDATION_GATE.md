# Atlasum Windows validation gate

> **Status z 2026-12-30: opis stanu docelowego.** Skrypt dziś się nie uruchamia ([F-25](../architecture/AUDIT_2026-12-30.md)). Naprawia go zadanie 8 z [EXECUTOR_SESSION_30H.md](../prompts/EXECUTOR_SESSION_30H.md).

## Cel

Ten gate dostarcza jeden powtarzalny test natywnego środowiska Windows. Build na Linux nie jest dowodem dla WinUI XAML, MAUI, ścieżek, blokad plików, NuGet package consumption ani runtime hosta Console.

## Wymagania

- Windows 10/11,
- .NET SDK 10,
- workload `maui-windows`,
- dostęp do NuGet.org do restore BouncyCastle,
- PowerShell 7.

## Uruchomienie

Z głównego katalogu repozytorium:

```powershell
pwsh -NoProfile -File .\scripts\validate-windows-gate.ps1
```

Skrypt zapisuje pod `.validation/windows-<timestamp>/`:

- log każdego kroku,
- strukturalne TRX z licznikami testów,
- `.nupkg` i `.snupkg`,
- świeży projekt konsumenta package API,
- `windows-validation-report.json`.

Normalne `bin/obj` projektów pozostają w standardowych, ignorowanych katalogach repozytorium. Dane syntetyczne konsumenta są w tymczasowym katalogu użytkownika i są usuwane po smoke.

## Zakres

| Obszar | Dowód |
| --- | --- |
| Core | 22/22 testów |
| Integration | 64/64 testów |
| Vault | 14/14 testów |
| SecureSync | 15/15 testów |
| Web/Console | Release build bez błędów i ostrzeżeń |
| MAUI Windows | natywny XAML/WinUI build |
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
