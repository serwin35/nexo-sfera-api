# Stan magazynu na koniec dnia dla wszystkich kart (`stock-history`)

Notatka z 13.12.2026: SDK 62.0.0.9537 (metadane, IL, dokumentacja bazy), kod mostu. Tylko odczyt, nic nie było
uruchomione na bazie Nexo. Cel: porównać stany na koniec lat 2021–2025 między ILUO a Subiektem nexo, karta po karcie,
żeby wiedzieć, ile się zmieniło i co trzeba wyjaśnić.

## Po co nowy odczyt

- `GET /api/inventory/stock-at-date` odpowiada dla jednej karty i stoi na `IMagazynier.IloscWolna` /
  `IloscDostepna(D)`. To liczby „ile można wydać w dniu D”, a nie stan na koniec dnia D: według analizy z 9.12 data
  ogranicza w nich tylko przychody, a rozchody z każdego dnia się liczą [unverified tutaj].
- `GET /api/reports/inventory/turnover` i `GET /api/inventory/stock/*` pokazują stan dzisiejszy (`StanyMagazynowe`).
- `stock-history` liczy stan na koniec dowolnego dnia dla wszystkich kart magazynu, z ruchu magazynowego, tak jak liczy
  go raport Nexo „Remanent na dzień”.

## Zapytanie i odpowiedź

```
GET /api/inventory/stock-history?date=2025-12-31&warehouse=MG&onlyNonZero=true&pageSize=20000
GET /api/inventory/stock-history?date=2025-12-31&warehouse=MG&productSymbol=DMSUDKP03820_10
```

- `date` (wymagana, `yyyy-MM-dd`): stan na **koniec** tego dnia.
- `warehouse`: symbol magazynu, domyślnie MG.
- `productSymbol`: tylko ta karta (dokładny symbol). Karta bez ruchu do tego dnia wraca z zerami; nieznany symbol to
  404.
- `page`, `pageSize` (domyślnie 1, 1000; najwyżej 20000): karty po symbolu (porządek porządkowy, bez kultury), potem
  po id.
- `onlyNonZero=true`: bez kart ze stanem 0.
- `groupBy=documentSymbol` i opcjonalnie `from=yyyy-MM-dd`: rozbicie ruchu na rodzaje dokumentów (niżej). `from` bez
  `groupBy` to 400, bo `from` ogranicza tylko rozbicie.

Każda pozycja (`items[]`): `productId`, `productSymbol`, `productName`, `unit`, `receivedQuantity`, `issuedQuantity`,
`stockQuantity` = przyjęte − wydane, `receivedValue`, `issuedCost`, `stockValue` = wartość przyjęć − koszt wydań,
`receiptRows`, `issueRows` (liczba wierszy `Przychody` / `Rozchody`).

Nagłówek: `date`, `movementsBefore` (granica, patrz niżej), `warehouseSymbol`, `warehouseName`, `dateField`, `rule`,
`readAt`, `page`, `pageSize`, `totalCount`, `totalPages`, `totals` (sumy po wszystkich stronach),
`cancelledDocumentMovements`, `warnings`.

Błędy: 400 z listą wszystkich powodów naraz (zła data, `page`, `pageSize`); 404 jednym tekstem dla braku magazynu i
magazynu poza oddziałami klucza; 404 dla nieznanej karty; 500 gdy odczyt się nie udał (szczegóły w logu mostu) albo gdy
anulowane dokumenty trzymają więcej niż 2000 wierszy ruchu (most wtedy nie liczy, zamiast liczyć źle).

## Reguła: co się liczy

1. **Przychody** (`Przychody`) magazynu z `Data` przed `movementsBefore` (D + 1 dzień, 00:00): dostawy (PZ, PW),
   zwroty (przychód ze `Zwrot` / `RozchodZrodlowy`, np. KWZ, korekty paragonów), przyjęcia MM. Kolumna: „data, z którą
   przychód wchodzi na magazyn” [doc].
