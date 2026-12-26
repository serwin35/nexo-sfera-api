# Montaż kompletu: `POST /api/assembly/production` i trzy odczyty

Kontrakt dla klienta (WolfFire, etap 6b). Most zakłada jedno zlecenie montowania (ZM) z podanym składem, a Nexo przy
tym samym zapisie tworzy z niego RW składników i PW kompletu. Każde żądanie ma klucz idempotencji. Źródło: ADR „zapis
ZM” w COD-4025, rew. 2, sekcja „Kontrakt mostu”. Kod: `AssemblyProductionController`, `AssemblyProduction` (zapis),
`AssemblyOrderReader` (odczyty), `AssemblyProductionRules` i `DocumentKey` (reguły bez SDK).

`POST /api/assembly/montaz` i `/realize` działają jak dotąd. To osobna trasa, a nie nowe pole w `realize`: starszy most
odpowie na nią 404 i niczego nie zapisze, a nieznane pole pominąłby bez słowa i zmontował komplet ze składem z karty.

## Żądanie

| Pole | Wymagane | Reguła |
|---|---|---|
| `referenceKey` | tak | 1–50 znaków `A-Z a-z 0-9 : _ -`, zapis w `Dokument.NumerReferencyjny` ZM. Format `wfpp:{id}:{n}` należy do WolfFire, most go nie wymusza. Klucze porównywane są dokładnie, z wielkością liter |
| `kitId` | tak | ID karty kompletu w Nexo |
| `quantity` | tak | liczba kompletów > 0, w jednostce podstawowej karty |
| `warehouseSymbol` | tak | symbol magazynu kompletu i składników, np. `MG` |
| `composition` | tak | `card`: skład z karty kompletu. `list`: cały skład to `components[]`, składniki z karty spoza listy znikają. Karta bez składu też działa z `list` |
| `components[]` | przy `list` 1–100, przy `card` odrzucane | `productId` (każdy raz), `quantityPerKit` (napis dziesiętny > 0, do 6 miejsc, np. `"0.024"`), `unit` |
| `components[].unit` | tak | jednostka, którą ma karta składnika: symbol ze słownika Nexo (`szt`) albo jego synonim (`szt.`). Wielkość liter bez znaczenia |
| `notes` | nie | do 4000 znaków, `Dokument.Uwagi`. Bez danych klienta |
| `apply` | nie | domyślnie `false`: próba, most buduje i sprawdza ZM, ale go nie zapisuje |
| `issueDate` | — | odrzucane (400). Datą jest dzień zapisu, więc ponowienie następnego dnia jest tym samym żądaniem |

## Odpowiedzi `POST`

Koperta jak wszędzie w moście: `success`, `data`, `message`, `errors`. Błąd techniczny (`500`, `503`) ma w `errors` tylko
identyfikator wpisu w logu mostu, bez treści wyjątku. Odmowę samego Nexo, np. brak prawa operatora, most cytuje w `422`.

| Kod | Znaczenie | Co robi klient |
|---|---|---|
| `201` | ZM zapisane; nagłówek `Location` z odczytem po kluczu | zapisuje powiązanie; gdy `state` jest inny niż `realized` albo `differences` nie jest puste, oznacza ZM „do sprawdzenia” |
| `200`, `replayed: false` | próba (`apply: false`), nic nie zapisano | — |
| `200`, `replayed: true` | klucz jest już na tym ZM: ten sam komplet i ilość, a przy `list` także ten sam skład; nic nie powstało. Także przy `apply: false` | **najpierw sprawdza `isCanceled`**: anulowane ZM nie zdjęło materiału |
| `400` | żądanie ma zły kształt; nic nie dotarło do Nexo; `errors` nazywa wszystkie złe pola | poprawia żądanie |
| `409` | klucz jest na innym dokumencie, na kilku albo w innej wielkości liter; `data` to lista (`id`, `fullNumber`, `symbol`, `referenceKey`, `customerId`, `isCanceled`), bez dokumentów z oddziałów spoza klucza API, więc może być pusta; nic nie powstało | kolejka ręczna |
| `422` | Nexo nie zmontuje kompletu tak, jak go zamówiono; `errors` to przyczyny, `data.shortages[]` braki; nic nie zapisano, numer nie został zużyty | kolejka ręczna z przyczynami |
| `503` | nie udało się wyszukać klucza albo most nie ma połączenia z Nexo; niczego nie próbowano | ponowienie później |
| `500` | wynik trzeba uznać za nieznany, także gdy błąd wystąpił przed zapisem | **najpierw** `GET by-reference`, dopiero potem ewentualne ponowienie |
| `401` | brak albo zły klucz API | — |

