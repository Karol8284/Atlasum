# Dokumentacja Atlasum

Spis wszystkich dokumentów ze statusem. Ostatni przegląd: 2026-12-30.

## Od czego zacząć

| Kto | Kolejność czytania |
| --- | --- |
| **Właściciel, przed dalszą pracą** | [bramki bezpieczeństwa, rozdział 7](security/REAL_DATA_SECURITY_GATES.md), potem [roadmapa](roadmap/MASTER_ROADMAP.md) i trzy pierwsze propozycje w [ADR](adr/README.md) |
| **Model wykonawczy** | tylko „Blok wspólny” i jedno zadanie z [EXECUTOR_SESSION_30H.md](prompts/EXECUTOR_SESSION_30H.md) |
| **Osoba oceniająca projekt** | [wizja](vision/PRODUCT_VISION.md), [audyt](architecture/AUDIT_2026-12-30.md), [ocena repozytorium](architecture/REPO_ASSESSMENT.md) |

**Ważne:** backupu projektów z V7–V8 nie używać dziś do prawdziwych danych. Audyt potwierdził, że może je zgubić.

## Statusy

| Status | Znaczenie |
| --- | --- |
| **obowiązujący** | można na nim polegać |
| **propozycja** | czeka na decyzję właściciela |
| **częściowo aktualny** | baner na początku dokumentu mówi, co jest nieaktualne |
| **archiwalny** | tylko do wglądu, nie jest aktualizowany |

## Wizja i plan

| Dokument | O czym | Status |
| --- | --- | --- |
| [vision/PRODUCT_VISION.md](vision/PRODUCT_VISION.md) | po co istnieje Atlasum, osiem filarów, czego nie robi | obowiązujący |
| [vision/MARKET_COMPARISON.md](vision/MARKET_COMPARISON.md) | podobne narzędzia, co z nich wziąć, zgodność licencji | obowiązujący; wybór licencji to propozycja |
| [roadmap/MASTER_ROADMAP.md](roadmap/MASTER_ROADMAP.md) | fazy F0–F6 z warunkami zamknięcia | obowiązujący |
| [prompts/EXECUTOR_SESSION_30H.md](prompts/EXECUTOR_SESSION_30H.md) | 12 zadań dla modelu wykonawczego | gotowy; zadania 5 i 12 czekają na decyzje |

## Architektura

| Dokument | O czym | Status |
| --- | --- | --- |
| [architecture/AUDIT_2026-12-30.md](architecture/AUDIT_2026-12-30.md) | stan kodu i 30 ustaleń z dowodami | obowiązujący dla `c273fb7` z zapisanymi później zmianami z `d98b025` |
| [architecture/REPO_ASSESSMENT.md](architecture/REPO_ASSESSMENT.md) | co zostaje, co przebudować, co zastąpić; co wolno z prawdziwymi danymi | obowiązujący |
| [adr/README.md](adr/README.md) | indeks decyzji i szablon | obowiązujący |
| [adr/0001](adr/0001-encrypted-project-backup-and-auto-sync.md) | backup projektów zamiast wirtualnego dysku | przyjęty; 0002 i 0003 proponują zastąpić jego część |
| [adr/0002](adr/0002-virtual-encrypted-drive-and-ide-workflow.md) | osobne profile dla kodu i dokumentów | propozycja |
| [adr/0003](adr/0003-vault-storage-engine-two-track-and-crypto-agility.md) | restic i Cryptomator teraz, własny silnik później | propozycja |
| [adr/0004](adr/0004-sync-architecture-cloud-first-and-p2p.md) | najpierw chmura, potem Syncthing | propozycja |
| [adr/0005](adr/0005-plugin-and-external-app-ipc-contract.md) | dostęp innych aplikacji i AI | propozycja |
| [adr/0006](adr/0006-multi-disk-archive-6tb-8tb-strategy.md) | katalog i porządkowanie 6–8 TB | propozycja |

## Bezpieczeństwo i walidacja

