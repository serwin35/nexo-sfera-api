# Paragony z NIP-em do zafakturowania (`receipts-to-invoice`)

Notatka z 18.12.2026 (COD-5163, plan COD-5158 rew. 1, kontrakt K1–K4). Źródła: `FakturyUproszczone.sgd` z `Sgd.pak`
SDK 63.0.0.9652 (join `_WymagaFakturowania`, baza listy, join `_PodmiotWybrany`) oraz dokumentacja bazy nexo 62.0.0
i 63.0.0. Tylko odczyt.

## Po co

Od 1.01.2027 paragon z NIP-em nabywcy do 450 zł przestaje być fakturą uproszczoną, więc do takiego PA trzeba wystawić
FS „do paragonu”. Subiekt 63 pokazuje takie PA w liście „Paragony i faktury uproszczone” (kolumna i filtr „Wymaga
fakturowania”, kolumna „Faktura do paragonu”). Most odtwarza tę regułę, a WolfFire codziennie zgłasza PA bez faktury.

## Zapytanie i odpowiedź (K1)

```
GET /api/documents/receipts-to-invoice?dateFrom=2027-01-01&dateTo=2027-01-31&includeInvoiced=false
```

- `dateFrom` (wymagane) i `dateTo` (domyślnie dziś) w formacie `yyyy-MM-dd`: lokalne dni `DataWprowadzenia`, oba
  włącznie. Najwyżej 366 dni.
- `includeInvoiced=true`: także PA już zafakturowane (`invoiced`). Domyślnie tylko `required`.
- `400`: brak `dateFrom`, dzień w innym formacie, `dateTo` przed `dateFrom`, zakres ponad 366 dni. Most nie łączy się
  wtedy z bazą.
- `503`: brak połączenia z Nexo albo błąd zapytania. Odpowiedź nie zawiera treści wyjątku (COD-3133), szczegóły są
  w logu mostu. Błąd nigdy nie daje pustej listy.

Wiersz (`data[]`, według czasu wprowadzenia i `id`):

| Pole | Źródło |
|---|---|
| `id` | `Dokumenty.Id` |
| `fullNumber` | `NumerWewnetrzny_PelnaSygnatura` |
| `enteredAt` | dzień `DataWprowadzenia`, `yyyy-MM-dd` |
| `issueDate` | dzień `DataWydaniaWystawienia`, a bez niej dzień wprowadzenia (jak `issueDate` w `GET /api/documents/{id}`) |
| `totalGross` | `Wartosc_BruttoPoRabacie` |
| `currency` | `Waluty.Symbol` |
| `isCanceled` | `StatusyDokumentow.Uniewazniony`; `null` bez statusu |
| `receiptInvoicing` | `required` albo `invoiced` |
| `invoiceForReceipt` | `{ id, fullNumber }` FS wystawionej „do paragonu” albo `null` |
| `branchSymbol` | symbol jednostki, w której wprowadzono PA; `null` bez jednostki |

Wiersz nie ma nazwy nabywcy ani NIP-u. PA anulowane są na liście z `isCanceled: true`.

**Zakres oddziału** działa jak w `GET /api/documents/{id}` (`RequestBranch.Granted`, `DocumentReadScope.Readable`).
Klucz z oddziałami nie widzi PA z innego oddziału. PA bez jednostki widzi każdy klucz, a PA z jednostką bez symbolu
nie widzi żaden ograniczony klucz. FS spoza oddziałów klucza zostawia `invoiceForReceipt: null`, a status zostaje
`invoiced`.

## Pola dokumentu (K2) i capabilities (K3)

- `GET /api/documents/{id}` paragonu (symbol zaczyna się od `PA`) ma `receiptInvoicing` (`notRequired`, `required`,
  `invoiced`) i `invoiceForReceipt`. Inne dokumenty i inne odczyty (`by-number`, `by-reference`, lista) mają oba pola
  `null`. Gdy odczyt reguły się nie uda, dokument i tak wraca, oba pola są `null`, a `message` mówi „receiptInvoicing
  could not be read”.
- `GET /api/documents/capabilities` → `receiptInvoicing: true`. Most bez tego wpisu nie ma listy: ścieżka trafia
  do `GET /api/documents/{id}`, który ją odrzuca.

## Reguła

Czysta funkcja `ReceiptInvoicingRules.Status`, testowana bez bazy, liczy status 1:1 z wyrażeniem Subiekta:

