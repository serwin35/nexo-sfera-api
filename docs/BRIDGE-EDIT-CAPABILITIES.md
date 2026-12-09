# What the bridge can change, and how to add what is missing

Date: 2026-12-09. Bridge: `main` at `5aff6a1` (merge of #112) plus this branch (`PUT /api/documents/{id}/dates`).
SDK: InsERT nexo Sfera 62.0.0.9537 (`docs/nexoSDK_62.0.0.9537`). Nothing here was run against a Nexo database.

Trigger: two purchase invoices with year typos, FZ 2924/11/1 (received "2924-11-08") and FZ 2024/04/62 (issued
"2023-04-23", due "2023-05-07"). The owner asked what the bridge lets us change and how to add the rest.

## 0. Sources and evidence tags

| Tag | Meaning |
|---|---|
| **[doc]** | XML summary next to the assemblies (`InsERT.Moria.API.XML` and others) |
| **[meta]** | Signature from the assembly metadata, no doc text |
| **[IL]** | Read from the method bodies (IL, token-resolved, no decompiler) |
| **[res]** | Message found in the embedded `.resources` of the assembly |
| **[db]** | `Dokumentacja_bazy_danych_nexo.htm` (table and column descriptions) |
| **[bridge]** | Bridge code or an earlier PR that observed the behaviour on production |
| **[unverified]** | Inferred, not read and not tested. Do not build on it without a test database. |

Tools: the metadata scanner and IL dumper from the 62.0.3 review (`paperclipai/data/nexo-sdk-62.0.3-review-20261205/tools`),
run read-only over `docs/nexoSDK_62.0.0.9537/Bin`. Related reading: `docs/SDK-ENTITY-REFERENCE.md` and the gap report of
2026-12-04 (`paperclipai/data/nexo-sdk-gap-20261204/report.md`), whose findings are referenced, not repeated.

## 1. Every write endpoint today

"Typed" means SDK members are called through their interfaces, so a renamed member fails the build. "Dynamic" means
`dynamic` or reflection: a wrong member name fails at runtime or, worse, is silently skipped. "Dry run" means the
endpoint can check without saving (`dryRun`, `validateOnly` or `apply: false`).

### 1.1 Documents (`/api/documents`)

| Method and route | What it writes | Typed | Dry run |
|---|---|---|---|
| `POST sales-invoice` | FS (stated number, extension, invoice form, requested payment) | mixed | no |
| `POST receipt` | PA | mixed | no |
| `POST shop-sale` | FS or PA for one shop order, once per `referenceKey` | yes | no |
| `POST advance-invoice` | Advance invoice | dynamic | no |
| `POST vat-margin-invoice` | VAT margin invoice | dynamic | no |
| `POST customer-order` | ZK (second, older path; skips unknown products, gap report §5) | dynamic | no |
| `POST realize-orders` | FS/PA/advance invoice from ZK | dynamic | no |
| `POST purchase-invoice` | Standalone FZ (skips unknown products, gap report §5) | dynamic | no |
| `POST purchase-invoice/from-receipts` | FZ realizing saved PZ (#112) | yes | yes |
| `POST sales-invoice-correction` | KFS (`SalesCorrectionWriter`) | yes | yes |
| `POST receipt-return` | ZW | yes | yes |
| `POST purchase-invoice-correction` | KFZ. Lines go through `AddCorrectionItems`, which binds to members that do not exist (`PozycjeKorygowane`, `Koryguj`, `IloscPoKorekcie`, `CenaNettoPoKorekcie`), so requested line changes are dropped | dynamic | no |
| `PATCH {id}` | See 2.1 | dynamic | no |
| `PUT {id}/payment-terms` | Replace the payment of FS/KFS/FZ/KFZ with one deferred payment (#106) | yes | yes |
| `PUT {id}/dates` | **New.** FZ issue, receipt, purchase and due dates; Nexo renumbers into the corrected period | yes | yes |
| `POST {id}/recalculate-from-gross` | Recalculate an FS from gross (its XML summary wrongly describes `associate`) | yes | yes |
| `POST {id}/issue-stock` | Issue the goods of a saved FS (status with automatic WZ) | yes | yes |
| `POST {id}/reservations` | Release or restore reservations of a ZK | yes | yes |
| `POST {id}/line-product` | Move one FZ line to another product card; Nexo carries it to the PZ | yes | yes |
| `POST {id}/associations` | "Dokumenty skojarzone" | yes | yes |
| `POST {id}/associate`, `DELETE {id}/associations/{targetId}` | Older link paths through `DokumentyPowiazane`; "assume success" (gap report §5) | dynamic | no |

### 1.2 Warehouse documents (`/api/warehouse-documents`)

| Method and route | What it writes | Typed | Dry run |
|---|---|---|---|
| `POST wz`, `pz`, `rw`, `pw`, `mm`, `rw/from-order` | New WZ, PZ, RW, PW, MM, RW realizing a ZK | mixed | no |
| `PATCH {id}` | See 2.4. Calls `manager.Edytuj`, which no manager has, so it cannot open a document (gap report §5) | dynamic | no |
| `POST {id}/receipt-date` | PZ header date back to the day its stock entered (only within the number's month) | yes | yes |
| `POST {id}/line-product` | Move one PZ line to another card | yes | yes |
| `POST {id}/associate` | Writes `DokumentyPowiazane` directly | dynamic | no |

### 1.3 Contractors and groups

| Method and route | What it writes | Typed |
|---|---|---|
| `POST /api/customers` | New card | mixed |
| `PUT /api/customers/{id}` | See 2.2 | mixed |
| `DELETE /api/customers/{id}` | `Usun()` on the card | dynamic |
| `POST/PUT/DELETE /api/contractor-groups[/{id}]`, `POST {id}/contractors[/bulk]`, `DELETE {id}/contractors/{contractorId}` | Groups and membership | mixed |

### 1.4 Products and catalogue

| Method and route | What it writes | Typed |
|---|---|---|
| `POST /api/products`, `PUT /api/products/{id}`, `DELETE /api/products/{id}` | Card create, update (2.3), recycle bin | yes |
| `POST {id}/units`, `DELETE {id}/units/{unitSymbol}`, `PUT {id}/units/base`, `PUT {id}/units/defaults` | Units | yes |
| `POST {id}/components`, `DELETE {id}/components/{componentProductId}` | Kit components | mixed |
| `PUT /api/products/{id}/variant-properties`, `POST /api/products/{id}/variants`, `PUT /api/products/{id}/model`, `POST /api/product-properties/{id}/values` | Variants and their properties | yes |
| `POST/PUT/DELETE /api/product-groups[/{id}]`, `POST {id}/move`, `POST {id}/assign-products` | Product groups | mixed |
| `POST/PUT/DELETE /api/product-attributes[/{id}]`, `POST {id}/values`, `POST assign` | Attributes | dynamic |
| `POST/PUT/DELETE /api/product-templates[/{id}]`, `POST {id}/create-product` | Templates | dynamic |
| `POST /api/product-symbols/batch-generate` | Symbols | mixed |
| `PUT /api/photo-gallery/{id}/ai-generated` | AI flag of a photo | yes |
| `POST /api/dictionary/price-lists`, `PUT .../status`, `PUT .../items`, `POST .../reprice`, `POST .../items/recalculate-costs`, `PUT .../items/price-lock` | Price lists | yes |

### 1.5 Orders, offers, production, stock

| Method and route | What it writes | Typed |
|---|---|---|
| `POST /api/customer-orders`, `PUT {id}` (header only: deadline, external and reference number, title, notes, status, delivery method), `DELETE {id}` (`Usun()`, ignores prepayments), `POST {id}/close` | ZK | mixed |
| `POST /api/orders/supplier`, `POST /api/orders/offers` | ZD, commercial offer | dynamic |
| `POST /api/offers`, `POST {id}/accept`, `POST {id}/close` | Offers (OE) | dynamic |
| `POST /api/assembly/assemble` (alias `montaz`), `disassemble` (alias `demontaz`), `from-order-line`, `realize`, `DELETE {id}` | ZPM/ZPR | mixed |
| `POST /api/inventory/lot-swap`, `lot-swap/returned-reissue`, `cost-correction` | Delivery swaps and KK, behind `Inventory:LotSwapEnabled` | yes |

### 1.6 Payments and KSeF

| Method and route | What it writes | Typed |
|---|---|---|
| `POST /api/payments/cash/kp`, `cash/kw` | KP, KW | mixed |
| `POST /api/payments/bank/bp`, `bank/bw` (optional settlements), `bank/{id}/settlements`, `settlements` | Bank operations, settlements, compensations | yes |
| `POST /api/ksef/generate/{documentId}`, `generate/batch`, `send/{electronicDocumentId}`, `send/batch` | e-invoices to KSeF | mixed |
| `POST /api/ksef/status/check`, `status/check/batch`, `upo/download`, `receive`, `receive/{ksefNumber}` | KSeF status, UPO, receiving | mixed |
| `POST /api/ksef/inbox/{id}/import`, `inbox/import-pending` | FZ/KFZ from received e-invoices | mixed |

### 1.7 Infrastructure

`POST /api/health/reconnect`, `POST /api/settings/connection/test`, `POST /api/settings/connection/reconnect`,
`PUT /api/settings/connection` (behind `Settings:ConnectionWriteEnabled`), `POST /api/diagnostics/disable-pz-financial-aspect`
and `POST /api/diagnostics/test-pz-creation-with-dates` (behind `Diagnostics:Enabled` and `Diagnostics:WriteEnabled`).
None of them changes business data except the diagnostics pair; diagnostics answer 404 on production (#112).

## 2. Fields that can change after creation

### 2.1 Documents

| Field | How | Notes |
|---|---|---|
| Issued by (`Wystawil`, `WystawilaOsoba`), received by (`Odebral`), notes (`Uwagi`), external number (`NumerZewnetrzny`) | `PATCH /api/documents/{id}` | Dynamic. A field that fails is logged and the rest is **still saved** (200 "with some warnings"). |
| Sale date (`DataSprzedazy`) | `PATCH` | Dynamic; works only where the member exists (`DokumentHandlowy`) [bridge]. |
| Due date | `PATCH` `dueDate` | **Never worked**: `Dokument` has no `TerminPlatnosci` (CHANGELOG 2026-12-08, `SDK-ENTITY-REFERENCE.md`). Use `payment-terms` or, for an FZ, `dates`. |
| Status | `PATCH` `statusId` | Any `StatusDokumentu` id is assigned without checking its document type or `Uniewazniony`, so it can cancel a document unchecked [bridge]. |
| Description | `PATCH` | `Opis` does not exist on `Dokument`; falls back to `Tytul` [meta]. |
| Payment form and due date | `PUT {id}/payment-terms` | FS, KFS, FZ, KFZ; one deferred payment; refused when settled by anything else. |
| FZ issue, receipt and purchase dates, due date, number | `PUT {id}/dates` | **New.** See section 4. |
| FS: recalculation from gross, stock issue, warehouse date of the issue | `recalculate-from-gross`, `issue-stock` | |
| Line product (FZ, PZ) | `line-product` | Same quantity and net price only. |
| Lines (quantity, price, VAT, add, remove) | none | Gap report gap 2. |
| Buyer, recipient, payer, supplier | none | Gap 3.2. |
| Number alone | none | Gap 3.1. |

### 2.2 Contractors

`PUT /api/customers/{id}` writes `shortName`, `fullName`, `nip`, `regon` and `allowTradeCredit` (#111, read back, "not
kept" gives 500) and refuses every other field it receives with a 400 naming it. **PR #113** (open) adds `email`,
`phone`, `website`, the main `address` and `isActive`, with NIP normalisation; it is referenced here, not repeated. After
#113 the request model still holds fields nothing writes: `euTaxId`, `sun`, `contractorType`, `isOneTime`,
`bankAccount`, `bankName`, `paymentTermSales`, `paymentTermPurchase`, `tradeCreditLimit`, the VAT flags, `documentBlock`,
`displayMessage`, `messageText`, `notes`, `loyaltyProgramParticipant`. They are refused, not ignored.

### 2.3 Products

`PUT /api/products/{id}` (typed, all or nothing): `symbol`, `name`, `description`, `ean` (+ `eanUnitSymbol`), `pkWiU`,
`weight`, `volume`, `groupId`, `recordPrice`, `supplierId`. Refused with a reason: `priceNet` (prices live in price
lists: use `PUT /api/dictionary/price-lists/by-id/{id}/items`), `vatRate` (not supported), `isActive` (Nexo has no flag:
the recycle bin is `DELETE`), `type` (Nexo: "Nie można zmieniać rodzaju asortymentu w kartotece"). Units, kit components
and variant properties have their own endpoints (1.4).

### 2.4 Warehouse documents

`PATCH /api/warehouse-documents/{id}` lists `wystawil`, `wystawilaOsobaId`, `odebral`, `notes`, `externalNumber`,
`externalDocumentDate`, `description`, but cannot open a document (`Edytuj` does not exist), and two of its members do not
exist either (`DataDokumentuZewnetrznego`, `Opis`), so in practice nothing changes [bridge, gap report §5]. What works:
`receipt-date` (PZ header date back to its stock date, same month) and `line-product`.

## 3. Gaps

Locks that recur below, and where the bridge reads them:

| Lock | Read from | Nexo's own rule |
|---|---|---|
| Settled | `Dokument.Rozrachunek` (`Kwota`, `KwotaPozostala`), `PozycjaHarmonogramuRozrachunku.Rozliczenia` [meta] | "Nie można edytować gdy płatność odroczona została już rozliczona." (`BlokujPlatnosciGdyRozliczonoOdroczoneKomunikat`) [res] |
| Booked | `DokumentHandlowy.DokumentDoKsiegowania`: `StatusKsiegowy` 0 Brak … 3 W przygotowaniu, 4 Zatwierdzony, 5 Zaksięgowany, 6 Nie podlega; `StatusWysylki`; `Nieaktualny` [meta, db] | None found in the Logistyka resources. The `Nieaktualny` column ("czy dokument do dekretacji jest nieaktualny względem dokumentu źródłowego") suggests Nexo marks the posting outdated instead of refusing [db, unverified]. The bridge must refuse itself. |
| Linked | `DokumentyRealizowane`, `DokumentyRealizujace`, `DokumentyPowiazane`, `DokumentDZ.KorektyDokumentuZakupu` [meta] | "Nie można edytować dokumentu, dla którego istnieje korekta lub kolejna zaliczka." (`NieMoznaEdytowacGdyKorektaLubZaliczka`); "Nie można edytować dokumentu magazynowego powiązanego z dokumentem handlowym." (`NieMoznaEdytowacGdyPowiazanyZHandlowym`) [res] |
| KSeF | `NumerKSeFDokumentu.Numer`, `KSeFExtensions.StatusKSeF(Dokument)` [meta] | "Nie można unieważnić dokumentu, gdy wygenerowana e-Faktura ma nadany numer KSeF.", "Nie można usunąć e-Faktury przekazanej do wysyłki.", "Nie można zmieniać formy faktury gdy dokument został przekazany do KSeF." [res] |
| Closed period | `sfera.BlokadyOkresowObrachunkowych().Dane.Znajdz()` → `BlokadaOkresowObrachunkowych.DoSubiekt` (Subiekt), `Do` (accounting) [meta, db] | "Data nie może pochodzić z zablokowanego okresu{0}." (`UstawionoZablokowanaDateKomunikatBledu`) [res] |
| Filed JPK_V7 | Nothing in Nexo locks a period because its JPK was filed, unless the period is locked above. `JednolitePlikiKontrolne` (read by `JPKController`, dynamic) lists Nexo-generated JPK files [bridge, unverified fields]. | None. The accountant decides. |

### 3.1 Dates and number of an issued document

**SDK 62 supports it, through Nexo's own numbering.** [IL] of `InsERT.Moria.Numeracja.ObslugaNumeracji` and
`InsERT.Moria.Dokumenty.Logistyka.DokumentPart` (shared by every Logistyka document):

1. Opening a saved document initialises its numbering from its number: `DokumentPart.Initialized` →
   `ZainicjujObslugeNumeracji` → `ObslugaNumeracji.Zainicjalizuj`, which keeps the saved number as `OryginalnaSygnatura`.
2. `DokumentPart.AnyPropertyChanged` passes every changed property to `ObslugaNumeracji.ObsluzPoZmianieWartosci`, with no
   check of the operating mode. For a property that is part of the number (`IZrodloNumerow.CzyElementNumeru`, e.g. the
   numbering date `CzyDataNadaniaNumeru`):
   - same counter (the new date stays in the period): the number stays (`UzupelnijSygnatureObiektu`); a chronology
     problem gives the warning "Zmiana daty nadania numeru zaburza chronologię licznika" (`ZmianaDatyNadaniaNumeruBlad`,
     severity Warning);
   - another counter: the old number is copied aside (`_kopiaOryginalnejSygnatury`), `OryginalnaSygnatura` cleared, and a
     number is reserved in the new counter (`Zarezerwuj()`, Nexo's next number), with the info "Zaktualizowano rezerwacje
     numeru po zmianie kontekstu nadawanych numerów dla tego obiektu." (`ZaktualizowanoRezerwacjePoZmianieKontekstuBlad`,
     severity Info). The in-memory `NumerWewnetrzny` (`PelnaSygnatura`, `Numer`, `IdLicznika`) follows at once
     (`PrzepiszDaneSygnatury`).
3. `Zapisz()` → `ObslugaNumeracji.ObsluzZapis` in editing mode: when a reservation exists it releases the original
   number (`ZwolnijOryginalnyNumer`) and approves the reservation (`ZatwierdzRezerwacje`), then frees the copied old
   number in its counter (`IZrodloNumerow.ZwolnijNumer(_kopiaOryginalnejSygnatury)`).
4. A stated number: `IObiektNumerowany.ZarezerwujNumer(int)` [doc: "Jeżeli była wcześniej jakaś rezerwacja zostanie ona
   zwolniona"], allowed when `IZrodloNumerow.MoznaNadacNumerRecznie` [meta]. Free chronological numbers:
   `IZrodloNumerow.DostepneNumery(encja, rozszerzenie)` → `PrzedzialDostepnychNumerow` (`Poczatek`, `Koniec`,
   `PierwszaData`, `OstatniaData`) [doc].
5. Giving a reservation back without saving: `IObiektNumerowany.ZwolnijNumer()` [doc: "Zwalnia zarezerwowany numer"]. On
   a saved document it is `ZwolnijNumer(false, false, true)`, which releases only the current reservation and never the
   original number [IL].

Severities come from `[DefaultSeverity]` on the error classes (`DataErrorSeverity`: 1 Info, 2 Warning, 3 Error) [meta]:
they appear in `IObiektBiznesowy.Bledy` but do not stop `MoznaZapisac`.

Other effects of a date change on a purchase document [IL, `DokumentPart.DataWydaniaWystawieniaOfDokumentChanged`]: when
the issue date moves to another year Nexo checks that the supplier's invoice number is unique in the new context
(`CzyWalidowacNumerOryginaluWKontekscieDostawcy` → `WalidujUnikalnoscNumeruOryginalu`); for DZ/KDZ it re-evaluates the
split-payment flag, VAT deductibility and the VAT exemption reason (`UstawZnacznikWymaganejPodzielonejPlatnosci`,
`UstawVatPodlegaOdliczeniu`, `UstawPrzyczyneZwolnieniaVat`). `PUT {id}/dates` reports the first two flags in `changes`.
A receipt-date change also updates the Intrastat date of a document that is subject to it and, on a correction, its
recognition date (`DataWprowadzeniaOfDokumentChanged`).

Which date a series follows is a register setting (`AtrybutyLicznikow.DataNadaniaNumeru` [db]). For this company's FZ it
is the receipt date: FZ 2924/11/1 carries the 2924-11 of its receipt date, and FZ 2024/04/62 carries 2024/04 although it
was issued in 2023. The same held for KFS/ZW in #84 ("Nexo numbers by the entry date").

Field meaning [db]: `DataWprowadzenia` "Dla dokumentów wystawianych przez użytkownika jest to data wystawienia. Dla
dokumentów odbieranych (np. faktury zakupu, przyjęcia zewnętrzne) jest to data otrzymania."; `DataWydaniaWystawienia`
"Data oryginału dokumentu odbieranego z zewnątrz"; `DokumentHandlowy.DataMagazynowa` "Dla dokumentów zakupu będzie to
data przyjęcia towaru na magazyn".

| Document | State | Recommended endpoint |
|---|---|---|
| FZ | **Implemented here**: `PUT /api/documents/{id}/dates` (section 4). | |
| KFZ | Not trivially the same: changing its receipt date also sets when the correction is recognised (`DokumentPart.DataWprowadzeniaOfDokumentChanged` → `IDaneKorygowanegoDokumentuPart.UstawDateUjeciaKorekty`, `DaneKorygowanegoDokumentu.DataUjeciaKorekty`) [IL, meta]. | Extend `dates` with a `correctionRecognitionDate` rule once the accountant states it. |
| FS, KFS | Same numbering path [IL]. Extra locks: a KSeF number or a sent status (the issue date is `P_1` of the e-invoice, a business rule); automatic WZ are renumbered with the FS (resource: "Dokument został już wysłany do KSeF i wykazano w nim numery dokumentów WZ. Wskutek wprowadzonych zmian numery WZ zostaną zmienione…") [res]; output VAT period moves with the sale date. | `dates` for FS/KFS before KSeF only, refusing linked WZ whose stock was issued. [unverified at runtime] |
| PZ, WZ | The header date does not move stock: PZ MG/2024/07/38 was moved a day and its goods kept their stock date [bridge, `ReceiptDate.cs`]. Stock dates move only through private members (`IDyspozytorPrzyjec.ZmienDatePrzyjecia`, `IKoordynatorDokumentowoMagazynowy.ZmienDateWydania`) [meta, private]. | Keep `receipt-date` (header follows stock). A real stock-date change needs a test database first. |
| Number alone (no date) | `ZarezerwujNumer(int)` on a saved document + `Zapisz()` takes the same path (step 3 with a reservation) [IL]. Breaks chronology if out of date order. | `PUT /api/documents/{id}/number` `{number, expectedNumber, validateOnly}`, manual numbering only. [unverified at runtime] |

### 3.2 Buyer or supplier on a document

**SDK 62 has it** [doc]: `IDokumentZakupu.PodmiotyDokumentu` → `IObslugaPodmiotowDokumentuZakupu.UstawDostawceWedlugId(int)`
/ `WedlugNIP` / `WedlugSymbolu` ("Ustawia innego dostawcę na dokumencie", `NieUdaloSieUstawicPodmiotuException`) and the
`SprobujUstawic…` variants returning `LogicznyWynikOperacji`; for sales, `IDokumentSprzedazy.PodmiotyDokumentu` →
`IObslugaPodmiotowDokumentuSprzedazy.UstawNabywceWedlugId`, `UstawOdbiorceWedlugId`, `UstawPlatnikaWedlugId`. The party
history follows (`DokumentPart.AnyPropertyChanged` → `AktualizujHistoryczneDanePodmiotuPoZmianiePola`) [IL].

Locks: a sales invoice in KSeF (the buyer is `Podmiot2` of the e-invoice); any settlement (the settlement's contractor
would have to move too) [unverified whether Nexo moves `Rozrachunek.Podmiot`]; an FZ realizing PZ of another supplier
(#112 requires one supplier) [unverified Nexo rule]; booked; closed period. A purchase invoice is the supplier's
document: a wrong supplier is usually fixed by deleting and re-entering the FZ.

Recommended: `PUT /api/documents/{id}/party` `{role: "buyer"|"recipient"|"payer"|"supplier", contractorId,
expectedContractorId, expectedNumber, validateOnly}`, refusing settled, booked, KSeF and linked documents, and reading
back `Podmiot`, `PodmiotWybrany` and the settlement's contractor. **Not implemented.**

### 3.3 Contractor card fields

PR #113 adds contacts, the main address and `isActive`. Still missing after it: bank accounts, payment terms for sales and
purchases, credit limit, EU VAT number, flags (VAT payer, agricultural producer, document block, message). SDK: the card
is `IPodmioty.Znajdz(Podmiot)` → `IPodmiot` (`Zapisz`, `Bledy`) [meta]; each field is a `Podmiot` member
(`docs/SDK-ENTITY-REFERENCE.md`). Recommended: extend `PUT /api/customers/{id}` field by field with the read-back of #111
and #113. Exact members for bank accounts and terms: [unverified, not read here].

### 3.4 Deleting and cancelling documents

**SDK 62 has both.** Delete: `IObiektBiznesowy.MoznaUsunac`, `Usun()` [doc]; `IPrzyjecieZewnetrzne.Usun(UsuwaniePlatnosci)`,
`IWydanieZewnetrzne.Usun(UsuwaniePlatnosci)` / `Deaktywuj(UsuwaniePlatnosci)` [meta]
(`UsuwaniePlatnosci.UsunPlatnosciNatychmiastowe` / `OdlaczPlatnosciNatychmiastowe`, gap report). Cancel: no public
`Uniewaznij` member; a document is cancelled by a `StatusDokumentu` with `Uniewazniony` for its type [meta, gap report].

Nexo's own refusals [res]: "Nie można usunąć dokumentu, do którego istnieje korekta.", "… z którego rozchodowano
pozycje.", "… gdyż nie można wycofać skutków magazynowych.", "Nie można usunąć dokumentu zakupu, do którego wystawiono
dokument sprzedaży {0}.", "Nie można usunąć e-Faktury przekazanej do wysyłki.", "Nie można unieważnić dokumentu, gdy
wygenerowana e-Faktura ma nadany numer KSeF.", "Nie można unieważnić dokumentu przekazanego do wysyłki.", "Nie można
unieważnić dokumentu.".

Today: `DELETE` exists only for customers, products, ZK, production orders and associations; documents are cancelled
only through `PATCH statusId`, unchecked.

Recommended:
- `DELETE /api/documents/{id}?expectedNumber=…&validateOnly=true`: typed `Znajdz`, `MoznaUsunac` + `Bledy`, refused when
  settled, booked, KSeF, corrected or linked; reports the number that becomes a gap and the VAT record that goes.
- `POST /api/documents/{id}/cancel` `{expectedNumber, validateOnly}`: picks the type's `Uniewazniony` status itself.
- Remove `statusId` from `PATCH` (or check the status's type and refuse `Uniewazniony` there).

Whether deleting a 2024 FZ or PZ cascades to stock, payments and VAT records was not tested [unverified].

### 3.5 Corrections

| Correction | State | SDK |
|---|---|---|
| KFS | Typed, dry run (`SalesCorrectionWriter`) | `KorektyDokumentowSprzedazy().UtworzKorekteFakturySprzedazy`, `IPozycjeKorektDokumentu.SprobujKorygowacPozycjeWedlugId` [doc] |
| ZW | Typed, dry run | `UtworzZwrotDoParagonu` |
| KFZ | **Broken**: dynamic; requested line changes are dropped (1.1) | `KorektyDokumentowZakupu().UtworzKorekteFakturyZakupu(DokumentDZ)`, same line members as KFS [doc]; KPZ for an invoiced PZ is refused by Nexo (`KorektaPrzyjeciaZewnetrznegoBO.SprawdzBlokujPowiazanyZHandlowym`) [IL, gap report] |
| KPZ, KWZ, KRW, KPW | None | `KorektyPrzyjecZewnetrznych()`, `KorektyRozchodowWewnetrznych()`, `KorektyPrzychodowWewnetrznych()` [meta] |

Recommended: move `purchase-invoice-correction` onto a typed `PurchaseCorrectionWriter` mirroring `SalesCorrectionWriter`
(line plan, read-back, `validateOnly`), then KPZ for un-invoiced PZ. A KFZ is a VAT document: it needs the supplier's
correcting invoice number.

## 4. What this branch adds: `PUT /api/documents/{id}/dates`

Why a dedicated endpoint and not `PATCH`: `PATCH` is dynamic, saves whatever part worked, has no `validateOnly`, and
reports success for members that do not exist. A date and number correction on a fiscal document needs a dry run, Nexo's
validation, a stated current number, refusals before anything is opened and a read-back. Keeping it apart also leaves
`PATCH`'s contract unchanged.

Body: `issueDate`, `entryDate`, `saleDate`, `dueDate`, optional `number`, `expectedNumber` (required to save),
`validateOnly`. Flow (one `ExecuteWithLockAsync`): SQL facts → checks → `DokumentyZakupu().Znajdz` → receipt date, issue
date, purchase date, stated number, due date on the business object → the number Nexo shows → the bridge's checks
(`DocumentDatesRules.CheckPlanned`) → `MoznaZapisac` → `Zapisz()` → read-back in SQL. Nothing is saved on any refusal; a
number reserved for the change is given back when nothing is saved.

Refused (400): not an FZ; cancelled; not PLN; a KSeF number or a sent KSeF status; corrections; settled fully or in part;
an immediate payment or a prepayment; `StatusKsiegowy` 3–5; a date (old or new) on or before `BlokadaOkresowObrachunkowych.DoSubiekt`;
a receipt date before the issue date; a number not in the period of the corrected date; a renumber the bridge cannot place;
a warehouse date Nexo would move on an invoice with its own stock document; Nexo's `MoznaZapisac`.

### 4.1 The two invoices

1. FZ 2924/11/1 (id 113535):
   ```
   PUT /api/documents/113535/dates
   {"entryDate":"2024-11-08","expectedNumber":"FZ 2924/11/1","validateOnly":true}
   ```
   Expect `after.number` "FZ 2024/11/N" (Nexo's next number in 2024/11), `vat.periodBefore` "2924-11",
   `vat.periodAfter` "2024-11". Read `changes` and `warnings`: if the purchase or due date also carries 2924, add
   `saleDate` / `dueDate`. To place the number chronologically, pick one from `chronologicalNumbers` whose
   `firstDate`..`lastDate` covers 2024-11-08 and send it as `number` (manual numbering must be allowed). Then the same
   body without `validateOnly`.
2. FZ 2024/04/62 (id 115622):
   ```
   PUT /api/documents/115622/dates
   {"issueDate":"2024-04-23","dueDate":"2024-05-07","expectedNumber":"FZ 2024/04/62","validateOnly":true}
   ```
   The number stays (the receipt date does not move). A `saleDate` of 2023 shows up as a warning; send it too if so. Then
   without `validateOnly`.

### 4.2 VAT period (JPK_V7)

By default an FZ belongs to the VAT purchase register of the month it was received (`DataWprowadzenia`; art. 86 ust. 10b
pkt 1 of the VAT Act; the deduction may also be made in one of the next three periods, art. 86 ust. 11). The response
states the period before and after and what JPK_V7 shows (`DataZakupu` = issue date, `DataWplywu` = receipt date, field
names of the JPK_V7M(2) schema). The bridge does not decide.

- FZ 2924/11/1 moves from 2924-11 to **2024-11**. If JPK_V7 for 11/2024 was filed without this invoice, deducting its VAT
  there needs a corrected JPK_V7 for 11/2024, or the deduction in a later open period (art. 86 ust. 11 and 13). If the
  accountant filed it from the paper copy, Nexo only catches up.
- FZ 2024/04/62 stays in **2024-04**; only the purchase row's date changes (2023-04-23 → 2024-04-23). If JPK_V7 for
  04/2024 was filed with the old date, the accountant decides whether to correct it.

Whether Nexo's JPK generator takes exactly `DataWprowadzenia` was not read from the SDK [unverified].

## 5. Not verified

- Nothing ran against Nexo. The renumbering path is read from IL; the first `validateOnly` on 113535 shows what Nexo
  does. Things it will show: the new number, whether Nexo moves the warehouse, purchase and due dates itself, Nexo's
  messages, and `MoznaZapisac`.
- `IZrodloNumerow.CzyDataNadaniaNumeru("DataWprowadzenia")`: the attribute name format is not documented; when it does not
  answer, the bridge falls back to the period the current number carries (`numberingDate` in the response).
- Whether a number reservation reaches the database before `Zapisz()` (`Przedzialy.SesjaRezerwujaca` [db] suggests it
  does). The bridge gives it back either way.
- Whether changing the dates of an FZ realizing a PZ touches the PZ (#112 says no stock moves; not observed for edits).
- Whether Nexo itself refuses editing a booked document (no such rule found; the bridge refuses status 3–5).
- For FZ 2024/04/62 the issue year moves from 2023 to 2024, so Nexo checks the uniqueness of "F/000189/04/24" for the
  supplier in the new context; a duplicate entry would come back as Nexo's own refusal.
- Everything marked [unverified] above.
