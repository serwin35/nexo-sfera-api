# Sprzedaż sklepu: `POST /api/documents/shop-sale` i `GET /api/documents/by-reference/{key}`

Kontrakt dla klienta (WolfFire, krok W-2b). Most wystawia FS albo PA za jednym zamówieniem sklepu, bez ZK w Nexo,
jednym żądaniem z kluczem idempotencji. Źródło: ADR COD-3982 rew. 5, sekcja 4.1, i uwaga 3 w sekcji 10. Kod:
`ShopSalesController`, `ShopSaleCreator` (SDK), `ShopSaleRules` (reguły bez SDK), `DocumentByReference`.

`POST /api/documents/sales-invoice` i `/receipt` (migracja ILUO) działają jak dotąd i nie dzielą z tą ścieżką kodu.

## Żądanie

| Pole | Wymagane | Reguła |
|---|---|---|
| `referenceKey` | tak | 1–50 znaków `A-Z a-z 0-9 : _ -`, zapis w `Dokument.NumerReferencyjny`. Format `wfshop:{id}:{n}` należy do WolfFire, most go nie wymusza. Klucze porównywane są dokładnie, z wielkością liter |
| `documentType` | tak | `FS` albo `PA` |
| `customerId` | FS: tak, PA: nie | ID podmiotu Nexo. Przy PA pole jest odrzucane |
| `warehouseSymbol` | tak | symbol magazynu Nexo, np. `MG` |
| `saleDate` | tak | `yyyy-MM-dd`, nie później niż dziś (dzień hosta mostu). Trafia do `DataSprzedazy`, bez synchronizacji z datą wystawienia |
| `items[]` | tak, 1–500 | `productId` (ID karty), `quantity` (napis, > 0, do 4 miejsc), `priceGross` (napis, ≥ 0, do 2 miejsc), opcjonalny `itemRef` (reguła klucza, unikalny w żądaniu) |
| `payment` | tak | `methodId` (ID formy płatności Nexo), `status`: `paid` albo `due`; `dueDate` (`yyyy-MM-dd`, nie przed `saleDate`) tylko przy `due` |
| `invoiceForm` | nie | `Papierowa` albo `KSEF`, tylko przy FS. Brak albo `null`: forma domyślna Nexo |
| `externalNumber` | nie | do 64 znaków, `Dokument.NumerZewnetrzny` |
| `notes` | nie | do 4000 znaków, `Dokument.Uwagi` |
| `issueDate`, `documentNumber` | — | odrzucane (400). Data wystawienia to dzień zapisu, numer nadaje Nexo |

Liczby, które trafiają na dokument, są napisami dziesiętnymi z kropką (`"12.30"`), bez wykładnika i separatora tysięcy.
Ilość jest w **jednostce podstawowej karty** Nexo.

## Odpowiedzi `POST`

Koperta jak wszędzie w moście: `success`, `data`, `message`, `errors`.

| Kod | Znaczenie | Co robi klient |
|---|---|---|
| `201` | dokument zapisany, `data.replayed: false`, nagłówek `Location` z odczytem po kluczu | zapisuje powiązanie |
| `200` | dokładnie ten klucz jest już na dokumencie tego samego typu i tego samego nabywcy (przy PA: bez nabywcy), `data.replayed: true`; nic nie powstało | zapisuje powiązanie z tym dokumentem; patrz `isCanceled` niżej |
| `400` | żądanie ma zły kształt; nic nie dotarło do Nexo; `errors` nazywa pola | poprawia żądanie, nie ponawia bez zmian |
| `409` | klucz jest na innym typie, u innego nabywcy (także na PA z nabywcą), na kilku dokumentach albo na dokumencie z kluczem innej wielkości liter; `data` to lista (`id`, `fullNumber`, `symbol`, `referenceKey`, `customerId`, `isCanceled`); nic nie powstało | kolejka ręczna |
| `422` | Nexo nie wystawi dokumentu tak, jak go zamówiono; `errors` to wszystkie przyczyny; nic nie zapisano, numer nie został zużyty | kolejka ręczna z przyczynami |
| `503` | wyszukanie klucza się nie udało; nic nie próbowano | ponowienie później |
| `500` | wynik nieznany (wyjątek w trakcie albo przy `Zapisz()`); szczegóły tylko w logu mostu | **najpierw** `GET by-reference`, dopiero potem ewentualne ponowienie |
| `401` | brak albo zły klucz API | — |

Ponowienie po timeoucie albo 500 wysyła **to samo** żądanie (ten sam klucz, typ i nabywca). Jeśli pierwsze dotarło
do Nexo, drugie dostaje `200` z `replayed: true`, a nie drugi dokument.

### Przyczyny 422

- nieznany magazyn, nabywca, produkt albo forma płatności (także nieaktywna);
- forma płatności nie pasuje do statusu: `paid` wymaga formy natychmiastowej, `due` formy odroczonej
  (`TypPlatnosci.Odroczony`), albo Nexo nie pozwala jej dodać (`CzyMoznaDodacPlatnosc`);
