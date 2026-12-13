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
- `page`, `pageSize` (domyślnie 1 i 20000, czyli cały magazyn w jednym wywołaniu; najwyżej 20000): karty po symbolu
  (porządek porządkowy, bez kultury), potem po id.
- `onlyNonZero=true`: bez kart ze stanem 0.
- `groupBy=documentSymbol` i opcjonalnie `from=yyyy-MM-dd`: rozbicie ruchu na rodzaje dokumentów (niżej). `from` bez
  `groupBy` to 400, bo `from` ogranicza tylko rozbicie.

Każda pozycja (`items[]`): `productId`, `productSymbol`, `productName`, `unit`, `receivedQuantity`, `issuedQuantity`,
`stockQuantity` = przyjęte − wydane, `receivedValue`, `issuedCost`, `stockValue` = wartość przyjęć − koszt wydań,
`receiptRows`, `issueRows` (liczba wierszy `Przychody` / `Rozchody`).

Nagłówek: `date`, `movementsBefore` (granica, patrz niżej), `warehouseSymbol`, `warehouseName`, `dateField`, `rule`,
`readAt`, `page`, `pageSize`, `totalCount`, `totalPages`, `totals` (sumy po wszystkich stronach),
`cancelledDocumentMovements`, `warnings`.

Błędy: 400 z listą wszystkich powodów naraz (zła data, `page`, `pageSize`, `from`, `groupBy`); 404 jednym tekstem dla
braku magazynu i magazynu poza oddziałami klucza; 404 dla nieznanej karty; 500, gdy odczyt się nie udał, także po
przekroczeniu limitu czasu polecenia SQL (szczegóły w logu mostu; niżej „Zapytania, wydajność, spójność”).

## Reguła: co się liczy

1. **Przychody** (`Przychody`) magazynu z `Data` przed `movementsBefore` (D + 1 dzień, 00:00): dostawy (PZ, PW),
   zwroty (przychód ze `Zwrot` / `RozchodZrodlowy`, np. KWZ, korekty paragonów), przyjęcia MM. Kolumna: „data, z którą
   przychód wchodzi na magazyn” [doc].
2. **Minus rozchody** (`Rozchody`) wzięte z tych przychodów, które należą do wydania (`Rozchod.Wydanie` ustawione) i
   mają `Data` przed tą samą granicą („data, z którą wydawany jest asortyment” [doc]). Rozchód nie może być wcześniejszy
   niż jego przychód (reguła egzekutora), więc rozchód zawsze idzie za swoim przychodem.
3. **Nie liczą się**: rezerwacje (`Rozchod` bez `Wydanie`, z `Rezerwacja`) i dyspozycje (bez `Wydanie`, z
   `SesjaRezerwujaca`, chwilowe). To nie ruch magazynowy, tylko blokada dostawy.
4. **Dokumenty anulowane** (status z `StatusDokumentu.Uniewazniony`): ruch, który Nexo jeszcze dla nich trzyma,
   **liczy się**, jak w raporcie Nexo (raport nie filtruje po statusie), i jest wymieniany jako ostrzeżenie w
   `cancelledDocumentMovements`: liczba wierszy przychodów i rozchodów, `products[]` z ilościami na kartę
   (`receivedQuantity`, `issuedQuantity`), dokumenty (z oddziałów spoza klucza tylko liczba). Ustawienie statusu
   anulującego daje dokumentowi skutek magazynowy tego statusu (zwykle „brak”), a Nexo zdejmuje wtedy ruch (IL z gałęzi
   anulowania), więc oczekiwane jest **zero**. Co most wymienia: wiersze `Wydanie.Rozchody` pozycji anulowanego
   dokumentu, przychody jego dostaw (`Przyjecie.Partie[].Przychody`, bez zwrotów i bez przychodów z rozchodu) i
   przychody jego zwrotów (`Zwroty[].Przychody`); wiersz osiągalny przez dwie pozycje liczy się raz. Pomijanie byłoby
   błędem: przy pominiętym przychodzie anulowanej PZ zostałyby odjęte ważne wydania z niego (przykład z gate B: PZ
   anulowana 10, ważna WZ 4 z niej, inny przychód 5; Nexo 11, pominięcie dałoby 5).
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
| Anulowane dokumenty | liczy ich ruch | liczy i wymienia z ilościami na kartę (oczekiwane zero) |
| „Uwzględnij rezerwacje dostaw” | opcja | nie (rezerwacja to nie ruch) |
| Towary w drodze (MM) | opcja | nie (towar na magazynie, jak domyślnie) |

