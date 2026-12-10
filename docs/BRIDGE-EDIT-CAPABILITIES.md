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
| Buyer, recipient, payer (FS, WZ), seller (FZ), supplier (PZ) | `PUT {id}/party` | **New.** See 3.2. |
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
| Closed period | `sfera.BlokadyOkresowObrachunkowych().Dane` → `BlokadaOkresowObrachunkowych.DoSubiekt` (Subiekt), `Do` (accounting) [meta, db]. The lock follows **one** date per document type: `IParametryDokumentow.RodzajDatyDlaBlokadyOkresu(IKonfiguracjaObowiazujaca)` → `DataDlaBlokadyOkresu.DataOtrzymania` (0) or `DataOryginalu` (1), "Rodzaj daty sprawdzanej przy blokadzie okresu" [doc]; the configuration comes from `sfera.Konfiguracje().PobierzParametryKonfiguracji(Dokument)` [meta] | "Data nie może pochodzić z zablokowanego okresu{0}." (`UstawionoZablokowanaDateKomunikatBledu`) [res] |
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
   a saved document it is `ZwolnijNumer(false, false, true)`, which, read from the IL, releases only the current
   reservation and not the original number [IL; **unverified at runtime**: compiled-code reading only, not observed on a
   database].

Severities come from `[DefaultSeverity]` on the error classes (`DataErrorSeverity`: 1 Info, 2 Warning, 3 Error) [meta]:
they appear in `IObiektBiznesowy.Bledy` but do not stop `MoznaZapisac`.

Other effects of a date change on a purchase document [IL, `DokumentPart.DataWydaniaWystawieniaOfDokumentChanged`]: when
the issue date moves to another year Nexo checks that the supplier's invoice number is unique in the new context
(`CzyWalidowacNumerOryginaluWKontekscieDostawcy` → `WalidujUnikalnoscNumeruOryginalu`); for DZ/KDZ it re-evaluates the
split-payment flag, VAT deductibility and the VAT exemption reason (`UstawZnacznikWymaganejPodzielonejPlatnosci`,
`UstawVatPodlegaOdliczeniu`, `UstawPrzyczyneZwolnieniaVat`). `PUT {id}/dates` refuses a change of the first two unless
the request sets `acceptVatFlagChanges: true`, and reports a changed exemption reason in `changes`.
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

### 3.2 Buyer, recipient, payer, seller, supplier on a document

