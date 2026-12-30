# Google Drive read-only UI

> **Status z 2026-12-30: aktualny.** Dotyczy tylko odczytu metadanych. Próba na prawdziwym koncie: `NOT RUN`.

## Cel

Ten slice dodaje Google Drive jako zewnętrzne źródło metadanych, bez pobierania zawartości plików, uploadu i zmian w Drive. Użytkownik może:

1. jawnie połączyć Google Drive przez OAuth,
2. przejrzeć strony folderów,
3. otworzyć podfolder,
4. wykonać ograniczony rekursywny indeks metadanych,
5. zobaczyć pliki, rozmiary, MIME, datę modyfikacji i link Google.

Tekst nie integruje Drive z `Atlasum.Vault` ani `Atlasum.SecureSync`; V6 pozostaje transport-neutralnym design preview.

## Warstwa odpowiedzialności

| Warstwa | Odpowiedzialność |
| --- | --- |
| `Atlasum.Core.GoogleDrive` | Modele i port `IGoogleDriveProvider` |
| `Atlasum.Application.GoogleDrive` | Ograniczone przeszukiwanie, paginacja, depth/item limits, progress |
| `Atlasum.Infrastructure.GoogleDrive` | OAuth PKCE, `Google.Apis.Drive.v3`, metadata mapping, tokeny procesu |
| `Atlasum.Presentation` | Strona `/drive`, nawigacja, folder browser, index UI |
| `Atlasum.Web` | OAuth endpoints i composition root |

`Atlasum.Infrastructure.GoogleDrive` jest osobnym projektem referencjonowanym tylko przez Web. Google SDK nie trafia przez bazowy `Atlasum.Infrastructure` do Console, MAUI ani hostów niewykorzystujących Drive.

## OAuth

Atlasum używa:

- scope: `https://www.googleapis.com/auth/drive.metadata.readonly`,
- PKCE `S256`,
- losowego OAuth state,
- state powiązanego z HttpOnly/SameSite=Lax cookie,
- limitu oczekującego state: 10 minut,
- access/refresh tokenów tylko w pamięci procesu.

Nie są używane:

- `drive` ani `drive.readonly` do pobierania treści,
- token store na dysku,
- tokeny w URL, logach, DTO ani bazie SQLite,
- client secret w repozytorium.

Google wymaganych callback URI rejestruje zgodnie z typem OAuth klienta. Lokalny domyślny callback:

```text
http://localhost:5278/drive/callback
```

Jeżeli zmienisz `Atlasum:Web:Port`, ustaw dokładnie odpowiadający callback przez User Secrets albo zmienną środowiskową. Jeżeli `Atlasum:GoogleDrive:RedirectUri` nie jest jawnie ustawiony, Atlasum wyprowadza callback automatycznie z aktualnego portu.

## Konfiguracja lokalna

W Google Cloud Console:

1. utwórz projekt albo wybierz istniejący,
2. włącz Google Drive API,
3. skonfiguruj OAuth consent screen,
4. utwórz OAuth client typu `Web application`,
5. dodaj dokładny callback `http://localhost:5278/drive/callback`.

Ustaw wartości bez zapisywania ich w repozytorium:

```powershell
dotnet user-secrets --project src/Atlasum.Web/Atlasum.Web.csproj set "Atlasum:GoogleDrive:ClientId" "<client-id>"
dotnet user-secrets --project src/Atlasum.Web/Atlasum.Web.csproj set "Atlasum:GoogleDrive:ClientSecret" "<client-secret>"
dotnet user-secrets --project src/Atlasum.Web/Atlasum.Web.csproj set "Atlasum:GoogleDrive:RedirectUri" "http://localhost:5278/drive/callback"
```

Zmienne środowiskowe mogą użyć:

```text
Atlasum__GoogleDrive__ClientId
Atlasum__GoogleDrive__ClientSecret
Atlasum__GoogleDrive__RedirectUri
```

## API Drive

Adapter wywołuje `files.list` z:

- `q = '<folderId>' in parents and trashed = false`,
- fields tylko dla ID, nazwy, MIME, rozmiaru, parent IDs, czasu utworzenia/modyfikacji i web link,
- `pageSize` maksymalnie 1000,
- `SupportsAllDrives` i `IncludeItemsFromAllDrives`.

Nie wywołuje `files.get` do eksportu/dostępu do treści, `files.update`, `files.create`, `files.delete`, uploadu ani synchronizacji.

## Limity indeksu

Domyślne:

- głębokość: 8, maksymalnie 20,
- elementy: 10 000, obsługiwany zakres 1..100 000,
- strona API: 1000 podczas skanu, 100 w UI,
- wynik UI pokazuje pierwsze 1000 plików, ale zachowuje pełny result w pamięci.

Anulowanie przerywa skan, a błąd jednej gałęzi jest raportowany bez oznaczania całego indeksu jako success.

## Bramka bezpieczeństwa

- state+PKCE blokują OAuth code interception/replay,
- tokeny są process-local; restart wymaga ponownego połączenia,
- `Disconnect` usuwa token z pamięci i singletonu DriveService; nie deklaruje odwołania całego grant w Google,
- `CompleteAuthorization` nie przyjmuje brakującego state/code,
- callback jest `no-store`,
- link do Google jest przyjmowany tylko jako HTTPS,
- UI nie renderuje hasła/tokenów.

## Walidacja

Walidacja bez konta Google:

```bash
dotnet test tests/Atlasum.IntegrationTests/Atlasum.IntegrationTests.csproj -c Release --filter GoogleDrive
dotnet build src/Atlasum.Web/Atlasum.Web.csproj -c Release
```

Testy obejmują PKCE, state, ograniczony scope, paginację, depth, limit, cancellation i błąd gałęzi.

Walidacja live OAuth: `NOT RUN`, dopóki lokalny Google OAuth client i konto testowe nie zostaną dostarczone. Nie należy wpisywać Client ID/Secret w logach, issue ani plikach repozytorium.

Wynik walidacji 2026-12-24:

- Drive integration tests: 7/7 PASS,
- pełna regresja: 122/122 PASS (Core 22, Integration 71, Vault 14, SecureSync 15),
- Web i Console Release build: 0 warningów, 0 błędów,
- NuGet audit `Atlasum.Infrastructure.GoogleDrive`: brak podatnych pakietów,
- Web browser smoke `/drive`: PASS; 0 console errors,
- OAuth redirect z custom port 5388: PASS; callback wyprowadzony jako `http://localhost:5388/drive/callback`,
- OAuth URL: PKCE `S256`, state, scope `drive.metadata.readonly`, state cookie `HttpOnly`/`SameSite=Lax`,
- favicon/static assets: PASS,
- live Google OAuth i listing prawdziwego konta: NOT RUN.

## Poza zakresem

- Google Drive backup,
- upload/download content,
- dwukierunkowa synchronizacja,
- osadzanie Vault/SecureSync,
- zapisywanie refresh tokena na dysku,
- MAUI Drive,
- shared-drive permission UX,
- Web login użytkowników Atlasum i wielodostęp.