2. **Minus rozchody** (`Rozchody`) wzięte z tych przychodów, które należą do wydania (`Rozchod.Wydanie` ustawione) i
   mają `Data` przed tą samą granicą („data, z którą wydawany jest asortyment” [doc]). Rozchód nie może być wcześniejszy
   niż jego przychód (reguła egzekutora), więc rozchód zawsze idzie za swoim przychodem.
3. **Nie liczą się**: rezerwacje (`Rozchod` bez `Wydanie`, z `Rezerwacja`) i dyspozycje (bez `Wydanie`, z
   `SesjaRezerwujaca`, chwilowe). To nie ruch magazynowy, tylko blokada dostawy.
4. **Dokumenty anulowane** (status z `StatusDokumentu.Uniewazniony`): ruch, który Nexo jeszcze dla nich trzyma, jest
   pomijany po id i wymieniany w `cancelledDocumentMovements` (wiersze przychodów, wiersze rozchodów, dokumenty; z
   oddziałów spoza klucza tylko liczba). Ustawienie statusu anulującego daje dokumentowi skutek magazynowy tego statusu
   (zwykle „brak”), a Nexo zdejmuje wtedy ruch (IL z gałęzi anulowania), więc oczekiwane jest **zero**. Co most bierze:
   wiersze `Wydanie.Rozchody` pozycji anulowanego dokumentu, przychody jego dostaw (`Przyjecie.Partie[].Przychody`, bez
   zwrotów i bez przychodów z rozchodu) i przychody jego zwrotów (`Zwroty[].Przychody`). Pominięty przychód odpada
   razem z rozchodami z niego (stan liczony jest po przychodach, jak w raporcie), także z rozchodami dokumentów
   nieanulowanych; tych most nie wylicza osobno.
5. **Bufor / niezatwierdzone**: SDK 62 nie ma typowanego stanu „w buforze” ani na `Dokument`, ani na
   `StatusDokumentu`. Dokument, którego status nie daje skutku magazynowego (`SkutekMagazynowyWydania` /
   `SkutekMagazynowyPrzyjecia` = brak albo rezerwacja), nie ma wierszy z `Wydanie`, więc jego „wydanie” się nie liczy.
   Czy status ze skutkiem „rezerwacja” dla przyjęcia zostawia wiersze `Przychody` [unverified]: jeśli tak, liczy je i
   raport Nexo, i most.

Ilości są w jednostce magazynowej karty (`Przychody.Ilosc`, `Rozchody.Ilosc`: „w jednostce magazynowej” [doc]).
`unit` to symbol jednostki magazynowej karty (`Asortyment.JednostkaMagazynowa`), a bez niej podstawowej; `null`, gdy
Nexo nie ma żadnej (bez zgadywania „szt.”).

## Skąd ta reguła: raport Nexo „Remanent na dzień”

`InsERT.Moria.Asortymenty.RaportRemanentuNaDzien.PobierzDaneWstepneZoptymalizowane` (InsERT.Moria.Asortymenty.dll,
odczytane z IL):

- bierze przychody `p` z `p.Data <= DataRemanentu` i magazynem z wybranych;
- stan przychodu = `p.Ilosc − Σ p.Rozchody.Where(r => r.Data <= DataRemanentu && (r.Wydanie != null || (rezerwacje
  dostaw zaznaczone && r.Rezerwacja != null && !r.Rezerwacja.Ilosciowa))).Ilosc`;
- grupuje po karcie (`Przychod.Asortyment`);
- nie filtruje po statusie dokumentu;
- w trybie „towary w drodze” (`SposobPokazywaniaTowarowNaRemanencie` 1–3) dokłada towar MM w drodze; domyślnie
  (`NaMagazynie`) liczy tylko przychody i rozchody, jak most.

UI (`RemanentNaDzienDataSource`) ustawia `DataRemanentu` z `IDataSystemowa.KontekstDaty()`.

Różnice mostu wobec raportu:

| | Raport Nexo | Most |
|---|---|---|
| Granica dnia | `Data <= DataRemanentu` | `Data < D + 1 dzień` (cały dzień D). To samo, gdy daty są o północy. Wiersze z godziną liczy `totals.receiptRowsWithTimeOfDay` / `issueRowsWithTimeOfDay` i ostrzega. |
| Anulowane dokumenty | liczy ich ruch | pomija i wymienia (oczekiwane zero) |
| „Uwzględnij rezerwacje dostaw” | opcja | nie (rezerwacja to nie ruch) |
| Towary w drodze (MM) | opcja | nie (towar na magazynie, jak domyślnie) |

## Rozbicie na dokumenty (`groupBy=documentSymbol`)

```
GET /api/inventory/stock-history?date=2025-12-31&warehouse=MG&groupBy=documentSymbol&from=2025-01-01&onlyNonZero=true&pageSize=20000
```

Po co: wyjaśnić różnicę z ILUO rodzajem dokumentu (PZ, WZ, MM, korekty…) bez pobierania tysięcy dokumentów.

- Stan (`stockQuantity`, wartości) liczy się zawsze od pierwszego ruchu. Rozbicie obejmuje ruch z datą od `from`
  (domyślnie od pierwszego ruchu) do końca `date`, z tymi samymi regułami (tylko wydania, bez anulowanych dokumentów).
- Każda pozycja dostaje `periodReceivedQuantity`, `periodIssuedQuantity` (ruch w okresie liczony bez dokumentów),
  `byDocumentSymbol[]` = `{documentSymbol, receivedQuantity, issuedQuantity, receiptRows, issueRows}` i
  `breakdownAddsUp`. `totals` dostają to samo zsumowane po wszystkich kartach (`totals.byDocumentSymbol`,
  `productsWithUnreliableBreakdown`). Nagłówek: `groupBy`, `breakdownFrom`.
- `documentSymbol` to `Dokument.Symbol`, „symbol pobrany z wbudowanej konfiguracji dokumentu” [doc]; dokument z
  własnej konfiguracji ma swój symbol w `SymbolRzeczywisty`, którego most tu nie używa.
- Dokument ruchu to dokument pozycji, która go trzyma:
  - przychód ze zwrotu (`Przychod.Zwrot` ustawione): pozycja zwrotu, `Zwrot.PozycjaDokumentu`
    (`Zwroty.PozycjaDokumentuId`, wiele do jednego, bez duplikatów) [doc, meta]; zwrot idzie więc do swojej korekty
    (np. KWZ), a nie do PZ swojej partii;
  - inny przychód: pozycja jego dostawy, `Partia.Przyjecie.PozycjaDokumentu` (`PozycjeDokumentu.Przyjecie_Id`) [doc];
  - rozchód: pozycja wydania, `Rozchod.Wydanie.PozycjaDokumentu` (`PozycjeDokumentu.Wydanie_Id`) [doc]. Tak samo czyta
    wydania raport Nexo (`Pozycje[].Wydanie.Rozchody`) [IL].
  - Przesunięcie to para dokumentów `DokumentMMW` (pozycje z wydaniem) i `DokumentMMP` [IL raportu], więc MM
    pokaże się jako dwa symbole (jakie dokładnie: [unverified], przypuszczalnie MMW i MMP).
- `unknown`: ruch, którego żadna pozycja dokumentu nie trzyma. Przypuszczalnie: przychody bez dostawy, wydania
  „ruchu wewnętrznego” przy przenoszeniu rezerwacji (`Wydanie.RuchWewnetrzny`), udziały produkcyjne
  (`UdzialyProdukcyjne.Wydanie_Id` / `Przyjecie_Id`) [unverified]. Liczba takich wierszy idzie do `warnings`.
- Kontrola: `PozycjeDokumentu.Przyjecie_Id` i `Wydanie_Id` nie mają w dokumentacji bazy ograniczenia unikalności. Gdyby
  dwie pozycje (np. PZ i FZ) wskazywały tę samą dostawę albo to samo wydanie, SQL zwróci ruch dwa razy. Dlatego rozbicie
  każdej karty jest porównane z jej ruchem w okresie liczonym bez dokumentów: niezgodność daje `breakdownAddsUp: false`,
  licznik w `totals` i ostrzeżenie z symbolami kart (do 20). Takiego rozbicia nie używać.