- po `Przelicz()` cena brutto po rabacie (`Cena.BruttoPoRabacie`) albo wartość pozycji (`Wartosc.BruttoPoRabacie`)
  różni się od żądanej o grosz lub więcej. Rabat kontrahenta, promocja albo cena sztywna dają 422: **most nie zeruje
  rabatów i nie poprawia ceny Nexo**, więc nabywca z rabatem w Subiekcie dostaje stałe 422;
- suma brutto dokumentu albo kwota do zapłaty różni się od sumy żądania;
- brak stanu: suma ilości karty towarowej ze wszystkich pozycji większa niż `IMagazynier.IloscWolna` w magazynie
  w chwili żądania. Most czyta stan przed dodaniem pozycji. **Karty usługowe** (`RodzajAsortymentu.CzyUsluga()`, np.
  personalizacja, wysyłka) nie są sprawdzane. Karta, której rodzaju nie da się odczytać, jest sprawdzana jak towar;
- dokument nie ma dokładnie jednej płatności żądanej formy na całą kwotę (płatność domyślna z kartoteki nabywcy też
  się liczy), albo termin płatności odroczonej różni się od `dueDate`;
- Nexo nie zachował liczenia od brutto, daty sprzedaży albo formy faktury;
- `Zapisz()` odmówił: komunikaty walidacji Nexo.

Różnica zaokrągleń między mostem a Nexo kończy się fałszywym 422 (dokument ręczny), nigdy dokumentem z inną kwotą.

## Odczyt po kluczu: `GET /api/documents/by-reference/{key}`

Klucz w ścieżce zakodowany (`wfshop%3A1234%3A1`).

| Kod | Znaczenie |
|---|---|
| `200` | dokładnie jeden dokument z kluczem: `data` jak w `POST` (bez `replayed`) |
| `404` | wyszukanie się udało i żaden dokument nie ma klucza |
| `409` | kilka dokumentów ma klucz albo jeden ma go w innej wielkości liter (baza porównuje klucze bez wielkości liter); `data` to lista |
| `503` | wyszukanie się nie udało. **Nie** oznacza „brak dokumentu” |
| `400` | klucz, którego most nie zapisałby (reguła z tabeli żądania) |

Wyszukanie obejmuje dokumenty każdego typu (jedno zapytanie SQL po `NumerReferencyjny`), więc klucz wpisany ręcznie
na innym dokumencie też daje konflikt.

## Dokument w odpowiedzi

`id`, `fullNumber`, `symbol` (`FS`/`PA`), `referenceKey`, `customerId`, `issueDate`, `saleDate`
(`yyyy-MM-dd`), `externalNumber`, `totalNet`, `totalGross`, `amountToPay`, `invoiceForm`, `isCanceled`, `replayed`
(tylko `POST`), `items[]` (`id`, `lp`, `itemRef`, `productId`, `quantity`, `priceGross`, `valueGross`).

- `itemRef` pochodzi z `PozycjaDokumentu.NumerReferencyjny`, a pozycje idą w kolejności żądania (`lp` od 1). Gdy
  `itemRef` jest `null` (pozycja bez referencji albo zmieniona w Subiekcie), klient przypisuje pozycje po `lp`
  z zamrożonego żądania.
- `200` z `replayed: true` i `isCanceled: true` **nie** jest wystawioną sprzedażą: dokument z tym kluczem anulowano.
  O „Wystaw ponownie” z kolejnym numerem klucza decyduje klient.
- Żadne pole dokumentu nie spada do wartości domyślnej (`0`, `null`, pusta lista), gdy odczytu nie da się wykonać:
  odpowiedź jest wtedy `503` (odczyt po kluczu) albo `500` (wynik nieznany po zapisie). Wyjątek: `invoiceForm` jest
  `null`, gdy formy nie da się odczytać, jak w każdej odpowiedzi z dokumentem mostu. `isCanceled: null` znaczy dokument
  bez statusu.

## Ograniczenia

- `IloscWolna` nie odejmuje rezerwacji ilościowych, np. z ZK. Przy 7 wolnych i 2 zarezerwowanych kontrola przepuści
  sprzedaż 7 sztuk, a Nexo wyda najwyżej 5. Co wtedy robi `Zapisz()`, sprawdzi próba na żywym Nexo.
- Klucz nie jest unikalny w bazie Nexo. Jedna praca na wątku SDK łączy sprawdzenie klucza i `Zapisz()` dla żądań tego
  mostu, ale nie chroni przed Subiektem ani innym programem, który zapisze ten sam `NumerReferencyjny`. Taki przypadek
  kończy się 409.
- Wyszukanie po `NumerReferencyjny` przeszukuje tabelę dokumentów w SQL (bez indeksu po tej kolumnie). Czas mierzy
  próba P-1 na kopii bazy.
- Zachowania SDK (jeden dokument przy ponowieniu, niezużyty numer przy 422, rabat, stan, usługi, PA bez drukarki
  fiskalnej) sprawdzają próby P-1…P-10 na kopii bazy (W-4). Testy mostu sprawdzają reguły i kontrakt HTTP z atrapą SDK.
