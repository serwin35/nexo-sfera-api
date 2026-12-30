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
| `POST customer-order` | ZK (second, older path). Every line is matched to its card first; a missing product, a unit the card lacks or a field it never applied (`discountPercent`, `vatRate`, `name`, `description`, `warehouseSymbol`) refuses the whole request (`DocumentLineProducts`) | mixed | no |
| `POST realize-orders` | FS/PA/advance invoice from ZK | dynamic | no |
| `POST purchase-invoice` | Standalone FZ. Lines as `customer-order`: refused whole, never skipped | mixed | no |
| `POST purchase-invoice/from-receipts` | FZ realizing saved PZ (#112) | yes | yes |
| `POST sales-invoice-correction` | KFS (`SalesCorrectionWriter`) | yes | yes |
| `POST receipt-return` | ZW | yes | yes |
| `POST purchase-invoice-correction` | KFZ of a saved FZ: quantities, net prices, product swap (`PurchaseCorrectionWriter`, 3.5.1). Before, lines went through `AddCorrectionItems`, bound to members that do not exist, and were dropped | yes | yes |
| `PATCH {id}` | See 2.1 (`DocumentHeaderWriter`, all or nothing, read back) | yes | yes |
| `PUT {id}/payment-terms` | Replace the payment of FS/KFS/FZ/KFZ with one deferred payment (#106), of FS/FZ with one immediate (`paymentDate`) | yes | yes |
| `PUT {id}/dates` | **New.** FZ issue, receipt, purchase and due dates; Nexo renumbers into the corrected period | yes | yes |
| `POST {id}/recalculate-from-gross` | Recalculate an FS from gross (its XML summary wrongly describes `associate`) | yes | yes |
| `POST {id}/issue-stock` | Issue the goods of a saved FS (status with automatic WZ) | yes | yes |
| `POST {id}/reservations` | Release or restore reservations. A ZK with a reservation type is released whole by a status without reservation (as "Bez rezerwacji" in Subiekt), which drops the supplementary reservation too; a release of chosen lines of such a ZK is refused, because the save reserves them again. A ZK whose status reserves nothing is restored by `statusId`. Lines and stock counters are read before and, after a save, back; a released line still held answers 500 (`notReleased`). Scoped to the API key's branches (COD-5154) | yes | yes |
| `POST {id}/line-product` | Move one FZ line to another product card; Nexo carries it to the PZ | yes | yes |
| `POST {id}/associations` | "Dokumenty skojarzone", read back. Both documents checked against the API key's branches first (404, the dry run too) | yes | yes |
| `POST {id}/associate` | Older form of `{id}/associations` with `apply: true`: a `Skojarzenie`, read back. Only `relationType: related`; realization and correction links are Nexo's own (400). It used to add to `DokumentyPowiazane` on an entity and answer success without saving | yes | no |
| `POST {id}/cancel` | **New, off by default** (`DocumentRemoval:Enabled`, else 404). Cancels an FZ, PZ or WZ with the cancel status of its type, which must withdraw its stock effect; the reason goes to the notes and the audit log; refuses linked, settled or paid, booked, KSeF, locked-period documents, stock taken from its deliveries and goods no longer free (3.4) | yes | yes |
| `DELETE {id}` | **New, off by default.** Deletes an FZ, PZ or WZ (never an FS) under the same refusals; the reason goes to the audit log; Nexo releases the number (3.4) | yes | yes |
| `DELETE {id}/associations/{targetId}` | Deletes the `Skojarzenie` between the two (either way round) with `Skojarzenia().Znajdz(...).Usun()`, read back; a link Nexo keeps itself (`DokumentyPowiazane`, `DokumentyRealizujace`) is refused (400). It used to answer success without saving | yes | no |

`GET {id}/associations` also lists the `Skojarzenie` entries (`relationType: related`), so `POST {id}/associations` can
be read back there.

Reads of one document: `GET {id}` and `GET {id}/associations` see only the API key's branches (`DocumentReadScope`): a
document outside them answers 404 with the text of a missing one, and a linked document outside them is left out of
`relatedDocuments` / the list, counted in `message`; a correction's original outside them loses its id and number.
`GET /api/inventory/lot-trace` keeps such a document's type and quantities but not its number. A document without a unit
(`MiejsceWprowadzeniaId` null) is read by every key (`DocumentReadScope.Readable`); one whose unit has no symbol is not.
The writes keep refusing a document without a unit to a limited key.

Reads that pick a document: `GET by-number/{number}` of `/api/documents`, `/api/offers` and `/api/customer-orders` compare
the full number exactly (letter case and surrounding blanks aside, `%2F` for '/'), answer 409 with the ids when several
documents carry it, and see only the API key's branches (`DocumentByNumber`). They used to return the first document whose
number *contained* the one asked for (`FS 2024/07/7` could answer `FS 2024/07/77`).

### 1.2 Warehouse documents (`/api/warehouse-documents`)

| Method and route | What it writes | Typed | Dry run |
|---|---|---|---|
| `POST wz`, `pz`, `rw`, `pw`, `mm`, `rw/from-order` | New WZ, PZ, RW, PW, MM, RW realizing a ZK. An unknown warehouse or contractor, a line Nexo does not take and a field the endpoint does not write refuse the document | mixed | no |
| `PATCH {id}` | See 2.4. Opens the document through the manager of its kind (`PrzyjeciaZewnetrzne().Znajdz` …); it used to call `manager.Edytuj`, which no manager has | yes | yes |
| `POST {id}/receipt-date` | PZ header date back to the day its stock entered (only within the number's month) | yes | yes |
| `POST {id}/line-product` | Move one PZ line to another card | yes | yes |
| `POST {id}/line-price` | Net price or net value of one PW line (`priceNet` or `valueNet`), all or nothing; lists the issues that took from it and the cost-correction range they need | yes | yes |
| `PUT {id}/receipt-lines` | Lines of a saved PZ in one save: change quantity and/or net price, add, remove (`ReceiptLinesWriter`, 3.6) | yes | yes |
| `POST pz-correction` | KPZ of a saved PZ no FZ realizes (`PurchaseCorrectionWriter`, 3.5.1) | yes | yes |
| `POST {id}/associate` | Alias of `POST /api/documents/{id}/associate` (`DocumentSkojarzenie.AssociateLegacy`): a `Skojarzenie`, read back, branch-scoped (404). It used to write `DokumentyPowiazane` through `dynamic` and save the whole document, with no read-back | yes | no |

### 1.3 Contractors and groups

| Method and route | What it writes | Typed |
|---|---|---|
| `POST /api/customers` | New card. An unknown JSON field (also in `address`) and `documentBlock: true` are refused (400); every 400, the model validation's too, carries `saved: false` | mixed |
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
| `POST /api/customer-orders`, `PUT {id}` (header only: deadline, external and reference number, title, notes, status, delivery method), `DELETE {id}` (`Usun()`, ignores prepayments). `POST {id}/close` always answers 400: it saved the order unchanged | ZK | mixed |
| `POST /api/orders/supplier`, `POST /api/orders/offers` | ZD, commercial offer. An unknown contractor, warehouse or product and a field they do not write refuse the request (400) | mixed |
| `POST /api/offers`, `POST {id}/accept`, `POST {id}/close` | Offers (OE); creating one refuses as above | mixed |
| `POST /api/assembly/assemble` (alias `montaz`), `disassemble` (alias `demontaz`), `from-order-line`, `realize`, `DELETE {id}` | ZPM/ZPR | mixed |
| `POST /api/assembly/production` | ZPM with its RW and PW, components of the card or of the request, once per `referenceKey`; dry run by default | yes |
| `POST /api/inventory/lot-swap`, `lot-swap/returned-reissue`, `cost-correction` | Delivery swaps and KK, behind `Inventory:LotSwapEnabled`; only for a key of the whole company (403 otherwise, dry run included) | yes |

### 1.6 Payments and KSeF

| Method and route | What it writes | Typed |
|---|---|---|
| `POST /api/payments/cash/kp`, `cash/kw` | Nothing: always 400, the write never put the amount on the cash operation | - |
| `POST /api/payments/bank/bp`, `bank/bw` (optional settlements), `bank/{id}/settlements`, `settlements` | Bank operations, settlements, compensations | yes |
| `POST /api/payments/bank/vat-transfers` | A transfer between a main bank account and its VAT account: two linked bank operations in one save, once per `externalReference`; dry run | yes |
| `POST /api/ksef/generate/{documentId}`, `generate/batch`, `send/{electronicDocumentId}`, `send/batch` | e-invoices to KSeF | mixed |
| `POST /api/ksef/status/check`, `status/check/batch`, `upo/download`, `receive`, `receive/{ksefNumber}` | KSeF status, UPO, receiving | mixed |
| `POST /api/ksef/inbox/{id}/import`, `inbox/import-pending` | FZ/KFZ from received e-invoices | mixed |
| `POST /api/ksef/inbox/{id}/link` | Links a received e-invoice to the FZ/KFZ that already holds it (Nexo's manual link, `Powiaz`), behind `Ksef:InboxLinkEnabled`; dry run, `validateOnly`, `apply` | yes |

### 1.7 Infrastructure

`POST /api/health/reconnect`, `POST /api/settings/connection/test`, `POST /api/settings/connection/reconnect`,
`PUT /api/settings/connection` (behind `Settings:ConnectionWriteEnabled`), `POST /api/diagnostics/disable-pz-financial-aspect`
and `POST /api/diagnostics/test-pz-creation-with-dates` (behind `Diagnostics:Enabled` and `Diagnostics:WriteEnabled`).
None of them changes business data except the diagnostics pair; diagnostics answer 404 on production (#112).

## 2. Fields that can change after creation

### 2.1 Documents

| Field | How | Notes |
|---|---|---|
| Issued by (`Wystawil`), received by (`Odebral`), notes (`Uwagi`), external number (`NumerZewnetrzny`) | `PATCH /api/documents/{id}` | Typed (`DocumentHeaderWriter`), all or nothing: every field is checked before the document is opened, then `MoznaZapisac`, one `Zapisz()` and a read-back (not kept: 500). An empty string clears a field. `validateOnly`. A field it cannot write, or does not know, refuses the request (400) instead of the old 200 "with some warnings". |
| Issuing person (`WystawilaOsoba`) | none | `PATCH` `wystawilaOsobaId` is refused: the member is an `Osoba` [meta], and the id was looked up among contractors, so it never bound. |
| Sale date (`DataSprzedazy`) | `PATCH` `saleDate` | ZK only, read back through `ZamowieniaOdKlientow()`. Refused (400) on sales and purchase documents and their corrections (`DokumentHandlowy`: there it is the VAT tax point, and `PATCH` has no KSeF, booking or VAT period check; an FZ has `PUT {id}/dates`) and on any other document. No caller sends it. |
| Due date | `PATCH` `dueDate` | **Refused** (400): `Dokument` has no `TerminPlatnosci`; the term is `PlatnoscDokumentu.Termin` [meta]. Use `payment-terms` or, for an FZ, `dates`. |
| Status | `PATCH` `statusId` | Checked on the opened copy. Refused (400): a status whose `TypyDokumentow` lacks the document's `Konfiguracja.TypDokumentu`, a cancel status (`Uniewazniony`; cancel with `POST {id}/cancel`, 3.4), a status change on a cancelled document, and a status that differs from the current one in anything but `Nazwa`, `Mnemonik`, `Opis`, `Kolejnosc` (allowlist: every other scalar member of `StatusDokumentu`, read by reflection, and the statuses it gives linked documents, read by SQL; stock and reservations go through `issue-stock`, `reservations`). The current status is accepted as is. |
| Description | none | `PATCH` `description` is refused: `Opis` does not exist on `Dokument` [meta]; it used to overwrite the title (`Tytul`). |
| Payment form and due date | `PUT {id}/payment-terms` | FS, KFS, FZ, KFZ; one deferred payment (FS, FZ: or one immediate); refused when settled by anything else. |
| FZ issue, receipt and purchase dates, due date, number | `PUT {id}/dates` | **New.** See section 4. |
| FS: recalculation from gross, stock issue, warehouse date of the issue | `recalculate-from-gross`, `issue-stock` | |
| Line product (FZ, PZ) | `line-product` | Same quantity and net price only. |
| Line net price or value (PW) | `line-price` | **New.** One line; Nexo rounds (price to the document's price precision, value to the currency's). Issue costs follow only after `cost-correction`. |
| PZ lines: quantity, net price, add, remove | `PUT /api/warehouse-documents/{id}/receipt-lines` | **New.** All operations in one save; a line with anything taken from its delivery keeps its price and cannot go below what was taken or be removed. See 3.6. |
| Lines of other documents (FS, FZ, WZ, RW, PW quantity, ZK …), VAT rate of a line | none | Gap report gap 2, narrowed to these. An invoiced PZ changes through its FZ (KFZ). |
| Buyer, recipient, payer (FS, WZ), seller (FZ), supplier (PZ) | `PUT {id}/party` | **New.** See 3.2. |
| Lines (quantity, price on other documents, VAT, add, remove) | none | Gap report gap 2. The net price of a PZ line is the next gap for the PZ entered on the own company (3.2.1): its price is often a guess until the invoice arrives. |
| Buyer, recipient, payer (FS, WZ), seller (FZ), supplier (PZ) | `PUT {id}/party` | **New.** See 3.2. A PZ supplier also moves from the own company's card (a placeholder) to the real supplier, another taxpayer: 3.2.1. |
| Number alone | none | Gap 3.1. |

### 2.2 Contractors

`PUT /api/customers/{id}` writes `shortName`, `fullName`, `nip`, `regon` and `allowTradeCredit` (#111, read back, "not
kept" gives 500); #113 added `email`, `phone`, `website`, the main `address` and `isActive`, with NIP normalisation.
The card-fields PR adds the bank account, terms, credit limit, VAT settings, message, notes and flags (3.3) and
`validateOnly`. Still refused with a 400 that gives the reason: `sun`, `contractorType`, `bankName`, `documentBlock`.
`POST /api/customers` writes the same new fields when they differ from a new card's defaults.

### 2.3 Products

`PUT /api/products/{id}` (typed, all or nothing): `symbol`, `name`, `description`, `ean` (+ `eanUnitSymbol`), `pkWiU`,
`weight`, `volume`, `groupId`, `recordPrice`, `supplierId`. Refused with a reason: `priceNet` (prices live in price
lists: use `PUT /api/dictionary/price-lists/by-id/{id}/items`), `vatRate` (not supported), `isActive` (Nexo has no flag:
the recycle bin is `DELETE`), `type` (Nexo: "Nie można zmieniać rodzaju asortymentu w kartotece"). Units, kit components
and variant properties have their own endpoints (1.4).

### 2.4 Warehouse documents

`PATCH /api/warehouse-documents/{id}` writes `wystawil`, `odebral`, `notes` (`Uwagi`) and `externalNumber`
(`NumerZewnetrzny`) on a WZ, PZ, RW, PW or MMW, typed and all or nothing as `PATCH /api/documents/{id}` (`validateOnly`,
read-back, the API key's branches). It opens the document through the manager of its kind (`WydaniaZewnetrzne`,
`PrzyjeciaZewnetrzne`, `RozchodyWewnetrzne`, `PrzychodyWewnetrzne`, `WydaniaMiedzymagazynowe`); before, it called
`manager.Edytuj`, which none has, so every request failed. Refused (400): `externalDocumentDate` (no SDK 62 member:
`DataDokumentuZewnetrznego` does not exist [meta]; which member holds the supplier document date on a PZ is
[unverified]), `description` (no `Opis`), `wystawilaOsobaId` (never bound: see §2.1) and unknown fields. An MMP is not edited (404).
Also: `receipt-date` (PZ header date back to its stock date, same month), `line-product` and `line-price` (net price
or value of one PW line; the issues that took from it keep their cost until `POST /api/inventory/cost-correction`), and
`PUT {id}/receipt-lines` (the lines of a saved PZ: quantity, net price, add, remove; 3.6).

## 3. Gaps

Locks that recur below, and where the bridge reads them:

| Lock | Read from | Nexo's own rule |
|---|---|---|
| Settled | `Dokument.Rozrachunek` (`Kwota`, `KwotaPozostala`), `PozycjaHarmonogramuRozrachunku.Rozliczenia` [meta] | "Nie można edytować gdy płatność odroczona została już rozliczona." (`BlokujPlatnosciGdyRozliczonoOdroczoneKomunikat`) [res] |
| Booked | `DokumentHandlowy.DokumentDoKsiegowania`: `StatusKsiegowy` 0 Brak … 3 W przygotowaniu, 4 Zatwierdzony, 5 Zaksięgowany, 6 Nie podlega; `StatusWysylki`; `Nieaktualny` [meta, db] | None found in the Logistyka resources. The `Nieaktualny` column ("czy dokument do dekretacji jest nieaktualny względem dokumentu źródłowego") suggests Nexo marks the posting outdated instead of refusing [db, unverified]. The bridge must refuse itself. |
| Linked | `DokumentyRealizowane`, `DokumentyRealizujace`, `DokumentyPowiazane`, `DokumentDZ.KorektyDokumentuZakupu` [meta]. Per line, with the deliveries each line brought in or took: `GET /api/documents/{id}/line-links` (`PozycjeRealizowane`/`PozycjeRealizujace`, `PozycjaZrodlowa`/`PozycjaAutomatyczna`, `WszystkiePozycjeKorekt`, `Przyjecie.Partie[].Przychody`, `Wydanie.Rozchody`), read only; a linked purchase invoice is told by its document type (`purchaseInvoice`: `Konfiguracja.TypDokumentu` in `TypDokumentu.Zakup`), not its symbol. Saving a purchase invoice in the cancelled status deletes its realization records, except an automatic warehouse line's link with its own invoice line (`DokumentPart.UsunRealizacjeDlaUniewaznionego`) [IL; **unverified on data**] | "Nie można edytować dokumentu, dla którego istnieje korekta lub kolejna zaliczka." (`NieMoznaEdytowacGdyKorektaLubZaliczka`); "Nie można edytować dokumentu magazynowego powiązanego z dokumentem handlowym." (`NieMoznaEdytowacGdyPowiazanyZHandlowym`) [res] |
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
5. Giving a reservation back without saving: `IObiektNumerowany.ZwolnijNumer()` [doc: "Zwalnia zarezerwowany numer"].
   The bridge gives a number reserved for a new document back only when the document is surely not saved (a refusal
   before `Zapisz()`, or `Zapisz()` returned false); when `Zapisz()` throws, the commit may have happened, so the number
   is kept and the answer is 500 "outcome unknown" with the number (`NumberReservation`, `ExplicitDocumentNumber`). On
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
typed, all or nothing, `validateOnly`, read back in SQL. **It moves a role only between two cards of one taxpayer**
(duplicate cards), with one exception, the supplier of a PZ entered on the own company's card (3.2.1): the card the role names now and the target must carry the same NIP (normalized as in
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
| Linked documents | Fails closed, read in SQL: `DokumentPowiazany` (a WZ points to its FS, a PZ to its FZ), documents whose `DokumentPowiazany` is this one, `DokumentyPowiazane`, `DokumentyRealizowane`, `DokumentyRealizujace`, `SkojarzeniaWKtorychGlowny`, `SkojarzeniaWKtorychSkojarzony`, and since gate B of #123 what Nexo cascades over: `DokumentHandlowy.AutomatyczneWZ`/`PZ`/`KWZ`/`KPZ`, `DokumentWZ`/`DokumentPZ.DokumentZrodlowy`, `Dokument.DokumentyRW`, `DokumentyDS`, `PozycjaDlaKtorejDokumentZwiekszaKoszt`, `DokumentHandlowy.NotyKorygujace` and `OdbiorSprzedazy`, and the other side of the added cost, `PozycjaDokumentu.DokumentyZwiekszajaceKoszty` (documents that add cost to a line of this one, e.g. a carrier's invoice on a PZ line [meta, SDK 63]) (`OfType<…>()` on `Dokumenty().Dane`, the shape `BankSettlementWriter` already uses). Counted and listed (`linkedDocuments`, relations `linked-to`, `linked-from`, `related`, `realizes`, `realized-by`, `associates`, `associated-by`, `automatic`, `automatic-of`, `warehouse-document`, `adds-cost-to`, `cost-added-by`; correction notes and the sale pickup are counted, not listed); any refuses, and links that cannot be read refuse. A linked document in a branch the API key was not granted is given by symbol and relation only, in `linkedDocuments` (`accessible: false`) and in the refusal, as `line-links` does. Checked again on the opened copy. (`DocumentLinks.Read` is not used here: it ignores `DokumentPowiazany` and turns a collection that fails into an empty one.) |
| Cancelled | `StatusDokumentu.Uniewazniony`. |
| Target card | Missing, inactive, `Nieokreslony` or `Jednorazowy`. |
| Another taxpayer | The card the role names now and the target have different NIPs, or either has none, or the NIP is not a plausible tax id (see above), or the role is empty. Exception: the supplier of a PZ that names the own company (3.2.1). |
| Stock (PZ) | The lots of the PZ's lines, their receipts, or the issues and reservations taken from them cannot be read (`stockBefore`). |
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
- A different taxpayer: refused, see above, except the PZ supplier entered on the own company (3.2.1).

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

#### 3.2.1 A PZ supplier entered on the own company's card

**Implemented** in the same endpoint, no new field. Trigger: DMservice records some PZ before the purchase invoice
arrives, with its own company card as a placeholder supplier, and sets the real supplier once the invoice is there
(17 such PZ in Q4 2026). Before, the endpoint refused them: "moves a role only between cards with the same NIP".

What a PZ holds [bridge, read on production 2026-12-22, PZ MG/2026/12/79, `validateOnly`]: `seller` and `supplier`
are both read from `Podmiot` (the PZ has no `NabywcaSprzedawca`), `buyer` and `recipient` from `MojaFirma`, and all four
named the own company's card, which is also the document's `MojaFirma`. The printed data (`PodmiotWybrany`) was the own
company's name and NIP. So the supplier is one field: `SprobujUstawicDostawceWedlugId` sets `Podmiot`, the seller follows
it (`followedRoles: [seller]`, as the FS payer follows the buyer), and `MojaFirma` stays. `seller` on a PZ stays refused
("send role supplier"): the separate seller (`NabywcaSprzedawcaWybrany`, `SprobujUstawicSprzedawceWedlugId`) is not this
case.

The rule (`DocumentPartyRules.KindOf`, `changeKind: supplier-from-own-company`, capabilities
`documentPartyFromOwnCompany: { PZ: [supplier] }`) applies when:

- the document is a PZ and the role is `supplier`;
- the card the supplier names now is the own company: one of Nexo's own company cards
  (`Podmioty().Dane.Wszystkie().OfType<PodmiotMojaFirma>()`, the query `BankSettlementWriter` and Nexo's
  `OperacjaBankowaBO` use), or a card with a plausible NIP of one of them. Read from Nexo on every request; no id or NIP
  is written in the code. If those cards cannot be read, nothing is the own company and the same-NIP refusal says so;
- the target carries another NIP. A target with the own company's NIP stays a same-taxpayer change, as before.

Then, besides every refusal of 3.2 (linked FZ, automatic PZ of an FZ and KPZ among them, the period lock, a settlement,
booking, cancelled, `MoznaZapisac`, Nexo's own refusal), 400 when:

- the own company has no plausible NIP;
- the target is an own company card, carries the own company's NIP, has no NIP, or a NIP that is neither a Polish NIP with
  its check digit nor an EU VAT number. Active, not undefined, not one-time: `CheckTarget`, as before;
- the PZ has a separate seller (`NabywcaSprzedawca`), which would not follow the supplier;
- on Nexo's copy the seller does not follow the supplier, or the buyer or recipient moves (`CheckOwnCompanyPlan`;
  `CheckPlanned` alone would take a buyer moved from the own company to the target for a role that followed);
- the PZ does not print the own company's NIP now, or Nexo's copy would not print the target's card and NIP
  (`CheckPrintedSupplierFromOwnCompany`, in place of the "printed NIP must stay" check). The change of the printed data
  is a warning that lists both.

After the save, as in 3.2, plus the printed NIP (`PodmiotWybrany.NIP`) must be the target's (500 `notKept`).

**One way.** After the save the supplier is not the own company, so the same-NIP rule holds again: the endpoint moves the
supplier neither back to the placeholder nor on to another taxpayer. A wrong supplier, or a 500 `notKept` that has to be
taken back, is corrected by hand in Subiekt. `warnings` says so (also with `validateOnly`), and so does `notKept`.

**Retry.** A request for a card the PZ already names saves nothing. It still checks the printed card, the settlements and,
unless `expectedContractorId` has the target's NIP, that the printed NIP is the target's, so a retry after a 500 for the
printed NIP answers 500 again; a check without `expectedContractorId` (`validateOnly`) only warns, because an older PZ may
print the NIP the card had then. The stock before the change is not known to a retry: `stockBefore` is empty, `stockAfter`
is the stock now, and a warning says it was not compared. A 200 after a 500 does not confirm the stock: compare
`stockAfter` with `stockBefore` of the 500, or read `lot-trace`.

**Stock.** Lots (`Partia`) and stock movements (`Przychod`, `Rozchod`) name no contractor [meta: no `Podmiot` member on
`Partia`, `Przychod`, `Rozchod`, `Przyjecie`, `Wydanie`], so a supplier change has nothing to carry there, and the line
content guard of 3.2 keeps quantities and prices. That `Zapisz()` of a PZ whose header changed does not post its stock
again is [unverified at runtime]; the IL was not read for this change. So for every PZ party change (both kinds) the
bridge reads, in SQL and in the shapes `GET {id}/line-links` uses: the lots of its lines (`Przyjecie.Partie`), the
receipts into them (`Partia.Przychody`), and every `Rozchod` taken from them (`Przychod.Rozchody`, `Partia.Rozchody`),
with the document that issued it and its cost (`stockBefore`; an issuing document in a branch the API key was not
granted is shown without its id, number and cost, `documentAccessible: false`, as `line-links` does, and the `notKept`
texts name it the same way; the comparison takes the records whole). `stockBefore` is read again right before `Zapisz()`,
and after the save the bridge reads the same again (`stockAfter`). A record gone or changed (quantity, date, warehouse,
lot, receipt, issuing document, cost) is 500 `notKept`, and so is a new lot or receipt, another issue of a document that
had taken from the PZ, and any new record next to a changed one. When every earlier record is unchanged, a new
reservation, or an issue of a document that had taken nothing from the PZ, is a WZ or reservation made in Subiekt between
the two reads: a warning, listed in full, and not a failure (`DocumentPartyRules.StockChanges`). On PZ
MG/2026/12/79 that is lot 117985, receipt 118114 (6 units) and issues 145740 (2) and 145741 (4) of WZ MG/2026/12/28
[bridge, `lot-trace`]: those issues stay valid only if they still take the same quantities from the same receipt.
A reservation turned into an issue, or removed, in that short time still shows as a change (500): read the PZ and
`lot-trace` before anything else.

**PW** is not included: a PW is an internal receipt with no supplier role in this endpoint (`SupportedSymbols`), and no
purchase invoice realizes it, so there is no placeholder to replace.

**Not in this change (follow-up):** the net price of a PZ line. A PZ entered before its invoice often has a guessed
price; `POST /api/warehouse-documents/{id}/line-price` changes a PW line only. Changing it on a PZ moves the stock cost of
the issues already taken (as on PW: `cost-correction`), so it is its own gap.

**First use on production** (nothing of this ran against a Nexo database):

1. `GET /api/documents/capabilities` lists `documentPartyFromOwnCompany`.
2. Pick one PZ of the list (e.g. PZ MG/2026/12/79), with the supplier's invoice in hand; no FZ realizes it yet. Call
   `GET /api/documents/{id}` and `GET /api/inventory/lot-trace` for its product.
3. `PUT /api/documents/{id}/party` with `validateOnly: true`, `role: supplier`, the supplier's `contractorId`,
   `expectedContractorId` (the own company's card) and `expectedNumber`.
4. A person reads `changeKind`, `before`/`after`, `followedRoles` (`seller`), `mainPartyAfter`, `warnings`,
   `nexoMessages` and `stockBefore`. The supplier must be right: the endpoint does not take the change back.
5. The same `PUT` once without `validateOnly`; then `GET`, `lot-trace` again, and the PZ in Subiekt.
6. Only then the next PZ, and then the FZ from receipts (`POST purchase-invoice/from-receipts`).

### 3.3 Contractor card fields

**Done** in `PUT /api/customers/{id}` (and `POST`), typed through the card's business object (`IPodmioty.Znajdz(Podmiot)`
→ `IPodmiot`), all or nothing, each field compared on the card before `Zapisz()` and read back in SQL after it
(`CustomerCardFieldRules`, `CustomerCardFieldWriter`). Members are SDK 62.0.0.9537 `Podmiot` members read from the
assembly metadata [meta]; the rules around them from the compiled code [IL] and the XML docs [doc]:

| Field | Member | Rules |
|---|---|---|
| `bankAccount` | `PodmiotBO.DodajRachunekBankowy(numer, null)` (public on the business object class, not on `IPodmiot`) [meta], `RachunekPodstawowy` (set) [meta] | A new account is added by Nexo's own method: `Rachunki.Add`, `Aktywny`, `Numer`, `Waluta` = the system currency from the card's own unit of work (`IParametryWalutPrivate.GetWalutaSystemowa(UnitOfWork)`), the bank branch's name from the JORG directory [IL]. An existing account with the number is promoted (reactivated if inactive); nothing is deleted. Nexo makes a new main account active (`WlascicielPodstawowegoOfRachunekBankowySetting`); when a card reaches two accounts it reactivates an inactive main account and reads the main account without a null check (`RachunekOfWlascicielAdded`), so a card whose only account is not main is refused with a reason [IL]. Nexo checks the number: NRB or IBAN (`WalidujNumerRachunku`), unique on the card (`BrakUnikalnosciNumeruRachunkuBlad`), and against other contractors (`IstniejeRachunekOTymSamymNumerzeBlad`) [IL]. The bridge checks NRB/IBAN check digits first (`BankAccountNumberRules`). |
| `paymentTermSales`, `paymentTermPurchase` | `TerminPlatnosciSprzedaz`, `TerminPlatnosciZakup` (int?) [meta] | Days: `FunkcjaWyznaczaniaTerminuPlatnosci.WyznaczTerminPlatnosciWDniach` reads them for sales / purchase documents [IL]. Bridge: 0–999. |
| `tradeCreditLimit` | `LimitKredytuKupieckiego` (decimal?) [meta] | In the card's `WalutaLimitow`, which may be EUR: the bridge does not change it. Rights `KlienciCheckPoints` on change; < 0 refused; above 0 needs `WalutaLimitow` (`BrakWalutyLimituKredytowegoBlad`) [IL]: only on a card without one the bridge sets the system currency (id from `IParametryWalut.WalutaSystemowa`, entity from `sfera.Waluty().Dane` like the `Panstwo`/`Magazyn` lookups; accepted on the card [unverified]; any failure a 400). Two decimals. |
| `maxCreditPaymentTerm` | `MaksymalnyTerminPlatnosciKredytu` (int?) [meta] | < 0 refused [IL]. New request field. |
| `euTaxId`, `isEuTaxpayer` | `NIPUE`, `PodatnikUE` [meta] | An EU taxpayer needs a VATIN (`JestPodatnikiemUEWPowiazaniuZNIPUEBlad`) [IL]. The bridge sets `PodatnikUE` with the VATIN (as `POST`), refuses `false` while the card holds a VATIN. |
| `alwaysUseEuVat`, `vatDeductible`, `agriculturalProducer` | `ZawszeStosujNIPUE`, `VatPodlegaOdliczeniu`, `ProducentRolny` [meta] | `ProducentRolny`: `VersionRuleBlad` in a product without the feature [IL]. |
| `displayMessage`, `messageText` | `WyswietlajKomunikat`, `TekstKomunikatu` [meta] | Showing needs a text (bridge). |
| `notes` | `Uwagi` (nvarchar 256) [meta, db] | |
| `isOneTime` | `Jednorazowy` [meta] | |
| `loyaltyProgramParticipant` | `UczestnikProgramuLojalnosciowego` [meta] | `true` adds the default programme when the card has none; `false` removes nothing (`PodmiotBO.UczestnikProgramuLojalnosciowegoOfPodmiotChanged`) [IL]. |

Refused, with the reason in the 400:

| Field | Why |
|---|---|
| `sun` | `Podmiot.SUN` throws "Pole jest tylko do odczytu" unless InsERT's own synchronisation sets it (`IPodmiot.SynchronizujSUN`) [IL]. |
| `contractorType` | `RodzajKontrahenta` is "pole nieużywane" [doc]. Company ↔ person is `IPodmiot.PrzeksztalcFirmeNaOsobe` / `PrzeksztalcOsobeNaFirme` [meta], a different operation, not exposed. |
| `bankName` | The bank of an account is a bank's card (`RachunekBankowy.PodmiotBankowy`) [meta]; choosing it by name [unverified]. A new account's name comes from InsERT's bank directory through `DodajRachunekBankowy` [IL]. |
| `documentBlock` | `BlokadaWystawianiaDokumentow` "nie jest używane" [doc]. Nexo's sales block after the credit limit is `BlokadaObslugiKlienta` (byte?, enum `InsERT.Moria.Klienci.BlokadaObslugiKlienta`) [meta]; its values [unverified]. |

`validateOnly: true` (default false) applies and checks every field, asks `MoznaZapisac` and returns the card as it
would be saved, without saving; false gives 400 with `Bledy`, no verdict gives 500. `PUT` refuses JSON properties its
model does not have (a misspelt `validateOnly` would otherwise save). An older bridge ignores both: check
`customerUpdateValidateOnly: true` in `GET /api/documents/capabilities` first.

Every `PUT`/`POST /api/customers` response carries `saved`: `false` = nothing was saved (every 400, 404, 409 and
`validateOnly`), `true` = saved (200/201, or 500 "saved, but not as requested"); absent after an unexpected 500 =
unknown.

**First use on production** (nothing of this ran against a Nexo database): check `customerUpdateValidateOnly: true`;
one card, `GET /api/customers/{id}` first (note the limits currency when sending `tradeCreditLimit`); then `PUT` with
`validateOnly: true` and every field you mean to send; then the same `PUT` without it, **one field per call**,
`bankAccount` and `tradeCreditLimit` first (the two with Nexo-side rules); `GET` after each and compare. Stop at the first
answer other than 200 and read `saved`: `false` means nothing changed (fix the request); `true` means saved, but not as
requested (fix the card in Subiekt); absent means unknown (check the card with `GET`).

### 3.4 Deleting and cancelling documents

`POST /api/documents/{id}/cancel` (unieważnij) and `DELETE /api/documents/{id}` (usuń), typed
(`DocumentRemovalWriter`, `DocumentRemovalRules`, `DocumentRemovalAudit`). One document per request, never a cascade: a
document linked to anything is refused.

**Off by default (kill switch).** Both endpoints answer a bare `404` (as on a bridge without them) and capabilities omit
`documentRemoval`/`documentRemovalFields` unless `DocumentRemoval:Enabled` is `true` in the bridge's settings
(`ConfigurationFlag`, as `Diagnostics:WriteEnabled`; not a secret). The template and the development settings ship it
`false`, and a test keeps them so. Production stays off until the first-use protocol below; turning it off again is
the same setting and a restart.

**Version 1 after gate B (#123 follow-up)** is deliberately narrow until first use shows what Nexo does: no FS, no
document with any settlement or payment, no link Nexo would cascade over, a cancelled PZ/WZ only when the cancel status
withdraws its stock effect, and no removal of a receipt whose goods are no longer free.

**Which document, which operation (v1).**

| Symbol | Cancel | Delete | Why |
|---|---|---|---|
| FS | **no** | **no** | An issued invoice keeps its number as a VAT/JPK record: issue a correction (KFS). Cancelling one before KSeF needs, before it comes back: KSeF status `DoWyslaniaNieWygenerowano` only (`NieDotyczy`/`NiePodlegaWysylce` → KFS), `AwariaKSeF` null, not an offline form, no `Paragony`, no `DokumentyZrodlowe`/`DokumentPochodny`, no fiscalization (`StatusFiskalizacji`, `DaneFiskalizacji`, `PochodziZUrzadzeniaFiskalnego`), no `WiadomosciPocztowe`, no `ZdarzeniaWydrukuNiefiskalnego` — and no settlement or payment, which an FS almost always has (H2), so it would be refused anyway. |
| FZ | yes | yes | A purchase invoice entered by mistake (duplicate, wrong supplier). Refused while it has a settlement or payment (nearly always: v1 fail-closed), automatic PZ, or a stock effect of its own. |
| PZ | yes | yes | Only while nothing was issued or reserved from its lots, its goods are still free (`IMagazynier.IloscWolna`), and (cancel) the cancel status's stock effect is `Brak`. |
| WZ | yes | yes | Gives its goods back to the lots they came from; (cancel) only with a cancel status whose stock effect is `Brak`. |
| KFS, KFZ, KWZ, KPZ | no | no | Corrections: Nexo's rules for removing a correction (the corrected document's state is recalculated) were not read [unverified]. |
| PA, ZW | no | no | Fiscal receipts. |
| ZK, ZD, RW, PW, MM, FW, others | no | no | Not verified in v1. ZK has its own `DELETE /api/customer-orders/{id}` (dynamic, unchanged). |

**SDK 62.0.0.9537.**
- Cancel has no member of its own (no public `Uniewaznij`) [meta]. A document is cancelled by a `StatusDokumentu` with
  `Uniewazniony` whose `TypyDokumentow` holds the document's `Konfiguracja.TypDokumentu` [meta]; that is the path
  Nexo's own handlers react to [IL]. The bridge reads every cancel status (`StatusyDokumentow().Dane`), keeps those of
  the type: one → used; several → the request names one (`statusId`), the refusal lists them; none → refused. It sets
  `Dane.StatusDokumentu` on the opened copy (as `PATCH` sets a status, #116).
- Setting the status runs [IL]: `DokumentPart.StatusDokumentuOfDokumentSetting` (refuses a status when a correction of
  the delivery cost exists, and a cancel status when a following correction is not cancelled:
  `NieMoznaEdytowacGdyKorektaLubZaliczka`), `DokumentPart.<StatusDokumentuOfDokumentSet>` (the stock effect becomes the
  status's: `PodajSkutekDlaStatusu` → `SkutekMagazynowyPrzyjecia` for PZ, KPZ, PW, KPW, MMP, otherwise
  `SkutekMagazynowyWydania`; `ZezwalajNaNiepelnaRealizacje`; reservation type; cost forecasts cleared;
  `UsunRealizacjeDlaUniewaznionego`), `DokumentHandlowyPart` (cost corrections checked, automatic documents switched
  off for a cancelled trade document), `PlatnoscDokumentuPart` (payment term corrections cleared),
  `KoordynatorDS`/`DZ.ObsluzZmianeStatusuDokumentu` (statuses given to automatic WZ/KWZ, realizations unlinked) and
  `KoordynatorPZ`/`WZ.ObsluzZmianeStatusu`, `RozszerzenieDokumentuGenerujacegoEFakture.WalidujEdycjeDokumentuPrzekazanegoDoKSeF`.
  No numbering call: the number stays.
- Delete [IL]: `IObiektBiznesowy.Usun()` runs `Delete(…)` and then, when the object owns its unit of work, `Zapisz()`, in
  one call (`BusinessObject`3.Usun3rdParty`); the bridge never calls it. `IPrzyjecieZewnetrzne.Usun(UsuwaniePlatnosci)` and `IWydanieZewnetrzne.Usun(UsuwaniePlatnosci)` set how
  immediate payments go and call `Delete()` without saving; for an FZ (no such member) the bridge calls
  `InsERT.Mox.BusinessObjects.IBusinessObject.Delete()`, which `DokumentZakupuBO` implements through `BusinessObject`3`
  [meta], and refuses when the object does not implement it. `Delete()`: `CanDelete()` (else
  `CannotDeleteEntityException` with Nexo's reason), Nexo's `Deleting` handlers, `Repository.Delete`; nothing is written
  before `Zapisz()` [IL, unverified at runtime]. Before it the bridge reads `MoznaUsunac` (= `CanDelete()`; parts throw
  `CannotDeleteEntityException` with the reason, which the bridge reports).
- What Nexo refuses on delete [IL]: cost corrections (`DokumentPart.CanDelete`, `UsuwanieDokumentZKorektaKosztow`), a
  document that corrects a cost, a date in the locked period; settled payments (`PlatnoscDokumentuPart.CanDelete`:
  `KwotaPozostala` ≠ `Kwota`); permissions (`ZezwalajNaAnulowanieDokumentu` on FS/WZ); receipts whose deliveries were
  issued (`DokumentZeSkutkiemPart.Deleting` → `SprawdzUsunietePrzyjecia`), an inactive product on a line with a stock
  effect (`BlokadaUsuwaniaDokumentuAsortymentNieaktywny`).
- Numbering on delete [IL]: `DokumentPart.Deleting` → `ObslugaNumeracji.ObsluzUsuwanie()` → `ZwolnijNumer(true,
  false, false)`: the reservation is released and the original number goes back to the approving number source
  (`ZrodloNumerowZatwierdzajace.ZwolnijNumer`), not the immediate path. Whether the next document takes it or it stays a
  gap depends on the counter [unverified]; that the release happens only with `Zapisz()` [unverified].

Nexo's own messages [res]: "Nie można usunąć dokumentu, do którego istnieje korekta.", "… z którego rozchodowano
pozycje.", "… gdyż nie można wycofać skutków magazynowych.", "Nie można usunąć dokumentu zakupu, do którego wystawiono
dokument sprzedaży {0}.", "Nie można usunąć e-Faktury przekazanej do wysyłki.", "Nie można unieważnić dokumentu, gdy
wygenerowana e-Faktura ma nadany numer KSeF.", "Nie można unieważnić dokumentu przekazanego do wysyłki.", "Nie można
unieważnić dokumentu.".

**What happens to …**
- Stock and reservations: cancel → the stock effect Nexo plans for the copy once the cancel status is set
  (`SkutekMagazynowy`); for a PZ or WZ it must be `Brak` (else 400: name a cancel status whose stock effect is `Brak` with
  `statusId`, or cancel in Subiekt), for an FZ `Brak` or none. `stockEffects` is worded from that planned value
  ("lose their stock", "give their goods back", or "keep … " were it not `Brak`), reported before and after
  (`stockEffectBefore`, `stockEffectAfter`) and read back. Delete → the document's receipts and issues go with it, a WZ
  gives its goods back to its lots. A PZ whose lots were issued or reserved from (`Partia.Rozchody`,
  `Przychod.Rozchody`) is refused: Nexo would move those issues to other deliveries or refuse.
- Free quantity (quantity reservations): a PZ with a stock effect takes its goods out of stock when it goes. For each
  stock product of its lines, per warehouse (line's, else the document's), base unit, the bridge reads
  `IMagazynier.IloscWolna` at the end of the PZ's day (`DataWprowadzenia`, the day received) and with no date, as
  purchase corrections do; less free (the lower of the two) than the PZ takes out → 400. Listed in `freeStock`.
- Settlements and payments: **v1 refuses any** — open or settled, deferred or not — because what Nexo does with them on
  cancel and delete is not verified (fail closed until first use shows it). `validateOnly` answers the same 400 with
  each settlement (amount, open) and payment (kind, amount, finance document) listed. The after-save settlement read
  stays for when this is relaxed.
- Numbering: cancel keeps the number; delete gives it back to the counter (`numberEffect`).
- Linked documents: never touched; any link either way refuses (v1 has no cascades), including the links Nexo cascades
  over (automatic WZ/PZ/KWZ/KPZ, the trade document of an automatic WZ/PZ, RW/DS, a cost line, correction notes, a sale
  pickup; see 3.2 Linked documents, the same reader). Defense in depth: an FZ (or FS) whose own `SkutekMagazynowy` is
  not `Brak`/none is refused even when no link was counted.
- KSeF: an invoice with a KSeF number, a KSeF status outside `DoWyslaniaNieWygenerowano`, `NieDotyczy`,
  `NiePodlegaWysylce`, an e-invoice (also deleted or linked) or an offline form is refused (same list as 3.2).
- The reason (audit): a cancel appends one line to the document's notes (`Uwagi`, nvarchar(4000)) in the same save —
  `Unieważniono przez API yyyy-MM-dd HH:mm (klucz <API key name>): <reason>` (`cancelNote`); notes that would overflow
  refuse. Every save is written to the bridge's append-only audit log first (`DocumentRemoval:AuditLog`, default
  `%ProgramData%\NexoSferaApi\audit\document-removal.jsonl`, outside the deploy folder): one JSON line `attempt`
  (time, operation, id, symbol, number, gross total, status, reason, API key name) before `Zapisz()`, then `saved`,
  `notKept`, `saveFailed` or `saveRefused`. No `attempt` line → no save (500, `saved: false`); a failed outcome line is
  logged and warned, never hiding the save. A deleted document's reason lives only there.

**Request** (JSON body on both, `DocumentRemovalRequest`): `expectedNumber` and `expectedGrossTotal`
(`Wartosc.BruttoPoRabacie`, to the grosz) required to save, 409 when different (the number first); `reason` (3–500
characters, one line) required to save, written to the audit log (and, on cancel, the notes) and echoed; `statusId`
(cancel only, when Nexo has several cancel statuses for the type, or to pick one whose stock effect is `Brak`);
`validateOnly`. Unknown fields refused (400). Every answer states `saved` (envelope and `data`): `true` once `Zapisz()`
succeeded (also with `500` `notKept`), `false` for every 400, 404, 409, `validateOnly` and an unwritable audit log,
absent when `Zapisz()` threw (unknown: read the document). A body ASP.NET cannot read is a 400 with `saved: false` too
(`StatesSaved`). `PUT {id}/party` states `saved` the same way (a replay saves nothing: `false`).

**Refused (400, every reason at once, nothing saved; a document outside the key's branches is a 404 with the missing
document's message):** another symbol (FS: "issue a correction (KFS)"); cancelled (cancel again or delete); status
unreadable; KSeF (above); any settlement or payment, or settlements/payments unreadable; booked or being
booked (`StatusKsiegowy` 3–5); sent to the accounting office (`StatusWysylki` 2); any date of the document on or before
`DoSubiekt` or `Do` (stricter than PATCH: the whole document goes), lock unreadable; an exported or sent JPK_V7 covering an
FS/FZ date, or JPK files unreadable; corrections; cost corrections (`KorektyKosztowDokumentu`); any link either way (listed
in `linkedDocuments`, the kinds in 3.2), links unreadable; links on Nexo's copy, or a number or gross total there other
than the facts read (changed meanwhile); issues or reservations from the document's lots; an FS/FZ whose own lines move
stock or whose own stock effect is not `Brak`/none; a PZ whose goods are no longer free (`freeStock`), free quantity
unreadable; a cancel status whose planned stock effect is not `Brak` (PZ/WZ), or unreadable; notes that cannot take the
cancel note; no cancel status for the type (or several without `statusId`); Nexo's `MoznaUsunac`,
`CannotDeleteEntityException`, a refused status or note, `MoznaZapisac` (cancel). 500 without a save: the audit log could not be
written.

**Read again once Nexo holds it (gate B, L3).** The facts above are read in SQL before `Znajdz` opens (and locks) the
document, and a bank import, an issue from its lots or a KSeF send can change them without editing the document. After
`Znajdz` the bridge reads them again in SQL (projections, not the shared context's cached entity) and on Nexo's copy
(`KSeFExtensions.StatusKSeF`, the copy's own and its payments' `Rozrachunek`, `PlatnosciDokumentow`): any change of
status, number, gross total, KSeF status or number, e-invoices, settlements, payments or stock taken from its deliveries
refuses ("it changed since it was checked, before Nexo opened it: …; read it again before retrying"), a fact that cannot
be read again refuses, and every refusal above is checked again on what is true now ("Read again once Nexo opened it:
…", e.g. a quantity reservation made meanwhile). The window between this read and `Zapisz()` stays open; on delete
Nexo's own `CanDelete` (settled payments) covers part of it.

**`validateOnly`**: the same checks (a settlement or payment, a link, a planned stock effect other than `Brak`, goods
no longer free: the same 400, saying why), then Nexo cancels its own copy (status and cancel note) and `MoznaZapisac` answers,
or it deletes it (`MoznaUsunac`, `Delete()`; `MoznaZapisac` is not asked about a deleted copy, so a refusal of `Zapisz()`
itself shows only at the real deletion), and the copy is discarded: `200` with `numberEffect`, `stockEffects`, `freeStock`,
`statusAfter`/`stockEffectAfter`/`cancelNote` (cancel), `nexoMessages`, `saved: false`. Nothing goes to the audit log.

**After the save** (SQL read-back): cancel → status is the cancel status, number unchanged, stock effect as Nexo planned
on the copy, the notes hold the cancel note, else `500` with `notKept`; delete → the document is gone, else `500`. A
`Zapisz()` that throws → `500` "read GET /api/documents/{id} before trying again" (not retried, `saved` absent). Every
`500` after a save says it was saved and names the id. The outcome goes to the audit log.

**First use: protocol.** Nothing of this path has run against Nexo. Production ships with the endpoints off.
0. On the bridge host: `DocumentRemoval:Enabled: true` (and `DocumentRemoval:AuditLog` if the default
   `%ProgramData%\NexoSferaApi\audit\` is not wanted; the service account must be able to create and append to it),
   restart; `GET /api/documents/capabilities` → `documentRemoval`, `documentRemovalFields`. Also a `validateOnly`
   `PUT {id}/party` on any unlinked document still passes (the shared link reader now counts more kinds; an EF
   translation failure would refuse every party change with "links could not be read").
   Read-only, in the nexo database, the cancel statuses and the stock effect each gives:
   ```sql
   SELECT Id, Nazwa, TypyDokumentow, SkutekMagazynowyPrzyjecia, SkutekMagazynowyWydania, TypRezerwacji, Zamkniety
   FROM ModelDanychContainer.StatusyDokumentow
   WHERE Uniewazniony = 1
   ORDER BY Id;
   ```
   A PZ is cancelled with `SkutekMagazynowyPrzyjecia`, a WZ with `SkutekMagazynowyWydania`; v1 cancels only when that
   value is 0 (`Brak`). `TypyDokumentow` must hold the document's `Konfiguracja.TypDokumentu` (the bridge lists the
   candidates in `cancelStatuses`). No such status for a type → its cancel is always refused; note which `statusId` to
   send when there are several.
1. **Numbering check (before any real delete).** In a test series: note the last PZ of the series (`GET
   /api/documents?…`), `validateOnly` `DELETE` it, check in Subiekt that nothing changed and no number was released; then
   create the next PZ through the same bridge process (`POST` as the migrator/WolfFire does): it must get last+1. Only
   then a real delete of a throwaway last PZ, and the next PZ again: does it reuse the released number or leave a gap?
   (`numberEffect` says "released"; which one Nexo does is [unverified].)
2. A throwaway document made for the test (a PZ of one cheap line, nothing issued or reserved; a WZ of it; an FZ without
   PZ, settlement or payment — usually only possible with a zero or immediate-free payment, so expect FZ to refuse): note
   its number and the last numbers of its series, then `validateOnly: true`. Read `stockEffects`, `numberEffect`,
   `freeStock`, `nexoMessages`, `cancelNote`; check in Subiekt that the document and the series are unchanged.
3. The real call on the throwaway document; `GET /api/documents/{id}` (404 after delete; `statusId`, notes and
   `relatedDocuments` after cancel), the stock of its product (`GET` stock at date), the free quantity, the next document
   of the series, and the audit log (`attempt` then `saved`).
4. Then one real document per symbol, each with `validateOnly` first. Any surprise: stop, turn the flag off, check in
   Subiekt.

**Not verified [unverified]:** the whole write path (compiled against 62.0.0.9537 only); that `Znajdz` returns an object
implementing `IBusinessObject` for an FZ (else refused); that `Delete()` and the status change write nothing before
`Zapisz()` (numbering release, cost corrections); gap vs reuse of a released number; that EF6 translates the new
projections (`KorektyKosztowDokumentu.Count()`, `Przyjecie.Partie.Rozchody`, `OfType<DokumentHandlowy|DokumentWZ|DokumentPZ>()`
with `Automatyczne*`, `NotyKorygujace`, `DokumentZrodlowy`, `DokumentyRW`, `DokumentyDS`,
`PozycjaDlaKtorejDokumentZwiekszaKoszt.Dokument`, `OdbiorSprzedazy`); the stock effect each cancel status gives; that
`IloscWolna` with and without a date counts quantity reservations as the check assumes; that the KSeF status of
Nexo's copy equals the one read from the shared context for an unchanged document, and that the copy's settlements and
payments are read fresh at `Znajdz` (if not, every request is refused: step 2 shows it); that Nexo accepts and keeps
`Uwagi` set with a status change in one save; that the service account can write the audit folder; that a document
held in Subiekt makes `Znajdz` throw (answered 400).

Callers (read on 2026-12-13, again for the gate B follow-up the same day): WolfFire (develop) and the migrator (iluo-to-insert,
main) call neither route nor read `documentRemoval`/`saved` of `PUT {id}/party`; the migrator sends `statusId` only when
creating documents and `DELETE` only for associations; no script in paperclipai calls them. The `PATCH` refusal of a
cancel status names `POST /api/documents/{id}/cancel` and the symbols it takes; no caller matches its text.

### 3.5 Corrections

| Correction | State | SDK |
|---|---|---|
| KFS | Typed, dry run (`SalesCorrectionWriter`) | `KorektyDokumentowSprzedazy().UtworzKorekteFakturySprzedazy`, `IPozycjeKorektDokumentu.SprobujKorygowacPozycjeWedlugId` [doc] |
| ZW | Typed, dry run | `UtworzZwrotDoParagonu` |
| KFZ | Typed, `validateOnly` (`PurchaseCorrectionWriter`): `POST /api/documents/purchase-invoice-correction`; only corrections outside KSeF (a KSeF correction is imported) | `KorektyDokumentowZakupu().UtworzKorekteFakturyZakupu(DokumentDZ)` [doc]; lines as KFS plus `Dodaj(Asortyment, decimal, JednostkaMiaryAsortymentu)` for a swap [doc] |
| KPZ | Typed, `validateOnly`, only for a PZ no FZ realizes: `POST /api/warehouse-documents/pz-correction` | `KorektyPrzyjecZewnetrznych().UtworzKorektePrzyjeciaZewnetrznego(DokumentPZ)` [doc]; Nexo locks editing a KPZ linked with a purchase document (`KorektaPrzyjeciaZewnetrznegoBO.ZablokujJesliJestHandlowy`) [IL]; the bridge refuses a KPZ of any PZ linked with an FZ/KFZ |
| KWZ, KRW, KPW | None | `KorektyRozchodowWewnetrznych()`, `KorektyPrzychodowWewnetrznych()` [meta] |

#### 3.5.1 Purchase corrections (KFZ, KPZ)

Both endpoints take the same body (`PurchaseCorrectionRequest`) and answer `PurchaseCorrectionDto`:

- `originalDocumentId`: the FZ (KFZ) or PZ (KPZ). `expectedNumber`: its current number, required to save (409 when it
  differs).
- KFZ: `externalNumber` (the supplier's correcting invoice number), `issueDate` (its date), `receiptDate` (the day it was
  received; the KFZ number takes its month) are required; `warehouseDate` (default `receiptDate`) dates the stock it
  moves; `expectedGrossChange` (negative when the supplier owes us) is required to save. KPZ: `issueDate`;
  `expectedNetChange` is required to save; the KFZ fields are refused.
- KFZ and KSeF, one of two, required: `ksefNumber` (the supplier's correction is in KSeF) or `outsideKsefReason` (why it
  is not, up to 500 characters, logged and echoed). Reasons that hold: a foreign supplier; a correction issued before the
  supplier's KSeF obligation date (historical documents); a supplier exempt until 2027-01-01; a total KSeF failure. The
  accountant confirms the list. A domestic supplier under KSeF issues the correction in KSeF even when the corrected
  invoice was outside it, so "the original was outside KSeF" is not a reason. A correction
  with a `ksefNumber` is **always refused**: a KFZ entered by hand carries no KSeF number for JPK, and Nexo's KSeF import
  (which matches by KSeF number) would later make a second KFZ. The refusal says where Nexo holds the number (a document
  with `NumerKSeFDokumentu.Numer`, an e-invoice in the KSeF buffer `DokumentElektroniczny` with its processing status;
  other branches only counted) and points to the import (Subiekt, or `POST /api/ksef/inbox/{id}/import`; not received
  yet: `POST /api/ksef/receive/{ksefNumber}`). `Dokument.NumerKSeFDokumentu` has a setter, but that Nexo's import would
  then match a KFZ entered by hand is not provable from the SDK, so the bridge does not set it. Owner and accountant may
  relax this later. With `outsideKsefReason`, an e-invoice of the supplier (`PodmiotId` or `NIPSprzedawcy`) in the KSeF
  buffer with the same number (`NumerDokumentu`, spaces and case ignored) refuses, and so does a buffer that cannot be
  read (fail closed). A supplier with a Polish NIP and a correction issued or received on or after 2026-04-01 is a
  warning: it should be in KSeF unless exempt or KSeF failed. A Polish NIP is ten digits (optionally `PL`) and: the
  supplier's registration country (`Podmiot.PanstwoRejestracji`: `KodPanstwaUE` "PL" or `Nazwa` "Polska") is Poland,
  or, when Nexo holds no country, a valid check digit (mod 11, weights 6,5,7,2,3,4,5,6,7). Another registration country
  gives no warning.
- `items[]`: `originalPositionId` with `quantityCorrection` (the change: -2 takes two back) and/or `priceNetCorrection`
  (the net unit price after). A product swap ("korekta asortymentowa"): the replaced position goes to 0 in the same
  request, and a line with `replacesPositionId`, `productId` or `productSymbol`, `quantityCorrection` (its quantity) and
  `priceNetCorrection`; same unit, stock kind, VAT rate and warehouse as the replaced position, one new line per product.
- `tolerance` (0.00–0.05: grosz rounding, not a different amount), `notes` (`Uwagi`), `validateOnly`.
- The old dynamic shape is refused by name with the reason: `customerId`/`customerNIP` (no correction without a corrected
  document), `correctionReason` (a purchase correction has no header reason in Nexo; per line it is a dictionary entry,
  `PozycjaKorekty.PrzyczynaKorekty`, not set by the bridge), `dryRun` (→ `validateOnly`), `warehouseSymbol`,
  `originalDocumentNumber`, `reserveNumber`, `refundPaymentMethodId`, `branchSymbol`, and per line `unit`,
  `itemCorrectionReason`. The route is no longer in `customerNipNormalized`.

Refused before Nexo opens anything: a document outside the key's branches (404, the one message); another type; cancelled;
not PLN; booked (`StatusKsiegowy` 3–5); already corrected (a correction of a correction is not supported); for a KFZ, a
KPZ on one of its receipts (`WypelnijNaPodstawieKPZ` is not supported), a supplier correction number already on another
KFZ of the supplier, the KSeF rules above, or a warehouse day on or before Nexo's lock date (`DoSubiekt`: the stock it
moves would be dated in a closed period); for a KPZ, a PZ linked with an FZ or KFZ (realizing or realized, or an FZ as its
`DokumentPowiazany`) or links that cannot be read. An invoiced PZ is corrected through its invoice: Nexo locks editing a
KPZ linked with a purchase document (`KorektaPrzyjeciaZewnetrznegoBO.ZablokujJesliJestHandlowy`, field rule
`SprawdzBlokujPowiazanyZHandlowym`: `PodajPowiazaneDokumenty` of types `DokumentZakupu`/`KorektaDokumentuZakupu`) [IL];
the bridge's check on the PZ's links is stricter. Also refused: the corrected document in a locked period (the date
Nexo's lock follows for its type, `PeriodLock`, shared with `PUT {id}/dates`); dates before the corrected document's or
after today; a position not on the document, a quantity below 0, a product symbol that is not the position's, a price
change on a discounted line or on a document calculated from gross. Linked documents in branches the key may not see are
counted, never named (KPZ, FZ, KFZ, existing corrections, KSeF documents).

Refused after Nexo calculated the correction (nothing saved): the correction's own date in a locked period (both dates
when the setting cannot be read for the unsaved correction); any line Nexo did not keep as asked (quantity, price, a new
line's unit/VAT/warehouse, a line Nexo added on its own, an unrequested position changed); goods taken out that are not
free on the warehouse day or later (`IMagazynier.IloscWolna` per product at the end of the day and with no date, the lower
counts) or that Nexo reports missing (`IBraki`); goods a line takes out that are not left of **the delivery they came
from** (see below); a KFZ with no VAT table, or a VAT table more than max(0.05, 0.01 × (changed lines + VAT rates))
from the sum of the line differences; the
change against `expectedGrossChange`/`expectedNetChange` beyond `tolerance`; a branch other than the corrected
document's; `MoznaZapisac` false (Nexo's messages). Anything that throws before `Zapisz()` (`Przelicz` included) answers
400 "nothing was saved". After the save the lines are read back from the database: a difference answers 500 (`NotKept`)
with the saved id and number. A `Zapisz()` that throws is not retried (500).

The delivery check: lowering a quantity takes goods back out of the corrected line's own delivery
(`PozycjaDokumentu.Przyjecie` of the PZ line; for a KFZ, of the PZ line the FZ line was made from,
`PozycjeRealizowane`, or of the PZ line issued from the FZ line when the FZ was entered first, `PozycjeRealizujace` whose
document is a PZ).
A linked line whose delivery (`Przyjecie`) or whose link collections cannot be read refuses (fail closed: the deliveries
found may then not be all of them).
Exactly one delivery must be found (none or several: refused, correct it in Nexo), and the quantity (base unit) must not
exceed the lowest of: the sum over its lots (`Przyjecie.Partie`) of `IloscWolna(day, Partia, Magazyn)` at the end of the
warehouse day and with no date (receipts up to the day, issues and reservations of any day, so the days from the
warehouse date to today are covered), and `IloscDostepna(day, Przyjecie, Magazyn)` at the end of the day and with no
date (what is left after every movement). Otherwise Nexo would move earlier issues of that delivery to other deliveries.
Every stock figure is read before the correction's lines are set: Nexo disposes the goods as soon as a line's quantity goes
down, and `IloscWolna` read after that already lacks what the correction takes out (it would be counted twice).

Money: the expected change is compared with the document's change, the sums of Nexo's VAT table (`Dokument.TabeleVat`:
`WartoscNetto`, `WartoscVat`, `WartoscBrutto` per rate, what the VAT register takes; `changeSource: "TabeleVat"`). The
sum of the line differences (`linesNetChange`, `linesVatChange`, `linesGrossChange`) must agree with it to
max(0.05, 0.01 × (changed lines + VAT rates)): each changed line rounds once and each rate of the VAT table once more. A KPZ
with no VAT table uses the lines (`changeSource: "lines"`).

The response states, line by line, quantity, net price, net, VAT and gross before and after and the change, the document
change and the lines' change, the change per VAT rate (VAT table), Nexo's `KwotaDoZaplaty`, the number Nexo predicts
(`PodajPrzewidywanyNumer`, nothing reserved), for a KFZ the recognition date Nexo set (`DataUjeciaKorekty`,
`RodzajDatyUjeciaKorekty`: the VAT period is the accountant's decision) and `outsideKsefReason`, the stock and deliveries
checked, Nexo's messages, the booking status and the period lock, and warnings (an FZ from KSeF whose correction is said
to be outside KSeF).

**First use: protocol.** Nothing of this path has run against Nexo.
1. One real FZ with a paper correction outside KSeF in hand (or a KSeF correction, to see the refusal and where Nexo
   holds it): the same body with `validateOnly: true` only.
2. A person compares `lines` (every row: `requested: false` rows must show no change), `grossChange` against
   `linesGrossChange` and the paper, `vat` (rates and amounts as on the paper), `changeSource` (must be `TabeleVat`),
   `amountToPay`, `number`, `recognitionDate`, `stock`, `deliveries` (the PZ and the quantity left), `shortages`,
   `nexoMessages` and `warnings` with the paper correction, and checks in Subiekt that the FZ and its PZ are as
   expected.
3. Only then the same body without `validateOnly`, with `expectedNumber` and `expectedGrossChange`; then
   `GET /api/documents/{id}` of the KFZ and of the FZ (`relatedDocuments`), and in Subiekt whether Nexo made a KPZ and on
   which day, and that the KFZ's VAT table matches the response.
4. The first product swap and the first KPZ the same way, each on its own document. Any surprise: stop and check in
   Subiekt before the next one.

**Not verified [unverified]:**
- The whole write path; only the compiler checked the SDK members (62.0.0.9537), and IL/XML docs gave their meaning.
- The product swap on an existing FZ or PZ: IL shows Nexo blocks new lines only on collective corrections
  (`KorektaZbiorcza_BlokadaDodawaniaPozycji`) and has a message for fields locked on a line the corrected document did not
  have (`ZablokowaneGdyNowaPozycjaNaKorekcie`, fields not named); whether a plain KFZ/KPZ accepts the line, its price
  and keeps the replaced position's VAT rate and warehouse is not known. The read-back refuses whatever Nexo does not
  keep.
- Whether Nexo fills a new KFZ/KPZ with every position (as KFS does) or none; both are handled. A position Nexo did not
  fill takes a new price through the documented `SprobujKorygowacPozycjeWedlugId(int, string, decimal?, decimal, out
  PozycjaKorekty)` ("cena netto lub brutto" by the document's calculation; gross documents are refused); a line Nexo
  filled itself gets `Cena.NettoPrzedRabatem` set (a second call would add a second line). The read-back checks
  `Cena.NettoPoRabacie`.
- `Dokument.TabeleVat` on a correction holds the change and is filled by `Przelicz()` before the save [IL]: `Przelicz`
  writes the VAT summary into the document (`DokumentPart.PrzepiszTabeleDoDokumentu(Dokument, IZestawienieVAT)`,
  InsERT.Moria.Logistyka), and the SDK sample `Przyklady/DaneArchiwalne/DaneArchiwalneInsertNexo.cs` (lines 565–692)
  takes a correction's `NettoKorekta`/`VatKorekta`/`BruttoKorekta` from `TabeleVat.WartoscNetto`/`WartoscVat`/
  `WartoscBrutto`. Not yet seen at runtime: the first `validateOnly` shows `changeSource: "TabeleVat"` and the table.
- That a manual KFZ with `NumerKSeFDokumentu` set would be matched by Nexo's KSeF import: not provable, hence the refusal.
- The delivery of an FZ line: through its PZ line both ways (`PozycjeRealizowane` for an FZ made from a PZ,
  `PozycjeRealizujace` for a PZ issued from the FZ) or its own `Przyjecie`; an FZ line with no PZ line either way is
  refused when it takes goods out, and so is any of the four stock figures that cannot be read. Lot-level `IloscWolna(DateTime?, Partia, Magazyn)` and delivery-level
  `IloscDostepna(DateTime?, Przyjecie, Magazyn)` are documented but never ran here.
- Whether a KFZ of an FZ realizing a PZ makes a KPZ itself on save, and on which day; the bridge states the
  `DataMagazynowa` (with `SynchronizacjaDatyMagazynowej = Brak`) as the sales corrections do. The stock checks assume it
  moves stock; a KFZ that moves none may be refused needlessly.
- The day a KPZ moves stock (a warehouse document has no `DataMagazynowa`); the stock checks use its `issueDate`.
- The sign of `KwotaDoZaplaty` on a KFZ; it is reported as Nexo holds it and only compared without sign (warning).
- Whether `PobierzParametryKonfiguracji` answers for an unsaved correction (both dates are checked when it does not).
- The sign, amount and due date of the payment a KFZ gets. It needs one to save (seen 23.12.2026: "Suma płatności (0,00
  PLN) nie jest równa kwocie do zwrotu"), so when Nexo sets none the bridge defers the amount by the FZ's own deferred
  payment form, as for a KFS; an FZ with several forms or an immediate one is refused. Nexo sets the amount and the due
  date; `trace` → `payment` shows them, also with `validateOnly`. `refundPaymentMethodId` stays refused.

Callers (read on 2026-12-09): the migrator (iluo-to-insert, main c8a98e7) uses only `sales-invoice-correction` and
`receipt-return`; WolfFire (develop e48162056, main 84a1b102e) uses no correction endpoint; the bridge's MCP tools have
none. No caller sends the old purchase correction shape.

### 3.6 PZ lines (`PUT /api/warehouse-documents/{id}/receipt-lines`)

Trigger (2026-12-22): placeholder PZ entered before the supplier's invoice (supplier "[DMS]", placeholder prices) must
become the real delivery once the invoice is in. PZ MG/2026/09/82 (114778): 4 x DMSZEKM00434 at 30.00, two TOYA invoices
(1 at 31.22, 3 at 31.21); PZ MG/2026/11/98 (116220): two redundant lines (24 x DMSZEKM00240, nothing taken) to be reused
for another delivery with 7 other lines.

**What Nexo does with a line whose delivery was issued** (SDK 63.0.0.9652, `InsERT.Moria.Logistyka`):

- It does **not** recalculate the issues' cost; it refuses the edit.
  `WspolneOgraniczeniaEdycjiDokumentow.BlokujPrzyjecieRozchodowane_Pozycje_Cenowe` blocks a price change when the line's
  delivery is issued (`EgzekutorUtils.CzyRozchodowane(Przyjecie)`) and its cost is not entered by hand
  (`MetodaWyznaczaniaKosztuPozycji` ≠ `WpisanyRecznie`) [IL], with "Nie można edytować, jeśli przyjęcie pozycji jest już
  rozchodowane." (`NieMoznaZmienicGdyPozycjaJestRozchodowana`) [res]. Production, 18.12.2026: the `line-price` dry run on
  PW MG/2026/12/39 (issued on WZ 12/37) got exactly that refusal; the price moved only after the issue was moved to a
  technical PW with `lot-swap` and back (`paperclipai/data/nexo/stock/pw39-price-fix-20261218`) [bridge].
- `BlokujPrzyjecieRozchodowane_Pozycje` blocks line edits when the delivery or its returns are issued [IL]; which
  properties it guards was not found (the registration is not in the IL read), so whether Nexo lets the **quantity** of a
  partly issued line go down to what was taken is [unverified]: the bridge allows it and Nexo's refusal, if any, comes
  back in `errors`.
- Removing a line with issues: `DyspozytorPrzyjec.UsunPrzyjecia` → "Nie można usunąć przyjęcia z rozchodami."
  (`NieMoznaUsunacPrzyjeciaZRozchodami`) [IL, res]. Below what was issued: "Nie można zmniejszyć ilości poniżej ilości
  rozchodowanej: {0}." (`NieMoznaZmniejszycPonizejIlosciRozchodowanej`, used by the KPZ and the specification
  propagation) [res].
- What is taken: `IDokumentPrzyjmujacy.PodajIloscNierozchodowana(PozycjaDokumentu)` ("Ilość w jednostce bazowej" [doc])
  → `DyspozycjeHelper.PodajIloscNierozchodowana(pozycja, null)`: Σ over the line's receipts of (`Przychod.Ilosc` − Σ
  `Rozchody.Ilosc`), dispositions included [IL].
- `lot-swap` moves an issue to another delivery but does not recalculate document cost fields; the cost of the issue
  follows the new delivery only after `POST /api/inventory/cost-correction` (KK) over the issue days [bridge].

**What the endpoint does.** One `ExecuteWithLockAsync`: SQL facts and stock → checks → Nexo's copy
(`PrzyjeciaZewnetrzne().Znajdz`) → its lines, links, KPZ and payments against the SQL read → operations in request order
(`Ilosc`, `Cena.NettoPrzedRabatem`, `Pozycje.Remove`, `Pozycje.Dodaj(Asortyment, decimal, JednostkaMiaryAsortymentu)`) →
`Przelicz()` → the copy against the plan → `MoznaZapisac` → the stock read again → (`validateOnly` stops) → `Zapisz()` →
SQL read-back of the lines, totals, header and stock. Guards:

- `expectedNumber` and `expectedLines` (every line now: `lineId`, `productSymbol`, `quantity`, `priceNet`) required to
  save; another number or any line missing, extra or different → 409, nothing opened. A `validateOnly` response lists
  `expectedLines`. Unknown fields at any level → 400.
- **Not idempotent for `add`.** `expectedLines` guards against a stale view, not against a repeat: an `add` sent again
  with a fresh `expectedLines` (read after the first save) adds the line a second time. After a 500 or a timeout read
  `GET /api/documents/{id}` and compare its lines before sending anything again.
- Refused before Nexo opens anything: not a PZ (PW → `line-price`, FZ → KFZ), cancelled, not PLN, calculated from gross,
  VAT or the amount to pay not calculated by Nexo (`WyliczVAT`, `WyliczKwoteDoZaplaty` off), booked or being booked
  (3–5), sent to the accounting office (`DokumentDoKsiegowania.StatusWysylki` 2), with a KPZ, linked with any trade
  document (`DokumentHandlowy`: FZ, KFZ, FW, KFW…) in any relation (told by entity type), realizing or realized by
  another document (e.g. ZD), automatic (an FZ's PZ), adding cost to another document or with a document adding cost to
  its lines (`PozycjaDokumentu.DokumentyZwiekszajaceKoszty`), paid or settled, payments or links unreadable, in Nexo's
  locked period (`PeriodLock`: Subiekt's `DoSubiekt` or the accounting `Do`, the later one; both dates when the setting is
  unreadable). Associations and related documents are listed
  (`linkedDocuments`), not refused.
- Per line, against what was taken from its delivery (SQL: `Przyjecie.Partie[].Przychody[].Rozchody`, issues and
  dispositions, base unit, the larger of that sum and the stock records below; Nexo's own `PodajIloscNierozchodowana` on
  the copy must not show more): a price change with anything taken, a removal with anything taken, a quantity below what
  was taken; a line in a line realization; any change of a discounted line (its value is not quantity × price); a change
  that changes nothing; prices > 2 decimals, ≤ 0 or above 10 000 000; quantities ≤ 0 (removal is `remove`), > 4 decimals
  or above 10 000 000 (a huge number threw `OverflowException` before); a receipt left without lines.
- Stock of each changed line before anything is opened (`Przyjecie.Partie`, `Przychody`, `Rozchody`,
  `Przyjecie.KosztPierwotny`/`KorektyKosztow`, `KosztyDodatkowe`): its own receipts (returns and transfers aside) bring in
  its quantity in the base unit, its delivery's cost now (the `KosztPrzyjecia` with the highest `Lp`) is its net value
  for that quantity, no cost was added. Otherwise (a cost correction, a cost added, VAT not deducted) it is changed in
  Nexo: the read-back could not tell what the save did.
- New lines: product by `productId` or a unique `productSymbol`; refused when missing, ambiguous, in the recycle bin, a
  service, or without the unit named (symbol or name; default the base unit); refused when Nexo gives it a discount.
- Stock going out per product (lowered or removed lines, less lines of the same product raised or added; an added line
  counts only in the card's base unit): free on the receipt's day and now (`IloscWolna`) and enough left now for
  quantity reservations (`IloscZarezerwowanaIlosciowo`, which `IloscWolna` does not subtract).
- On the copy, before any operation: its lines are the ones read, and its links, KPZ, payments and settlements are
  counted as in SQL (`DokumentPowiazany`, `DokumentyPowiazane`, realization, associations, RW/DS, cost lines, sale
  pickup, `DokumentZrodlowy`, `DokumentyZwiekszajaceKoszty`, `DokumentyKPZ`, `PlatnosciDokumentow`, `Rozrachunek`);
  anything made in between refuses.
- On the copy, after the operations: untouched lines identical (product, quantity, unit, VAT and its rate, price,
  values), changed and new lines exactly as planned with net value = quantity × price and gross value = net × (1 + VAT
  rate), each ± 0.005; one new line per `add` and nothing else (e.g. no deposit line); header (number, dates, warehouse,
  status, supplier, currency, `WyliczVAT`, `WyliczKwoteDoZaplaty`, how Nexo totals it) unchanged; net total = Σ of the
  lines' net; gross total as Nexo totals the receipt (`Dokument.OperacjePrzeliczaniaDokumentu`): from the lines
  (`OdPozycji_ID`) = Σ of the lines' gross, per VAT rate (`WStawkach_ID`) = Σ over the rates of round(rate net × (1 +
  rate), 2), which may differ from the lines' sum by a grosz or more (PZ MG/2026/12/107: 2999.29, lines 2999.30; 249 of
  1447 multi-line net PZ read on 22.12 total per rate); another or an unreadable method refuses; amount to pay
  (`KwotaDoZaplaty`) = gross total.
- Right before `Zapisz()` the stock is read again and the plan made again with what is taken now (an issue entered in
  Subiekt meanwhile): if it no longer fits, nothing is saved; if it does, the difference is a warning. This read is what
  the read-back compares with (`stockBefore`).
- After `Zapisz()`: lines, totals, amount to pay, header and stock read back in SQL. Stock (`stockAfter`): every record
  of an untouched line as it was; on a changed line every issue, reservation and return as it was, its own receipts
  bringing in the saved quantity in the warehouses they were in, its cost now the saved net value; a removed line's
  receipts gone (also looked up by id); a new line received into the receipt's warehouse at its net value. A new issue of
  another document is a warning. Any other difference → 500 with `notKept` (`saved: true`). `Zapisz()` throwing → 500,
  `saved` absent. Any exception before `Zapisz()` → 500 with `saved: false`.
- The response lists every line before (with `taken` and `issues`: document, date, quantity, warehouse cost) and after,
  the stock before and after (`stockBefore`, `stockAfter`: kind, id, line, lot, receipt, quantity, date, warehouse,
  issuing document, cost; the shape of `party`'s stock), and, when a line the operations name has issues, the
  `cost-correction` range they need once moved and repriced. An issuing document in a branch the API key was not granted
  is shown without its id, number and cost (`documentAccessible: false`), here and in `line-price`.

**Recipe: split a placeholder PZ** (PZ MG/2026/09/82, 3 of 4 issued on RW MG/2026/09/22 on 28.09.2026):

1. `POST /api/warehouse-documents/pz`: a new PZ for the part that was issued (3 x DMSZEKM00434 at 31.21, supplier TOYA,
   external number of that invoice), dated **on or before the issues** (28.09.2026): `lot-swap` refuses a delivery later
   than the issue.
2. `GET /api/inventory/lot-trace?symbol=DMSZEKM00434&warehouse=MG` (or `GET /api/documents/{newId}/line-links`): the new
   PZ's receipt id (`Przychody.Id`) and the issue id of RW 09/22 (129474).
3. `POST /api/inventory/lot-swap` `{ issueId: 129474, toReceiptId: <new>, quantity: 3 }`, dry run, then `apply`.
4. `PUT /api/warehouse-documents/114778/receipt-lines` `{ expectedNumber, expectedLines, operations: [ { op: "change",
   lineId: 141851, quantity: 1, priceNet: 31.22 } ] }`: `validateOnly` first, then save. Nothing is taken from the line
   any more, so its price may change and it may go down to 1. Other goods of the same invoice (e.g. a blow gun at 10.15)
   go in with `{ op: "add", productSymbol, quantity, priceNet }`.
5. Supplier [DMS] → TOYA: `PUT /api/documents/114778/party` (placeholder supplier, separate PR) or Subiekt.
6. `POST /api/inventory/cost-correction` `{ warehouse: "MG", dateFrom: "2026-09-28", dateTo: "2026-09-28" }` (range from
   the response's `costCorrection`), dry run, then `apply`: RW 09/22 takes the real cost (whether PW 09/22, the kit it
   feeds, follows in the same KK is shown by its dry run).
7. The FZ from the PZ: `POST /api/documents/purchase-invoice/from-receipts`.

When nothing was issued from the placeholder (PZ 11/98), step 4 alone does it: `remove` the old lines and `add` the
delivery's lines in one save; the supplier still needs step 5 (a supplier with another NIP is outside `party`).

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
- `PATCH /api/documents/{id}` and `PATCH /api/warehouse-documents/{id}` (typed since 2026-12-09) compiled against SDK 62
  but never ran: that `IDokumenty.Znajdz` opens every document type, that the warehouse managers' business objects are
  `IObiektBiznesowy`, that `Konfiguracja.TypDokumentu` carries the same `TypDokumentu` flag values as
  `StatusDokumentu.TypyDokumentow`, that a document held in Subiekt makes `Znajdz` throw (answered 400) rather than open,
  and that `StatusDokumentuId` on the opened copy is the status the save replaces. The status allowlist is conservative:
  two statuses that differ only in a member Nexo ignores for that document type are still refused.
- `DELETE {id}/associations/{targetId}`: that `ISkojarzenie.Usun()` deletes at once (no `Zapisz()`); the read-back
  decides either way.
- The FZ and ZK line prices are still set late-bound (`Cena.NettoPrzedRabatem` …); a price that binds to no member now
  refuses the request instead of being dropped.
- Contractor card fields (3.3), compiled only: that EF6 translates the read-back projection
  (`RachunekPodstawowy.Numer`, `WalutaLimitow.Symbol`); that the card from `IPodmioty.Znajdz` is a `PodmiotBO` (else
  a new account is refused with 400); that a `Waluta` loaded through `sfera.Waluty().Dane` is accepted as the card's
  `WalutaLimitow`; that `MoznaZapisac` on `IPodmiot` answers before a save;
  whether `IstniejeRachunekOTymSamymNumerzeBlad` (another contractor's number) blocks the save or only warns; whether a
  VATIN on a card that is not an EU taxpayer is refused (the docs say `NIPUE` needs `PodatnikUE`, the validator only
  checks the reverse; the bridge always sets both).
- `PUT /api/warehouse-documents/{id}/receipt-lines` (3.6) compiled against SDK 63.0.0.9652 but never ran: that EF6
  translates the line and stock projections (`Cena.NettoPrzedRabatem`, `Cena.RabatWartosc`, `StawkaVat.Stawka`,
  `Przyjecie.Partie[].Przychody[].Rozchody`, `Przyjecie.KosztPierwotny`/`KorektyKosztow`/`KosztyDodatkowe`,
  `DokumentyZwiekszajaceKoszty`), that `Pozycje.Remove` and `Pozycje.Dodaj(Asortyment, decimal,
  JednostkaMiaryAsortymentu)` on a saved PZ's copy save as expected, that Nexo keeps a 2-decimal price exactly, that it
  allows a quantity change on a partly issued line, whether it adds lines of its own (deposits), and what it does to the
  stock on a save: whether a changed line's receipt and lot keep their ids (issues point at them), whether its cost is
  rewritten in `KosztPierwotny` or added as a correction with a higher `Lp` (both pass), and whether a PZ line's gross is
  net × (1 + rate) and its gross total the lines' sum or the per-rate sum as `OperacjePrzeliczaniaDokumentu` says (PZ
  totalled per rate: PZ MG/2026/12/107, 2999.29 against 2999.30 on its lines); the copy and read-back checks refuse or
  report whatever differs. Before the first production write, try it on a copy of the database (the list is in PR
  #149); then `validateOnly` on PZ 09/82 after the `lot-swap`.
- Everything marked [unverified] above.
