# Klasa A: dokumenty w Cryptomatorze

Dokumenty klasy A nie trafiają do roboczego `.vault` Atlasum. Atlasum
koordynuje backup zamkniętego katalogu sejfu Cryptomator; odszyfrowany wolumin
nie jest źródłem restic.

## Przygotowanie

1. Utwórz osobny sejf Cryptomator dla klasy A.
2. Hasło i recovery key przechowuj poza repozytoriem i poza katalogiem
   backupowanym przez restic.
3. W konfiguracji workera jako `sourcePath` wskaż zaszyfrowany katalog sejfu,
   nigdy odszyfrowany mount point.
4. Oznacz zestaw jako klasę `A`, przypisz medium źródła i docelowej kopii oraz
   logiczną etykietę lokalizacji.
5. Skonfiguruj co najmniej dwie repozytoria backupu: jedno lokalne oraz jedno
   offsite lub na odłączanym dysku. Ekran 3-2-1 nie pokaże `PROTECTED` bez
   trzech kopii, dwóch mediów, offsite i udanej weryfikacji.

## Backup

1. Zapisz i zamknij otwarte dokumenty.
2. Odlokuj tylko katalog potrzebny do pracy; po zakończeniu odmontuj wolumin.
3. Uruchom backup workera po odmontowaniu.
4. Sprawdź, że wynik restic ma stan `Complete`, a problem list jest pusta.
5. Uruchom „Próbne odtworzenie”. Nie używaj hasła z przeglądarki ani z pliku
   repozytorium.

## Odtworzenie

1. Odtwórz snapshot do nowego katalogu staging.
2. Zweryfikuj SHA-256 i integralność snapshotu narzędziem restic/Atlasum.
3. Dopiero z odtworzonego zaszyfrowanego katalogu otwórz sejf Cryptomator.
4. Skopiuj potrzebne dokumenty do osobnego katalogu docelowego, nie nadpisując
   bezpośrednio istniejących plików.
5. Po kontroli usuń staging i odmontuj Cryptomator.

## Test przed użyciem

Na danych syntetycznych:

1. utwórz sejf Cryptomator i jeden dokument,
2. wykonaj backup restic,
3. usuń oryginalny katalog testowy,
4. odtwórz z repozytorium i otwórz w Cryptomatorze,
5. porównaj SHA-256 dokumentu,
6. zapisz datę, wersje aplikacji oraz wynik w raporcie bramki G1/G7.

Test z prawdziwymi dokumentami pozostaje ręczny i wymaga ochrony hasła oraz
klucza odzyskiwania poza katalogiem poddanymi backupowi.