- Dwa dodatkowe zapytania SQL (przychody i rozchody, każde jedno `GROUP BY` po karcie i symbolu), razem najwyżej 8.

## Wartość

Jak w raporcie: koszt jednostkowy przychodu na dzień D to koszt dostawy jego partii (`Partia.Przyjecie`):

- ostatnia korekta kosztu z datą do końca D (`Przyjecie.KorektyKosztow`, najwyższe `KosztPrzyjecia.Lp`; „koszt z
  najwyższym Lp dla danego przyjęcia jest aktualnym kosztem przyjęcia, dla kosztu pierwotnego Lp = 0” [doc]), a bez niej
  koszt pierwotny (`KosztPierwotny`), jako `Wartosc × Kurs / Ilosc` (0, gdy `Ilosc` = 0);
- plus koszty dodatkowe z datą do końca D (`Σ KosztDodatkowy.Wartosc × Kurs`) na jednostkę dostawy
  (`Przyjecie.Ilosc`, 0, gdy 0).

`receivedValue` = Σ ilość przychodu × koszt jednostkowy, `issuedCost` = Σ ilość rozchodu × koszt jednostkowy jego
przychodu, `stockValue` = różnica przed zaokrągleniem, czyli stan × koszt magazynowy na dzień. Przychód bez dostawy
(`Partia` albo `Przyjecie` puste) liczy się w ilości, a jego wartość to 0, jak w raporcie
(`totals.receiptRowsWithoutDelivery` i ostrzeżenie). Wartości w PLN, na pozycji zaokrąglone do groszy (połówki od
zera); sumy w `totals` zaokrąglone raz z dokładnej sumy, więc suma pozycji może się różnić o grosze. Wydruk raportu
Nexo może zaokrąglać inaczej [unverified].

## Oddziały (klucz z `AllowedBranches`)

Magazyn jest widoczny, gdy kluczowi przyznano jedną z jednostek organizacyjnych, które go używają
(`Magazyn.JednostkiOrganizacyjne`: „jeden magazyn może być wykorzystywany przez wiele jednostek organizacyjnych” [doc]).
Inaczej 404 tym samym tekstem co brak magazynu. Magazyn, którego nie używa żadna jednostka, nie należy do żadnego
oddziału, więc czyta go każdy klucz (ta sama reguła odczytu co dokumenty w #126: klucz z oddziałami nie może stracić z
oczu czegoś, czego żaden oddział nie posiada). Jednostka bez symbolu nie pasuje do żadnego oddziału (fail closed). Stan
wspólnego magazynu obejmuje ruch wszystkich oddziałów (to jeden stan). Anulowane dokumenty z oddziałów spoza klucza są
tylko liczone; dokument bez jednostki jest wymieniony.

## Zapytania, wydajność, spójność

- Najwyżej 6 zapytań SQL: magazyn, karta (z `productSymbol`), trzy na ruch anulowanych dokumentów, jedno z sumami po
  kartach (`GROUP BY`, podzapytania na rozchody i koszt dostawy); z rozbiciem na dokumenty dwa więcej. Żadna encja nie jest materializowana, nic nie jest
  zapisywane ani rezerwowane.
- Każda strona liczy wszystko od nowa (sumy i porządek wymagają wszystkich kart), więc do porównania: `onlyNonZero=true`
  i duże `pageSize`.
- Odczyty nie są jedną migawką. Nie porównuj w trakcie zapisów z datą wsteczną (migracja ILUO): strony mogłyby się nie
  zgadzać; `readAt` mówi, kiedy liczono.
- Zapytanie trzyma kolejkę SDK mostu na czas liczenia; czas na bazie produkcyjnej nieznany [unverified].
- Tłumaczenie na SQL sprawdzone tylko w IL Entity Framework z SDK: agregaty nad podzapytaniami dostają zapytanie
  wewnętrzne (`GroupByAggregatesNeedInnerQuery` w InsERT.Mox.EntityFramework.Ms.SqlServer), pusta lista `Contains` to
  stała „fałsz” (`ContainsTranslator.TranslateContains`), więc `NOT IN` bez anulowanych niczego nie odfiltrowuje.