Przy `card` powtórzone żądanie nie porównuje składu, bo karta mogła się od tego czasu zmienić.

### Przyczyny 422

`errors` podaje przyczyny znalezione do momentu, w którym most przerwał pracę. Po ich usunięciu może się pojawić następna.

- nieznany komplet, magazyn albo składnik; karta składnika nie ma podanej jednostki;
- karta kompletu bez składu przy `card`;
- status „Przyjęty towar” (35) w Nexo nie istnieje albo nie tworzy RW i PW;
- skład po `Przelicz()` inny niż żądany: inny składnik, jednostka albo ilość na komplet;
- suma składnika spoza tolerancji, także przy `card`, np. gdy ilość zablokowana na karcie nie wzrosła z liczbą kompletów;
- brak stanu: `shortages[]` podaje `productId`, `symbol`, `unit`, `needed` i `free` w jednostce podstawowej karty. Liczy
  się stan wolny w magazynie na koniec dnia zapisu, odczytany przed zbudowaniem ZM, więc `free` to stan sprzed żądania,
  a ilość równa stanowi przechodzi. Składnik z kilku pozycji karty liczony jest razem. Usługi pomijamy;
- na ZM jest składnik, którego stanu most nie odczytał przed jego zbudowaniem. Samo Nexo by go nie zatrzymało
  (`canSave: true` przy braku). Gdy sam odczyt stanu zakończy się błędem, odpowiedzią jest `500`;
- operator mostu nie ma w Nexo prawa do zmiany ilości składnika;
- ZM powstałoby w oddziale, do którego klucz API nie ma dostępu;
- Nexo odmówiło zapisu: komunikaty walidacji Nexo.

### Tolerancja składu

Ilość na jeden komplet musi być równa żądanej. Suma może być większa od iloczynu, ale o mniej niż jeden krok dokładności
jednostki, bo Nexo zaokrągla sumę w górę. Przykład: 0,0245 mb × 15 = 0,3675, więc przy jednostce z 3 miejscami przejdzie
0,368, a 0,367 i 0,369 nie.

## Dane ZM w odpowiedzi

`POST` i `GET by-reference` zwracają te same pola:

- `referenceKey`, `kitId`, `kitSymbol`, `quantity`, `warehouseSymbol`, `issueDate` (`yyyy-MM-dd`), `isCanceled`;
- `state`: `realized` (ZM, RW i PW zapisane i zgodne), `savedWithDifferences`, `orderWithoutRwAndPw`, `orderWithoutRw`,
  `orderWithoutPw`, `savedNotRead` (zapisane, ale odczyt po zapisie się nie udał: pewne jest
  tylko `order.id`, resztę zwróci `GET by-reference`), a przy próbie `nothingSaved`. `state` nie mówi o anulowaniu, od tego jest `isCanceled`;
- `order` (ZM), `issue` (RW) i `receipt` (PW): `id`, `number`, `symbol`, `status`, `isCanceled`, `warehouseCost`,
  `netValue`, `lines[]`;
- `differences[]`: czym zapisany dokument różni się od żądania, RW od składu ZM, PW od kompletu, a koszt PW od kosztu RW.
  Gdy brakuje RW albo PW, też jest to tutaj.

**Koszt to `warehouseCost`** (co zeszło ze stanu i co na niego weszło). `netValue` liczy się z ceny ewidencyjnej karty
i bez niej wynosi 0.

`POST` dodaje `apply`, `replayed`, `saved`, `composition`, `cardComponents[]` (skład z karty), `components[]` (skład po
`Przelicz()`), `statusBefore`, `status`, `canSave`, `shortages[]`, `refusals[]` i `nexoMessages[]`.

## Odczyty

Każdy odczyt kończy się odpowiedzią albo błędem. `503` **nie** oznacza „brak dokumentu”, a lista nigdy nie jest skrócona.

### `GET /api/assembly/by-reference/{key}`

Klucz w ścieżce zakodowany (`wfpp%3A1234%3A1`).