## Rozbicie na dokumenty (`groupBy=documentSymbol`)

```
GET /api/inventory/stock-history?date=2025-12-31&warehouse=MG&groupBy=documentSymbol&from=2025-01-01&onlyNonZero=true&pageSize=20000
```

Po co: wyjaśnić różnicę z ILUO rodzajem dokumentu (PZ, WZ, MM, korekty…) bez pobierania tysięcy dokumentów.

- Stan (`stockQuantity`, wartości) liczy się zawsze od pierwszego ruchu. Rozbicie obejmuje ruch z datą od `from`
  (domyślnie od pierwszego ruchu) do końca `date`, z tymi samymi regułami (tylko wydania; ruch anulowanych dokumentów
  liczy się jak w stanie). Bez `groupBy` most nie liczy ani rozbicia, ani sum okresu.
- Każda pozycja dostaje `periodReceivedQuantity`, `periodIssuedQuantity` (ruch w okresie liczony bez dokumentów),
  `byDocumentSymbol[]` = `{documentSymbol, receivedQuantity, issuedQuantity, receiptRows, issueRows}` i
  `breakdownAddsUp`. `totals`: `periodReceivedQuantity` / `periodIssuedQuantity` po wszystkich kartach,
  `byDocumentSymbol` zsumowane **tylko po kartach, których rozbicie się sumuje**, `breakdownAddsUp` (czy sumuje się
  rozbicie każdej karty), `productsWithUnreliableBreakdown` i osobno `unreliableByDocumentSymbol` (rozbicie kart, które
  się nie sumują; nie używać). Nagłówek: `groupBy`, `breakdownFrom`.
- `documentSymbol` to `Dokument.Symbol`, „symbol pobrany z wbudowanej konfiguracji dokumentu” [doc]; dokument z
  własnej konfiguracji ma swój symbol w `SymbolRzeczywisty`, którego most tu nie używa.
- Dokument ruchu to dokument pozycji, która go trzyma:
  - przychód z `Zwrot` (zwrot; według przeglądu gate B także przyjęcie MM, które zachowuje przesuniętą partię
    [unverified na danych]): pozycja zwrotu, `Zwrot.PozycjaDokumentu` (`Zwroty.PozycjaDokumentuId`, wiele do jednego,
    bez duplikatów) [doc, meta]; zwrot idzie więc do swojej korekty (np. KWZ), a przyjęcie MM do MMP, a nie do PZ
    swojej partii;
  - przychód z rozchodu (`RozchodZrodlowy` ustawione) bez `Zwrot`: `unknown`. Zachowuje partię wydanego towaru, więc
    pozycja dostawy tej partii to pierwszy dokument partii (np. PZ), a nie dokument tego ruchu;
  - inny przychód: pozycja jego dostawy, `Partia.Przyjecie.PozycjaDokumentu` (`PozycjeDokumentu.Przyjecie_Id`) [doc];
  - rozchód: pozycja wydania, `Rozchod.Wydanie.PozycjaDokumentu` (`PozycjeDokumentu.Wydanie_Id`) [doc]. Tak samo czyta
    wydania raport Nexo (`Pozycje[].Wydanie.Rozchody`) [IL].
  - Przesunięcie to para dokumentów `DokumentMMW` (pozycje z wydaniem) i `DokumentMMP` [IL raportu], więc MM
    pokaże się jako MMW (wydanie z magazynu) i MMP (przyjęcie na magazyn); dokładne napisy [unverified].
- `unknown`: ruch, którego dokumentu most nie umie przypisać: przychody z rozchodu bez `Zwrot` (wyżej) i ruch, którego
  żadna pozycja dokumentu nie trzyma. Przypuszczalnie: przychody bez dostawy, wydania
  „ruchu wewnętrznego” przy przenoszeniu rezerwacji (`Wydanie.RuchWewnetrzny`), udziały produkcyjne
  (`UdzialyProdukcyjne.Wydanie_Id` / `Przyjecie_Id`) [unverified]. Liczba takich wierszy idzie do `warnings`.