## Pierwsze użycie: protokół

Zanim użyjesz dat historycznych:

1. **Dziś**: `GET /api/inventory/stock-history?date=<dziś>&warehouse=MG&onlyNonZero=true&pageSize=20000`. Zapisz czas
   odpowiedzi, `readAt`, `totals` i `warnings`. `cancelledDocumentMovements` powinno być puste; wiersze z godziną
   (`receiptRowsWithTimeOfDay`, `issueRowsWithTimeOfDay`) rozstrzygają, czy daty ruchu niosą godzinę.
2. **Pięć kart** (różne przypadki: dużo dostaw, zwrot, MM, rezerwacja ZK, korekta kosztu): porównaj `stockQuantity` z
   `GET /api/inventory/stock/product/{id}?warehouseSymbol=MG` (`stockQuantity` tam = `IloscDostepna +
   IloscZarezerwowanaIlosciowo + IloscZadysponowana` ze `StanyMagazynowe`, stan na teraz). **Muszą być równe.**
   Dopuszczalne różnice tylko: rezerwacje dostaw karty (`IloscZarezerwowanaDostawowo`, `stock/product` ich nie
   dodaje [unverified], więc wybierz karty bez nich albo sprawdź je w Subiekcie), ruch z datą po dziś, ruch anulowanych
   dokumentów z nagłówka. Każda inna różnica: stop, nie używać dat historycznych, zgłosić.
3. **Raport Nexo** „Remanent na dzień” (magazyn MG, towary na magazynie, bez rezerwacji dostaw) na jeden koniec roku dla
   2–3 tych kart: ilość i wartość mają się zgadzać (wartość do groszy).
4. Rozbicie: `groupBy=documentSymbol&from=<1 stycznia>` dla dzisiejszej daty. `totals.productsWithUnreliableBreakdown`
   ma być 0; sprawdź, jakie symbole wyszły (zwłaszcza MM i korekty) i ile wierszy jest w `unknown`. Dla jednej karty z
   MM porównaj z listą jej dokumentów w Subiekcie.
5. Dopiero potem 2021-12-31 … 2025-12-31 (rozbicie z `from` = 1 stycznia danego roku). Przy każdym roku czytaj
   `warnings` (godzina w datach, anulowane dokumenty, ujemne stany, przychody bez dostawy, `unknown`, rozbicie, które
   się nie sumuje).

## Niezweryfikowane

- Czy `Przychody.Data` / `Rozchody.Data` niosą godzinę (punkt 1 protokołu to rozstrzygnie) i jaką godzinę ma
  `DataRemanentu` w raporcie Nexo.
- Jaki skutek magazynowy daje każdy status anulujący i czy anulowanie zawsze zdejmuje ruch (sekcja
  `cancelledDocumentMovements` to pokaże).
- Czy status bez skutku magazynowego przyjęcia (bufor) zostawia wiersze `Przychody`.
- Czy przychód MM do magazynu nie ma pustego `RozchodZrodlowy` przy partii dostawy anulowanej PZ (wtedy mógłby wpaść do
  ruchu anulowanego dokumentu); bez anulowanych dokumentów nieistotne.
- SQL generowany przez EF z SDK na tej bazie i jego czas; limit czasu polecenia.
- Skala dzielenia `decimal` w SQL wobec raportu (różnice rzędu groszy na wartości).
- Czy `StanyMagazynowe.IloscDostepna` pomniejsza rezerwacje dostaw.
- Teza z briefu, że `IloscDostepna(D)` ogranicza datą tylko przychody.
- Rozbicie: czy któraś dostawa albo wydanie ma dwie pozycje dokumentu (kontrola `breakdownAddsUp` to wychwyci), jakie
  symbole mają dokumenty MM i co trafia do `unknown`.
