# Lokalne sejfy w Web

> **Status z 2026-12-30: częściowo nieaktualny.** Strona `/vaults` ma już podgląd mediów i backup projektów. Backupu projektów nie używać do prawdziwych danych ([audyt](../architecture/AUDIT_2026-12-30.md): F-01, F-02, F-03).

## Cel

Strona `/vaults` umożliwia tworzenie i kontrolowane otwieranie lokalnych sejfów z poziomu Web hosta. Jest niezależna od Google Drive i nie wykorzystuje Drive jako magazynu.

Sekrety przyjmowane są wyłącznie w hostowej warstwie `Atlasum.Web`. `Application`, współdzielony `Presentation` i Google Drive nie otrzymują hasła, recovery tokena ani klucza.

## Funkcje

- create lokalnego pliku `.vault`,
- jawne dodanie istniejącego pliku `.vault`,
- usunięcie pozycji z listy bez kasowania pliku,
- jednorazowe pokazanie recovery tokena,
- lista, status i strukturalna weryfikacja,
- open dla jednej sesji przeglądarki,
- lista wpisów bez ujawniania treści,
- lock,
- encrypted backup,
- recovery z tokenem i rotacją hasła/tokena,
- automatyczne wygaśnięcie sesji po 15 minutach bez użycia,
- lock wszystkich sesji przy disposal hosta,
- M1 local intake JPG/PNG/WebP/PDF/MP4/WebM przez jawny file picker.

Sejfy są przechowywane w:

```text
<LocalApplicationData>/Atlasum/Vaults
```

Web host może użyć innego katalogu przez konfigurację `Atlasum:Vault:Directory`
(zmienna środowiskowa: `Atlasum__Vault__Directory`). Obraz Docker wskazuje
`/data/vaults` wewnątrz trwałego wolumenu `/data`.

Lista Vaultów nie jest wynikiem automatycznego skanowania dysku. Host przechowuje
rejestr jawnie utworzonych albo wybranych plików `.vault`. Istniejące pliki
z domyślnego katalogu są migrowane do rejestru tylko raz przy pierwszym uruchomieniu
po przejściu na nową wersję; później aplikacja nie wykrywa nowych plików w tle.
„Usuń z listy” odłącza wpis rejestru i zamyka jego aktywne sesje, ale nie usuwa
ani nie przenosi pliku z dysku.
Katalog może mieć tylko jednego aktywnego właściciela hosta naraz. Drugi proces,
który wskaże ten sam katalog Vault, otrzyma błąd niedostępności zamiast nadpisywać
rejestr; blokada jest zwalniana po zamknięciu hosta.

Migracja pomija pojedyncze pliki z uszkodzonym lub nieobsługiwanym nagłówkiem
albo niedostępne do odczytu; każde pominięcie sygnalizuje komunikatem na stderr.
Poprawne pliki nadal trafiają do rejestru. Pominięte pliki po naprawieniu wymagają
jawnego dodania — migracja nie jest ponawiana. Poprawny rejestr zachowuje oczekiwany
Vault ID również wtedy, gdy plik zniknie lub zostanie podmieniony: taki wpis można
usunąć z listy, ale nie można otworzyć niewłaściwego sejfu.
Przywrócenie innej zawartości otwartego sejfu, także kopii z tym samym Vault ID,
zamyka nieaktualną sesję i jej strumienie przy odświeżeniu stanu sesji.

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

Strona nadal nie oferuje edycji istniejących wpisów, preview, uploadu cloud ani
podłączenia Google Drive do Vault.

## M1 local media intake

Po odblokowaniu Vault strona Web przyjmuje jeden jawnie wybrany lokalny plik.
Przyjazne rozszerzenia i typ przekazany przez browser są tylko wskazówką UI;
decyzja MIME pochodzi z sygnatury binarnej. Strumień jest czytany w chunkach po
1 MiB, hash SHA-256 jest liczony podczas odczytu, a content + `MediaObject` są
publikowane atomowo w jednej nowej generacji.

M1 używa konserwatywnego limitu 16 MiB na obiekt, ponieważ bieżący Vault V1 ma
monolityczny payload i wymaga kilku pełnych kopii podczas szyfrowania/commitu.
Kontrakt M0 nadal obsługuje obiekty do 64 MiB dla streamu, ale intake V1 nie
obiecuje stałej pamięci dla pełnych 64 MiB. Zwiększenie tego limitu wymaga
osobnej decyzji i zmiany formatu/streaming encryption, nie prostego podniesienia
wartości.

Windows i Android używają natywnego `FilePicker` w hostowym komponencie MAUI.
Rejestracja istniejącego pliku wymaga trwałej, lokalnej ścieżki; MAUI na Androidzie
może zwrócić ścieżkę kopii tymczasowej w cache dla wybranego URI, dlatego host
odrzuca takie wskazania zamiast rejestrować nietrwałą kopię. W takim przypadku
wybierz plik z lokalizacji udostępniającej trwałą ścieżkę albo umieść go w katalogu
lokalnych sejfów. Współdzielone `Application` i `Presentation` nie otrzymują
hasła, klucza, fizycznej ścieżki Vault ani mutującego portu. Provider Android,
który nie zwraca seekowalnego strumienia i wiarygodnej długości, jest odrzucany
fail-closed.

Anulowanie żądania pozostawia poprzednią generację Vault aktywną. Ostatni
checkpoint cancellation występuje po zapisaniu tymczasowego pliku i przed
`File.Move`; sam atomowy replace jest nieodwołalnym punktem commitu. Oryginalne
źródło pozostaje bez zmian.

M1 nadal nie udostępnia preview, range HTTP, miniatur, uploadu cloud ani żadnego
providera.

## Walidacja 2026-12-26

- testy lifecycle + M1 Vault katalogu: 8/8 PASS,
- Vault media: 54/54 PASS,
- pełna regresja Core + Integration + Vault + SecureSync: 170/170 PASS,
- Web Release build: 0 warningów, 0 błędów,
- browser smoke:
  - strona i empty state: PASS,
  - create: PASS,
  - jednorazowy token: PASS,
  - open: PASS,
  - empty preview: PASS,
  - encrypted backup: PASS,
  - lock: PASS,
  - 0 błędów konsoli,
  - M1 upload syntetycznego JPG z fałszywym rozszerzeniem: PASS,
  - lock/reopen zachowuje media manifest: PASS.

Runtime Windows/Android nadal pozostaje `NOT RUN`; nie używaj prawdziwych danych
przed ukończeniem platform gate. Live Google OAuth i lokalna strona Vault są
niezależne.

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