| Dokument | O czym | Status |
| --- | --- | --- |
| [security/REAL_DATA_SECURITY_GATES.md](security/REAL_DATA_SECURITY_GATES.md) | bramki G0–G7, model zagrożeń, 3-2-1, crypto agility | obowiązujący |
| [security/VAULT_V3_SECURITY_DESIGN.md](security/VAULT_V3_SECURITY_DESIGN.md) | wymagania bezpieczeństwa sejfu | obowiązujący, wdrożony częściowo |
| [security/VAULT_V4_IMPLEMENTATION.md](security/VAULT_V4_IMPLEMENTATION.md) | format `.vault` V1 bajt po bajcie | częściowo aktualny |
| [security/VAULT_V2_BOUNDARY.md](security/VAULT_V2_BOUNDARY.md) | granica katalogu i sejfu, scenariusze ręczne | częściowo aktualny |
| [security/VAULT_V5_INTEGRATION.md](security/VAULT_V5_INTEGRATION.md) | granica `Application` i sejfu | częściowo aktualny |
| [security/VAULT_V6_SECURE_SYNC_DESIGN.md](security/VAULT_V6_SECURE_SYNC_DESIGN.md) | protokół `SecureSync` i jego luki | obowiązujący jako raport z prototypu |
| [security/WINDOWS_VALIDATION_GATE.md](security/WINDOWS_VALIDATION_GATE.md) | procedura bramki Windows | częściowo aktualny, skrypt nie działa |

## Opis działających funkcji

| Dokument | O czym | Status |
| --- | --- | --- |
| [reference/GOOGLE_DRIVE_READONLY.md](reference/GOOGLE_DRIVE_READONLY.md) | konfiguracja i ograniczenia widoku Google Drive | obowiązujący |
| [reference/LOCAL_VAULT_UI.md](reference/LOCAL_VAULT_UI.md) | strona `/vaults`, ścieżki i sesje | częściowo aktualny |
| [reference/AI_ANALYSIS_CONCEPT.md](reference/AI_ANALYSIS_CONCEPT.md) | koncepcja lokalnych rekomendacji AI | obowiązujący jako koncepcja, bez wdrożenia |

## Archiwum

| Dokument | Co jeszcze jest w nim przydatne |
| --- | --- |
| [archive/PROJECT_ROADMAP.md](archive/PROJECT_ROADMAP.md) | zasady architektury i historia etapów |
| [archive/SECURE_STORAGE_ROADMAP.md](archive/SECURE_STORAGE_ROADMAP.md) | wymagania dla własnego silnika, rozdziały 5 i 10 |
| [archive/MEDIA_VAULT_CLOUD_ROADMAP.md](archive/MEDIA_VAULT_CLOUD_ROADMAP.md) | opis etapów M0–M2 |
| [archive/V7_V8_PROJECT_BACKUP_ROADMAP.md](archive/V7_V8_PROJECT_BACKUP_ROADMAP.md) | zamysł backupu projektów; statusy niewiarygodne |
| [archive/ENGINEERING_HARDENING_ROADMAP.md](archive/ENGINEERING_HARDENING_ROADMAP.md) | uzasadnienie CI i konfiguracji |
| [archive/ATLASUM_DEVELOPMENT_PLAN.md](archive/ATLASUM_DEVELOPMENT_PLAN.md) | dawna kolejność prac i pomysł na benchmark AI |

Plik [VAULT_V4_IMPLEMENTATION.md](VAULT_V4_IMPLEMENTATION.md) w katalogu głównym to tylko przekierowanie.

## Zasady utrzymania

1. Plan jest jeden: [MASTER_ROADMAP.md](roadmap/MASTER_ROADMAP.md). Nowe roadmapy nie powstają obok niego.
2. Istotna decyzja trafia do ADR. Zaczyna jako `Proposed`, a status zmienia właściciel.
3. Wynik testu wymaga daty, komendy i statusu `PASS`, `FAIL`, `BLOCKED` albo `NOT RUN`.
4. Dokument, który przestał być prawdziwy, dostaje baner albo trafia do archiwum. Nie zostaje bez oznaczenia.
