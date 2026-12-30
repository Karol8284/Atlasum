# Vault V5 - kontrolowana integracja

> **Status z 2026-12-30: granica między `Application` a sejfem obowiązuje.** Informacja o braku ekranu sejfu w Web i MAUI jest nieaktualna, oba hosty już go mają.

## Status

Status: techniczny preview kontrolowanej integracji na lokalnym hoście Console.

Data implementacji: 2026-12-24.

V5 nie przenosi kryptografii do `Atlasum.Application` ani `Presentation`. Interfejs aplikacyjny widzi wyłącznie stan odblokowanej sesji, metadane obiektów i kontrolowany strumień odczytu. `Infrastructure` pozostaje właścicielem adaptera do `VaultSession`.

## Granice odpowiedzialności

| Warstwa | Odpowiedzialność |
| --- | --- |
| `Atlasum.Vault` | Format, Argon2id/AES-GCM, DEK, recovery, lock, atomowy zapis |
| `Atlasum.Infrastructure.Vault` | Osobny adapter hosta: otwieranie jawnie odblokowanego `VaultSession`, streamy, unieważnienie i lock |
| `Atlasum.Application.Vault` | Orkiestracja listowania i strumienia; brak hasła, klucza, pathu fizycznego i typów Vault |
| `Atlasum.Console` | Pobranie hasła bez echo, jawne polecenie, wyświetlenie listy i lock przy wyjściu |
| `Atlasum.Presentation` / Web / MAUI | Brak dostępu w V5 do materiału sekretnego i brak pośredniego UI Vault |

## Kontrakt

`IVaultPreviewProvider`:

- `IsOpen`
- `List()`
- `OpenRead(entryName)`
- `Lock()`
- brak argumentu password/key/secret/path

`VaultPreviewService` działa wyłącznie nad już odblokowanym providerem. Próba listowania albo otwarcia streamu po lock kończy się jawnym `InvalidOperationException`.

`LocalVaultPreviewProvider` w osobnym projekcie `Atlasum.Infrastructure.Vault`:

1. otwiera `VaultSession`,
2. zwraca metadane z odszyfrowanego manifestu,
3. tworzy stream z kopii bytes,
4. rejestruje aktywne streamy,
5. zeruje i unieważnia każdy stream przy `Lock`,
6. blokuje Vault,
7. przechodzi do stanu zamkniętego.

`OpenRead` i `Lock` są serializowane, aby stream nie mógł powstać między testem stanu a zamknięciem. Każdy stream ma osobny monitor odczytu/zeroing, więc `Lock` czeka na zakończenie rozpoczętego odczytu i nie zeruje bufora w trakcie.

## Host Console

```text
atlasum vault preview <vault-path>
```

Hasło:

- nie występuje w argumentach procesu,
- nie jest echo'owane przez terminal,
- jest przechowywane przez krótki czas w maksymalnie 1024-znakowym buforze,
- jest usuwane z bufora po utworzeniu wyniku,
- jest zerowane w char-array po wywołaniu Vault.

Polecenie jest dispatchowane przed inicjalizacją normalnych repozytoriów SQLite. Awaria Vault nie tworzy ani nie modyfikuje katalogu Atlasum.

## Cykl życia

```text
Console -> Infrastructure.Open(path, password)
        -> Atlasum.Vault session Open
        -> Application Preview service
        -> controlled read-only stream
        -> Dispose / Lock
        -> zero streams -> Vault Lock
```

Po powrocie z komendy provider jest zawsze disposed, a plik Vault może zostać otwarty przez kolejny proces. Działa również przy wyjątku: provider i char-array są czyszczone w `finally`/`using`.

## Testy

Dodane testy integracyjne:

- listowanie i odczyt syntetycznego wpisu przez `VaultPreviewService`,
- zero/unieważnienie aktywnego streamu po lock,
- ponowne otwarcie Vault po zamknięciu hosta,
- kontrolowany błąd przy przekierowanym/wejściu bez terminala,
- automatyczny lock po zakończeniu komendy Console,
- brak password w output/error,
- brak mutacji/magazynu katalogu przy niedostępnym Vault,
- współbieżny odczyt i `Lock` bez częściowych zerowych danych,
- refleksyjny test, że publiczny kontrakt `Application` nie przyjmuje `password`, `key`, `secret` ani fizycznego `path`.

Wynik 2026-12-24:

- Core: 22/22
- Integration: 64/64
- Vault: 14/14
- łącznie: 100/100

## Bramka bezpieczeństwa

Niezależny security review V5: **PASS**, bez otwartych podatności.

V5 zachowuje:

- brak kluczy i haseł w `Application` i `Presentation`,
- brak referencji do Vault w bazowym projekcie `Atlasum.Infrastructure`; Web/MAUI nie ładuje adaptera,
- brak bezpośredniego połączenia tabel katalogu z Vault,
- fail-closed przy braku/awarii Vault,
- podstawowe skanowanie i katalog niezależne od aktywacji Vault,
- kontrolowany stream zamiast ścieżki wewnętrznej.

## Ograniczenia V5

- Rzeczywisty host V5 to obecnie Console; Web/MAUI nie otrzymały UI ani unlock flow.
- Runtime Windows i Android nadal wymaga natywnego smoke testu przed produkcyjnym release.
- V5 nie dodaje synchronizacji, transportu ani serwera.
- Interfejs preview jest read-only; mutacje Vault nie są wystawione przez `Application`.
- V6 pozostaje osobną bramką.