| Kod | Znaczenie |
|---|---|
| `200` | dokładnie jedno ZM z tym kluczem, razem z RW i PW |
| `404` | wyszukanie się udało i żaden dokument nie ma klucza |
| `409` | kilka dokumentów ma klucz, jeden ma go w innej wielkości liter, nie jest to ZM albo dokument leży w oddziale spoza klucza API; `data` to lista dokumentów, które klucz może zobaczyć |
| `503` | wyszukanie albo odczyt się nie udały |
| `400` | klucz, którego most nie zapisałby |

### `GET /api/assembly/by-kit/{kitId}?from=yyyy-MM-dd`

Wszystkie ZM kompletu z datą `from` albo późniejszą, także anulowane i wpisane ręcznie w Subiekcie. Liczy się data na
dokumencie. **ZM wpisanego później z datą wcześniejszą niż `from` na liście nie ma**, bo Nexo nie zapisuje dnia wpisania.
Klient, który musi je znać, podaje wcześniejsze `from` albo czyta powiązania ZK. Pozycja: `id`, `number`, `issueDate`, `quantity`,
`referenceKey`, `isCanceled`, `issueId` (RW), `receiptId` (PW). ZM z Subiekta też ma `referenceKey`: Nexo nadaje każdemu
nowemu dokumentowi GUID.

Pusta lista (`200`) znaczy, że takich ZM nie ma. `400` brak albo zły `from`, `404` nie ma takiej karty, `403` któreś ZM leży
w oddziale spoza klucza API (lista nie byłaby pełna), `503` odczyt się nie udał.

### `GET /api/assembly/documents?orderId=&issueId=&receiptId=`

Czy ZM, RW i PW o tych ID są jeszcze w Nexo. Wystarczy jedno ID. Odpowiedź ma `order`, `issue` i `receipt`: `id`, `exists`,
`number`, `isCanceled`; dokument, o który nie pytano, jest `null`.

`exists: false` pojawia się tylko po udanym wyszukaniu. `400` bez żadnego ID, `409` gdy ID należy do dokumentu innego
rodzaju, `403` gdy dokument leży w oddziale spoza klucza API, `503` gdy odczyt się nie udał.

`isCanceled: null` na odczytanym dokumencie znaczy dokument bez statusu. Poza tym `null` jest tam, gdzie dokumentu nie ma: przy
próbie, przy `422`, przy `exists: false` i gdy odczyt po zapisie się nie udał.

## Ograniczenia

- Klucz nie jest unikalny w bazie Nexo. Sprawdzenie klucza i `Zapisz()` są jedną pracą na wątku SDK, więc dwa żądania tego
  mostu nie założą dwóch ZM. Nie chroni to przed Subiektem ani innym programem; taki przypadek kończy się 409.
- Klucz jest tylko na ZM. RW i PW go nie mają, wskazuje je ZM.
- ZM nie jest powiązane z ZK w Nexo. Numer ZK może być w `notes`.
- Próby na żywym Nexo (WF_Test, SDK 63.0.0.9652):
  - 24.12.2026, prototyp bez klucza: ZM z własnym składem, karta bez składu, powiązane RW i PW (S-1, S-2, S-4) przeszły;
  - 25.12.2026: zaokrąglenia (S-3), klucz i powtórzenie (S-5), wycofanie ZM (S-7), lista i błąd odczytu (S-8) przeszły;
  - 25.12.2026, braki (S-6): **nie przeszły**. Odmowa niczego nie zapisała i nie zużyła numeru, ale most czytał stan po
    dodaniu składników i odejmował ilość dwa razy: przy stanie 7 odmówił 4 kompletów (`free: 3`) i 7 kompletów (`free: 0`).
    Teraz czyta stan przed `Montuj`. Powtórki na żywym Nexo jeszcze nie było.
- Wycofanie ZM w Subiekcie (S-7): po usunięciu nie ma ZM, RW ani PW, a klucz jest wolny. Po unieważnieniu ZM i RW mają
  `isCanceled: true`, PW **znika** (`exists: false`), a klucz zostaje. Numer usuniętego ZM dostaje następne ZM, więc
  dokumenty rozpoznaje się po ID.
- `IloscWolna` nie odejmuje rezerwacji ilościowych, np. z ZK. Przy 7 wolnych i 2 zarezerwowanych kontrola przepuści
  ilość 7, a Nexo wyda najwyżej 5. Co wtedy robi `Zapisz()`, sprawdzi próba na żywym Nexo.
- Nie sprawdzono wycofania ZM, którego komplety są już sprzedane, ani praw operatora mostu (próby szły na operatorze Szef).
