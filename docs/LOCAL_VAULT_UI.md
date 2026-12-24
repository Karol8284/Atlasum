# Lokalne sejfy w Web

## Cel

Strona `/vaults` umożliwia tworzenie i kontrolowane otwieranie lokalnych sejfów z poziomu Web hosta. Jest niezależna od Google Drive i nie wykorzystuje Drive jako magazynu.

Sekrety przyjmowane są wyłącznie w hostowej warstwie `Atlasum.Web`. `Application`, współdzielony `Presentation` i Google Drive nie otrzymują hasła, recovery tokena ani klucza.

## Funkcje

- create lokalnego pliku `.vault`,
- jednorazowe pokazanie recovery tokena,
- lista, status i strukturalna weryfikacja,
- open dla jednej sesji przeglądarki,
- lista wpisów bez ujawniania treści,
- lock,
- encrypted backup,
- recovery z tokenem i rotacją hasła/tokena,
- automatyczne wygaśnięcie sesji po 15 minutach bez użycia,
- lock wszystkich sesji przy disposal hosta.

Sejfy są przechowywane w:

```text
<LocalApplicationData>/Atlasum/Vaults
```

Backupy:

```text
<LocalApplicationData>/Atlasum/Vaults/Backups
```

Jeżeli .NET nie zwróci `LocalApplicationData`, Atlasum używa kolejno `XDG_DATA_HOME`, `~/.local/share`, a następnie `~/.atlasum-data`. Brak stabilnego katalogu użytkownika kończy się błędem zamiast fallbacku do katalogu tymczasowego. Katalog Vault jest tworzony z uprawnieniami `0700`, a nowe pliki Vault z `0600` na Unixie.

## Bezpieczeństwo hosta

- Razor Pages ma automatyczny antiforgery token dla POST,
- browser session ID jest losowym 32-bajtowym cookie `HttpOnly`/`SameSite=Strict`,
- cookie nie jest tokenem OAuth, hasłem ani kluczem Vault,
- password/recovery fields są usuwane z PageModel po każdym handlerze,
- `LocalVaultCatalogService` serializuje dostęp do sesji i wygaśnia ją po 15 minutach,
- `Lock` zamyka streamy i blokuje `VaultSession`,
- nazwa sejfu musi pozostać bezpieczną nazwą pliku i nie może zawierać separatora ani wyjść poza katalog,
- backup jest tworzony przez zweryfikowaną aktywną sesję i nie nadpisuje istniejącego pliku.

Strona nie oferuje importu, edycji, uploadu zawartości ani podłączenia Google Drive do Vault.

## Walidacja 2026-12-24

- testy lifecycle Vault katalogu: 5/5 PASS,
- pełna regresja: 127/127 PASS (Core 22, Integration 76, Vault 14, SecureSync 15),
- Web Release build: 0 warningów, 0 błędów,
- browser smoke:
  - strona i empty state: PASS,
  - create: PASS,
  - jednorazowy token: PASS,
  - open: PASS,
  - empty preview: PASS,
  - encrypted backup: PASS,
  - lock: PASS,
  - 0 błędów konsoli.

Runtime Windows/Android pozostaje `NOT RUN`; nie używaj prawdziwych danych przed ukończeniem platform gate. Live Google OAuth i lokalna strona Vault są niezależne.

## Komendy testowe

```bash
dotnet test tests/Atlasum.IntegrationTests/Atlasum.IntegrationTests.csproj -c Release --filter LocalVaultCatalogServiceTests
dotnet build src/Atlasum.Web/Atlasum.Web.csproj -c Release
dotnet run --project src/Atlasum.Web/Atlasum.Web.csproj
```

Otwórz:

```text
http://localhost:5278/vaults
```