- Kontrola: `PozycjeDokumentu.Przyjecie_Id` i `Wydanie_Id` nie mają w dokumentacji bazy ograniczenia unikalności. Gdyby
  dwie pozycje (np. PZ i FZ) wskazywały tę samą dostawę albo to samo wydanie, SQL zwróci ruch dwa razy. Dlatego rozbicie
  każdej karty jest porównane z jej ruchem w okresie liczonym bez dokumentów: niezgodność daje `breakdownAddsUp: false`,
  licznik w `totals`, `totals.breakdownAddsUp: false` i ostrzeżenie z symbolami kart (do 20). Taka karta nie wchodzi do
  `totals.byDocumentSymbol`, tylko do `totals.unreliableByDocumentSymbol`. Takiego rozbicia nie używać.
- Dodatkowe zapytania SQL: przychody i rozchody (każde jedno `GROUP BY` po karcie i symbolu), a z `from` jeszcze
  jedno z ruchem okresu bez dokumentów (do kontroli); razem najwyżej 9. Bez `from` okres to cały ruch, więc kontrola
  bierze sumy stanu.
- Rozbicie to dodatkowe zapytania na cały magazyn, więc wywołanie z `groupBy` mierz osobno (nie zakładaj czasu
  wywołania bez niego). Dla końca roku podawaj `from` = 1 stycznia tego roku (`from=2025-01-01&date=2025-12-31`), żeby
  rozbicie objaśniało ruch tego roku.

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
Nexo może zaokrąglać inaczej [unverified]; przy porównaniu z nim tolerowane jest do 0,01 zł na kartę (protokół, krok 2).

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
  kartach (`GROUP BY`, podzapytania na rozchody i koszt dostawy); z rozbiciem na dokumenty najwyżej 9. Żadna encja nie
  jest materializowana, nic nie jest zapisywane ani rezerwowane.
- Każda strona liczy wszystko od nowa (sumy i porządek wymagają wszystkich kart), dlatego domyślne `pageSize` to 20000:
  cały magazyn w jednym wywołaniu.
- Odczyty nie są jedną migawką. Nie porównuj w trakcie zapisów z datą wsteczną (migracja ILUO): strony mogłyby się nie
  zgadzać; `readAt` mówi, kiedy liczono.
- Jedno wywołanie trzyma wątek SDK mostu (inne wywołania, także WolfFire i migrator, czekają) przez wszystkie swoje
  zapytania. Każde zapytanie działa pod limitem czasu polecenia kontekstu Entity Framework z SDK:
  `SecureObjectContext.SetCommandTimeout` bierze `ITimeoutSettings.CommandTimeout` (nullable) [IL]; bez ustawienia
  obowiązuje domyślne ADO.NET, 30 s [unverified]. Zapytanie ponad limit kończy wywołanie błędem 500. Czas na bazie
  produkcyjnej nieznany [unverified]. Jeśli pierwsze użycie trwa dłużej niż ok. 20 s, sumy przechodzą na surowy SQL z
  jawnym limitem czasu (jak lot-trace, `CommandTimeout = 60`).
- Tłumaczenie na SQL sprawdzone tylko w IL Entity Framework z SDK: agregaty nad podzapytaniami dostają zapytanie
  wewnętrzne (`GroupByAggregatesNeedInnerQuery` w InsERT.Mox.EntityFramework.Ms.SqlServer), pusta lista `Contains` to
  stała „fałsz” (`ContainsTranslator.TranslateContains`).

## Pierwsze użycie: protokół

Zanim użyjesz dat historycznych. Zasady każdego kroku:

- **Poza godzinami pracy**, gdy WolfFire i migrator ILUO stoją; **jedno wywołanie naraz** (most ma jeden wątek SDK, a
  `stock` i `stock-history` skanują cały magazyn). Zapisz czas odpowiedzi.
- **500 z przekroczonym limitem czasu = stop**, bez ponawiania; zgłosić (przejście na surowy SQL z jawnym limitem).
  Odpowiedź dłuższa niż ok. 20 s też do zgłoszenia, nawet jeśli przeszła.
- **Klucz z oddziałami** (`AllowedBranches`): magazyn MG bez jednostki organizacyjnej czyta każdy klucz; MG z
  jednostkami tylko klucz, któremu przyznano jedną z nich, inaczej 404 jak dla braku magazynu. Przed krokiem 1 sprawdź,
  które to przypadek dla MG i użytego klucza; 404 przy kluczu bez oddziałów to błąd, nie zakres.