**Implemented**: `PUT /api/documents/{id}/party` (`DocumentPartyRules`, `DocumentPartyWriter`), one role per request,
typed, all or nothing, `validateOnly`, read back in SQL. **This version moves a role only between two cards of one
taxpayer** (duplicate cards): the card the role names now and the target must carry the same NIP (normalized as in
`CustomerNipRules.Normalize`), neither may be empty, and it must be a plausible tax id: a Polish NIP with a valid check
digit (weights 6,5,7,2,3,4,5,6,7, not one digit repeated) or an EU VAT number with its country prefix. A placeholder such
as "BRAK" refuses. A different buyer on an FS needs a correction invoice; a different seller on an FZ is another
supplier's invoice. Both are out of scope and refused with 400. Body: `{role, contractorId, expectedContractorId,
expectedNumber, validateOnly}`; `expectedContractorId` and `expectedNumber` are required to save, any other field is
refused (400). Capabilities: `documentPartyRoles` (symbol → roles, the first is the main contractor) and
`documentPartyFields`.

| Symbol | Role (Nexo's name) | What Nexo writes | Setter [meta] |
|---|---|---|---|
| FS | `buyer` (Nabywca, main) | `PodmiotWybrany` → `Podmiot` | `IObslugaPodmiotowDokumentuSprzedazy.SprobujUstawicNabywceWedlugId` |
| FS | `recipient` (Odbiorca) | `OdbiorcaWybrany` → `Odbiorca` | `…SprobujUstawicOdbiorceWedlugId` |
| FS | `payer` (Płatnik) | `Platnik` (a `PodmiotHistoria`) | `…SprobujUstawicPlatnikaWedlugId` |
| WZ | `recipient` (Odbiorca, main) | `PodmiotWybrany` → `Podmiot` | `IObslugaPodmiotowWydaniaZewnetrznego.SprobujUstawicOdbiorceWedlugId` |
| WZ | `buyer` | `NabywcaSprzedawcaWybrany`, `RolaInnegoPodmiotu` = 0 | `…SprobujUstawicNabywceWedlugId` |
| WZ | `payer` | `Platnik` | `…SprobujUstawicPlatnikaWedlugId` |
| FZ | `seller` (Sprzedawca, main) | `PodmiotWybrany` → `Podmiot` | `IObslugaPodmiotowDokumentuZakupu.SprobujUstawicSprzedawceWedlugId` |
| PZ | `supplier` (Dostawca, main) | `PodmiotWybrany` → `Podmiot` | `IObslugaPodmiotowPrzyjeciaZewnetrznego.SprobujUstawicDostawceWedlugId` |

The "what Nexo writes" column is `DokumentPodmiotExtensions._podmiotySetters` for a saved document [IL]. **Correction of
the earlier text here:** the contractor of an FZ is its *seller*. `UstawDostawceWedlugId` ("Ustawia innego dostawcę")
sets `DostawcaWybrany`, a separate "other supplier", and leaves `Podmiot` as it is [IL]. Nexo's own label of the main
party (`EtykietaPodmiotu`) is "Nabywca" on an FS, "Odbiorca" on a WZ, "Sprzedawca" on an FZ and "Dostawca" on a PZ [IL].
`supplier` on an FZ is refused with a pointer to `seller`.

How Nexo reads a role [IL, `DokumentPodmiotExtensions._getters`]: the first non-empty field of a list that depends on
the entity type. An FS recipient is `Odbiorca`, else `Podmiot`. An FS payer is `Platnik`. An FZ supplier is `Dostawca`,
else `Podmiot`. A PZ seller is `NabywcaSprzedawca`, else `Podmiot`. A WZ buyer is `NabywcaSprzedawca` when
`RolaInnegoPodmiotu` is 0, else `Podmiot`. The bridge applies this table to the SQL facts. On the opened document it
compares the result with Nexo's own getters (`PodmiotNabywca`, `PodmiotOdbiorca`, `PodmiotPlatnik`,
`PodmiotSprzedawca`, `PodmiotDostawca` [meta]), before and after the change. Any difference refuses.

What Nexo does with the change [IL]:

- Every setter goes through `SferyczneUstawianiePodmiotu.SprobujUstawicPodmiot`. Nexo itself refuses an unknown card, a
  role the document type does not have, and an **inactive card** (`PodmiotJestNieaktywnyKomunikat`). There is
  therefore no request flag for inactive cards.
- A new main contractor (`DokumentPart.PodmiotOfDokumentSet`) changes several things on the document:
  - the address, taken from the card;
  - the currency, when the card's sales currency differs (`Przewalutuj`);
  - the calculation method, taken from the card;
  - the prices (`PrzeliczCenyPoZmianieNabywcy`);
  - the default transaction, the delivery method and the invoice form (`UstawFormeFakturyPoZmianieKlienta`);
  - Intrastat data, VAT deductibility and the tax-id kind.
- A new FS buyer (`DokumentSprzedazyBO.PodmiotWybranyOfDokumentDSSet`):
  - applies promotions;
  - may switch the buyer to the card's head office, or clear a recipient equal to the new buyer (profile
    `DOKUMENTY_INNE_PODMIOTY`);
  - sets the payer to the new buyer's payer (`PodmiotExtensions.PodajPlatnika`), unless `NieZmieniajPlatnika` is set.
- A new FS recipient may move the payer to the recipient (`ZmienionoPlatnikaNaOdbiorceInformacja`).
- The settlement: `PlatnoscDokumentuPart.UstawPodmiot` moves the payment coordinator, and with it `Rozrachunek.Podmiot`,
  to the document's financial party (`PodmiotFinansowy`: the payer on a sales document, the seller on a purchase one)
  [IL; **unverified at runtime**].

So the bridge checks Nexo's copy before `Zapisz()`, and refuses with 400 when:

- the requested role does not end on the card (e.g. Nexo chose the head office);
- another role moves anywhere other than from the previous card (or from empty) to the new one. A move from the previous
  card to the new one is allowed and reported in `followedRoles` and `warnings`; the payer following the buyer is one;
- a printed NIP on Nexo's copy differs from the one the document prints now: the main contractor (`PodmiotWybrany`), the
  recipient (`OdbiorcaWybrany`) and the payer (`Platnik`, its own history record). A recipient or payer record that
  disappears also refuses; one that appears (a role that followed from empty) is a warning;
- any of these would change:
  - net, gross or the amount to pay;
  - currency, both exchange rates (`KursWalutyDokumentu`, `KursWalutyVat`), calculation method, transaction or price level;
  - `VatPodlegaOdliczeniu`, split payment, invoice form, `WyliczenieVAT`, `PrzyczynaZwolnieniaVAT`;
  - the tax id kind (`IdentyfikatorPodatkowyKlienta`), `ProceduryJpkVat`, `TypDokumentuJpkVat`, `PodlegaDeklaracjiIntrastat`;
  - the contractor bank account on the document (`RachunekBankowyKlienta`), compared by number
    (`BankAccountNumberRules.Key`). Nexo clears it when the main card leaves an FS or FZ
    (`DokumentPart.PodmiotOfDokumentUnset`, `DokumentObslugujeRachunekBankowy`: DS, DZ, KDS, KDZ [IL]). The bridge then
    puts back the new card's active account with the same number (from `Podmiot.Rachunki` on the copy, a warning says
    which). When the new card has none, it refuses: "add account <masked number> to card <id> first (Subiekt or
    `PUT /api/customers/{id}` `bankAccount`), then retry";
  - any line: quantity, prices, values or VAT rate;
  - any payment: kind, amount, due date or payment form (`FormaPlatnosci`);
- the links counted on the opened copy (`DokumentPowiazany`, `DokumentyPowiazane`, realization, associations) are not
  zero, or cannot be read;
- Nexo's financial party (`PodmiotFinansowy`) differs from the bridge's table (payer of an FS, seller of an FZ or PZ),
  when the document has a settlement;
- a settlement that moves would lose its repayment account: a liability (`Podtyp.Typ` 2, `TypRozrachunku.Zobowiazanie`)
  repaid by bank (`DomyslnySposobRozliczania` 2 `OperacjaBankowa` or 3 `DyspozycjaBankowa`) whose
  `RachunekBankowySplaty.Wlasciciel` is not the new financial party. Nexo clears that account when the settlement's
  `Podmiot` changes (`RozrachunekBO.AktualizujRachunekBankowySplaty` [IL]). The message says to clear the repayment
  account in Subiekt or set one of the new card, then retry;
- `MoznaZapisac` is false or cannot be read.

A new delivery method is only a warning. So is a change of the printed name or address (`PodmiotWybrany.Nazwa`,
`AdresKontrahenta.LiniaCalosc`), which lists both values; `mainPartyAfter` shows what Nexo would print, also with
`validateOnly`.

Locks. Each one refuses with 400 before the document is opened, and all of them are listed at once:

| Lock | How the bridge detects it (SQL, before opening) |
|---|---|
| KSeF | Fails closed. `NumerKSeFDokumentu.Numer`; `KSeFExtensions.StatusKSeF` other than `DoWyslaniaNieWygenerowano`, `NieDotyczy` or `NiePodlegaWysylce`, or a status that cannot be read; any `DokumentElektroniczny` (it keeps its own `Podmiot` [meta]) or deleted one (`DaneUsunietychDokumentowElektronicznych`); `PowiazanieZDokumentemElektronicznym` or `ReczniePowiazanyDokumentElektroniczny` set; an offline or emergency invoice form (`KSeFExtensions.FormaFakturyNienatychmiastowa`: `KSEFOffline`, `KSEFAwaryjna`) [meta, IL]. |
| Settled or paid | A settlement that has `Rozliczenia` or `KwotaPozostala ≠ Kwota`, whether it is the document's own `Rozrachunek` or a payment's. A settlement tied to anything else: `DyspozycjaBankowa`, `DokumentWindykacyjny`, `Cesja`/`RozrachunekCesyjny`/`SplataCesyjna`, `NotaKsiegowa`, `KwotaPropozycjiKompensaty ≠ 0`, `BazowyZapisWEwidencjiVAT`, `ZapisWKPiR`, `ZapisWEP`, `ZapisWZPiK`, `ZapisWEwidencjiVATOSS`, any `PozycjeDokumentowKsiegowych`. A payment that is not deferred, or that has a `PrzeplywFinansowy`. An open settlement is allowed: it must follow, and the read-back checks that it did. |
| Booked | `DokumentDoKsiegowania.StatusKsiegowy` 3–5. `StatusWysylki` 2 (sent to the office) is a warning. |
| Closed period | Any of `DataWprowadzenia`, `DataWydaniaWystawienia` or `DataSprzedazy` on or before `DoSubiekt`, read through `PeriodLock`. This is every date, not only the one Nexo's lock follows, because the change rewrites the whole document. An unreadable lock refuses. A date on or before `Do` is a warning. |
| Corrections | FS: `KorektyDokumentuSprzedazy` and `KorektyZbiorcze`. FZ: `KorektyDokumentuZakupu` and `KorektyZbiorcze`. WZ: `DokumentyKWZ`. PZ: `DokumentyKPZ`. |
| Linked documents | Fails closed, read in SQL: `DokumentPowiazany` (a WZ points to its FS, a PZ to its FZ), documents whose `DokumentPowiazany` is this one, `DokumentyPowiazane`, `DokumentyRealizowane`, `DokumentyRealizujace`, `SkojarzeniaWKtorychGlowny`, `SkojarzeniaWKtorychSkojarzony`. Counted and listed (`linkedDocuments`, relations `linked-to`, `linked-from`, `related`, `realizes`, `realized-by`, `associates`, `associated-by`); any refuses, and links that cannot be read refuse. Checked again on the opened copy. (`DocumentLinks.Read` is not used here: it ignores `DokumentPowiazany` and turns a collection that fails into an empty one.) |
| Cancelled | `StatusDokumentu.Uniewazniony`. |
| Target card | Missing, inactive, `Nieokreslony` or `Jednorazowy`. |
| Another taxpayer | The card the role names now and the target have different NIPs, or either has none, or the NIP is not a plausible tax id (see above), or the role is empty. |
| Branch | A document outside the key's branches answers 404, like a missing one. |

A JPK_V7M/V7K file that was exported or sent (`JednolitePlikiKontrolne`: `StatusEksportu` `Wyeksportowany` or
`StatusWysylki` set) and whose period covers a date of an FS or FZ is a warning for the accountant.

409 is returned when `expectedNumber` or `expectedContractorId` does not match. The number is checked first, so a request
sent to the wrong id answers 409 even when that document already names the card. 200 with `changed: false` is returned
when the role already names the card; this makes a retry after a save safe. That answer still checks the document as
after a save (`PodmiotWybrany` belongs to `Podmiot`, each settlement names the financial party) and answers 500 with
`notKept` when it does not hold.

Read-back after the save, in SQL:

- every role, from `Podmiot`, `Odbiorca`, `NabywcaSprzedawca` (with `RolaInnegoPodmiotu`), `Dostawca`, `MojaFirma` and
  `Platnik.PodmiotDlaKtoregoHistoria`, compared with Nexo's plan;
- `PodmiotWybrany` (the printed data: id, name, NIP) must belong to `Podmiot`;
- the totals must be unchanged;
- each settlement's `Podmiot` must be the financial party, and its `RachunekBankowySplaty` must be the one it had;
- the contractor bank account (`RachunekBankowyKlienta`) must have the number it had.

Any difference returns 500 with `notKept`. A failure while discarding Nexo's copy or reading back after a successful
`Zapisz()` is logged and still answers that the document was saved (500, `notKept`, with its id). `remainingReferences` lists the document's fields and settlements that still
name the previous card. Move those before the previous card is deleted.

Not in this version:

- Corrections.
- FS↔WZ pairs and FZ realizing PZ: they are linked, so they are refused. Nexo refuses to edit a warehouse document linked
  to a trade document ("Nie można edytować dokumentu magazynowego powiązanego z dokumentem handlowym" [res]). Whether
  saving the FS carries a new buyer to its WZ is [unverified]. This is the next step for the duplicate-card cleanup,
  where most FS have a WZ.
- `supplier` on an FS (`DostawcaWybrany`) and `seller` on a PZ (`NabywcaSprzedawcaWybrany`).
- Setting a role that is empty: `expectedContractorId` must name a card.
- A different taxpayer: refused, see above.

[unverified], compiled code only:

- That EF6 translates the new projections: `Platnik.PodmiotDlaKtoregoHistoria.Id`, `DokumentyElektroniczne.Count()`,
  `DaneUsunietychDokumentowElektronicznych.Count()`, `KorektyZbiorcze`, `DokumentyKWZ`/`DokumentyKPZ`, the link counts
  and listings (`SelectMany` over the link collections, the `DokumentPowiazany` reverse query), the settlement
  projection (navigations to its attachments, `PozycjeDokumentowKsiegowych.Count()`), `AdresKontrahenta.LiniaCalosc`
  and the `JednolitePlikiKontrolne` query. A link query that fails refuses; a JPK query that fails is a warning.
- That `AdresKontrahenta` is the main contractor's printed address, and that Nexo's copy holds the new card's address
  after the setter (it is only compared for a warning).
- That `DokumentyPowiazane` is the reverse of `DokumentPowiazany`. Both directions are read, so it does not matter for
  the refusal.
- That a WZ is a sales document for `PodmiotFinansowy` (payer). It only matters for a WZ with a settlement, which the
  bridge checks against Nexo's own reading before saving.
- What `JednolityPlikKontrolny.StatusWysylki` values mean; any value counts as sent, for a warning only.
- That EF6 translates the projections added in the second review: `RachunekBankowySplaty.Wlasciciel.Id`, `Podtyp.Typ`,
  `DomyslnySposobRozliczania`, `OdbiorcaWybrany`, `AdresOdbiorcy`, `AdresPlatnika`, `RachunekBankowyKlienta.Numer`.
- That `AdresOdbiorcy` and `AdresPlatnika` are the printed addresses of the recipient and the payer (warnings only).
- That Nexo accepts `RachunekBankowyKlienta` set on the copy to the new card's account (an entity of the copy's context,
  from `Podmiot.Rachunki`). Its white-list check (`RachunekBankowySpozaBialejListy…`) shows in `nexoMessages` or refuses
  through `MoznaZapisac`. The number is read back after the save.
- That `Podmiot.Rachunki` holds the card's own accounts, as `CustomerReader` assumes.
- `src/Helpers/BankAccountNumberRules.cs` is a byte-identical copy of the file #115 adds, checked with `cmp`.
- That `Rozrachunek.Podmiot` follows on save. It is read back; a miss gives 500 `notKept` naming the settlement.
- That `SprobujUstawic…` reports an edit lock (`ObsluzBlokadyEdycji`) as `Wynik: false` rather than throwing. Both are
  handled as a 400.
- How often the content guard refuses a real change, e.g. when the kept card has other payment terms or another price
  level. `validateOnly` shows it.

**First use on production** (nothing of this ran against a Nexo database):

1. Check that `GET /api/documents/capabilities` lists `documentPartyRoles`.
2. Pick one FS issued to a duplicate card: no WZ or other link, unsettled, unbooked, not in KSeF, and the kept card has
   the same NIP. Call `GET /api/documents/{id}` and note its number and contractor.
3. Call `PUT /api/documents/{id}/party` with `validateOnly: true`, the role, `contractorId`, `expectedContractorId` and
   `expectedNumber`.
4. A person reads `before`/`after`, `followedRoles`, `warnings`, `nexoMessages`, `settlements` and
   `remainingReferences`.
5. Send the same `PUT` once, without `validateOnly`.
6. Call `GET /api/documents/{id}`, compare, and check the settlement in Subiekt.

Stop at the first answer other than 200. A 400 or 409 means nothing changed. A 500 means: read the document before
anything else.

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
`acceptVatFlagChanges`, `acceptOldDateInLockedPeriod`, `expectedDuplicateIds`, `validateOnly`. Flow (one
`ExecuteWithLockAsync`):
1. SQL facts and checks. The invoice's own branch is checked first (404 for a branch the API key was not granted).
   - Period lock: read as a query, so no row means no lock; a read failure refuses. Nexo locks on one configured date
     (`RodzajDatyDlaBlokadyOkresu`: receipt date or the original's issue date), reported as `periodLock.followsDate`;
     only that date is checked. Its new value on or before `DoSubiekt` refuses; its old value there refuses unless
     `acceptOldDateInLockedPeriod: true`, which gives a prominent warning. A setting that cannot be read refuses when a
     Subiekt lock is set.
   - Duplicates: the supplier's other purchase invoices with the same supplier invoice number (any year). Matches are
     named in `duplicateInvoices`, messages and warnings only in the key's branches. When the change moves the issue or
     receipt year (the typo case), an active match refuses with 409 unless `expectedDuplicateIds` lists exactly the visible
     ones; a match in another branch refuses with a generic message and cannot be confirmed. Without a year move every
     match is a warning (a hidden one generic).
2. `DokumentyZakupu().Znajdz`, then the receipt, issue and purchase dates on the business object.
3. A stated `number` only when Nexo already moved the invoice to another counter
   (`DocumentDatesRules.CheckBeforeReserve`: the in-memory number changed, its `IdLicznika` changed and it carries the
   corrected period); otherwise refused and nothing is reserved. So `ZarezerwujNumer(int)`, which releases the
   reservation held before it, can only release Nexo's new reservation.
4. The due date, then the number Nexo shows, the bridge's checks (`CheckPlanned`), `MoznaZapisac`, `Zapisz()`.
5. Read-back in SQL; `changes`, `vat` and `warnings` are recomputed from what was saved. Into `notKept` (500): a
   requested value Nexo did not keep; with `dueDate`, a settlement due date (`Rozrachunek.TerminPlatnosci`) that differs
   from the saved payment's; a VAT flag or exemption reason that changed during the save against the plan.

Nothing is saved on any refusal; a number reserved for the change is given back when nothing is saved.

Refused (400): not an FZ; cancelled; not PLN; a KSeF number or a sent KSeF status; corrections; settled fully or in part;
an immediate payment or a prepayment; `StatusKsiegowy` 3–5; a new value of the lock date on or before
`BlokadaOkresowObrachunkowych.DoSubiekt`, or its old value there without `acceptOldDateInLockedPeriod`; the period lock or
its date setting cannot be read; a receipt date before the issue date; a number not in the period of the corrected date; a
stated number while the invoice stays in its counter; a renumber the bridge cannot place; a warehouse date Nexo would move
on an invoice with its own stock document; a change of `VatPodlegaOdliczeniu` or `WymagaPodzielonejPlatnosci` without
`acceptVatFlagChanges: true`; Nexo's `MoznaZapisac`. 409: `expectedNumber` differs, or a duplicate supplier invoice
number when a year moves (see above).

Warnings (not refusals): an old or new date on or before the accounting lock (`Do`); a date still after today; a purchase or
warehouse date more than 90 days from the issue date; a payment or settlement due date more than 365 days from the issue
date or from today (a leftover 2924); a changed VAT exemption reason shows in `changes`; a cancelled invoice with the same
supplier number; a duplicate without a year move, or confirmed with `expectedDuplicateIds`; an old date accepted in the
locked period; a replay whose number still carries another period. Before the save, `after.settlementDueDate` keeps the old
value with `settlementDueDateRebuiltOnSave: true` when the payment's due date changes (Nexo rebuilds the settlement on
save).

### 4.0 First use: protocol

The write path has never run against Nexo. For the first invoices:
1. `validateOnly: true` only.
2. A person reads `after` (number and every date), `changes` (especially `requested: false` rows), `nexoMessages`,
   `warnings`, `vat`, `duplicateInvoices`, `booking` and `periodLock`, and compares them with the paper invoice.
3. Only then the same body without `validateOnly`, and `GET /api/documents/{id}` afterwards.
4. Any surprise (a number outside the expected series, an unrequested change, a Nexo message not understood): stop and
   check in Subiekt before the next invoice.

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
   body without `validateOnly`. If `changes` shows a VAT flag Nexo re-evaluates, the save needs
   `"acceptVatFlagChanges": true`, after the accountant agrees. The receipt year moves (2924 → 2024), so a duplicate of
   "FV 1517/11/2024" for DEPOL refuses with 409; after checking it, `expectedDuplicateIds` with the listed ids lets the
   change go ahead. If `periodLock.followsDate` is `entryDate` and 2024-11 is locked, the change is refused; unlock first.
2. FZ 2024/04/62 (id 115622):
   ```
   PUT /api/documents/115622/dates
   {"issueDate":"2024-04-23","dueDate":"2024-05-07","expectedNumber":"FZ 2024/04/62","validateOnly":true}
   ```
   The number stays (the receipt date does not move). A `saleDate` of 2023 shows up as a warning; send it too if so. The
   issue year moves from 2023 to 2024, so a duplicate entry of "F/000189/04/24" for the supplier is answered with 409
   before anything is opened (confirmable with `expectedDuplicateIds`). If the lock follows the issue date
   (`periodLock.followsDate` = `issueDate`) and 2023 is locked, the old date 2023-04-23 needs
   `"acceptOldDateInLockedPeriod": true` after the accountant agrees. Then without `validateOnly`.

### 4.2 VAT period (JPK_V7)

By default an FZ belongs to the VAT purchase register of the month it was received (`DataWprowadzenia`; art. 86 ust. 10b
pkt 1 of the VAT Act). Art. 86 ust. 11 allows the deduction in that period or one of the next three; after that by
correcting the declaration for the period of the right (art. 86 ust. 13, within five years); whether a later period within
the ust. 11 window is accepted is the accountant's decision. The response states the period before and after, whether the ust. 11 window has passed on the day of the call,
and what JPK_V7 shows (`DataZakupu` = issue date, `DataWplywu` = receipt date, field names of the JPK_V7M(2) schema). The
bridge does not decide.

- FZ 2924/11/1 moves from 2924-11 to **2024-11**. Today (December 2026) the ust. 11 window for 11/2024 (JPK_V7 up to
  02/2025, due 2025-03-25) has long passed: deducting this invoice's VAT needs a correction for 11/2024 (art. 86
  ust. 13); whether a later period within the ust. 11 window is accepted is the accountant's decision. If the VAT was
  already deducted from the paper invoice, Nexo only catches up with what was filed.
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
- For FZ 2024/04/62 the issue year moves from 2023 to 2024, and the IL shows Nexo re-checking the uniqueness of
  "F/000189/04/24" for the supplier (`WalidujUnikalnoscNumeruOryginalu`). That a duplicate would come back as Nexo's own
  refusal is **unverified** (the rule body was not read). The bridge no longer relies on it: it checks the supplier's
  other purchase invoices with the same normalised number itself, any year, and answers 409.
- Reading the lock as a query (`Dane.Wszystkie()`) and the lock-date setting through `IParametryDokumentow` compiled
  but never ran; whether `Znajdz()` throws on "no record" was not tested either, hence the query.
- That `ZwolnijNumer()` on a saved document never frees the original number is read from compiled code only
  (`ObslugaNumeracji.ZwolnijNumer()` = `ZwolnijNumer(false, false, true)`), **unverified at runtime**.
- Everything marked [unverified] above.
