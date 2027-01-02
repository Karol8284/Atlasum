# 0002 — Wirtualny szyfrowany dysk i praca w IDE

- **Status:** Proposed
- **Date:** 2026-12-30
- **Częściowo zastępuje:** [0001](0001-encrypted-project-backup-and-auto-sync.md), punkt 3 decyzji (całkowite odrzucenie WinFsp i Dokany)

## Context

Właściciel chce dysku z literą, na przykład `X:`, na którym może otwierać zaszyfrowane projekty wprost w IntelliJ IDEA i Visual Studio 2026. ADR 0001 odrzucił wirtualne dyski dla V7–V8.

Fakty, które zmieniają obraz:

- Dysk C: na laptopie właściciela jest już chroniony BitLockerem (Windows 11 Pro). Kradzież laptopa nie ujawnia kodu. Dysk D: nie jest chroniony.
- Cryptomator i WinFsp są już zainstalowane.
- Format `.vault` przepisuje cały plik przy każdej zmianie, więc nie nadaje się pod losowy zapis z IDE ([F-16](../architecture/AUDIT_2026-12-30.md)).
- [Testy autora WinFsp](https://winfsp.dev/doc/WinFsp-Performance-Testing/) pokazują szybki odczyt i zapis z cache, ale wolniejsze operacje na nazwach plików. Git, NuGet i `node_modules` to głównie takie operacje. Skala spowolnienia w naszym przypadku jest nieznana.

Kod i dokumenty mają różne potrzeby. Kod wymaga szybkości i pełnej zgodności z systemem plików. Dokumenty wymagają szyfrowania, które przetrwa w chmurze i na telefonie.

## Decision

1. **Atlasum nie pisze własnego systemu plików w fazach F0–F5.**
2. **Obowiązują dwa profile, a trzeci jest odłożony:**

| Profil | Dane | Rozwiązanie | Rola Atlasum |
| --- | --- | --- | --- |
| **Kod** | aktywne projekty, `.git`, Docker | zwykły folder na dysku z BitLockerem; gdy potrzebna jest osobna litera i zamykanie, kontener VHDX z BitLockerem albo VeraCrypt | backup przez restic, kontrola stanu ochrony |
| **Dokumenty** | klasa A, pliki współdzielone z telefonem | sejf Cryptomator montowany przez WinFsp (dla wielu dysków jako podfoldery jednego wspólnego punktu wejścia, zgodnie z [ADR 0006](0006-multi-disk-archive-6tb-8tb-strategy.md)) | w F3 otwieranie i zamykanie przez Cryptomator CLI, przypominanie o zamknięciu |
| **Własny dysk** | — | WinFsp nad silnikiem z Toru B | dopiero w F6, po spełnieniu progów z pomiaru |

3. **Artefakty builda nie trafiają na dysk szyfrowany per plik.** W .NET służy do tego `ArtifactsPath` w `Directory.Build.props`, a w innych ekosystemach ich własne ustawienia katalogu wyjściowego. Artefakty zawierają skompilowany kod, więc ich katalog też musi leżeć na dysku z BitLockerem.
4. **Synchronizacja i kopia nie działają na plikach w trakcie builda.** Backup czyta migawkę VSS, a nie żywe pliki.
5. **Pomiar wyprzedza każdy kod oparty na WinFsp.**

## Pomiar rozstrzygający

Automatyczny benchmark bazowy:

```powershell
.\scripts\measure-winfsp.ps1 -Trials 5
```

Skrypt tworzy wyłącznie syntetyczne drzewa w katalogu tymczasowym i zapisuje
mediany do `.validation/winfsp-<timestamp>/winfsp-benchmark-report.json`.
Nie otwiera realnego sejfu, nie przyjmuje hasła i nie obiecuje pomiaru
Cryptomator/WinFsp bez parametrów `VaultPath` i `MountRoot` oraz ręcznie
potwierdzonego unlock.

Warianty: NTFS na C: jako odniesienie, kontener VHDX z BitLockerem, Dev Drive w VHDX, kontener VeraCrypt, Cryptomator przez WinFsp.

Operacje na kopii repozytorium Atlasum, mediana z pięciu prób:

- `git status` na zimno i na ciepło,
- `git clone` lokalny,
- `dotnet build` od zera i przyrostowo, z artefaktami w środku i na zewnątrz,
- utworzenie i usunięcie 20 000 małych plików,
- pół dnia zwykłej pracy w IDE z zapisem błędów blokady.

Do wyniku należy zapisać stan Microsoft Defender i wykluczenia.

| Profil | Próg przyjęcia (propozycja) |
| --- | --- |
| Kod | najwyżej 1,25 × czas odniesienia dla builda i `git status`, zero błędów blokady |
| Dokumenty | otwarcie i zapis dokumentu bez zauważalnej zwłoki, zero błędów |
| WinFsp dla kodu | najwyżej 1,5 × czas odniesienia we wszystkich operacjach, zero błędów blokady |

## Alternatives considered

1. **Własny system plików na WinFsp od razu.** Najbliżej wizji, ale wymaga gotowego silnika z losowym zapisem, a błąd w nim uszkadza dane. Odłożone.
2. **Dokany.** Licencja pakietu .NET jest swobodniejsza, projekt jest żywy. Nie daje przewagi, dopóki Atlasum jest otwarte. Zapasowa opcja przy zamkniętej wersji komercyjnej.
3. **Cloud Files API.** Dobre dla plików na żądanie z chmury. Trzyma pobrane pliki jawnie na NTFS, więc nie jest sejfem.
4. **ProjFS.** Zaprojektowany dla dużych repozytoriów git. Też zapisuje jawną treść na dysku.
5. **WebDAV.** Działa wszędzie, ale Cryptomator sam ostrzega przed niską wydajnością i limitem wielkości pliku na Windows.
6. **Tylko BitLocker, bez osobnego dysku.** Najprostsze i wystarczające przeciw kradzieży. Nie pozwala zamknąć projektów przy włączonym komputerze, stąd opcja kontenera.

## Consequences & risks

- **Korzyść:** wymaganie da się spełnić dziś, bez pisania kodu i bez ryzyka dla danych.
- **Koszt:** dwa narzędzia zamiast jednego spójnego dysku Atlasum.
- **Ryzyko kontenera:** VHDX i VeraCrypt to jeden duży plik. Do kopii trafiają pliki z jego wnętrza, a nie sam kontener.
- **Ryzyko Defendera:** wykluczenia z antywirusa osłabiają ochronę. Dev Drive ma [tryb wydajności](https://learn.microsoft.com/en-us/windows/dev-drive/), który jest bezpieczniejszy niż wykluczenie. Połączenie Dev Drive z BitLockerem trzeba potwierdzić w pomiarze.
- **Licencja:** użycie WinFsp w Atlasum wymaga noty i linku w interfejsie oraz dokumentacji.

## Review conditions

- Pomiar pokaże, że Cryptomator przez WinFsp mieści się w progach dla kodu.
- Tor B osiągnie bramkę G5 z [REAL_DATA_SECURITY_GATES.md](../security/REAL_DATA_SECURITY_GATES.md).
- Zmieni się model licencji Atlasum.