1. **Dziś, cała lista** wobec stanu bieżącego. `GET /api/inventory/stock-history?date=<dziś>&warehouse=MG` (domyślne
   `pageSize` 20000) i `GET /api/inventory/stock?warehouseSymbol=MG&pageSize=20000&refresh=true` (tam `stockQuantity`
   = `IloscDostepna + IloscZarezerwowanaIlosciowo + IloscZadysponowana` ze `StanyMagazynowe`). Porównaj po `productId`
   wszystkie karty; karta obecna tylko po jednej stronie ma mieć 0 po drugiej. **Każda niewyjaśniona różnica = stop**,
   nie używać dat historycznych, zgłosić. Wyjaśnione mogą być tylko: rezerwacje dostaw karty
   (`IloscZarezerwowanaDostawowo`, `stock` ich nie dodaje [unverified]), ruch z datą po dziś. Zapisz też `readAt`,
   `totals`, `warnings` i `cancelledDocumentMovements` (oczekiwane puste; wiersze z godziną,
   `receiptRowsWithTimeOfDay` / `issueRowsWithTimeOfDay`, rozstrzygają, czy daty ruchu niosą godzinę).
2. **Jeden koniec roku, cała lista** wobec eksportu raportu Nexo „Remanent na dzień” (magazyn MG, według symbolu,
   towary na magazynie, bez rezerwacji dostaw) na ten sam dzień. Porównaj po symbolu wszystkie karty: **ilość
   dokładnie; wartość z tolerancją do 0,01 zł na kartę** (skala `decimal` w SQL wobec raportu). Większa różnica
   wartości albo jakakolwiek różnica ilości: stop, zgłosić.
3. Rozbicie: `groupBy=documentSymbol&from=<1 stycznia>` dla dzisiejszej daty, osobnym wywołaniem i z osobnym
   pomiarem czasu. `totals.breakdownAddsUp` ma być `true` (`productsWithUnreliableBreakdown` 0); sprawdź, jakie symbole
   wyszły (zwłaszcza MMW / MMP i korekty) i ile wierszy jest w `unknown`. Dla jednej karty z MM porównaj z listą jej
   dokumentów w Subiekcie.
4. **Dopiero potem** pozostałe lata 2021-12-31 … 2025-12-31 (rozbicie z `from` = 1 stycznia danego roku), każdy na
   tych samych zasadach. Przy każdym roku czytaj `warnings` (godzina w datach, anulowane dokumenty, ujemne stany,
   przychody bez dostawy, `unknown`, rozbicie, które się nie sumuje).

## Niezweryfikowane

- Czy `Przychody.Data` / `Rozchody.Data` niosą godzinę (punkt 1 protokołu to rozstrzygnie) i jaką godzinę ma
  `DataRemanentu` w raporcie Nexo.
- Jaki skutek magazynowy daje każdy status anulujący i czy anulowanie zawsze zdejmuje ruch (sekcja
  `cancelledDocumentMovements` to pokaże).
- Czy status bez skutku magazynowego przyjęcia (bufor) zostawia wiersze `Przychody`.
- Czy przychód MM do magazynu nie ma pustego `RozchodZrodlowy` przy partii dostawy anulowanej PZ (wtedy zostałby
  wymieniony jako ruch anulowanego dokumentu; na stan to nie wpływa, bo liczy się tak czy inaczej); bez anulowanych
  dokumentów nieistotne.
- SQL generowany przez EF z SDK na tej bazie i jego czas; limit czasu polecenia (30 s przyjęte z ADO.NET, gdy SDK
  go nie ustawia).
- Skala dzielenia `decimal` w SQL wobec raportu (różnice rzędu groszy na wartości).
- Czy `StanyMagazynowe.IloscDostepna` pomniejsza rezerwacje dostaw.
- Teza z briefu, że `IloscDostepna(D)` ogranicza datą tylko przychody.
- Rozbicie: czy któraś dostawa albo wydanie ma dwie pozycje dokumentu (kontrola `breakdownAddsUp` to wychwyci), jakie
  dokładnie symbole mają dokumenty MM (oczekiwane MMW / MMP), czy przyjęcie MM ma `Zwrot` z pozycją MMP (z przeglądu
  gate B; bez tego trafi do `unknown`) i co jeszcze trafia do `unknown`.
