# Porównanie z rynkiem i licencje

| Pole | Wartość |
| --- | --- |
| Data obserwacji | 2026-12-30 |
| Źródło wersji i dat | GitHub API i NuGet, odczytane tego dnia |
| Cel | wybrać, co uruchamiać jako silnik, co naśladować, a czego unikać |

Role w tabelach:

- **Silnik**: Atlasum uruchamia narzędzie jako osobny proces i dba o jego konfigurację.
- **Wzorzec**: warto przejąć pomysł, nie kod.
- **Obok**: użytkownik używa narzędzia samodzielnie, Atlasum współpracuje z jego danymi.

## 1. Wniosek

Dojrzałe narzędzia rozwiązują już backup, sejf, synchronizację i pooling lepiej, niż jedna osoba napisze to w kilka lat. Żadne z nich nie daje jednak wspólnego obrazu: co mam na wszystkich dyskach, które dane są naprawdę zabezpieczone i co mogę bezpiecznie usunąć. To jest miejsce dla Atlasum.

Własny kod powinien więc powstawać w katalogu, planie operacji, widoku 3-2-1 i orkiestracji silników.

## 2. Sejf i szyfrowany dysk

| Narzędzie | Stan | Rola | Przejąć | Unikać |
| --- | --- | --- | --- | --- |
| [Cryptomator](https://github.com/cryptomator/cryptomator) | 1.20.0 (2026-12-17), GPL-3.0; publiczny audyt Cure53 | **Silnik** dla dokumentów | szyfrowanie per plik, które dobrze współpracuje z chmurą; osobne klucze plików; dane powiązane blokujące zamianę plików między folderami | dużej liczby drobnych plików, jak repozytoria kodu, bez wcześniejszego pomiaru |
| [Cryptomator CLI](https://github.com/cryptomator/cli) | 0.7.1 (2026-12-21), AGPL-3.0 | **Silnik** do montowania z poziomu Atlasum | hasło przez standardowe wejście, montowanie przez WinFsp | WebDAV jako domyślnej drogi; projekt sam ostrzega przed słabą wydajnością |
| [VeraCrypt](https://github.com/veracrypt/VeraCrypt) | 1.26.31 (2026-11-02); [analiza BSI i Fraunhofer SIT z 2020 r.](https://www.bsi.bund.de/SharedDocs/Downloads/EN/BSI/Publications/Studies/Veracrypt/Veracrypt.pdf?__blob=publicationFile) | **Obok**, kontener z literą dysku | jeden zamykany wolumen zachowujący się jak zwykły dysk | synchronizacji kontenera do chmury, bo mała zmiana dotyka dużego pliku; brak ochrony integralności |
| BitLocker | wbudowany w Windows Pro | **Obok**, ochrona dysku | zero kosztu wdrożenia; na maszynie właściciela C: jest już chroniony, D: nie | traktowania go jako backupu |
| [Unified Vault Format](https://github.com/encryption-alliance/unified-vault-format) | specyfikacja w toku, MIT; wspierają ją Cryptomator, Cyberduck, gocryptfs i rclone | **Wzorzec** dla Toru B | wymiana kluczy, wersjonowanie algorytmów, wektory testowe | opierania prawdziwych danych na niedokończonej specyfikacji |

## 3. Backup

| Narzędzie | Stan | Rola | Przejąć | Unikać |
| --- | --- | --- | --- | --- |
| [restic](https://github.com/restic/restic) | 0.20.0 (2026-11-19), BSD-2-Clause | **Silnik** backupu | deduplikacja treścią, repozytorium odczytywalne bez lokalnej bazy, [VSS na Windows](https://restic.readthedocs.io/en/latest/040_backup.html) dla zablokowanych plików, wyniki JSON | zakładania, że miał formalny audyt; są tylko [uwagi eksperta](https://words.filippo.io/restic-cryptography/) |
| [Kopia](https://github.com/kopia/kopia) | 0.23.1 (2026-06-16), Apache-2.0 | **Alternatywa** dla restic | GUI, polityki retencji, praca wielu klientów naraz | wersji starszych niż 0.23.1, która według informacji o wydaniu usuwa rzadki błąd grożący utratą danych |
| [rclone](https://github.com/rclone/rclone) | 1.76.1 (2026-12-09), MIT | **Silnik** transportu dla restic | gotowa obsługa Google Drive i OneDrive | używania samego `rclone crypt` jako backupu, bo nie ma historii wersji |
| [Backrest](https://github.com/garethgeorge/backrest) | 1.15.1 (2026-12-11), GPL-3.0 | **Wzorzec** | czytelny panel zadań i historii dla restic | dublowania całego panelu; Atlasum ma pokazać stan ochrony danych |
| [Duplicati](https://github.com/duplicati/duplicati) | 2.4.1.2 stable (2026-11-30) | **Wzorzec** | projekt w C#, warto czytać kod | zależności od lokalnej bazy przy odtwarzaniu |
| BorgBackup | nie sprawdzano stanu | odrzucony | | według handoffu wymaga WSL na Windows i nie ma natywnego S3 |

## 4. Synchronizacja

| Narzędzie | Stan | Rola | Przejąć | Unikać |
| --- | --- | --- | --- | --- |
| [Syncthing](https://github.com/syncthing/syncthing) | 2.2.0 (2026-12-08), MPL-2.0 | **Silnik** P2P | tożsamość urządzenia z certyfikatu, bloki, kopie konfliktowe, REST API do sterowania | traktowania synchronizacji jako backupu |
| [Fork Syncthing dla Androida](https://github.com/researchxxl/syncthing-android) | 2.2.0.2 (2026-12-15), MPL-2.0 | **Obok** na telefonie | warunki pracy: Wi-Fi, ładowanie, harmonogram | uzależnienia od jednego opiekuna; [oficjalna aplikacja](https://github.com/syncthing/syncthing-android) została zarchiwizowana w grudniu 2024, a fork zmienił właściciela |
| Proton Drive | usługa zamknięta po stronie serwera | **Wzorzec** | prosty język o prywatności | zależności od jednego dostawcy |

## 5. Galeria i katalog

| Narzędzie | Stan | Rola | Przejąć | Unikać |
| --- | --- | --- | --- | --- |
| [Immich](https://github.com/immich-app/immich) | 4.0.1 (2026-12-21), AGPL-3.0 | **Wzorzec** albo obok na przyszłym NAS | oś czasu, kopia zdjęć z telefonu w tle, oddzielenie oryginałów od miniatur | wymagania serwera i wielu kontenerów do zwykłego obejrzenia zdjęć |
| [PhotoPrism](https://github.com/photoprism/photoprism) | wydanie 2026-12-23 | **Wzorzec** | praca na istniejących folderach bez importu | |
| [TagSpaces](https://github.com/tagspaces/tagspaces) | 6.15.2 (2026-12-21), AGPL-3.0 | **Wzorzec** | tagi i opisy bez zamykania plików w bazie | tagów w nazwach plików, bo zmieniają oryginał |
| Obsidian | zamknięte źródła | **Wzorzec** | notatki jako zwykłe pliki, relacje między nimi | |

## 6. Dyski, wyszukiwanie i duplikaty

| Narzędzie | Stan | Rola | Przejąć | Unikać |
| --- | --- | --- | --- | --- |
| WizTree, Everything | zamknięte źródła | **Wzorzec** | odczyt tablicy MFT zamiast chodzenia po folderach, wynik podczas pisania | wymagania uprawnień administratora jako jedynej drogi |
| TreeSize | komercyjny, z darmową wersją | **Wzorzec** | czytelne drzewo zajętości | |
| [Czkawka](https://github.com/qarmin/czkawka) | 12.0.2 (2026-09-09) | **Wzorzec** | etapowe porównanie: rozmiar, fragment, pełny skrót; zapamiętane skróty; podobne obrazy | |
| [dupeGuru](https://github.com/arsenetar/dupeguru) | ostatnie wydanie 4.3.1 z 2022-07-09, GPL-3.0 | **Wzorzec** | folder referencyjny, którego nie wolno czyścić | |
| [mergerfs](https://github.com/trapexit/mergerfs) z [SnapRAID](https://github.com/amadvance/snapraid) | 2.42.0 i 15.3 (2026-12-22) | **Obok** na Linuksie | dyski pozostają zwykłymi, czytelnymi dyskami | używania dla często zmienianych plików |
| StableBit DrivePool z SnapRAID | DrivePool płatny, SnapRAID GPL-3.0 | **Obok** na Windows | jak wyżej | dołączania DrivePool do dystrybucji |

SnapRAID [sam siebie opisuje](https://www.snapraid.it/faq) jako częściową kopię chroniącą przed awarią ograniczonej liczby dysków. Nie zastępuje backupu.

## 7. Matryca licencji

Rekomendacja: **AGPL-3.0-or-later** dla całego Atlasum. Ostateczny wybór należy do właściciela.

| Składnik | Licencja | Atlasum na AGPL-3.0 | Atlasum na GPL-3.0 | Zamknięta wersja komercyjna |
| --- | --- | --- | --- | --- |
| [WinFsp](https://github.com/winfsp/winfsp/blob/master/License.txt) | GPL-3.0 z wyjątkiem dla FLOSS | tak, z notą | tak, z notą | tylko z płatną licencją WinFsp |
| BouncyCastle.Cryptography | MIT | tak | tak | tak |
| UvfLib.Core, cryptolib | AGPL-3.0 | tak | tak, ale warunki AGPL obejmują połączoną całość | nie, bez osobnej umowy |
| Cryptomator, Cryptomator CLI | GPL-3.0, AGPL-3.0 | tak, jako osobny proces | tak, jako osobny proces | osobny proces; dołączanie do instalatora wymaga sprawdzenia |
| restic, rclone, Kopia | BSD-2, MIT, Apache-2.0 | tak | tak | tak |
| Syncthing | MPL-2.0 | tak | tak | tak, z zachowaniem źródeł plików MPL |
| Dokany (`DokanNet`) | MIT dla pakietu .NET | tak | tak | do sprawdzenia dla sterownika |
| ModelContextProtocol | Apache-2.0 | tak | tak | tak |
| VeraCrypt | licencja złożona | tylko uruchamianie zainstalowanego programu | jak obok | jak obok |

Wyjątek WinFsp stawia trzy warunki:

1. Atlasum jest wydane na wolnej lub otwartej licencji.
2. Interfejs i dokumentacja użytkownika zawierają tekst „WinFsp - Windows File System Proxy, Copyright (C) Bill Zissimopoulos” i link do repozytorium.
3. Program nie jest łączony ani rozpowszechniany z zamkniętymi komponentami.

**Dlaczego AGPL, a nie GPL.** AGPL pozwala łączyć kod GPL-3.0 i AGPL-3.0, więc nie zamyka drogi do bibliotek ekosystemu Cryptomatora. Chroni też przed zamkniętą usługą sieciową zbudowaną na tym kodzie.

**Koszty tego wyboru:**

- część firm nie używa kodu AGPL, co zawęża przyszłe zastosowania biznesowe,
- właściciel może sprzedawać osobną licencję tylko do kodu, do którego ma pełne prawa, więc przed pierwszym obcym wkładem potrzebna jest umowa współtwórcy,
- dołączenie biblioteki AGPL lub GPL od innego autora zamyka drogę do zamkniętej wersji.

To analiza techniczna, a nie porada prawna. Przed komercjalizacją potrzebny jest prawnik.

## 8. Czym Atlasum ma się różnić

1. Jeden katalog wszystkich dysków, także odłączonych.
2. Odpowiedź na pytanie „które moje dane nie mają dziś dobrej kopii”.
3. Bezpieczny plan porządkowania z cofaniem, wspólny dla ręcznych decyzji, reguł i AI.
4. Próbne odtwarzanie jako codzienna funkcja, a nie rada w dokumentacji.

Jeśli funkcja nie wzmacnia żadnego z tych punktów, należy użyć gotowego narzędzia.