```sql
CASE WHEN KonfiguracjaId NOT IN ('15B484F1-…', 'C59DD1BC-…', '1F30DF50-…')   -- Paragon, Paragon imienny, Paragon fiskalny
       OR DataWprowadzenia < '20270101'
       OR ISNULL(DokumentHandlowy_WystawionyNaFirme, 0) = 0
       OR NOT ((ISNULL(DokumentHandlowy_SposobWskazaniaKontrahenta, 0) = 2 AND ISNULL(DokumentHandlowy_IdentyfikatorKontrahenta, '') <> '')
            OR (ISNULL(DokumentHandlowy_SposobWskazaniaKontrahenta, 0) = 1
                AND (ISNULL(_PodmiotWybrany.NIP, '') <> '' OR ISNULL(_PodmiotWybrany.NIPSformatowany, '') <> ''
                     OR ISNULL(_PodmiotWybrany.NIPUE, '') <> ''))) THEN NULL   -- notRequired
     WHEN DokumentDS_DokumentPochodny_Id IS NOT NULL THEN 2                     -- invoiced
     ELSE 1                                                                     -- required
END
```

`_PodmiotWybrany` to `LEFT JOIN PodmiotHistorie ON PodmiotHistorie.Id = Dokumenty.PodmiotWybranyId`. Wartości 1 i 2 to
`InsERT.Moria.Dokumenty.Logistyka.StatusFakturowaniaParagonu` z SDK 63 (`Wymaga`, `Zafakturowano`). Most nie używa
tego typu, tylko własnego enuma `ReceiptInvoicing` o tych samych liczbach.

Semantyka SQL zachowana w C#:
- Lista Subiekta bierze tylko dokumenty z `KonfiguracjaId` z jej listy. PA bez konfiguracji nie trafia więc do reguły
  i ma status `notRequired`.
- `NULL < '20270101'` jest nieznane, więc PA bez `DataWprowadzenia` nie jest wykluczony. Lista wymaga daty, więc
  taki PA może się pojawić tylko w `GET /api/documents/{id}`.
- SQL Server porównuje napisy bez końcowych spacji, więc wartość z samych spacji jest pusta. Tabulator nie jest.

**Konfiguracje własne.** Według dokumentacji bazy `KonfiguracjaId` „zawsze jest identyfikatorem konfiguracji
wbudowanej”. Dokument z własnej konfiguracji ma tu GUID konfiguracji, z której ją utworzono, a własny GUID trafia do
`KonfiguracjaRzeczywistaId`. Własna konfiguracja paragonu wchodzi więc do reguły tak samo jak w Subiekcie.

**FS wystawiona osobno.** Ustawia `DokumentDS_DokumentPochodny_Id` tylko FS wystawiona „do paragonu”. FS wystawiona
osobno nie zdejmuje PA z listy, tak samo jak w Subiekcie.

**Próg** 2027-01-01 jest stałą w kodzie (`ReceiptInvoicingRules.Threshold`), bez przełącznika w konfiguracji. SQL
dostaje go jako parametr, więc testy podają inną datę.

## Zapytanie SQL

`ReceiptInvoicingReader`: jedno zapytanie do bazy firmy z klucza (`ISferaService.GetConnectionString`), poza wątkiem
SDK, jak lot-trace, z limitem 60 s. Wszystkie wartości (trzy konfiguracje, próg, zakres, `id`) idą jako parametry.
SQL wybiera tylko kandydatów: `KonfiguracjaId IN (…)`, `DataWprowadzenia >= @threshold`, zakres dat. Status liczy
reguła, a zakres oddziału nakłada `ReceiptInvoicingRules.Rows`. Joiny pochodzą z listy Subiekta (tu jako `LEFT JOIN`):
`PodmiotHistorie`, `Waluty`, `StatusyDokumentow`, `JednostkiOrganizacyjne` oraz FS z `DokumentDS_DokumentPochodny_Id`.

Wszystkie kolumny istnieją w dokumentacji bazy 62.0.0 i 63.0.0 z tymi samymi typami. Kod nie używa typów SDK 63, więc
działa na bazie 62 przed aktualizacją i na 63 po niej. Uwaga: `main` od 8aace24 (`WalidatorNumeruKsef`) buduje się
już tylko na SDK 63.

## Sprawdzenie na kopii bazy

`ReceiptInvoicingDatabaseTests` uruchamia się tylko ze zmienną `NEXO_RECEIPTS_TEST_CONNECTION` (connection string do
kopii, tylko odczyt). `NEXO_RECEIPTS_TEST_THRESHOLD` (domyślnie 2026-11-01) przesuwa próg wstecz.

- `TheRuleMatchesSubiektsSqlReceiptByReceipt`: odczyt mostu i reguła C# kontra wyrażenie Subiekta, wykonane dosłownie
  na tej samej bazie, dokument po dokumencie. Wypisuje liczby `required` i `invoiced`.
- `ReceiptsOf2026ByConfiguration`: PA z 2026 według `KonfiguracjaId`, `KonfiguracjaRzeczywistaId` i symbolu
  konfiguracji, z informacją, czy wchodzą do reguły.

Wynik zawiera tylko liczby i GUID-y, bez numerów, nazw i NIP-ów.

```
dotnet test tests/NexoSferaApi.Tests --filter FullyQualifiedName~ReceiptInvoicingDatabaseTests --logger "console;verbosity=detailed"
```
