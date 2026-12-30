# Changelog

All notable changes to the Nexo Sfera API will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Changed (2026-12-30) - a request the bridge cannot carry out as sent is refused, never changed
**Breaking for API clients.** These requests answered 201 (or 200) with a document that differed from the request. They
now answer 400 with the field in `errors`, before `Zapisz()`; nothing is saved. A field left out, blank or `false` still
means the default. `FS`, `PA`, `ZK`, `FZ`, advance and VAT margin are `POST /api/documents/sales-invoice`, `receipt`,
`customer-order`, `purchase-invoice`, `advance-invoice` and `vat-margin-invoice`; ZD is `POST /api/orders/supplier`.

**Before this bridge is deployed, the ILUO migration client must be ready.** Deploy the client first (the bridge running now
accepts the corrected requests too); the other way round its import stops with 400.
1. FS and PA with `calculatePricesFromGross: false`: one price per line, `priceNet`. It sent `priceNet` and `priceGross`,
   and an FS then took the gross price, a PA the net one; compare the totals of a few net invoices with ILUO. From gross
   nothing changes.
2. PA with `type: 0`: no `customerNIP`. The bridge used to drop it silently. `type: 1` creates a named receipt instead,
   which is a separate decision.

The requests of WolfFire (`POST /api/customer-orders`, `shop-sale`, `realize-orders`) need no change.

What is refused:
- **Lines** (FS, PA, advance, VAT margin, ZD, `POST /api/orders/offers`, `POST /api/offers`; FZ and ZK did so already): a
  line without `productId` or `productSymbol` (a `productEan` alone is not looked up), an unknown product, a symbol of
  several cards, a unit the card does not have, `priceNet` with `priceGross`, `discountPercent`, `name`, `description`,
  `vatRate` and the line's `warehouseSymbol`, and a line Nexo does not take. Written, so accepted: `vatRate` on FS and PA,
  the line's `warehouseSymbol` on FS, both prices on FS and PA with `calculatePricesFromGross`, the discount on both offers.
- **Lines of WZ, PZ, RW, PW**: a line without `productId`, `productSymbol` or `productEan`, or one Nexo does not take:
  "Not every line could be added - document not created".
- **Unknown `warehouseSymbol`**: FS, PA, ZK, FZ, advance, VAT margin, `realize-orders`, WZ, PZ, RW, PW, `rw/from-order`, ZD,
  `POST /api/ksef/inbox/{id}/import` and `import-pending` (the whole run). The document used to go to the default warehouse.
  An API key whose `DefaultWarehouse` is not in Nexo no longer creates a document in a named branch.
- **`currency` other than PLN**: FS, PA, ZK, FZ, advance, VAT margin, ZD, `POST /api/orders/offers`, KP and KW. The
  document was issued in PLN with the same figures. `POST /api/customer-orders` keeps its documented behaviour.
- **Header fields that were never written**: ZK and FZ `paymentMethodId`, `paymentMethod`, `isDeferredPayment`, `dueDate`,
  `saleDate`, `statusId`, `calculatePricesFromGross`, and FZ `notes` when `type` is 1, 2, 4, 10 or 11; VAT margin the same
  without `saleDate`, with `notes`; advance `orderId`, `advanceAmount`, `advancePercentage`, `paymentMethod`, `notes`; PA
  `customerId` and `customerNIP` unless `type` is 1 (named); ZD `paymentMethod`, `expectedDeliveryDate`;
  `POST /api/orders/offers` `validUntil`; `POST /api/offers` `salesRepId`. FS `saleDate` when Nexo does not take it.
- **WZ, PZ, RW, PW fields**: `targetWarehouseSymbol`, `operationDate`, `externalDocumentDate`, and on a line `batchNumber`,
  `serialNumber`, `expirationDate`, `productionDate`, `sourceLocation`, `targetLocation`. `relatedDocumentNumber` on WZ, RW
  and PW, and on a PZ when Nexo does not take it. `contractorId`, `contractorNIP`, `contractorSymbol` on RW and PW.
- **Contractor**: an unknown id, NIP or symbol on WZ, PZ, ZD and both offers (it was logged, and the document saved
  without a contractor), an id and a symbol of different cards on WZ and PZ. A contractor Nexo refuses on a WZ or PZ is no
  longer assigned to `Dokument.Podmiot` past that refusal.
- **`POST /api/payments/cash/kp`, `/kw`**: always 400. The bridge never wrote the amount of a cash operation.
- **`POST /api/customer-orders/{id}/close`**: always 400. It answered 200 without closing the order.
- **MCP `CreateSalesInvoice`, `CreateReceipt`, `CreateCustomerOrder`**: all or nothing. An unknown product was skipped and
  `priceNet` never reached the line (`PozycjaDokumentu` has no `Dane`), with `success: true`. Another item field and a
  `paymentMethod` that is not the exact name of a payment form are refused too.

### Fixed (2026-12-30) - a refused document gives its reserved number back
- With `reserveNumber: true` a document refused after the reservation (a line, the contractor, a date, `Zapisz()` returning
  false) kept its number and left a gap in the series. FS, PA, `POST /api/documents/realize-orders`, WZ, PZ, RW,
  `rw/from-order`, PW, MM, `POST /api/offers` and the assembly orders (`/api/assembly`) now release it
  (`IObiektNumerowany.ZwolnijNumer`), as ZK and FZ did. Not tried on a live Nexo yet.
- The number of a saved document is never released. When `Zapisz()` throws, the document may be saved, so the number stays
  reserved. Answers and status codes are unchanged, except on the assembly orders (next point).
- `POST /api/assembly/assemble`, `disassemble` (`montaz`, `demontaz`) and `from-order-line`: when `Zapisz()` throws without
  validation messages from Nexo (a SQL timeout, a lost connection), the answer is 500 "the outcome is unknown" with the error
  id, not 400 "Failed to save", which a client read as "nothing was saved" and sent again. With validation messages it stays
  400, as on RW; the text of the exception is only in the bridge log. Look in `GET /api/assembly` before a retry.
- FS takes a `productSymbol` in another letter case again when exactly one card differs only in that; several such cards
  refuse the invoice. With `warehouseSymbol` the stock check before it still needs the exact symbol.

### Fixed (2026-12-30) - dates, prices and notes of orders and offers
- ZD and `POST /api/orders/offers` with a date, and ZD and both offers with a line price or discount, no longer end with
  500: the date goes to `DataWydaniaWystawienia`, price and discount to `PozycjaDokumentu.Cena`.
  `POST /api/orders/offers` creates the offer from `DaneDomyslne.Oferta`. A line's `unit` is applied. Not tried on a live
  Nexo yet.
- `POST /api/documents/customer-order` writes `notes` whatever `type` says; with an invoice or receipt type they were
  skipped.

### Added (2026-12-26) - transfers between a main bank account and its VAT account (COD-6291)
- `POST /api/payments/bank/vat-transfers`: moves an amount between a main account and the VAT account Nexo links to it
  (`direction`: `to_vat`, `from_vat`). Two linked bank operations in one `Zapisz()`, both or neither; 201 has both ids and
  Nexo's messages. `externalReference` is required and goes to `TNR` of the operation on the main account; sent again it
  is a 409 with the existing pair. `dryRun` builds both in memory and saves nothing.
- Every 400 has a `code`: `invalid_request`, `bank_account_not_found`, `bank_account_unusable`, `vat_account_missing`,
  `vat_transfers_created_by_nexo` or `refused_by_nexo`. The fifth one, also in a dry run: the company's parameter
  `TworzOperacjeBankowaNaWartoscVATDlaPP` is anything but "no", "ask" included, so Nexo adds the transfers of split
  payments itself.
- The warning that the VAT account's balance goes below zero comes only with a save, Nexo adds it while saving.
- `GET /api/payments/bank/vat-account?bankAccountId=&dateFrom=`: the parameter (`off`, `on`, `ask`), the balance before
  `dateFrom` and in total, and every operation from that day on, not paged, with its direction, the operation on the other
  account (null when it is no longer in Nexo) and the reference of the pair. The balance is Nexo's own sum: reconciled
  operations, by `Data`.
- `GET /api/payments/bank` and `/bank/{id}`: `vatTransferType` and `counterpartOperationId` on a side of a VAT transfer,
  absent on every other operation. The type names the side (`main_account_side`, `vat_account_side`), not the direction.
- The bridge reads the parameter from the database each time; Nexo itself may use the former value for up to 5 minutes. In
  the trial a split payment saved 2 seconds after switching it off still got Nexo's transfers, one saved after 6 minutes
  did not.
- Deleting the main side of a transfer in Subiekt frees its reference: a repeated request is then a 201 with a new pair,
  while the operation left on the VAT account still counts in the balance. Look for an operation without
  `counterpartOperationId` in `vat-account` first.
- Tried on an empty test company, Nexo 63.0.0.9652 (COD-6306).
- `GET /api/documents/capabilities` → `bankVatTransfers` lists both paths. BP and BW are unchanged.

### Fixed (2026-12-25) - free stock is read before the lines of a new document
- `POST /api/assembly/production`, `POST /api/assembly/realize` and `POST /api/documents/shop-sale` read the free stock
  (`IMagazynier.IloscWolna`) after the lines went in. Nexo disposes their stock while the document is still unsaved, so the
  check took the quantity off twice. Live trial S-6 (25.12.2026, 7 pieces free): 3 kits passed, 4 were refused with
  `free: 3`, 7 with `free: 0`; `realize` refused 3 kits with 4 free. `shop-sale` has the same order of calls and was not
  tried live: it could have refused the last piece.
- The stock is now read before the first line (`StockAtDate.FreeBeforeLines`), for `card` and `realize` from the components
  of the kit card. A quantity equal to the free stock passes, and `shortages[].free`, `freeOnIssueDate` and "available" show
  the stock before the request.
- A component found on the order whose stock was not read before it refuses the order (422; 400 on `realize`). Nexo would
  not stop it: it answered `canSave: true` for 1000 pieces with 7 free. A read that throws is a 500, as before.
- Known limit: `IloscWolna` does not take off quantity reservations (of a ZK), and Nexo issues at most what they leave. The
  double count refused some of these by accident; now a quantity between the two passes this check and is left to `Zapisz()`.
- Unchanged: status codes and fields, services are not checked, a component on several lines counts once with its needs
  added. `montaz` and `issue-stock` are not touched; `issue-stock` reads the stock of an invoice that has no WZ yet.

### Added (2026-12-24) - assembly order with the caller's own components, once per key
- `POST /api/assembly/production`: one assembly order (ZPM) that Nexo realizes on save into an RW and a PW, dry run unless
  `apply` is true. `composition: list` makes `components[]` the whole composition (a component of the kit card that is not
  listed is left out, and a card without components works too); `card` takes the components of the card.
- `referenceKey` goes to `Dokument.NumerReferencyjny`, checked and saved in one work item on the SDK thread. The same key
  with the same kit and quantity (for `list` also the same components) returns 200 with `replayed: true` and `isCanceled`;
  a key on another document, on several, or in another letter case returns 409. Nothing is created in either case.
- 422 with the reasons, nothing saved and no number used: an unknown kit, warehouse, component or unit, missing free
  stock (`shortages[]`), or components after `Przelicz()` that differ from the request. The total of a component may
  exceed quantity x kits by less than one step of its unit, because Nexo rounds it up. 503 when the key could not be
  searched or the bridge has no Nexo connection; 500 for any other failure, to be treated as an unknown outcome. `issueDate` is refused (400).
- A unit may be named by its alias in the unit dictionary (`szt.` for `szt`).
- `GET /api/assembly/by-reference/{key}`, `GET /api/assembly/by-kit/{kitId}?from=` and
  `GET /api/assembly/documents?orderId=&issueId=&receiptId=`: typed reads of the order with its RW and PW, of every order
  of a kit dated on a day or later, and of whether the three documents still exist. All say `isCanceled`. A failed
  read is 503, never an empty list or a 404; a list that would leave out orders of another branch is 403.
- A technical error answers with an error id, never its text; what Nexo itself refuses is quoted in `errors`. `montaz` and `realize` are unchanged. The key rule of `shop-sale`
  moved to `DocumentKey`; it now also refuses a key with a trailing line break.
- Why: WolfFire assembles finished production with the material it really used (ADR in COD-4025). `montaz` refuses own
  components, `realize` takes those of the card, and neither has a key. Contract: `docs/assembly-production.md`.

### Fixed (2026-12-24) - `priceNet` of a new PZ or PW
- `POST /api/warehouse-documents/pz` and `/pw` save a line at the `priceNet` asked for. Nexo gives a new line the discount
  of the contractor or the price list, and the bridge wrote only the price before discount, so a line sent at 207.00 was
  saved at 184.00 (11.11 %) without a word. The discount of a line with a `priceNet` is now taken off (`Cena.RabatProcent`
  and `Cena.RabatWartosc` = 0) before the price is written.
- After `Przelicz()` (new on a PW with a price) and before `Zapisz()` the net price after discount is read back. Another
  price, or a discount that stays, answers 400 and saves nothing; `errors` name the line, both prices and the discount.
- A price of up to 2 decimals must hold exactly. One with more may be rounded by Nexo to 2 or more decimals (at most half
  a grosz, as in `line-price`), which `message` says; a price above 0 rounded to 0 is refused. A document
  counted from gross rounds twice, so a price with more than 2 decimals can be refused there: send 2 decimals.
- Unchanged: lines without `priceNet`, and WZ, RW and MM, which Nexo values itself. Not tried on a live Nexo yet:
  the Nexo user of the bridge needs the right to change discounts.

### Changed (2026-12-24) - checks and answers of the document writes
- `PUT /api/documents/{id}/payment-terms`: a sales document changes only with KSeF status `DoWyslaniaNieWygenerowano`,
  `NieDotyczy` or `NiePodlegaWysylce`; a generated e-invoice or an unreadable status is refused (400). A `paymentDate`
  before the invoice's issue date is refused. A save that differs from the request, or that cannot be read back, answers
  500 with the new `notKept` (it was 200 with a warning). Repeating the request answers 500 again while an immediate
  payment leaves something to settle, and warns that a deferred one does not confirm the removal of the former KP/KW. The
  KSeF state is read again once Nexo opened the document, and an e-invoice Nexo holds refuses whatever the status says.
- `PUT /api/warehouse-documents/{id}/receipt-lines`: the accounting period lock (`Do`) refuses, as `DoSubiekt` does.
- `POST /api/documents/{id}/cancel`, `DELETE /api/documents/{id}`: `linkedDocuments` and `errors` give only the symbol and
  relation of a document in a branch the API key was not granted; entries have `accessible` (as in `party`), no `date`.
  `PUT /api/documents/{id}/dates` does the same; its entries keep `date` when accessible.
- `PUT /api/documents/{id}/party`: repeating a change with `validateOnly` and no `expectedContractorId` warns of another
  printed NIP instead of answering 500.
- `PUT /api/settings/connection`: 500 when the file could not be written (it was 200 with `updated: false`). The temporary
  file is created with the permissions of the secrets file and removed when the swap fails. When it is the only copy left,
  the next write puts it back first, or refuses when it is not whole.
- `POST /api/documents/purchase-invoice-correction`: `trace` → `payment` shows the payment's form, amount and due date.
### Fixed (2026-12-23) - KFZ without a payment, deletion of a document
- `POST /api/documents/purchase-invoice-correction`: when Nexo leaves the KFZ without a payment, the amount is deferred by
  the FZ's own deferred payment form, as for a KFS. Before, every such KFZ was refused with "Suma płatności (0,00 PLN)
  nie jest równa kwocie do zwrotu". An FZ with several payment forms or an immediate one is still refused, with the reason.
- `DELETE /api/documents/{id}` no longer asks Nexo's `MoznaZapisac` about the copy it has just deleted. That copy has no
  links left, so every deletion was refused ("Konfiguracja: Nie ustawiono powiązanego obiektu", ...). All other checks,
  `MoznaUsunac`, the audit log and the read-back after the save are unchanged, and a cancel still asks it.
### Added (2026-12-22) - immediate payment on a saved invoice
- `PUT /api/documents/{id}/payment-terms` takes `paymentDate`: an unpaid deferred payment of an FS or FZ becomes one
  immediate payment (e.g. Gotówka) and Nexo creates the KP/KW or bank operation on that date. `dryRun` shows it as
  `createdFinanceDocument`; `remainingAmount` says what is left. Refused, in Polish: a settled or partly settled document, a
  correction or a corrected invoice, one booked, sent to the accounting office or in KSeF (FS), a locked period, a date
  within a cash report. A form such as PayNow posts a BP/BW on the bank account (`warnings`). Not tried on a live Nexo yet.
### Added (2026-12-22) - lines of a saved PZ (`receipt-lines`)
- `PUT /api/warehouse-documents/{id}/receipt-lines` with `{ expectedNumber, expectedLines, operations, validateOnly }`
  changes the lines of a saved external receipt (PZ) in one save: `change` (quantity and/or net price), `add`, `remove`.
  For a placeholder PZ turned into the real delivery. Typed (`ReceiptLinesWriter`, `ReceiptLinesRules`), one
  `ExecuteWithLockAsync`, `MoznaZapisac`, one `Zapisz()`, read-back in SQL (500 `notKept` otherwise).
- Nexo refuses a price change on a line whose delivery was issued and never recalculates the issues' cost (IL
  `BlokujPrzyjecieRozchodowane_Pozycje_Cenowe`; production refusal on PW MG/2026/12/39, 18.12.2026). The bridge refuses
  first: a price change or removal of a line with anything taken from its delivery (issues and dispositions), a quantity
  below it. The response lists the issues and the `cost-correction` range; the recipe (new PZ, `lot-swap`, then the
  price, then KK) is in `docs/BRIDGE-EDIT-CAPABILITIES.md` §3.6.
- Refused (400, nothing saved): not a PZ, cancelled, not PLN, gross, VAT or the amount to pay not calculated by Nexo
  (`WyliczVAT`, `WyliczKwoteDoZaplaty`), booked, sent to the accounting office (`StatusWysylki` 2), with a KPZ, linked
  with any trade document (FZ, KFZ, FW, KFW…), realizing or realized, automatic, with cost added by another document,
  paid or settled, locked period, prices with more than 2 decimals, any change of a discounted line, quantities or
  prices above 10 000 000, unknown or ambiguous products, missing units, a changed line whose receipts or delivery cost
  do not match it, stock not free (net per product of what the change adds back) or held by quantity reservations,
  links, KPZ or payments made between the SQL read and Nexo's copy, any difference on the copy (gross = net × (1 + VAT
  rate) per line, net total = Σ lines, gross total = Σ lines or Σ per VAT rate as `OperacjePrzeliczaniaDokumentu` says,
  amount to pay = gross; an unreadable method refuses). 409 on `expectedNumber`/`expectedLines`.
  `capabilities`: `receiptLineEdit`, `receiptLineEditOperations`, `receiptLineEditFields`. Gap 2 narrowed to lines of
  other documents.
- Stock in the shape of `party` (PR #148): `stockBefore` (read before the change and again right before `Zapisz()`; an
  issue entered meanwhile is a warning, or refuses when the plan no longer fits) and `stockAfter` (lots, receipts,
  issues, reservations, delivery costs). After the save every issue and reservation must be as before, each changed or
  new line received and costed as saved, a removed line's receipts gone; otherwise 500 with `notKept`. An exception
  before `Zapisz()` gives 500 with `saved: false`.
- `add` is not idempotent: sent again with a fresh `expectedLines` it adds the line twice.
- `line-price` and `receipt-lines`: an issuing document in a branch the API key was not granted is shown without its
  id, number and the issue's cost (`documentAccessible: false`).
### Added (2026-12-22) - PZ supplier from the own company's card
- `PUT /api/documents/{id}/party` with `role: supplier` on a PZ now also moves the supplier from the own company's card
  (a placeholder used until the purchase invoice arrives) to the real supplier, a card of another taxpayer. The own
  company is read from Nexo on every request (`PodmiotMojaFirma` cards, or a card with their NIP); no id or NIP is in
  the code. The answer says which rule applied (`changeKind`: `same-taxpayer` or `supplier-from-own-company`), and
  `GET /api/documents/capabilities` lists `documentPartyFromOwnCompany: { PZ: [supplier] }`. No new request field.
- Refused (400) on top of every existing refusal (linked FZ, KPZ, period lock, settlement, `MoznaZapisac`, ...): a target
  that is an own company card, carries the own company's NIP, or has no valid NIP (Polish check digit or EU VAT); an own
  company without a valid NIP; a PZ with a separate seller (`NabywcaSprzedawca`); a seller that would not follow the
  supplier, a buyer or recipient that would move; a PZ that does not print the own company's NIP, or printed data Nexo
  would not take from the target. The printed NIP is read back after the save (500 `notKept`).
- Every PZ party change (both rules) reads the lots of its lines, their receipts and every issue or reservation taken
  from them before (`stockBefore`) and after the save (`stockAfter`); an issuing document in a branch the API key was
  not granted is shown without its id, number and cost (`documentAccessible: false`), there and in `notKept`, as
  `line-links` does. A lot, receipt or issue gone or changed, and a new record the save may have made, is 500 `notKept`;
  an issue or reservation another document took meanwhile is a warning. The stock is read again right before the save,
  and stock that cannot be read refuses.
- A retry on a PZ that already names the card also checks the printed NIP (500 `notKept` when it is not the new
  supplier's), and returns the stock as it is now (`stockAfter`) with a warning that it was not compared.
- The change is one way: the endpoint moves the supplier neither back to the own company nor on to another taxpayer. The
  answer says so (`warnings`, `notKept`); a wrong supplier is corrected by hand in Subiekt.
- `linkedDocuments` and the refusal text of `PUT {id}/party` give a linked document in a branch the API key was not
  granted without its id and number (`accessible: false`), as `line-links` does. `id` can now be null there.
- Documents that add cost to a line (`PozycjaDokumentu.DokumentyZwiekszajaceKoszty`, e.g. a carrier's invoice on a PZ
  line; relation `cost-added-by`) refuse a party change, and also `cancel` and `DELETE`, which share the link readers.
- Not included: PW (no supplier role, no purchase invoice realizes it) and the net price of a PZ line (follow-up).
### Changed (2026-12-22) - configuration split: settings in the repository, secrets on the host
- `src/appsettings.json` is tracked and ships with every build. It holds every setting that is not a secret:
  logging at `Information` (`Microsoft.AspNetCore` at `Warning`), Kestrel `http://0.0.0.0:5000`,
  `Ksef:InboxLinkEnabled` and `Inventory:LotSwapEnabled` on, `Inventory:LotSwapDatabases` = `Nexo_DMservice`. The
  switches that open something to every API key ship off: `Diagnostics:*`, `Settings:ConnectionWriteEnabled`,
  `Swagger:Enabled`, `DocumentRemoval:Enabled`; the owner turns one on deliberately with an environment variable of the
  service (they are on on the production host today). `src/appsettings.template.json` is gone.
- New host-only `appsettings.Secrets.json` next to `appsettings.json`: the `Sfera` section and `ApiKeys`, nothing else.
  Git-ignored, never in a publish output or release (csproj `CopyToPublishDirectory="Never"`), shape in
  `src/appsettings.Secrets.template.json`. Loaded after `appsettings.json` and `appsettings.{Environment}.json`;
  environment variables and the command line still override it. The SDK sync before the host reads it too.
- The bridge does not start without that file or without `Sfera:Server`, `Sfera:Database`, an active `ApiKeys:Keys`
  entry (and `Sfera:SqlLogin`/`SqlPassword` without Windows authentication). The critical log line names the file's path
  and the missing keys, never a value. Exit code 1. Development is no exception, so a host left on it cannot run with no
  key and its old switches on; local work without secrets opts in with `AllowStartWithoutSecrets=true`.
- A switch that is neither `true` nor `false` (`Swagger__Enabled=1`) stops the start with the name of the key instead of a
  stack trace. The startup log warns when the bridge runs as Development and when `appsettings.Secrets.json` holds
  sections other than `Sfera` and `ApiKeys`.
- `API_KEY` replaces the first entry of `ApiKeys:Keys` and is never an admin, also when that entry has `IsAdmin`.
- `scripts/migrate-config.ps1` (also in the release package) moves the secrets of an existing host: effective
  configuration in the bridge's own order, UTF-8, backup and secrets file closed to ordinary users, names of the keys that
  will differ after the deploy, `-WhatIf`.
- `appsettings.Development.json` turns `Inventory:LotSwapEnabled` off as well.
- `appsettings.Development.json` is for local development only and never published; production runs as `Production`.
  One-time steps on the host: README "Wdrożenie na hoście".
- `GET /api/settings/info` adds `configuration`: environment, the configuration files in use (in load order), every
  feature switch (`HostSettings.FeatureFlags`) as a boolean, `Inventory:LotSwapDatabases`, the log levels. No secret,
  no connection string, no path. The startup log prints the same summary (`Configuration: {...}`) and warns when an
  `appsettings.{Environment}.json` overrides the repository's file outside Development.
- `PUT /api/settings/connection` needs, besides `Settings:ConnectionWriteEnabled` (404), a bridge-admin key: new
  `ApiKeys:Keys[].IsAdmin` (default `false`), claim `NexoAdmin`, policy `AdminApiKey`, enforced by `[AdminKey]` after the
  switch so a disabled endpoint still answers 404; other keys get 403. `useWindowsAuth: false` without `sqlPassword` is
  400. It writes the `Sfera` section of
  `appsettings.Secrets.json` in every environment, keeping its other keys, the API keys and the spelling of existing
  keys, and swaps the file in atomically. It no longer depends on `Development`, never writes `appsettings.json`, no
  longer drops `DefaultWarehouse`/`DefaultBranch`/SDK keys, and no longer echoes passwords back as
  `environmentVariables` (field removed). `requiresRestart` is now `true`: the connection pool keeps the settings it
  started with, so a reconnect alone did not apply a change.
- `scripts/build-release.ps1` ships the repository's `appsettings.json` instead of copying the template over it, and
  refuses an output folder that holds `appsettings.Secrets.json` (a running installation). `scripts/configure.ps1`
  writes `src/appsettings.Secrets.json` (Sfera + ApiKeys only) and asks before replacing it.
- Tests: `HostSettingsTests` (portable): layer order with the real host builder, the startup refusal, the summary
  without secrets, the secrets-file write, and the repository's files (no secrets, pinned production switches, template
  placeholders, publish exclusion, `.gitignore`). `ApiSecurityTests`: the publish output (risky switches off), every
  `[ConfigurationFlag]` in the summary, `GET /api/settings/info`, the admin key and the SQL password on the connection
  write.

### Security (2026-12-22) - no exception text in responses (COD-3133)
- A technical error no longer sends the text of its exception (SQL, paths, connection details) or its stack trace to the
  client. `errors` of a 500 is `["Internal bridge error; see the bridge log, traceId: <id>"]`; the status and the shape of
  the answer are unchanged. MCP tools give the same text in `detail`. The exception is in the bridge log under that id: as
  `RequestId` in the scope of the entry (the console log now prints scopes) or as `traceId` in its text. A 500 after
  `Zapisz()` threw (outcome unknown) carries the id as well.
- Unhandled exceptions (`ErrorHandlingMiddleware`): the same for 400 `Invalid operation`, 401, 404 and 500; a bad
  argument is still named. The extra details of the `Development` environment are gone.
- `GET /api/health/sdk-sync`, `/api/health/sdk-version-check` and `/api/diagnostics/ef6-config` give the name of the
  exception's type only. `POST /api/documents/realize-orders` no longer returns a stack trace; its `message` is a fixed
  text and the reason is in `errors`.
- A refusal from Nexo (a value or an operation it does not accept) still reaches the client, in one line of at most 300
  characters. Where such a `catch` also takes technical errors, those now give the error id, database errors of Entity
  Framework included.
- Known loss: an explanation the bridge itself threw and answered as 500 (e.g. `Product X has no unit of measure 'Y'` on
  warehouse documents) is now only in the log; it becomes a 4xx with its text in COD-1462.
- New project `tests/NexoSferaApi.PortableTests` (net8.0, no SDK, any OS) with a guard that reads all of `src`.

### Added (2026-12-22) - link a received e-invoice to an existing FZ/KFZ
- `POST /api/ksef/inbox/{id}/link` with `{ documentId, expectedDocumentNumber, expectedKsefNumber, apply, validateOnly }`
  links an e-invoice received from KSeF (the buffer's `DokumentElektroniczny`) to the FZ, or for a correction the KFZ,
  that already holds it, as Subiekt's "Powiąż ręcznie" does, instead of importing it as a second document. Off unless
  `Ksef:InboxLinkEnabled` is true (404). Typed (`KsefInboxLinkWriter`, `KsefInboxLinkRules`): SDK 63.0.0.9652
  `IDokumentImportowanyEFaktury.Powiaz(DokumentElektroniczny, out string komunikat) : bool` on the document's business
  object (`DokumentyZakupu()` / `KorektyDokumentowZakupu()` → `Znajdz` → `ObslugaImportuEFaktur`), `MoznaZapisac`, one
  `Zapisz()` that saves the document and the e-invoice (status ToProcessInSubiekt → ProcessedManually) together.
- Dry run by default (reads, opens nothing); `validateOnly` lets Nexo link in memory and reports its messages;
  `apply` saves and reads back in SQL that the document names the e-invoice (`ReczniePowiazanyDokumentElektronicznyId`),
  the e-invoice's status, the document's number, gross and KSeF invoice form (500 `notKept` otherwise).
- Refused with 400, every reason at once, nothing saved: an e-invoice not in the buffer (or another branch), not
  received, without XML, to be processed in accounting, undefined, rejected, processed into or linked to another
  document, from outside the production KSeF; a correction to an FZ or the reverse; a document that is not an FZ/KFZ,
  cancelled, or with another e-invoice (by hand, made from one, associated) or another typed KSeF number; another seller
  NIP (separators and "PL" ignored), invoice number (case and spaces ignored), currency, or gross more than 0.01 apart
  (KFZ: the VAT table's gross change against P_15); Nexo's own refusal. 409 when `expectedDocumentNumber` or
  `expectedKsefNumber` does not match; 200 `alreadyLinked` when the e-invoice already names the document; 404 for a
  document outside the API key's branches.
### Fixed (2026-12-22) - KSeF number of a document (COD-5267)
- `GET /api/documents/{id}` (and `by-number`, `PATCH {id}`, the read-back of `purchase-invoice/from-receipts`) returns the
  KSeF number in `ksefStatus.ksefNumber`. It was always null: the mapper read `Dokument.NumerKSeF`, which does not exist in
  the SDK. That mapper is gone; none of the members it read exist, so no other field of `ksefStatus` changes.
- The number comes from where SDK 63.0.0.9652 takes it itself: the linked e-document (`DokumentyElektroniczne`), the one
  linked by hand, the number typed on a purchase document (`NumerKSeFDokumentu`, never set on an FS), and last the data of
  a deleted e-document. One SQL query per document. Without a number it stays null, and without a number and a status
  `ksefStatus` stays null.
### Added (2026-12-22) - VAT amount of a split payment on BP and BW (COD-5473)
- `POST /api/payments/bank/bp|bw` take `vatAmount`, greater than 0 and less than `amount`, and store it in
  `OperacjaBankowa.KwotaVAT`. Nexo makes the operation a split payment when that is the contractor's default kind of
  receipt or disbursement, and refused every such BP and BW ("Kwota VAT musi być większa od zera"), as the bridge could
  not send the amount. `vatAmount` on any other operation, on a KP or on a KW is a 400.
- A split payment without `vatAmount` is a 400 with `code: "vat_amount_required"` (new `ApiResponse.code`, absent when
  there is none), in a dry run and in a save. The bridge decides by the operation's kind (`JestPodzielonaPlatnoscia`), the
  condition of Nexo's own check (`OperacjaBankowaBO.WalidujKwoteVAT`), not by Nexo's message.
- **Changed for one case:** a BW that is a split payment, sent without `vatAmount` while the VAT account has a positive
  balance, was saved with a VAT amount Nexo made up, min(amount, that balance) (`AktualizujKwoteVAT`). It is now refused
  with the same code. Every other request without `vatAmount` works and answers as before.
- `vatAmount` in the answer of a save and of a dry run, in `GET /api/payments/bank` and `/bank/{id}`; absent when Nexo
  holds none. `GET /api/documents/capabilities` → `bankSettlementOptions` lists it.
- Nexo adds two linked transfers for the VAT amount when it saves a split payment, unless the company's bank parameters
  turn them off (`TworzOperacjeBankowaNaWartoscVATDlaPP`), as in Subiekt. The bridge neither stops nor reports them.
### Security (2026-12-22) - cost corrections and lot swaps only for a key of the whole company (COD-5329)
- `POST /api/inventory/cost-correction` never looked at the API key's branches: a key limited to some of them read the
  numbers and amounts of every branch's documents (`documentNumber` since #138) and, with `apply`, changed their
  warehouse cost. The dry run and the save now need a key without branches or one granted every unit Nexo lists
  (`RequestBranch.CoversCompany`, as `POST /api/payments/bank/{id}/settlements`). Another key gets 403 naming the
  branches it lacks, before the request is checked and before anything is calculated. When the units cannot be read, a
  key with branches gets 403 too, without the exception's text.
- `POST /api/inventory/lot-swap` and `POST /api/inventory/lot-swap/returned-reissue` follow the same rule: they move the
  issue of any branch's document to any branch's delivery and take KK corrections out, and answer with the return's
  document number, KK numbers and document ids.
- A key without branches works as before, with no extra query. A branch added in Nexo and not granted makes a key
  limited: add it to the key's `AllowedBranches`.
### Fixed (2026-12-22) - stock, reserved and available counted once (COD-5215)
**Contract change** in `GET /api/warehouses/stock/{symbol}`, `GET /api/inventory/stock` (and `stock/low`),
`GET /api/inventory/stock/product/{id}`, `GET /api/inventory/summary` and `GET /api/inventory/valuation`.

- The bridge took the physical stock (`StanMagazynowy.IloscDostepna`) for the free one and added reservations and
  allocations to it, so reserved goods counted twice: DMSUDKP00106 with 6 on the shelf and 2 reserved came out as a stock
  of 8 with 6 available. The four counters are independent (SDK 63.0.0.9652 IL); one rule (`StockFigures`) now reads them:

  | Field (`warehouses/stock` / `inventory/stock`) | Before | Now |
  |---|---|---|
  | `quantity` / `stockQuantity` | `IloscDostepna` + `IloscZarezerwowanaIlosciowo` + `IloscZadysponowana` | `IloscDostepna` (physical stock) |
  | `reserved` | `IloscZarezerwowanaIlosciowo` only | the three fields below added up |
  | `reservedQuantity` | `IloscZarezerwowanaIlosciowo` + `IloscZadysponowana` | the three fields below added up |
  | `available` / `availableQuantity` | `IloscDostepna` | stock - reserved, below zero when Nexo's counters hold back more than there is |
  | `reservedByQuantity` (new, both) | - | `IloscZarezerwowanaIlosciowo` |
  | `reservedForDeliveries` (new, both) | - | `IloscZarezerwowanaDostawowo` |
  | `allocated` (new, both) | - | `IloscZadysponowana` |

  DMSUDKP00106 (6 / 2 / 0 / 0): `quantity` 8 → 6, `reserved` 2 → 2, `available` 6 → 4.
- **`reserved` and `reservedQuantity` changed their meaning**: both are now everything that holds goods back, delivery
  reservations included. A client that needs quantity reservations alone reads `reservedByQuantity`. Always
  `quantity = reserved + available`. The new fields are in every row, 0 when nothing is reserved.
- `summary`: the three totals follow the table. `valuation`: value of the physical stock; it used to add reserved and
  allocated goods to it, so `totalValue` and `categoryBreakdown` drop, and `productCount` no longer counts products that
  have reservations but no stock.
- Unchanged: `productsInStock`, `productsOutOfStock`, `productsLowStock`, `lowStock=true`, the stock check before a save
  and `availableStock` of assembly components are measured on `IloscDostepna`, as before.
- Release: WolfFire's change for these fields goes to production before the bridge.

### Fixed (2026-12-19) - MM in one step, all or nothing (COD-5232)
- `POST /api/warehouse-documents/mm` never worked (always 500: `DaneDomyslne.PrzesuniecieMiedzymagazynowe` does not
  exist) and would have made only the MMW, so the goods would leave the source warehouse and reach the target one only
  after an MMP made by hand. It now makes a one-step transfer: `PrzyjeciaMiedzymagazynowe().Utworz()`, which the SDK 63
  IL shows is `Utworz(DaneDomyslne.PrzyjecieMiedzymagazynowe)` plus `UtworzJakoPrzesuniecieJednokrokowe()`; the MMW is
  created in the MMP's `UnitOfWork`, follows its header and lines (`KoordynatorMMP.ZaktualizujPowiazaneMMW`), takes the
  source warehouse as its `Magazyn`, and one `Zapisz()` (one `UnitOfWork.SaveChanges()`) saves both or neither.
- Refused with 422 and `saved: false`, nothing saved: a missing or equal warehouse, an unknown warehouse symbol (no
  fall-back to the default configuration's warehouse), notes over 4 000 characters, every line Nexo did not add (listed
  with its index; no line is skipped any more), Nexo's own refusal. `branchSymbol` is applied as on WZ/PZ/RW/PW, the
  branch of both documents checked before the number and before `Zapisz()`. `issueDate` is set before the number on
  both documents in both dates, `DataWprowadzenia` (the date Nexo issues, numbers and books the document by) and
  `DataWydaniaWystawienia`, as WZ/PZ/RW/PW do; the coordinator copies neither after it creates the MMW.
- The response (`InterWarehouseTransferDto`) holds both documents read back from the database after the save, with
  `entryDate` (`DataWprowadzenia`) next to `issueDate`, compared with the request per product symbol, warehouse, notes,
  both dates and one-step flag, before the save and after it; a difference is a 500 with `saved` telling whether
  anything was saved. Other warehouse documents are unchanged.

### Added (2026-12-18) - receipts with the buyer's NIP that need an invoice (COD-5163)
- `GET /api/documents/receipts-to-invoice?dateFrom=yyyy-MM-dd[&dateTo=yyyy-MM-dd][&includeInvoiced=false]`: receipts
  (PA) that need a sales invoice "do paragonu" from 1 January 2027, by Subiekt 63's rule `_WymagaFakturowania` of the
  list "Paragony i faktury uproszczone" (`FakturyUproszczone.sgd`, SDK 63.0.0.9652): a Paragon, Paragon imienny or
  Paragon fiskalny entered on or after 2027-01-01, issued to a company, whose buyer is a typed NIP or a card with a NIP,
  NIP formatted or EU NIP; `invoiced` once `DokumentDS_DokumentPochodny_Id` is set. Rows: `id`, `fullNumber`,
  `enteredAt`, `issueDate`, `totalGross`, `currency`, `isCanceled`, `receiptInvoicing`, `invoiceForReceipt`,
  `branchSymbol`; no buyer name or NIP. 400 for a missing `dateFrom`, a day not yyyy-MM-dd, `dateTo` before `dateFrom`
  or more than 366 days; 503 without the exception's text when Nexo is not connected or the query fails, never an
  empty list. Scoped to the API key's branches as `GET /api/documents/{id}`.
- `GET /api/documents/{id}` of a receipt carries `receiptInvoicing` (`notRequired`, `required`, `invoiced`) and
  `invoiceForReceipt`; both null on every other document. `GET /api/documents/capabilities` → `receiptInvoicing: true`.
- One raw SQL read with every value a parameter (`ReceiptInvoicingReader`); the status is a pure function
  (`ReceiptInvoicingRules`). No SDK 63 type: the columns are the same in the databases of nexo 62 and 63. The
  threshold is a constant in code, passed to SQL as a parameter. Contract and rule: `docs/receipts-to-invoice.md`.

### Fixed (2026-12-18) - cost-correction shows the amounts
- `POST /api/inventory/cost-correction` returned the type name `InsERT.Moria.ModelDanych.WartoscKosztu` as each
  document's `correction`, so a dry run could not show what the KK would change. `correction` is now an object with
  the parts of `WartoscKosztu` in PLN (`goodsIssued`, `goodsReceived`, `packagingIssued`, `packagingReceived`,
  `services`, `additional`, `toRecognize`), and each document carries `documentNumber`. Clients that read the old
  string got no usable value from it.

### Added (2026-12-18) - net price or value of a saved PW line
- `POST /api/warehouse-documents/{id}/line-price` with `lineId`, `expectedProductSymbol`, `expectedQuantity`,
  `expectedPriceNet`, exactly one of `priceNet` and `valueNet`, and `apply` (dry run by default). For a PW booked at
  another cost than the RW it was produced from: PW MG/2026/12/39 (15.12.2026) took 4 x DMSZEKM00391 in at 298.81
  (1 195.24), RW MG/2026/12/40 is worth 1 235.27, and all 4 went out on WZ MG/2026/12/37 the same day.
- Typed (`PrzychodyWewnetrzne().Znajdz`, `Cena.NettoPrzedRabatem` or `Wartosc.NettoPoRabacie`, `Przelicz()`), all or
  nothing: refused unless the line holds the expected product, quantity and net price and has no discount, and unless
  only that line's price and value change and the net and gross totals move by exactly the line's change; every other
  line and the header (number, dates, warehouse, status, notes) must come out unchanged. Only PW: a PZ points to
  `pz-correction` (KPZ), an FZ to the KFZ. The API key's branches apply (404 outside them, as `PATCH`).
- Nexo does the arithmetic and the response shows it (`priceNetAfter`, `valueNetAfter`, totals before and after,
  `roundedByNexo`, the currency's `currencyDecimals` and `currencyPriceDecimals`). From the SDK 63 IL
  (`InsERT.Moria.Logistyka`): a price is rounded to the document's price precision and the value is price x quantity
  rounded to the currency's precision; a value is kept and the price is value / quantity rounded to the price
  precision. The price precision is `Waluta.PrecyzjaCeny` when the document's configuration has
  `PrecyzjaCenyNaDokumencie`, else `Waluta.Precyzja`. PW unit prices in production have 2 decimals (PW MG/2026/10/9
  and 10/10: 0.15444 became 0.15), so `priceNet: 308.8175` would give 308.82 and 1 235.28, while `valueNet: 1235.27`
  keeps 1 235.27 with a price of 308.82. The dry run says which.
- The response lists the issues that took from the line's lot (`Rozchody` with a `Wydanie`: document, date, quantity,
  warehouse cost) and, when there are any, the `POST /api/inventory/cost-correction` warehouse and date range their
  cost needs (`costCorrection`). The endpoint never runs the cost correction itself.
- A refusal by Nexo when it opens the PW, on the change itself, in `MoznaZapisac` or in `Zapisz()` (`Bledy`) is a 400
  with Nexo's message; when Nexo can save, its info and warnings are in `nexoMessages` (`SdkErrors.Notes`). 500 only
  when `Zapisz()` threw (outcome unknown) or the figures read after the save differ from the ones checked.

### Fixed (2026-12-17) - Nexo's warnings reach the client (COD-5161)
- `nexoMessages` of `PUT /api/documents/{id}/dates`, `PUT /api/documents/{id}/party`, `POST /api/documents/{id}/cancel`,
  `DELETE /api/documents/{id}`, the purchase correction endpoints and `PUT /api/customers/{id}` (`validateOnly`) was
  always empty once Nexo could save: it was read from `IObiektBiznesowy.Bledy`, which lists only entities with an
  Error-severity entry (`BusinessObject.InvalidData`). `SdkErrors.Notes` reads the entries from the entities themselves,
  walked as `InvalidData` walks them (`DataDomain.TraverseData` from `IBusinessObject.Data`), in the business object and in
  every other one of its unit of work (`UnitOfWork.Participants`, what `Zapisz()` saves), and leaves out entries that
  block by their type. A settlement's entry starts with its source document (`Rozrachunek.DokumentZrodlowy`,
  "FS 12/2026: …"). Info and warnings only; refusals and their messages are unchanged.

### Added (2026-12-17) - Nexo's messages on settlements (COD-5161)
- `POST /api/payments/bank/bp|bw`, `POST /api/payments/bank/{id}/settlements` (`data.nexoMessages`, absent on a read)
  and `POST /api/payments/settlements` (`data.nexoMessages`) return Nexo's warnings and info on the operation, the
  compensation or the settlement, read before the save and in a dry run. SDK 63 adds the KSeF collective-identifier
  warnings there (`RozliczeniaBezNumeruKSeFOstrzezenie`, `RozliczeniaSpozaIdentyfikatoraZbiorczegoOstrzezenie`,
  `BrakIdentyfikatoraZbiorczegoOstrzezenie`, `BrakDanychIdentyfikatoraZbiorczegoOstrzezenie`,
  `BrakIdentyfikatoraZbiorczegoTytulOstrzezenie`, `NiezgodnyIdentyfikatorZbiorczyTytulOstrzezenie`), on the settled
  copy of the other settlement that `Rozlicz` loads into the unit of work. Nexo validates an entity when a related
  collection changes (`AfterRelatedCollectionAddPrivate`) and re-checks the title warnings when `Tytul` changes
  (`TytulOfOperacjaBankowaChanged`), so no extra `MoznaZapisac` runs on these paths and saving is unchanged. A
  compensation dry run also runs Nexo's whole validation (`MoznaZapisac`, as before), so it can list a warning its
  real save reads only in `Zapisz()`. It returns the messages instead of logging them.
### Fixed (2026-12-17) - supplementary reservations: release drops them, every read shows them (COD-5154)
- **`POST /api/documents/{id}/reservations` `release` left the supplementary reservation in place and answered
  `saved: true`.** On 17.12 ZK 2026/07/3 [113724] was released, saved, and its counters did not move (28 of
  DMSUDKS00023_01GL still reserved by quantity); ZK 2026/05/6 kept 2 of DMSUDKP00106 and blocked RW MG/25/12/000020 of the
  ILUO backfill. IL of SDK 63.0.0.9652 (`InsERT.Moria.Logistyka`): `ZwolnijRezerwacje` does drop the supplementary
  reservation in memory (`KoordynatorDokumentowoMagazynowy.ZwolnijRezerwacje(pozycja, true)` always ends with
  `WycofajRezerwacjeDopelniajaca`), but `Zapisz()` disposes every changed line again by the order's reservation type
  (`AplikujSkutkiMagazynowe_PozycjaDokumentu` → `PrzeliczIlosciEgzekutoraRozchodowe` → `ZadysponujPozycje`), and on a
  partial status ("Częściowa rezerwacja dostaw") that creates a new `RezerwacjaDopelniajaca`. A release line by line of
  such an order turned delivery reservations into supplementary ones. Only the order's reservation type drops them for
  good: a status sets `DokumentZK.TypRezerwacji` (`StatusDokumentuOfDokumentZKSet`), whose handler
  (`TypRezerwacjiOfDokumentZKChanged` → `ZmienTypRezerwacji` → `ZmianaTypuRezerwacji(pozycja, null)`) removes the
  supplementary and the main reservation of every line. That is "Bez rezerwacji" in Subiekt.
- `release` of a ZK with a reservation type now sets a ZK status that reserves nothing, has no stock effect and neither
  cancels nor closes (the only one, or `statusId` among the candidates listed in `statusCandidates`), for the whole
  order. Nexo's copy must hold the new status and type before the save. Refused: an order whose current status cancels
  or closes it (a new status would undo the cancel or reopen it), whose status cannot be read, or whose lines hold
  nothing. Chosen lines (`symbols`) of an order with a partial reservation status are refused (the save would turn them
  into supplementary reservations); chosen lines of other reserving orders, a ZK whose status reserves nothing and every
  other document are released line by line as before. A line by line release of a document that still reserves is
  refused before the save when a chosen line has a supplementary reservation.
- `restore` of a ZK whose status reserves nothing (e.g. after such a release) needs `statusId` of a reserving ZK status
  (the release's `statusBefore`), and Nexo reserves the lines by the type of that status. Other documents and reserving
  orders: line by line as before.
- Every answer lists what each line holds before (`linesBefore`: delivery, stock, supplementary), what Nexo's copy holds
  after the change and before any save (`linesOnCopy`, dry run too), the products' counters (`countersBefore`:
  `IloscZarezerwowanaIlosciowo`, `IloscZarezerwowanaDostawowo` over their warehouses), `method`, `statusBefore` and
  `statusAfter`. After a save lines and counters are read back (`linesAfter`, `countersAfter`). A release answers 500
  with `notReleased` when a released line still holds anything or a product's counters dropped by less than its released
  lines held (a reservation the line no longer links but that stays open). `Zapisz()` throwing answers 500 with
  `saveFailed` and the data read before, and `MoznaZapisac = false` refuses an `apply` before the save. The endpoint is
  scoped to the API key's branches (404 outside them), as the other document writes.
- **`GET /api/inventory/reservations` lists every open reservation** (`Rezerwacje`, `Ilosc > IloscZrealizowana`) whatever
  holds it: a line of any document type (its own reservation or the supplementary one, `isSupplementary`), an inventory
  count (`inventoryId`), or nothing the model links. It used to read only `PozycjeDokumentu.Rezerwacja` of ZK and
  returned 0 rows on 16.12 with 81 reserved by quantity on 21 cards. Before answering, the full listing is checked
  against the counters: per product the open quantities must equal `IloscZarezerwowanaIlosciowo +
  IloscZarezerwowanaDostawowo` over its warehouses (with `productId`, that product only); a difference answers 500 with
  the products, never a shorter list. The two queries are not one snapshot, so a difference is read once more before the
  500. A key limited to branches sees every reservation (the list stays complete), but a document outside its branches
  only by type symbol: no id, number, customer or line. **Breaking:** `id` is now the reservation (`Rezerwacje.Id`, a line
  can hold two); the line is `lineId`. New: `sourceDocumentSymbol`. Invalidated documents are no longer skipped (a
  reservation they still hold counts on the counters).
- `GET /api/customer-orders/{id}` (and the order lines elsewhere): `isReserved`, `reservedQuantity` and
  `reservedQuantityInBaseUnit` include the supplementary reservation, `supplementaryReservedQuantityInBaseUnit` shows it;
  a line held only by it has `reservationKind: stock`.
- Tests: `ReservationRulesTests` (method per document, reservation type and current status, status choice, read-back of
  lines and counters, checksum with the numbers of ZK 2026/07/3). Run on macOS in a net9.0 harness of the same two files
  (20 passed, also with `LC_ALL=pl_PL.UTF-8`); the bridge and the test project build against SDK 63.0.0.9652 with no
  warning in the changed files. Not run yet: the Windows contract tests, and anything against the database (the reads
  and the status path are verified only through IL).
- Not covered: a reservation held by another document type with a partial reservation status (e.g. an FS) is still
  refused line by line, with a pointer to Subiekt; the bridge changes the status of a customer order only.

### Fixed (2026-12-17) - gate-B round 2 of the SDK 63 follow-up (#132)
- `SdkErrors.BySeverity` listed a message once with the severity of its first entry, so an error sharing a warning's
  text could end up as a note and a compensation dry run passed where Nexo refuses. A shared text now blocks if any of
  its entries does. Tests with real `DataErrorInfo` entities: an ignored member leaves a warning as a note, another
  error still blocks, an error with a warning's text blocks.
- `scripts/setup-sdk.ps1`: "source not found" lists the fallback folders skipped for another SDK release (it used
  `Write-Error`, which under `ErrorActionPreference=Stop` ended the script before any hint), and the script exits 1
  when required DLLs are still missing (it exited 0). Version paths read with `-LiteralPath`.

### Changed (2026-12-17) - SDK 63.0.0.9652
- **Breaking: the bridge targets nexo SDK 63.0.0.9652 and needs Nexo 63.0.0** on its host and database (README,
  `scripts/setup-sdk.ps1`). Deploy it after the Nexo upgrade, in the order in README "Wersja na hoście i aktualizacja
  Nexo": stop the bridge, back up the database, upgrade Nexo, build clean (`src\bin`, `src\obj`, `src\lib\nexo-sdk`
  removed), start, check `GET /api/health/version`, `/api/health/sdk-version-check` and `/api/health/sfera`. The last
  code on SDK 62.0.0.9537 is `b286e93` (first parent of the merge tagged `sdk-63.0.0.9652`; the older tag
  `sdk-62.0.0.9537` marks the start of 62, not its end). Rolling back also needs the pre-upgrade database backup and
  Nexo 62: the database conversion is one-way.
- Reviewed, read-only: InsERT's `ZmianyAPI_62.0.3_63.0.0.txt` and `ZmianyModeluDanych_62.0.3_63.0.0.txt` item by item,
  the public metadata and normalised IL of every referenced assembly plus `EgzekutorMagazynowy` and `Dokumenty.SQL`,
  every `dynamic`, reflection and name-string member the bridge uses, every column its SQL reads, and the enum values it
  stores (62.0.0.9537 → 63.0.0.9652). The warehouse engine (`EgzekutorMagazynowy`, 1157 methods), dispositions, the
  quantity-reservation bypass, `IDokumentRezerwujacy`, cost corrections, realization, numbering and period locks are
  unchanged in IL. All 1289 static SDK references of the bridge exist in 63. Build on macOS against 63: 0 errors, no
  new compiler warnings, same assembly-version conflicts as on 62. The 63 DLLs still target .NET 8 and reference the
  same SqlClient, `Microsoft.Extensions.*` and `ConfigurationManager` versions.
- SDK 63 drops Enums.NET, MathNet.Numerics, Microsoft.IO.RecyclableMemoryStream, Microsoft.Xades, NPOI.*, SixLabors.*
  and `InsERT.WebServices.Client.Sts.VM.3.0.17`, and adds `InsERT.Moria.WooCommerce(.Configuration)` and PdfiumViewer.
  None is referenced by the bridge; no 63 DLL references a dropped one, so stale copies in `bin` are never loaded.

### Added (2026-12-17) - the SDK release of the build is checked at startup (COD-5161)
- The build bakes the Nexo SDK it is built on into the assembly (`AssemblyMetadata` `NexoSdkVersion`: `ProductVersion` of
  `InsERT.Moria.Sfera.dll` in `NexoSdkPath`, without "+hash", read by an inline MSBuild task). The startup SDK sync
  (`Sfera:AutoSyncSdk`) still picks the newest deployment, but logs an error when it is another release than the
  build's (a newer Nexo installed before the database conversion), on the console and again through the host's logger;
  a build without the release logs a warning. Startup is not refused.
- `GET /api/health/version`: `builtSdkVersion`; `sdkMismatch` (the bridge runs on another release: the SDK it loaded or
  the deployment the sync picked at startup); `installedSdkMismatch` (the newest deployment on the host now differs, so
  the next start would load it). `GET /api/health/sdk-sync` and `/api/health/sdk-version-check` carry `builtSdkVersion`
  and `sdkMismatch` for their deployment.

### Fixed (2026-12-17) - SDK deployment picked by its real version
- `NexoSdkSynchronizer` ranked Nexo deployments by `FileVersion` of `InsERT.Moria.Sfera.dll`, which is 1.0.0.0 in every
  release (obfuscated); only `ProductVersion` carries "63.0.0.9652+hash". Every deployment tied and the folder with more
  DLLs won: after the upgrade an old 62 folder (600 DLLs) would beat the 63 one (592) and its binaries would be copied
  over the 63 ones. The product version now wins, the file version is a fallback (`SdkVersionOf`). Only folders with at
  least half the DLLs of the largest one compete (`ChooseDeployment`), so a partial folder never wins on version alone.
  Tests in `NexoSdkVersionTests`. `GET /api/health/sdk-version-check` runs the same folder search, but reads more
  configuration than startup does (startup: `appsettings.json`, `Sfera__NexoInstallPath`, `NEXO_INSTALL_PATH`). Without
  this build, `Sfera:NexoInstallPath` set from one of those to the exact 63 `Binaries` folder avoids the pick.
- `scripts/setup-sdk.ps1` stops unless its source is SDK `-ExpectedVersion` (63.0.0.9652, read from the Sfera
  `ProductVersion`; it printed the always-1.0.0.0 `FileVersion` before), skips fallback folders of other releases, and
  recovers missing DLLs only from folders of the same release. `-AllowOtherVersion` overrides.

### Fixed (2026-12-17) - compensation dry run refused on warnings
- `IObiektBiznesowy.Bledy` (`BusinessObject.InvalidData`, same IL in 62.0.0.9537 and 63.0.0.9652) holds only entities
  with at least one Error-severity entry, each with all its entries, and `MoznaZapisac` is `!InvalidData.Any()`. A
  non-empty list is Nexo's own "cannot save", so the pre-save checks of a correction settlement and of bank dry runs
  stay as they were; the SDK 63 KSeF collective-identifier warnings reach them only next to a real error.
- The compensation dry run ignores the save-only `WalutaWartosci` error; warnings or info left on the same entity still
  refused it. `SdkErrors.BySeverity` splits that rest by `[DefaultSeverity]` on the entry's exact type, read as Nexo
  reads it (`inherit: false`, none → Error): errors refuse, warnings and info are logged.

### Changed (2026-12-17) - KFZ KSeF number lookup normalised
- KFZ `ksefNumber` is looked up normalised by Nexo's own `WalidatorNumeruKsef.NormalizujNumerKsef` (63 stores KSeF
  numbers that way: other dashes → `-`, trimmed), so a number typed with an en dash finds the document that holds it.

### Notes (2026-12-17) - SDK 63 behaviour the bridge passes through
- Products: new split-payment warnings for CN codes and "own assessment" (the PKWiU one was already a warning in 62,
  63 renames it); none blocks a save.
- KFZ: `VatPodlegaOdliczeniu` is no longer recalculated on a date change of a non-collective purchase correction;
  the dates writer reports the before/after values it reads.
- KSeF numbers: every number is registered in `OplaconeNumeryKSeF`; a changed document KSeF number is copied by SQL to
  payments settled only with that document. Sending can be cancelled with a reason; FA schemas are unchanged.
- An FS realizing a WZ zeroes the WZ's uninvoiced amount by a SQL `UPDATE` after save. ZPM/ZPR get an edit lock once
  their automatic warehouse document is booked. A company save warns about PKD 2007 (PKD 2025 from 2027).
- Nothing new for ZK reservations: the complementary quantity reservation still has no SDK member to list or release it.

### Reverted (2026-12-14) - #128 (resolve the outcome of a throwing `Zapisz()`)
- Reverted before the next deploy: after a throw that happened after the commit, a missed lookup would call
  `ZwolnijNumer` on a confirmed number, which Nexo frees (`ZrodloNumerow.UsunNumer`) - a duplicate document number.
  Back to #125: a reserved number is kept whenever `Zapisz()` throws (500 "outcome unknown"); the manual recovery is
  GET by-number, then `POST /api/health/reconnect` or a graceful restart if absent. A reworked version follows.
### Changed (2026-12-13) - document cancel and delete: gate-B follow-up of #123
- Breaking: `POST /api/documents/{id}/cancel` and `DELETE /api/documents/{id}` are off unless `DocumentRemoval:Enabled`
  is `true` (both 404, as on a bridge without them; capabilities omit `documentRemoval` and `documentRemovalFields`).
  The template and development settings ship it `false`.
- Breaking: an FS is no longer cancelled (400 "Issue a correction (KFS)"); capabilities list `cancel: [FZ, PZ, WZ]`.
  The conditions for bringing it back are in `docs/BRIDGE-EDIT-CAPABILITIES.md` 3.4.
- Any settlement or payment refuses cancel and delete (was: only settled or tied ones, non-deferred payments or ones
  with a finance document); `validateOnly` says so.
- The links read before cancel, delete and `PUT /api/documents/{id}/party`, and again on Nexo's copy, include automatic
  WZ/PZ/KWZ/KPZ (`DokumentHandlowy.Automatyczne*`), the trade document of an automatic WZ/PZ (`DokumentZrodlowy`),
  `DokumentyRW`, `DokumentyDS`, `PozycjaDlaKtorejDokumentZwiekszaKoszt`, `NotyKorygujace` and `OdbiorSprzedazy`; any
  refuses (new relations in `linkedDocuments`: `automatic`, `automatic-of`, `warehouse-document`, `adds-cost-to`). An
  FS/FZ with a stock effect of its own is refused.
- Cancel of a PZ or WZ is refused unless the stock effect Nexo plans for the cancelled copy is `Brak`; `stockEffects` is
  worded from that planned value. Removing a PZ in stock is refused when a product's free quantity
  (`IMagazynier.IloscWolna` on its day and with no date) would fall below zero (`freeStock`).
- The reason is kept: every save first appends an `attempt` line to an append-only JSON-lines audit log
  (`DocumentRemoval:AuditLog`, default `%ProgramData%\NexoSferaApi\audit\document-removal.jsonl`), then the outcome;
  no line, no save (500, `saved: false`). Cancel also appends "Unieważniono przez API … (klucz …): reason" to the notes
  (`Uwagi`, `cancelNote`), read back after the save.
- `saved` is stated on every answer of cancel, delete and `PUT /api/documents/{id}/party` (envelope and `data`): true
  after `Zapisz()` succeeded (also with `notKept`), false for 400, 404, 409 and `validateOnly`, absent when `Zapisz()`
  threw; model-binding 400s carry `saved: false` (`StatesSaved`). `data.saved` was false after a throw.
- The `PATCH` refusal of a cancel status names the symbols `POST {id}/cancel` takes and that the bridge must enable it.
- Once Nexo holds the document (`Znajdz`), its facts are read again in SQL and on Nexo's copy (KSeF status, settlements,
  payments, stock taken from its deliveries, status, number, gross total); any change since the first read, or any
  refusal true only now, refuses (a bank import settling a payment meanwhile).
### Added (2026-12-13) - stock of every product at the end of a day (`GET /api/inventory/stock-history`)
- Read only. Per product of a warehouse (`warehouse`, default MG), at the end of `date`: `receivedQuantity`
  (Σ `Przychody.Ilosc` dated up to the day, returns and transfers in included), `issuedQuantity` (Σ `Rozchody.Ilosc`
  of real issues, `Wydanie` set, dated up to the day, taken from those receipts), `stockQuantity`, `receivedValue`,
  `issuedCost`, `stockValue` (PLN at the delivery's cost on the day: last cost correction dated up to it, else the
  original cost, plus additional costs per unit), `unit` (warehouse unit), `receiptRows`, `issueRows`. Header:
  `movementsBefore` (D + 1 day, 00:00), `dateField`, `rule`, `totals` over all pages, `warnings`, `readAt`.
- The rule is Nexo's "Remanent na dzień" (`RaportRemanentuNaDzien.PobierzDaneWstepneZoptymalizowane`, read in IL):
  reservations and dispositions (`Rozchody` without `Wydanie`) never count. Like the report, movements Nexo still
  holds for cancelled documents (`StatusDokumentu.Uniewazniony`) count; they are listed as a warning in
  `cancelledDocumentMovements` with the rows, the documents and the quantities per product (expected empty).
- `productSymbol` (one card, zeros when it has no movement), `page`/`pageSize` (default and at most 20000: the whole
  warehouse in one call; products by symbol), `onlyNonZero`. A key limited by `AllowedBranches` reads a warehouse when one of the units using it
  (`Magazyn.JednostkiOrganizacyjne`) was granted, or when no unit uses it (it belongs to no branch: the read rule of
  #126); otherwise 404 with the text of a missing warehouse. Cancelled documents outside the key's branches are counted,
  not named; one without a unit is named.
- `groupBy=documentSymbol` (with optional `from`, default the first movement): each item carries `byDocumentSymbol`
  (received and issued in [from, date] per `Dokument.Symbol` of the line holding the movement: the `Zwrot`'s line
  for a return or a transfer in, which keeps the moved lot (MMP; MMW for the issue out); `unknown` for a receipt made
  from an issue without a `Zwrot`, whose lot's delivery is another document; the delivery's line for other receipts;
  the issue's line for issues; `unknown` when none), `periodReceivedQuantity`, `periodIssuedQuantity` and
  `breakdownAddsUp` (false when the breakdown does not add up to the period's movements counted without documents,
  e.g. a delivery held by two lines). `totals.byDocumentSymbol` sums only the products whose breakdown adds up; the
  others are in `totals.unreliableByDocumentSymbol`, with `totals.breakdownAddsUp` and
  `totals.productsWithUnreliableBreakdown`; warnings likewise.
  The stock figures always count from the first movement; without `groupBy` neither the breakdown nor the period
  sums are read.
- Typed LINQ over `IMagazynier.Dane.Przychody()`/`Rozchody()` and `sfera.Dokumenty()`, at most 6 SQL queries (9 with
  the breakdown), sums in `GROUP BY`; no `dynamic`, nothing opened or saved. One call holds the SDK thread and each
  query runs under the SDK's SQL command timeout (ADO.NET's 30 s when unset, [unverified]); over it, a 500.
  Background, first-use protocol (off-hours, one call at a time; today's full list against `GET /api/inventory/stock`,
  then one year-end's full list against Nexo's "Remanent na dzień" export, quantity exact and value within 0.01 zł
  per product) and the [unverified] list:
  `docs/stock-history.md`.
### Security (2026-12-13) - branch scope of document reads
- Deploy precondition met: the owner confirmed that WolfFire's API key is granted DMs and IT. WolfFire
  (`SyncDocumentDetailsFromNexoJob`) takes a 404 on `GET /api/documents/{id}` for a deleted document and cancels its
  copy of the document when a 404 comes again 20 h or more later (COD-950/COD-965), so a key limited to fewer branches
  than WolfFire's documents would cancel them in WolfFire. Shipped in #122, taken out by #124 before this confirmation.
- `GET /api/documents/{id}` and `GET /api/documents/{id}/associations` see only the API key's branches: a document outside
  them answers 404 with the text of a missing one (`Document {id}: not found, or not in a branch this API key was
  granted.`, now also for a missing document; it was `Document with ID {id} not found`). A linked document outside them
  is left out of `relatedDocuments` and of the associations list, and `message` says how many were; a correction of a
  document outside them keeps `correction` without the original's id and number.
- `GET /api/inventory/lot-trace`: for a key limited to branches, a document of another branch keeps its place, type and
  quantities but not its number ("WZ in a branch this API key was not granted"), as `line-links` answers it.
- A document without a unit (`MiejsceWprowadzeniaId` null) belongs to no branch: these reads show it to every key. A
  document whose unit has no symbol, or whose unit cannot be read, stays hidden from a limited key. The writes still
  answer a document without a unit 404 for a key limited to branches. A key without branches sees everything, as before,
  with no extra query.
- `GET /api/documents/{id}/line-links` follows the same rule: the document asked for and every linked document without a
  unit are read whole by a limited key (they were hidden, `accessible: false`, and the document asked for answered 404);
  a unit without a symbol stays closed.
- `GET /api/documents/{id}/associations` is whole or not answered: a related or realizing document that cannot be
  mapped, or one read without its id, answers 500 "Associations could not be read; nothing reliable to list." with the
  cause in `errors` (it was logged and left out of a 200). WolfFire (`SyncOrderLinksFromNexoJob`) takes a 200 as the
  complete list and deletes every link missing from it; after a 5xx it keeps the links and retries. A failure to read
  the associations (`Skojarzenie`) answers the same 500, and a 500 now carries that message instead of "Error getting
  document associations".

### Fixed (2026-12-13) - gate-B follow-ups for FZ-from-PZ, purchase corrections, line links and number reservation
- Breaking for error handling: a reserved number is no longer given back when `Zapisz()` throws. `POST
  /api/documents/sales-invoice` and `receipt` (`documentNumber`), `customer-order` and `purchase-invoice`
  (`reserveNumber`) give it back (`ZwolnijNumer`) only on a refusal before `Zapisz()` or when `Zapisz()` returned false.
  A throw (the commit may have happened) keeps the number and answers 500 without `saved`: "Saving the ... threw: the
  outcome is unknown, it may be saved as FS 2024/06/24. Check GET /api/documents/by-number/... before retrying; the
  number is kept, not given back.", with `number: ... (kept)` first in `errors`. FS and PA answered such a throw with 400
  when Nexo had validation messages; every throw is now 500 (the ILUO migrator treats 5xx as an unknown outcome and looks
  the import up before retrying).
- `POST /api/documents/purchase-invoice/from-receipts`: after the save, an FZ-PZ document link (`DokumentyRealizowane`)
  that misses a requested PZ or names one not requested, or that cannot be read back, is 500 `notKept` with the saved
  id, as a line-level miss is (it was a "Saved, but..." warning with 201). Quantities are the same when they round to the
  same value at Nexo's 6 decimals (two stored values 0.000001 apart were taken as equal). A PZ line with a positive
  quantity and a base-unit quantity of 0 or less counts as unknown and refuses. A realization record holding the
  line-unit quantity (2 boxes of 12 instead of 24) is `notKept`: `RealizacjaPozycji.Ilosc` is in the base unit.
  Production confirmed the records keep `Ilosc` 0 after the save (FZ 2023/01/2, `recordQuantity` 0.0, 13.12.2026).
- Purchase corrections (KFZ, KPZ): the KSeF date warning recognises a Polish NIP by the supplier's registration country
  (`Podmiot.PanstwoRejestracji`) and, without one, by the NIP check digit, not by ten digits alone. The VAT table may be
  max(0.05, 0.01 × (changed lines + VAT rates)) from the line sums (was max(0.05, 0.01 × changed lines)). A linked line
  whose delivery (`PozycjaDokumentu.Przyjecie`) or link collections cannot be read refuses; the delivery was silently
  dropped.
- `GET /api/documents/{id}/line-links`: every reference has `purchaseInvoice`, true for a purchase invoice or its
  correction by document type (`Konfiguracja.TypDokumentu` in `TypDokumentu.Zakup`), whatever its symbol (a VAT RR
  invoice counts); a PZ line is invoiced through `sourceLine.purchaseInvoice`, not through the FZ/KFZ symbols. A return
  whose `returnLine` is hidden by branch withholds its `receiptId` too (`deliveriesIn[].receiptId` is now nullable).
  Documented: a link to a cancelled document (`cancelled: true`) is unknown, to be checked by hand (IL: saving a purchase
  invoice cancelled deletes its realization records except the automatic warehouse line's link; not checked on data);
  `lineBaseQuantity: null` is unknown, not 0.

### Added (2026-12-13) - cancel and delete a document (`POST /api/documents/{id}/cancel`, `DELETE /api/documents/{id}`)
- Typed (`DocumentRemovalWriter`, `DocumentRemovalRules`), one document per request, no cascades. Cancel: FS, FZ, PZ, WZ,
  with the cancel status of the document's type (`StatusDokumentu.Uniewazniony` whose `TypyDokumentow` holds its
  `Konfiguracja.TypDokumentu`; `statusId` when Nexo has several), set on Nexo's copy so Nexo's own status handlers run;
  the number stays. Delete: FZ, PZ, WZ (an issued FS is cancelled, not deleted), through Nexo's `MoznaUsunac` and
  `Delete()` on the copy (`IPrzyjecieZewnetrzne.Usun(UsuwaniePlatnosci)`, `IWydanieZewnetrzne.Usun(UsuwaniePlatnosci)`,
  `IBusinessObject.Delete()` for an FZ), then one `Zapisz()`; Nexo gives the number back to its counter.
- Body (both): `expectedNumber`, `expectedGrossTotal` and `reason` required to save (409 on a different number or total,
  the number first), `statusId` (cancel only), `validateOnly` (Nexo cancels or deletes its copy, nothing saved); unknown
  fields refused.
- Refused (400, every reason at once): KSeF (number, status outside the #120 allowlist, e-invoices, offline form),
  settled or tied settlements, payments not deferred or with a finance document, booked (`StatusKsiegowy` 3–5) or sent
  to the accounting office, any date in a locked period (Subiekt or accounting), an exported JPK_V7 covering an FS/FZ,
  corrections, cost corrections, linked documents either way (also on Nexo's copy), issues or reservations from the
  document's lots, already cancelled, other symbols; anything unreadable refuses. Branch scope: 404 as for a missing
  document.
- Read back in SQL after the save: cancel → cancel status, same number, the stock effect Nexo planned; delete → gone;
  otherwise 500 with `notKept` and the id. Settlements left after the save are reported as warnings.
- Capabilities: `documentRemoval` (`cancel`/`delete` → symbols), `documentRemovalFields`.
- `PATCH /api/documents/{id}` still refuses a cancel status; its message now names `POST /api/documents/{id}/cancel`.
### Fixed (2026-12-13) - customer id and NIP of two different cards are refused
- Every endpoint that takes a contractor by id or NIP refuses both when they name different cards (400, nothing saved):
  FS v3 (`sales-invoice`), the documents that set the customer through `SetCustomerOnDocument` (ZK, FZ, corrections
  without an original, named receipt, advance and VAT margin invoices), cash KP/KW, `POST /api/customer-orders`, ZD and
  offers (`/api/orders`), WZ and PZ. The id used to win silently over the NIP of another card. The check sits in
  `CustomerReader.ContractorByIdOrNip` (`IdNipMismatch` for the endpoints that resolve the id their own way); the MCP
  `CreateSalesInvoice` / `CreateCustomerOrder` already refused and now use the same check. BP/BW still take only one.

### Fixed (2026-12-13) - `POST /api/customers` refuses what it does not write
- A JSON property the request model does not have (also inside `address`) is refused by name (400), as on `PUT`; it
  used to be dropped while the card was created without it.
- `documentBlock: true` is refused (400): `Podmiot.BlokadaWystawianiaDokumentow` is unused in Nexo ("nie jest używane"),
  and the bridge no longer writes it. `false` (the default) writes nothing.
- A request ASP.NET refuses before `POST` or `PUT /api/customers` runs (a value over a length limit, a JSON value of the
  wrong type) is answered as `ApiResponse` with `saved: false`, `message` "Invalid request; nothing was saved" and one
  `field: message` per problem in `errors` (`StatesSavedAttribute`), instead of `ValidationProblemDetails` without
  `saved`. Every other endpoint keeps the framework's answer.

### Fixed (2026-12-13) - associations: branch scope of the writes, read-back in the list
- `POST /api/documents/{id}/associations` (the dry run too) and `POST /api/warehouse-documents/{id}/associate` see only
  the API key's branches: a document outside them answers 404 with the text of a missing one
  (`Document {id}: not found, or not in a branch this API key was granted.`, now also for a missing document;
  `POST {id}/associations` answered a missing one with 400 and `refusal`). The read-back (`applied`) was already there.
- `GET /api/documents/{id}/associations` lists the documents associated either way round ("dokumenty skojarzone",
  `relationType: related`, once each, after Nexo's own links), so an association saved by `POST {id}/associations` can
  be read back there.
- `POST /api/warehouse-documents/{id}/associate` is an alias of `POST /api/documents/{id}/associate`: a `Skojarzenie`,
  read back, only `relationType: related`. It used to add to `DokumentyPowiazane` through `dynamic` calls and save the
  whole document, with no read-back.

### Changed (2026-12-13) - docs
- `bankAccount` (`PUT`/`POST /api/customers`): when a new account makes it two on the card, Nexo itself reactivates an
  inactive main account (`RachunekBankowyPart.RachunekOfWlascicielAdded`); stated in the endpoint and model docs too.

### Fixed (2026-12-10) - product model, group, kind and linked cards through typed members (COD-1261)
- `GET /api/products/{id}`, `/by-symbol`, `/by-ean`, `POST /api/products` and `PUT /api/products/{id}` read the model,
  group, kind, custom flag, fund and linked cards only through the typed navigations (`Asortyment.Model`, `Grupa`,
  `Rodzaj`, `FlagaWlasna`, `Fundusz`, `AsortymentPowiazany`, `UslugaRec`). The dynamic mapper still read them as database
  columns (`Model_Id`, `Grupa_Id`, `Rodzaj_Id`, `FlagaWlasna_Id`, `Fundusz_Id`, `AsortymentPowiazany_Id`, `UslugaRec_Id`),
  which are not members of `Asortyment`: `customFlagId`, `relatedProductId`, `recServiceId` and `fundId` were always
  `null`.
- The kit check (`ProductReader.IsKit`: detail `isKit`/`components`, `POST /api/products/{id}/components`) uses the typed
  `CzyKomplet()`, without reflection and without the `Rodzaj_Id == 2` fallback.

### Changed (2026-12-10) - product detail (COD-1261)
- Breaking: `parentProductId` is renamed `additionalFeeProductId`. It always held `Asortyment.AsortymentId`, the linked
  additional fee card, never a parent; a variant points at its model through `modelId`.

### Added (2026-12-10) - product list and detail (COD-1261)
- `modelSignature` (`Model.Sygnatura.PelnaSygnatura`).

### Added (2026-12-10) - line-level links and deliveries of a document (`GET /api/documents/{id}/line-links`)
- Read only. Per line of a saved document: the lines of other documents it realizes (`realizes`,
  `PozycjaDokumentu.PozycjeRealizowane`) and that realize it (`realizedBy`, `PozycjeRealizujace`), each
  `RealizacjaPozycji` with its quantity, the other line's `lineBaseQuantity`, kind (`TypRealizacjiPozycji`) and `active`
  (`Istnieje`); the warehouse ↔ commercial pair (`sourceLine` = `PozycjaZrodlowa`, `automaticLine` =
  `PozycjaAutomatyczna`); corrections (`corrects` from `PozycjaKorekty.PozycjaOryginalna` / `PozycjaKorygowana`,
  `corrections` = `WszystkiePozycjeKorekt`, on the original line only); the deliveries it brought in (`deliveriesIn`:
  every receipt of its lots, `Przyjecie.Partie[].Przychody`, returns of its goods included with the returning line, and a
  returning line's own `Zwroty[].Przychody`, each with `taken` and `remaining` as `lot-trace` computes them) and took from
  (`deliveriesTaken`, gross: `Wydanie.Rozchody` with the delivery, lot and the receipt line that brought the lot in);
  `cancelled` (`StatusDokumentu.Uniewazniony`) on the header and every linked line.
- Answers, before a write on a PZ, FZ, WZ or FS, "is this PZ line invoiced, by which FZ line, and has its stock left?"
  (gap 9 of the SDK 62 gap report, seed 2). Invoiced = an `active` record of kind `realization`, or a `sourceLine` on an
  FZ/KFZ line (an automatic PZ may have no record). A record's `quantity` may be 0: on PZ→FZ nothing in the SDK sets
  `RealizacjaPozycji.Ilosc` (#118); what it covers is `lineBaseQuantity`. `GET {id}/associations` and
  `relatedDocuments` stay document-level.
- Paged by line number (`page`, `pageSize` 1–500, default 100) or one line (`lineId`). A document outside the API key's
  branches is a 404 with the same message as a missing one; a linked document in another branch keeps its link, type
  symbol, `cancelled` and quantities but not its id, number, line id, `lineBaseQuantity` or the stock ids that lead to it
  (`accessible: false`), so a PZ invoiced in another branch is not reported as uninvoiced.
- Where the SDK model has one reference but the database documents no unique key (`PozycjaAutomatyczna`,
  `PozycjaKorygowana`, `Przyjecie.PozycjaDokumentu`), a second row is a 500 naming the rows; the bridge never picks one.
- Typed LINQ over `Dokumenty().Dane`, run as SQL, no business object opened and no lazy loading: at most 9 queries per
  request whatever the number of lines (header with the line count, the page, one per kind of link for the whole page,
  and the three stock queries only when a line of the page has a receipt, a return or an issue); not one snapshot, so
  read again right before a write. New controller file; `DocumentsController` is unchanged. Not run against a Nexo
  database (see the PR's unverified list).

### Changed (2026-12-10) - `PUT /api/documents/{id}/party` after review
- Same taxpayer only: the card the role names now and the target must carry the same NIP (`CustomerNipRules.Normalize`),
  neither empty, and the role must not be empty; otherwise 400 saying that a different buyer needs a correction (FS) or is
  another supplier's invoice (FZ), out of scope. A printed NIP (`PodmiotWybrany`) that differs on Nexo's copy refuses; a
  changed printed name or address (`AdresKontrahenta`) is a warning with both values. `mainPartyAfter` (now with
  `address`) is filled from Nexo's copy with `validateOnly`.
- Links fail closed and include `DokumentPowiazany` both ways (a WZ points to its FS, a PZ to its FZ): counted and listed
  in SQL, refused when any or when unreadable, and counted again on the opened copy. `DocumentLinks.Read` is no longer
  used here.
- KSeF fails closed: only `DoWyslaniaNieWygenerowano`, `NieDotyczy` and `NiePodlegaWysylce` pass, an unreadable status
  refuses; deleted e-invoices, `PowiazanieZDokumentemElektronicznym`, `ReczniePowiazanyDokumentElektroniczny` and offline or
  emergency invoice forms (`FormaFakturyNienatychmiastowa`) refuse.
- The content guard also compares the tax id kind, `ProceduryJpkVat`, `TypDokumentuJpkVat`, `PrzyczynaZwolnieniaVAT`,
  both exchange rates, `WyliczenieVAT`, `PodlegaDeklaracjiIntrastat`, `RachunekBankowyKlienta` and each payment's form.
- A settlement tied to a bank order, a collection document, an assignment, an accounting note, a compensation proposal,
  a VAT/KPiR/EP/ZPiK/OSS entry or accounting document lines refuses. Its `RachunekBankowySplaty` is read before and after
  (`settlements[].repaymentAccountIdBefore/After`); a moved one is `notKept`.
- `changed: false` still checks the saved state (`PodmiotWybrany` of `Podmiot`, settlements on the financial party) and
  answers 500 with `notKept` when it does not hold. Nexo's `PodmiotFinansowy` must match the bridge's table before a
  save with a settlement.
- An unreadable `MoznaZapisac` refuses. Discarding Nexo's copy and the read-back after a successful `Zapisz()` can no
  longer turn a saved document into an unexplained error: both answer "saved" with the document id.
- An exported or sent JPK_V7M/V7K covering a date of an FS or FZ is a warning.
- Second review: Nexo clears `RachunekBankowyKlienta` when the main card leaves an FS or FZ; the bridge puts back the new
  card's active account with the same number (a warning), compares the account by number and reads it back, and refuses
  with "add account … to card …" when the new card has none. A liability repaid by bank whose repayment account belongs
  to another card than the new financial party refuses before the save (Nexo would clear it). `expectedNumber` is
  checked before the replay, so a wrong id answers 409. The printed NIP of the recipient (`OdbiorcaWybrany`) and the
  payer (`Platnik`) is guarded like the main contractor's. The shared NIP must be a Polish NIP with a valid check digit
  or an EU VAT number with its prefix. `BankAccountNumberRules.cs` is a byte-identical copy of the file #115 adds.

### Added (2026-12-10) - `PUT /api/documents/{id}/party`: move a party role to another contractor card
- New endpoint. It moves one role of a saved document to another card:
  - FS: `buyer`, `recipient`, `payer`;
  - WZ: `recipient`, `buyer`, `payer`;
  - FZ: `seller`;
  - PZ: `supplier`.

  Body: `{role, contractorId, expectedContractorId, expectedNumber, validateOnly}`. Typed through Nexo's party service
  (`PodmiotyDokumentu.SprobujUstawic…WedlugId`), all or nothing, one `Zapisz()`. Meant for moving documents off a
  duplicate card before it is deleted, and for wrong-customer documents from the ILUO migration.
- On an FZ the invoice's contractor is the **seller** (`UstawSprzedawceWedlugId`). `UstawDostawceWedlugId` sets a
  separate "other supplier" and leaves `Podmiot` unchanged [IL]. `docs/BRIDGE-EDIT-CAPABILITIES.md` 3.2 said otherwise
  and is corrected. `supplier` on an FZ is refused with a pointer to `seller`.
- Refused with 400 before the document is opened:
  - cancelled;
  - KSeF number, sent KSeF status, or an e-invoice;
  - settled or partly settled, a payment that is not deferred, or a finance document;
  - `StatusKsiegowy` 3–5;
  - any document date in Nexo's locked period, or a lock that cannot be read;
  - corrections;
  - any linked document (listed);
  - a target card that is missing, inactive, undefined or one-time.

  409 when `expectedNumber` or `expectedContractorId` does not match. A document outside the key's branches answers 404.
- Nexo's reading of every role (`DokumentPodmiotExtensions`) must match the SQL facts. After the change, refused with 400
  when:
  - the requested role does not end on the card;
  - another role moves anywhere other than from the previous card to the new one (the payer following the buyer is
    allowed and reported in `followedRoles`);
  - amounts, currency, calculation method, transaction, price level, VAT flags, invoice form, lines or payments would
    change.
- Read back in SQL after the save: every role, `PodmiotWybrany`, the totals, and each settlement's `Podmiot` against the
  document's financial party. Any difference is 500 with `notKept`. `remainingReferences` lists fields still naming the
  previous card.
- Capabilities: `documentPartyRoles`, `documentPartyFields`.
- `src/Helpers/PeriodLock.cs` is a byte-identical copy of the helper PR #117 extracts; whichever merges second keeps one.
- Not run against a Nexo database. The [unverified] list and the first-use protocol are in
  `docs/BRIDGE-EDIT-CAPABILITIES.md` 3.2.

### Changed (2026-12-09) - Typed purchase corrections: KFZ rewritten, KPZ added
- `POST /api/documents/purchase-invoice-correction` (KFZ) is typed (`PurchaseCorrectionWriter`), all or nothing, with a
  line plan, a read-back before and after the save and `validateOnly`. The old dynamic path bound members that do not
  exist (`PozycjeKorygowane`, `Koryguj`, `IloscPoKorekcie`, `CenaNettoPoKorekcie`), so requested line changes were dropped
  and the KFZ was saved anyway; it also dropped `notes`.
- New `POST /api/warehouse-documents/pz-correction` (KPZ) for a PZ no FZ realizes, same contract.
- A line corrects a position by id: quantity change and/or net price after. A product swap takes a position to 0 and
  adds a line of another product (same unit, VAT rate, warehouse); [unverified] on a real FZ, refused by the read-back
  when Nexo does not keep it.
- A KFZ needs the supplier's correcting invoice number and dates (`externalNumber`, `issueDate`, `receiptDate`); saving
  needs `expectedNumber` (409) and `expectedGrossChange` (KPZ: `expectedNetChange`) within `tolerance` (at most 0.05).
  The expected change is compared with Nexo's VAT table (`Dokument.TabeleVat`), which must agree with the lines to
  max(0.05, 0.01 × changed lines).
- KFZ and KSeF: `ksefNumber` or `outsideKsefReason`, one required. A correction in KSeF is always refused with where Nexo
  holds it and a pointer to the KSeF import (a manual KFZ has no KSeF number for JPK and a later import would duplicate
  it); one outside KSeF (`outsideKsefReason`: foreign supplier, issued before the supplier's KSeF date, exempt until
  2027-01-01, KSeF failure) is refused when the KSeF buffer holds the supplier's e-invoice with the same number or cannot
  be read, and warns when the supplier has a Polish NIP and the correction is dated from 2026-04-01.
- Refused before Nexo: outside the key's branches (404), booked (`StatusKsiegowy` 3–5), locked period (the KFZ's warehouse
  date included), cancelled, not PLN, already corrected, an FZ whose PZ has a KPZ, a duplicate supplier correction number,
  a PZ linked with an FZ/KFZ (stricter than Nexo's lock on a KPZ linked with a purchase document,
  `ZablokujJesliJestHandlowy`), a price change on a discounted line or a gross document. Linked documents in other branches
  are counted, not named. After Nexo's calculation: goods not free on the warehouse day (`IloscWolna`), not left of the
  delivery they came from (lots' `IloscWolna`, the delivery's `IloscDostepna`, all four read; the delivery found from
  the PZ line either way of the realization), or Nexo's shortages; lines not kept; the
  expected change missed. A throw before `Zapisz()` answers 400 "nothing was saved".
- **Breaking** for the KFZ route: the request body is `PurchaseCorrectionRequest`. A correction without a corrected FZ
  (`customerId`/`customerNIP`) is no longer made, and `correctionReason`, `dryRun`, `warehouseSymbol`,
  `originalDocumentNumber`, `reserveNumber`, `refundPaymentMethodId`, `unit`, `itemCorrectionReason` are refused by name
  with the reason. The response is `PurchaseCorrectionDto`. No caller used the route (migrator, WolfFire, MCP tools).
- Capabilities: `purchaseCorrection` (both endpoints) and `purchaseCorrectionFields`; `customerNipNormalized` no longer
  lists `documents/purchase-invoice-correction`.
- `PeriodLock` reads Nexo's period lock and the date it follows; `PUT /api/documents/{id}/dates` uses it unchanged.
- First-use protocol and the [unverified] list: `docs/BRIDGE-EDIT-CAPABILITIES.md` §3.5.1.

### Fixed (2026-12-09) - `POST /api/documents/purchase-invoice/from-receipts` refused every request
- Every request was refused before `Zapisz()` with "lines: line … of PZ … is realized for 0 of 1; a partial realization
  is refused" (production 9.12, PZ MG/2023/01/2, `validateOnly`). The partial-realization check of the #112 review
  follow-up read `RealizacjaPozycji.Ilosc` before the save. On a PZ→FZ realization Nexo creates the record without a
  quantity: in SDK 62.0.0.9537 `KreatorRealizacji.Utworz` hands the quantity to the strategy, and
  `StrategiaRealizacjiPrzyjeciaDoDZ.ObsluzDodawanieOverride` only adds the document links and never calls the base
  override that sets `Ilosc`.
- Before the save, each PZ line is covered by the invoice line that realizes it: the invoice line's
  `IloscWJednostceBazowej` (Nexo sets it with the line's quantity and unit) against the PZ line's, to the 6 decimals Nexo
  stores; a consolidated line against the sum of its PZ lines. Less refuses (partial realization), more refuses, a
  base-unit quantity that cannot be read refuses. The records' quantity is no longer read before the save. Each line of
  the response carries `baseQuantity`.
- After the save, the saved lines and realization records (`RealizacjaPozycji` with `Istnieje`) are read back in SQL into
  `savedRealization` (per PZ line: base quantity, invoice lines, the invoiced base quantity, what the records hold). A PZ
  line the saved invoice does not realize, realizes twice or for less or more than the line, records holding a quantity
  other than 0 and the line's, or a realization read-back that fails, answer 500 with `notKept`, the saved invoice's id
  and `document`.
- Not verified: whether Nexo writes `RealizacjaPozycji.Ilosc` for a PZ→FZ realization during the save. No code or SQL of
  SDK 62.0.0.9537 sets it on that path, so 0 passes; the first save shows it in `savedRealization[].recordQuantity`.

### Fixed (2026-12-09) - Unsafe document endpoints refuse instead of guessing
- `GET /api/documents/by-number/{number}`, `/api/offers/by-number/{number}`, `/api/customer-orders/by-number/{number}`:
  the full number (`NumerWewnetrzny.PelnaSygnatura`) is compared exactly, letter case and surrounding blanks aside, in one
  typed query instead of a scan with `Contains` (`FS 2024/07/7` could answer `FS 2024/07/77`). Several documents with the
  number: 409 listing their ids, nothing picked. None, or only outside the API key's branches: 404. Blank: 400. `%2F` in
  the route reads as '/'. A failed query is a 500, no longer a 404. The branch filter runs on every match, no cap before
  it.
- `PATCH /api/documents/{id}`: typed (`DocumentHeaderWriter`), all or nothing, `validateOnly`, read-back, branch-scoped
  (404). Every field is checked before the document is opened; a field that cannot be written refuses the request (400,
  nothing saved) instead of 200 "with some warnings". Refused: `dueDate` (the term is the payment's: `PUT {id}/payment-terms`
  or, for an FZ, `PUT {id}/dates`), `description` (no `Opis`; it used to overwrite `Tytul`), `wystawilaOsobaId` (the
  member, `WystawilaOsoba`, is an `Osoba`; the id was looked up among contractors and never bound, and which `Osoba` an
  employee id stands for is not verified), unknown fields, `saleDate` on anything but a ZK (on a sales or purchase
  document or its correction it is the VAT tax point, and `PATCH` has no KSeF, booking or VAT period check; an FZ has
  `PUT {id}/dates`), and `statusId` of another document type, a cancel status (`Uniewazniony`), a status change on a
  cancelled document, or a status that differs from the current one in anything but `Nazwa`, `Mnemonik`, `Opis` and
  `Kolejnosc` (stock effects, reservation, automatic documents, `Zamkniety`, `Edycja`, `Zaakceptowany`,
  `ZezwalajNaNiepelnaRealizacje`, `UwzglednijIWS`, `Przejsciowy`, the statuses it gives linked documents). The status is
  checked on the opened copy. A document Nexo does not open for editing (held in Subiekt) is a 400, no longer a 500.
  `notes`-only requests behave as before.
- `PATCH /api/warehouse-documents/{id}`: opens a WZ, PZ, RW, PW or MMW through the manager of its kind and writes
  `wystawil`, `odebral`, `notes`, `externalNumber` the same way; it used to call `manager.Edytuj`, which does not exist, so
  every request failed. `externalDocumentDate` and `description` are refused (no SDK 62 member), `wystawilaOsobaId` as
  above.
- `POST /api/documents/{id}/associate` writes a `Skojarzenie` through `DocumentSkojarzenie` and reads it back; it used to
  add to `DokumentyPowiazane` on an entity and answer success without saving (`saved = true`). Only `relationType: related`;
  `realization`, `correction` and others are refused (400). Both documents are branch-scoped (404). The answer keeps its
  shape (`sourceDocumentNumber`, `targetDocumentNumber`: the bare full number) and adds `alreadyAssociated`.
- `DELETE /api/documents/{id}/associations/{targetId}` deletes the `Skojarzenie` between the two documents (either way
  round) and reads back that none is left (500 otherwise); a link Nexo keeps itself (`DokumentyPowiazane`,
  `DokumentyRealizujace`) is refused (400). It used to answer success without saving.
- `POST /api/documents/purchase-invoice` (FZ) and `POST /api/documents/customer-order` (ZK): every line is matched to its
  card (two SQL queries) before the document is created. A line without `productId`/`productSymbol`, an unknown product,
  a symbol of several cards, an id whose card has another symbol, a unit the card lacks, both prices, or a field these
  endpoints never applied (`discountPercent` other than 0, `vatRate`, `name`, `description`, `warehouseSymbol`) refuses the
  whole request (400, items listed by index). A line Nexo does not add, or whose price binds to no member, aborts the
  request unsaved. A number reserved with `reserveNumber` is given back (`ZwolnijNumer`) on every way out but a save: a
  refused line, the branch check before `Zapisz()`, `Zapisz()` false, an exception. `productId` with a `productSymbol` in
  another letter case names the same card. Lines used to be skipped and the document saved with the rest.
- `GET /api/documents/capabilities`: `documentUpdateFields`, `warehouseDocumentUpdateFields`, `numberLookup`.
- `SavedSalesDocuments.Open` removed (its only caller was the old `PATCH`).
### Changed (2026-12-09) - `PUT /api/customers/{id}` writes bank account, terms, credit limit, VAT settings, message, notes; `validateOnly`; MCP NIP lookup
- `PUT /api/customers/{id}` writes `bankAccount` (becomes the main account, `Podmiot.RachunekPodstawowy`: the card's
  account with that number, reactivated if needed, or a new one added by Nexo's `PodmiotBO.DodajRachunekBankowy`:
  active, the system currency of the card's unit of work, named after the bank branch as in Subiekt; nothing is deleted
  or deactivated; a card whose only account is not the main one is refused, because Nexo fails adding a second one
  there), `paymentTermSales` / `paymentTermPurchase` (`TerminPlatnosciSprzedaz` / `Zakup`, days 0-999),
  `tradeCreditLimit` (`LimitKredytuKupieckiego`, >= 0, two decimals, **in the card's own `WalutaLimitow`, which may be
  EUR**: the bridge does not change it; only a card without one gets the system currency for a limit above 0), the new
  `maxCreditPaymentTerm`
  (`MaksymalnyTerminPlatnosciKredytu`), `euTaxId` (`NIPUE`, letters and digits upper case, with `PodatnikUE`),
  `isEuTaxpayer`, `alwaysUseEuVat`, `vatDeductible`, `agriculturalProducer`, `displayMessage`, `messageText`, `notes`,
  `isOneTime` and `loyaltyProgramParticipant`. Same pattern as #111/#113: typed through the card's business object,
  compared on the card before `Zapisz()` (400, nothing saved), read back in SQL after it (500 with the card when Nexo did
  not keep a value). Blank text is refused, not cleared. `notes` / `messageText` are compared with line ends as "\n".
- The account number is checked before Nexo (`BankAccountNumberRules`): NRB (26 digits, "PL" optional) or IBAN, ISO
  13616 check digits; stored compact, a Polish IBAN as its NRB. `bankAccount` takes up to 42 characters (was 34) so a
  spaced IBAN fits.
- Cross-field checks against the card: an EU taxpayer needs a VATIN, `isEuTaxpayer: false` is refused while the card
  holds one, `alwaysUseEuVat: true` needs a VATIN, `displayMessage: true` needs a text.
- Still refused (400), now with the reason: `sun` (read-only in Nexo), `contractorType` (unused field), `bankName` (the
  bank is a bank's card, `RachunekBankowy.PodmiotBankowy`), `documentBlock` (unused field).
- `validateOnly` (default false) on `PUT`: applies and checks everything, asks Nexo `MoznaZapisac` (false: 400 with its
  messages; no verdict: 500), saves nothing, returns the card as it would be saved. An older bridge ignores the field
  and saves: check `customerUpdateValidateOnly: true` in `GET /api/documents/capabilities` first.
- `PUT /api/customers/{id}` refuses JSON properties its model does not have, also inside `address` (400 naming them),
  so a misspelt `validateOnly` no longer saves. Callers checked: WolfFire's `PushContractorToNexoJob` sends only
  `fullName`, `shortName`, `regon`; the ILUO migrator has no customer `PUT`.
- `saved` on every `PUT` / `POST /api/customers` response: `false` = nothing saved (400, 404, 409, `validateOnly`),
  `true` = saved (200/201, or 500 "saved, but not as requested"); absent after an unexpected 500 = unknown.
- `POST /api/customers` writes the same new fields when they differ from a new card's defaults (before: 400) and reads
  them back after the save; `sun`, `contractorType` other than Customer and `bankName` stay refused. `euTaxId` is
  checked and stored as on `PUT` (before: trimmed only); a VATIN may be sent with separators (up to 32 characters).
- `customerUpdateFields` in `GET /api/documents/capabilities` lists the new fields; `customerUpdateValidateOnly: true`
  is new.
- MCP: `CreateCustomer` goes through `CustomerCreator` (normalised and checked NIP, duplicate NIP or symbol refused with
  the card's id, all or nothing; new `firstName` / `lastName` for a person; an address needs city and postal code).
  `GetCustomerDetails` by `nip`, and the buyer of `CreateSalesInvoice` / `CreateCustomerOrder`, use
  `CustomerReader.ContractorByNip` / `ContractorByIdOrNip`, so a NIP with separators or "PL" finds the card. A missing,
  ambiguous or refused customer is now an error before anything is saved (before, the failure was only logged and the
  save went ahead without a customer); `customerId` and `customerNip` sent together must name the same card. `GetCustomerDetails` reads the payment term and credit limit from `TerminPlatnosciSprzedaz` and
  `LimitKredytuKupieckiego` (the old member names do not exist, so they were always null).

### Changed (2026-12-09) - `PUT /api/documents/{id}/dates`, third review
- Settlement: with `dueDate`, a saved settlement due date (`Rozrachunek.TerminPlatnosci`) that differs from the saved
  payment's goes into `notKept` (500). Before the save, `after.settlementDueDate` keeps the old value with
  `settlementDueDateRebuiltOnSave: true` instead of null, and no warning is raised for it.
- Period lock: read as a query (`BlokadyOkresowObrachunkowych().Dane.Wszystkie()`), so no row means no lock and only a
  real read failure refuses. Nexo locks on one configured date per document type
  (`IParametryDokumentow.RodzajDatyDlaBlokadyOkresu` → `DataDlaBlokadyOkresu.DataOtrzymania` / `DataOryginalu`); only
  that date is checked, reported as `periodLock.followsDate`. A setting that cannot be read refuses when a Subiekt lock
  is set. The new value stays strict; the old value in the locked period refuses unless `acceptOldDateInLockedPeriod:
  true`, which adds a prominent `WARNING`.
- Duplicates: refused (409) only when the change moves the issue or receipt year (the typo case); otherwise a warning.
  `expectedDuplicateIds` that match exactly the visible active duplicates turn the refusal into a warning; ids that do not
  match refuse. A duplicate in another branch refuses on a year move and cannot be confirmed; otherwise it is a generic
  warning. Branch redaction unchanged.
- VAT during the save: a VAT flag or exemption reason that changed in the save against the plan goes into `notKept`.
- VAT note: "correction for 11/2024 (art. 86 ust. 13); whether a later period within the ust. 11 window is accepted is the
  accountant's decision".
- `RequestBranch.NotAccessible` documentation names the accepted exception: the dates endpoint may say that a duplicate
  exists in another branch, never which.

### Security (2026-12-09) - `PUT /api/documents/{id}/dates`: duplicate check scoped to the key's branches
- The duplicate supplier invoice number check read every branch and named the matches (id, number, supplier number) in
  `duplicateInvoices`, the 409 message and the warnings, so a key limited to some branches could learn of invoices in
  branches it cannot see. Each match now carries its branch (`MiejsceWprowadzenia`); only matches in granted branches
  (`RequestBranch.Grants`) are named. An active match in another branch still refuses the save with 409, saying only
  "a purchase invoice with this supplier invoice number exists in a branch this API key cannot access"; a cancelled one
  there is not mentioned. The invoice's own branch was already checked first (404, one message, as other endpoints).

### Changed (2026-12-09) - `PUT /api/documents/{id}/dates` after review
- A stated `number` is reserved only after the dates are set and Nexo already moved the invoice to another counter (number,
  `IdLicznika` and period changed); otherwise it is refused and nothing touches the numbering, so `ZarezerwujNumer(int)`
  can never release the saved number.
- Another active purchase invoice (`FZ*`) of the supplier with the same supplier invoice number (case and whitespace
  ignored, any year) refuses the change with 409 and is listed in `duplicateInvoices`; a cancelled one is a warning.
- A change of `VatPodlegaOdliczeniu` or `WymagaPodzielonejPlatnosci` that Nexo makes itself is refused unless
  `acceptVatFlagChanges: true`; a changed VAT exemption reason (`PrzyczynaZwolnieniaVAT`) is reported in `changes`.
- A period lock that cannot be read refuses the change instead of skipping the check; a date on or before the
  accounting lock (`Do`) is a warning.
- Due dates in warnings: the payment's and the settlement's (`Rozrachunek.TerminPlatnosci`) due date more than 365 days
  from the issue date or after today (a leftover 2924).
- After the save, `changes`, `vat` and `warnings` are recomputed from the read-back, not from the plan.
- The VAT note says when the art. 86 ust. 11 window has passed (for 11/2024 long ago) and that the deduction then needs a
  JPK_V7 correction for the period or one of the three following ones (ust. 11 and 13); the accountant decides.
- A replay whose dates are already as requested but whose number still carries another period is a warning.

### Added (2026-12-09) - correct the dates of a saved purchase invoice, renumbered by Nexo (`PUT /api/documents/{id}/dates`)
- For year typos such as FZ 2924/11/1 (received "2924-11-08") and FZ 2024/04/62 (issued "2023-04-23"). `issueDate`
  (`DataWydaniaWystawienia`), `entryDate` (`DataWprowadzenia`, the receipt date the FZ number follows), `saleDate`
  (`DataSprzedazy`) and `dueDate` (`PlatnoscDokumentu.Termin` of the single deferred payment), typed through
  `DokumentyZakupu().Znajdz(DokumentDZ)` → `IDokumentZakupu`, one `Zapisz()`.
- Renumbering is Nexo's own (SDK 62.0.0.9537, IL of `InsERT.Moria.Numeracja.ObslugaNumeracji` and
  `Dokumenty.Logistyka.DokumentPart`): a saved document's numbering keeps its number as `OryginalnaSygnatura`; a change
  of a number element (`AnyPropertyChanged` → `ObsluzPoZmianieWartosci`) reserves a number in the counter of the new
  period, and the save (`ObsluzZapis`, editing mode) releases the old number and approves the new one. The bridge reads
  the number Nexo shows and refuses one outside the corrected period; `number` reserves a stated one
  (`IObiektNumerowany.ZarezerwujNumer(int)`, series with manual numbering only). Without a save (validateOnly, a refusal,
  `Zapisz()` false) the reservation is given back (`ZwolnijNumer`, which never releases the original number); after
  `Zapisz()` threw it is not.
- Refused with 400 and nothing saved: not an FZ, cancelled, not PLN, a KSeF number or a sent KSeF status, corrections,
  settled fully or in part, an immediate payment or a prepayment, `StatusKsiegowy` 3-5, a date (old or new) on or before
  Nexo's Subiekt period lock, a receipt date before the issue date, a number not in the corrected period, a warehouse
  date Nexo would move on an invoice with its own stock document, and Nexo's own `MoznaZapisac`. `expectedNumber` is
  required to save (409 when it differs). An invoice that already has the values: 200 `changed: false`.
- The response lists every changed field (also those Nexo changed itself), the VAT register period before and after
  with notes for the accountant (the bridge does not decide on JPK_V7 corrections), free chronological numbers of the new
  series, linked documents, booking state, period locks and Nexo's own messages. After a save the values are read back
  in SQL; one Nexo did not keep gives 500 with `notKept` (the `allowTradeCredit` pattern).
- `GET /api/documents/capabilities` → `documentDates`, `documentDatesFields`. Analysis of every write endpoint and the
  remaining gaps: `docs/BRIDGE-EDIT-CAPABILITIES.md`.
### Changed (2026-12-09) - NIPs compared normalised; `PUT /api/customers/{id}` writes contacts, address, active flag
- One NIP comparison (`CustomerNipRules.Normalize`): letters and digits only (whitespace, '-', '.', '_', '/' removed),
  upper case, a "PL" prefix before ten digits dropped; other EU VAT numbers keep their prefix. Applied to the requested and the stored NIP in
  `GET /api/customers/by-nip/{nip}`, the duplicate check of `POST /api/customers`, the NIP change of `PUT`, and the
  `customerNIP` / `contractorNIP` lookups of customer orders and bank payments. One SQL query of five columns
  (`CustomerReader.NipOwners`: a `LIKE` per distinct digit, then the exact key in memory) instead of loading every card.
  SDK 62: Nexo itself only strips ' ', '-' and '_' when the NIP is set (`Nip.UsunZnakiSpecjalne`), so a "PL" prefix,
  dots or lower case could make the same NIP look different.
- `by-nip` no longer returns the first of several cards: the only card, or of several the only active one (`message`
  names the inactive ones passed over); otherwise 409 with every card in `data` (id, symbol, short name, stored NIP,
  active). A blank NIP is 400. Customer orders and bank payments use the same rule: an inactive duplicate no longer blocks
  them, several active cards are still refused.
- `POST /api/customers` stores the normalised NIP and refuses it (409) when any card, active or not, holds it; `data`
  is the only active card, else the lowest id, and `errors` names every card.
- `PUT /api/customers/{id}` writes `email`, `phone`, `website` (made the primary contact of the kind; a different
  previous primary contact stays as a secondary one), `address` (the main address, only the fields sent; a card without
  one gets a new main address and needs city and postalCode, country Polska by default) and `isActive`, typed through
  the card's business object (`CustomerUpdater`). Partial update stays: a field not sent is not touched. Blank values
  are refused (400) instead of clearing. The NIP is written normalised and only when it changes; a NIP another card holds
  is 409 with those cards in `data`. A whitespace-only NIP is now refused (it used to clear the NIP).
- Every written field is compared with the card right before `Zapisz()` (400, nothing saved) and read back in SQL after
  it (`CustomerUpdater.SavedValues`; the phone as `GET` reports it, `Podmiot.Telefon`); a value Nexo did not keep gives
  500 with the card in `data`, as `allowTradeCredit` already did.
- The PUT field list moved from `CustomerTradeCreditRules` to `CustomerUpdateRules`; `euTaxId`, `isOneTime`, bank,
  terms, credit limit, VAT flags, notes and messages stay refused (400). `GET /api/documents/capabilities` adds
  `customerUpdateFields` and `customerNipNormalized`.
- Every document endpoint that takes a contractor NIP uses the same lookup (`CustomerReader.ContractorByIdOrNip` /
  `ContractorByNip`): sales invoice (by id through `PodmiotyDokumentu.UstawNabywceWedlugId` instead of Nexo's raw
  `UstawNabywceWedlugNIP`), customer order, purchase invoice, sales and purchase correction without an original, named
  receipt, advance and VAT-margin invoice (`SetCustomerOnDocument`), WZ and PZ (`UstawOdbiorceWedlugId` /
  `UstawDostawceWedlugId` after the bridge resolved the NIP), supplier order, offer, KP/KW. An unknown id or a NIP with
  no card or several cards is now refused (400) before anything is saved; before, the endpoints logged it and went on
  without a contractor, or took the first card with the raw NIP. An id wins over a NIP. The unused
  `WarehouseDocumentsController.SetContractor` is removed. Nexo's own `Ustaw*WedlugNIP` takes the NIP with or without
  separators, but refuses any NIP several cards hold (even with one active) and does not see a `PL` prefix.
- When Nexo refuses the resolved contractor on a sales invoice, WZ or PZ (`Ustaw*WedlugId` throws, e.g.
  `NieUdaloSieUstawicPodmiotuException` for an inactive or blocked card), the document is refused (400) with Nexo's
  message; the bridge no longer assigns `Dane.Podmiot` past the refusal. `customerNipNormalized` lists every converted
  document endpoint.
- `PUT` address on a main address held as lines (no details, or lines edited by hand, `Adres.LiniowyAktualny`):
  writing details makes Nexo rewrite the lines from the details alone, so the whole address must be sent
  (buildingNumber, city, postalCode, and street, apartmentNumber, postOffice when the address has them; a village
  address has no street) or the update is refused (400, the current lines in the message). The replacement clears a
  stale street, apartment number and post office not sent, sets `LiniowyAktualny` to false before the country (a Polish
  country on a lines-current address makes Nexo parse the details back from the old lines), and checks before the save
  that Linia1-3 are what Nexo writes from the new details (`AdresFormatter.NaFormatPocztowy`, through reflection);
  lines Nexo did not rewrite (address details filled in by hand) refuse the update (400).
- `PUT` address takes `postOffice` (`AdresSzczegoly.Poczta`, up to 64 characters): a village whose post office is in
  another town keeps it. It is written, checked before the save and read back like the other address fields.
- `PUT phone`: a phone held only in `Podmiot.Telefon` (no phone contact holds it) is first kept as a secondary phone
  contact, since Nexo overwrites `Telefon` from the primary phone contact on save.
- `PUT email` / `website`: a contact that differs only in case is the same contact (promoted, case kept); the checks
  compare them case-insensitively. Phones still compare exactly.
- The 409 of an ambiguous NIP tells the operator to check whether the cards are the same buyer first: a gmina and its
  units can share one NIP (Podmiot3 on KSeF invoices).
- Not changed: the MCP tools `CreateCustomer` / `GetCustomerDetails` and `CreateInvoice` (`DocumentTools`, Nexo's raw
  `UstawNabywceWedlugNIP`).

### Added (2026-12-09) - purchase invoice (FZ) realizing saved PZ
- `POST /api/documents/purchase-invoice/from-receipts` creates an FZ that realizes saved PZ of one supplier, as
  Subiekt's "Faktura zakupu do PZ": the lines and prices come from the PZ and no stock moves. For the ILUO migration,
  where every purchase invoice was moved as a PZ and the FZ are still missing (2023: 606 PZ, 2 FZ).
- SDK 62.0.0.9537, typed: default FZ configuration in the PZ's branch and warehouse
  (`DokumentyZakupu().Utworz(FakturaZakupuVAT, ParametryTworzeniaDokumentu)`), then
  `IDokumentZakupu.WypelnijNaPodstawiePZ(IEnumerable<DokumentPZ>, DokumentPZ, ParametryGrupowaniaDZ)` with no grouping,
  no immediate payments or prepayments carried over and no PZ remarks (the rest copied from Nexo's own
  `ParametryGrupowaniaDZ.BezKonsolidacji`). Then the requested `issueDate`, `entryDate`, `saleDate`, `externalNumber`,
  `notes`, optional `tradeTransactionSymbol` (e.g. WNT), optional non-stock `additionalItems` (transport, services; a
  stock product is refused), `Przelicz()`, and one deferred payment through the typed `IPlatnosciNaDokumencie` (`Usun`
  what the fill added, `CzyMoznaDodacPlatnosc`, `DodajPlatnoscOdroczona`, `Termin` or `TerminDni`).
- Refused with 400 and nothing saved, before anything is created: PZ of different suppliers, warehouses or branches, not
  in PLN, without lines, without `TerminFakturowania` (Nexo will not invoice them; the endpoint does not set it),
  corrected (KPZ: not supported yet), already realized, already linked to another document (`DokumentPowiazany`; refused
  as a precaution), or linked or associated to an FZ; an
  inactive, immediate or non-purchase form; an unknown transaction, product or VAT rate; an issue, entry or sale date
  after today, an entry date before the issue date. To save, `externalNumber` and `expectedTotalGross` and/or
  `expectedAmountToPay` (for WNT) are required; `validateOnly` may leave them out.
- Refused last before `Zapisz()`: an invoice whose branch, supplier, warehouse, dates, external number or transaction
  differ from the request; a line from the receipts without its realization record (`RealizacjaPozycji` in
  `PozycjeRealizowane`; an unlinked FZ is never saved), PZ lines not realized exactly once or not for their whole
  quantity (in the base unit; how it is measured: see the fix of 2026-12-09 above); a payment that is not the
  one requested; an FZ of the same supplier with the same invoice number (case and every whitespace ignored); an amount
  outside `tolerance` (default 0.00) of `expectedTotalGross` / `expectedAmountToPay`. An FZ of a supplier with the same
  NIP issued the same day for the same gross is a warning, not a refusal. A PZ that is missing or outside the API key's branches: 404, one message.
  `branchSymbol` and `documentNumber` are refused.
- `validateOnly` fills and checks the invoice, returns its lines, totals, payment and the number Nexo predicts
  (`ZrodloNumerowRezerwujace.PodajPrzewidywanyNumer`, nothing reserved), and saves nothing. A save returns 201 with the
  same description, the invoice as `GET /api/documents/{id}` shows it, `payments` and `settlement` read back in SQL, and
  `realizedReceiptIds`; a read-back or a `Dispose()` that fails after the save is a warning, never an error without the
  id (the realization read-back added by the fix of 2026-12-09 above is `notKept`, 500, with the id).
- `GET /api/documents/capabilities` → `purchaseInvoiceFromReceipts`, `purchaseInvoiceFromReceiptsOptions`.

### Fixed (2026-12-08) - sales invoices and receipts get the requested payment (supersedes #34)
- `POST /api/documents/sales-invoice` (FS) and `POST /api/documents/receipt` (PA) ignored `paymentMethodId`,
  `paymentMethod`, `isDeferredPayment` and `dueDate` and always saved Nexo's default payment (the buyer's default terms or
  the default immediate form). Root cause: `DokumentSprzedazyBO.Platnosci` returns the business object itself, which
  implements `IPlatnosciNaDokumencie.DodajPlatnoscOdroczona` and `DodajPlatnoscNatychmiastowa` explicitly, so the
  `dynamic` calls threw `RuntimeBinderException` (logged at Debug) and the default payment followed. `Dokument` has no
  `TerminPlatnosci`, so the FS `dueDate` write did nothing either.
- With a form (`paymentMethodId`, or `paymentMethod` = exact `Nazwa`, case and outer spaces ignored) the bridge adds that
  payment through the typed interface after the lines, in place of the default: `Platnosci.Usun` (anything already on the
  new document), `Przelicz()`, `Platnosci.CzyMoznaDodacPlatnosc(form)`, then `DodajPlatnoscOdroczona(form)` with
  `Termin` = `dueDate` or `TerminDni` = `dueDays` (new, 0-3650), or `DodajPlatnoscNatychmiastowa(form)`. The form's
  `TypPlatnosci.Odroczony` decides the kind; `isDeferredPayment` (now optional) only has to agree with it.
- Refused with 400 and nothing saved, never replaced by the default: an unknown, inactive, untyped or non-sales form; a
  name that matches no form, or two active ones (part matches and the old name aliases are gone); `isDeferredPayment`
  against the form's kind; an immediate form with `dueDays` > 0 or a `dueDate` after the issue date; a form
  `CzyMoznaDodacPlatnosc` refuses (no buyer for a deferred form, a buyer without `ZezwalajNaKredytKupiecki`, ...); a
  deferred form whose schedule splits the payment when a due date is asked; and, last before `Zapisz()`, a payment Nexo
  holds that is not the one requested (form, kind, amount to pay, due date or days).
- Without a form nothing changes: Nexo's default payment, as before. `isDeferredPayment: true`, `dueDate` or `dueDays`
  without a form is now 400 (they were silently ignored); `isDeferredPayment: false` alone still passes.
- `dueDays` on `customer-order`, `purchase-invoice` and `vat-margin-invoice`, which share the request model but add no
  payment, is refused (400).
- The 201 response carries `payments` and `settlement` read back in SQL after the save (shape of
  `GET /api/documents/{id}`), and `dueDate`, `paymentDays`, `isPaid`, `isOverdue` derived from them.
  `GET /api/documents/capabilities` → `requestedPayment` lists `sales-invoice` and `receipt`.

### Fixed (2026-12-08) - compensations refused with "Nie można edytować tego pola."
- Every compensation (`POST /api/payments/settlements`, FS/KFS with FZ/KFZ, one pair or several documents) was refused
  with `Nexo refused the compensation: Nie można edytować tego pola.` The bridge assigned `Kompensata.WalutaWartosci`,
  which only Nexo may set: `KompensataBO.WalutaWartosciOfKompensataSetting` throws `RecznaZmianaPolaZabroniona` for any
  other caller. The bridge no longer assigns it. It sets `WalutaNaleznosci` and `WalutaZobowiazan` before the
  positions, and only when they are empty; adding a position then makes Nexo derive `Walutowosc` and `WalutaWartosci`
  (`KwotaOfPozycjaKompensatyChanged` → `AktualizujWartoscOrazWaluteKompensaty`), as it does again on save.
- Every refusal names the step Nexo refused: `Nexo refused the compensation at <step>: <Nexo's message>`. The steps are
  `Podmiot`, `WalutaNaleznosci`, `WalutaZobowiazan`, `DodajPozycjeKompensaty (documentId N)`, `DataWystawienia`, `Opis`,
  `Zrealizuj`, `MoznaZapisac` (dry run) and `Zapisz`; for an FS with a KFS (or an FZ with a KFZ), `Rozlicz`. A missing
  right in Nexo (`CheckpointException`) is such a refusal (400), no longer a 500.
- A dry run now runs Nexo's whole validation short of a save (`IObiektBiznesowy.MoznaZapisac`). A "not set" on
  `WalutaWartosci` is ignored there, because Nexo sets that field on save before it validates. A real save no longer
  refuses on errors read before `Zapisz()`: `Zapisz()` runs `KompensataBO.ChangesSaving` and then validates, and its
  errors come back. Still checked on a real save only: the rights to save, the numbering, split-payment settlements,
  the booking document and, when Nexo is set to warn, accounting settlements with non-accounting ones.

### Added (2026-12-08) - merchant credit on contractors (`allowTradeCredit`)
- `POST /api/customers` with `allowTradeCredit: true` and `PUT /api/customers/{id}` with `allowTradeCredit: true|false`
  set `Podmiot.ZezwalajNaKredytKupiecki` ("Zezwalaj na kredyt kupiecki"), typed, before the one `Zapisz()`. Both endpoints
  refused the field before. Without merchant credit Nexo refuses a deferred payment with days on the buyer's documents
  (`CzyMoznaDodacPlatnosc`), so ILUO buyers whose invoices were due after issue need it.
- On `POST`, `false` or no field writes nothing, as before: the card keeps what Nexo gives a new contractor. On `PUT`, no
  field leaves it as it is; every other field keeps today's handling.
- The value is checked on the card right before `Zapisz()` (400, nothing saved, when Nexo holds another) and read back
  in SQL after it. The response's `allowTradeCredit` is the saved value; a saved card Nexo did not keep it on gives
  500 with the card in `data`. Nexo refuses `false` while the card has a deferred default payment form
  (`DomyslnaFormaPlatnosciOdroczonaBezZgodyNaKredytKupieckiBlad`, 400 with Nexo's error); editing it needs the Nexo
  right `PrzyznawanieLimituKredytowego` (`KlienciCheckPoints`).
- `tradeCreditLimit` stays unsupported (400). `GET /api/documents/capabilities` → `customerTradeCredit` lists
  `create` and `update`.

### Added (2026-12-08) - change a saved invoice's payment to deferred (`PUT /api/documents/{id}/payment-terms`)
- Replaces the payment of a saved FS, KFS, FZ or KFZ with one deferred payment (`paymentMethodId` or `paymentMethod`,
  `dueDate` or `dueDays`) for the full amount to pay, so a BP/BW can settle a document Nexo shows as paid at issue
  (ILUO → Nexo payments). Typed SDK path: the document's business object by symbol (`DokumentySprzedazy()`,
  `KorektyDokumentowSprzedazy()`, `DokumentyZakupu()`, `KorektyDokumentowZakupu()` → `Znajdz`), `Platnosci.Usun`,
  `Platnosci.CzyMoznaDodacPlatnosc`, `Platnosci.DodajPlatnoscOdroczona(FormaPlatnosci)`, `Termin`/`TerminDni`, one
  `Zapisz()`.
- An immediate payment's KP/KW, bank operation or settlement record is deleted by Nexo in the same save
  (`PlatnoscDokumentuPart.AktualizujFinanse` → `KoordynatorPlatnosci.DeleteOrCancel`), as in the Subiekt window. The
  bridge allows it only when that finance document settles this document and nothing else and nothing else settles the
  document; a BP/BW, a compensation, a KP of several documents, a KP drawn as a prepayment or a bank operation on a
  statement is refused (400) with the reason. Also refused: receipts, cancelled, fiscal, non-PLN, several payments or
  instalments, a payment other than the amount to pay, a sales invoice sent to KSeF, an unknown field. Nexo's own
  refusals return Nexo's errors (`SdkErrors.Of`). A document outside the API key's branches gets the 404 a missing one
  gets, with the same message, checked first (see Security below).
- `expected` (kind, form, amount of the current payment) that does not match → 409, nothing saved. A document that
  already has the requested payment → 200 with `changed: false`. `dryRun: true` → 200 with the change made in memory.
- The response carries `paymentsBefore`, `payments` and `settlement` read back in SQL after the save (shape of
  `GET /api/documents/{id}`) and `removedFinanceDocument` (`kind`, `id`, KP/KW number, amount, date, cash register or
  bank account, `stillExists`). `GET /api/documents/capabilities` → `documentPaymentTerms` lists the symbols.

### Security (2026-12-08) - settlements reveal nothing of other branches' documents
- A document outside the API key's branches (`DefaultBranch`, `AllowedBranches`) was refused with its number and branch,
  next to the other refusals for it (payer, balance, currency, date). It now gets the refusal a missing document gets,
  `documentId N: not found, or not in a branch this API key was granted.`, checked first and alone: in a pair or a
  compensation nothing else is said of any document (`BankSettlementRules.NotAccessible`, `Accessible`), on BP/BW
  create, settling an existing operation and `POST /api/payments/settlements`. A key limited to some branches gets a
  409 that only says `externalReference` is used, not where (`another settlement`).
- `PUT /api/documents/{id}/payment-terms` answers a document outside the key's branches exactly as a missing one: 404,
  `documentId N: not found, or not in a branch this API key was granted.`, before anything else (a replay with
  `changed: false`, the expected payment's 409, the document's number, payments, KSeF data or finance documents). Its
  former branch refusal named the document's number and branch. One rule for both endpoints:
  `RequestBranch.Grants`, `RequestBranch.NotAccessible`.

### Fixed (2026-12-08) - compensations refused by Nexo
- Every compensation (`POST /api/payments/settlements`, FS/KFS with FZ/KFZ) was refused, dry run or not, with
  `WalutaNaleznosci`, `WalutaZobowiazan` and `WalutaWartosci` not set. The bridge now builds the `Kompensata` as
  Subiekt's "Rozlicz kompensatą" does (`KompensatyCommandsHandler.RozliczKompensata`): `Podmiot`, the positions, then
  `WalutaNaleznosci` and `WalutaZobowiazan` from the documents' `Rozrachunek.Waluta`, then `DataWystawienia`. A
  compensation outside the system currency (`IParametryWalut.WalutaSystemowa`) is refused before Nexo, as the bridge sets
  no exchange rates. (It also assigned `WalutaWartosci`, which Nexo refuses; fixed above.)

### Added (2026-12-08) - one compensation of several documents
- `POST /api/payments/settlements` also takes `receivables: [{documentId, amount}]` and `payables: [{documentId,
  amount}]` instead of `documentId`, `againstDocumentId`, `amount`: one `Kompensata` of one contractor on `date` with a
  position per document (`DodajPozycjeKompensaty` each), one `externalReference`. Both sums equal, at most 100 documents,
  each once and on the side of its settlement's type, sales documents against purchase documents, one currency, each
  amount at most the document's open balance, all checked before Nexo. 200 lists every document with its open balance
  read back after the save, with `compensationId` and `compensationNumber`. The pair body works as before.
  Capabilities → `documentSettlementOptions: ["receivables", "payables"]`.

### Added (2026-12-08) - settle existing bank operations and pairs of documents
- `POST /api/payments/bank/{id}/settlements` settles an existing bank operation (for example one imported from a
  statement) with documents: `settlements: [{documentId, amount}]`, optional `contractorId`/`contractorNIP`,
  `externalReference`, `dryRun`. Typed: `sfera.OperacjeBankowe().Znajdz`, `IOperacjaBankowa.Rozrachunek`,
  `IRozliczenie.Rozlicz(Rozrachunek, decimal)` per document, one `Zapisz()`. The amounts may add up to at most the
  operation's unsettled amount (its settlement's `KwotaPozostala`, else its `Kwota`), in one call or several. The
  operation's contractor must be each document's payer; one without a contractor takes it from the request and gets it
  assigned (refused if Nexo does not carry it to the settlement). `TNR` and the statement's title are left as they are
  (each settlement rewrites `Tytul`, which is put back); `externalReference` goes to `SesjaRozliczeniowa.Opis`. 200 returns
  the operation read back with every settlement and `unsettledAmount`; 404 no operation; 409 reference used. A bank
  operation belongs to no branch in Nexo, so only a key of the whole company settles an existing one: a key without
  branches, or one whose `DefaultBranch` and `AllowedBranches` cover every unit Nexo lists (head office and every
  branch, as `GET /api/organization/branches`, read per request). Any other key gets 403, naming the missing branches,
  before the operation is read; a branch added later and not granted makes the key limited again.
- `POST /api/payments/settlements` settles two documents of one contractor against each other. FS/KFS with FZ/KFZ is a
  compensation, Nexo's numbered `Kompensata` (`sfera.Kompensaty().Utworz()`, `Podmiot`, `DataWystawienia`, `Opis`,
  `DodajPozycjeKompensaty` for both, `Zrealizuj(date)`), `date` required and not before either settlement arose. FS
  with KFS and FZ with KFZ is a settlement of the correction's `IRozrachunek` (`IRozrachunki.Znajdz`) with
  `Rozlicz(Rozrachunek, decimal)`, dated by Nexo, so `date` is refused. Both must be one payer, a receivable and a
  payable, one currency, one instalment, each with `amount` open, in granted branches; `externalReference` goes to
  `Kompensata.Opis` or `SesjaRozliczeniowa.Opis` (409 when used). 200 returns both documents' open balances read back
  after the save.
- `allowUnsettledRemainder: true` on `POST /api/payments/bank/bp|bw`: the settlements may add up to less than `amount`,
  the rest stays unsettled on the operation (`unsettledAmount`). Without it they must be equal; over a document's open
  balance is refused either way.
- `GET /api/payments/bank` and `/bank/{id}`: `unsettledAmount`, `source` (`ZrodloOperacji`: manual, mt940, csv, online,
  custom), `reconciled` (`Status`), `importedContractorName` and `counterpartyAccountNumber` from the statement; filters
  `amount` and `unsettledOnly`.
- `GET /api/documents/capabilities`: `bankOperationSettlement`, `documentSettlement`, `documentSettlementKinds`
  (`compensation`, `correction`) and `bankSettlementOptions` (`allowUnsettledRemainder`).

### Changed (2026-12-08) - which documents a BP and a BW settle
- A BP settles receivables and a BW payables of FS, KFS, FZ and KFZ, by the settlement's type (`Rozrachunek.Typ`, what
  `RozliczenieRozrachunkowTegoSamegoTypu` enforces): a BP may now settle a KFZ the supplier refunds, a BW a KFS refunded
  to the customer. An FZ on a BP (or an FS on a BW) is refused as a payable (receivable) instead of by its symbol.

### Fixed (2026-12-08) - `GET /api/finance/bank-accounts`
- Read typed (`sfera.RachunkiBankowe().Dane`) instead of through members a bank account does not have (`Symbol`,
  `NumerRachunku`, `NazwaBanku`, `Swift`, `StanRachunku`, `Domyslny`), so `symbol`, `accountNumber` and `bankName` came
  back empty. `symbol` is now the account's name, the value `bankAccountSymbol` takes; `accountNumber` is `Numer`;
  `bankName` `PodmiotBankowy` or the SWIFT code's bank; `isDefault` the company's `RachunekPodstawowy`. New
  `isDefaultForCurrency`, `isOwn`, `manualOperationsAllowed`, `isVatAccount`. `currentBalance` is null (Nexo holds no
  balance on an account). Only the company's own accounts by default (`ownOnly=false` adds the contractors'). A 500 no
  longer returns the exception message.

### Added (2026-12-08) - BP/BW that settle documents (`settlements`, `externalReference`, `dryRun`)
- `POST /api/payments/bank/bp` settles FS and KFS receivables and `POST /api/payments/bank/bw` FZ and KFZ payables with
  the operation it creates: `settlements: [{documentId, amount}]`. Typed SDK path: `sfera.OperacjeBankowe().Utworz()`,
  `IOperacjaBankowa.Rozrachunek` (made by `Rozrachunkowa = true` when Nexo has none), `IRozliczenie.Rozlicz(Rozrachunek,
  decimal)` per document with `Dokument.Rozrachunek`, then one `Zapisz()`.
- Refused before anything is saved (400, one message per problem): no bank account or contractor while settling; an
  account that matches none or several of the company's own accounts (owner `PodmiotMojaFirma`), is inactive or takes
  operations only from a statement import; a document of another kind (named), cancelled, without a settlement, with
  the wrong settlement type (a KFS that refunds the customer is not a receivable), with several instalments, in another
  currency, of another payer (`Rozrachunek.Podmiot`), settled already or for less than the amount; a document listed
  twice; amounts that do not add up to `amount` (no overpayment); more than 100 documents; cents beyond 2 decimals; a
  document in a branch the API key was not granted (keys with `DefaultBranch`/`AllowedBranches` only). `Zapisz()`
  refusals return Nexo's errors (`SdkErrors.Of`).
- `externalReference` (max 100) is stored in `OperacjaBankowa.TNR`; a reference a bank operation already carries returns
  409 with that operation and saves nothing. `GET /api/payments/bank?externalReference=` finds it.
- `dryRun: true` runs every check and the settlements in memory and returns 200 with the operation as Nexo built it and
  each document's open balance after settling, nothing saved (as `sales-invoice-correction`).
- 201 returns the operation read back from Nexo after the save, with `settledDocuments` (`documentId`, `documentNumber`,
  `documentSymbol`, `settledAmount`, `remainingAmount` = the document's open balance now, `settlementDate`).
- `paymentDate` sets `Data` and `DataEfektywna`: Nexo dates the settlement with the later `DataPowstania` of the two
  settlements, and the operation's follows `Data`. `title` is set after the settlements, which rewrite `Tytul`.
- Bank operations carry no branch (`OperacjaBankowa`/`PrzeplywFinansowy` have no `MiejsceWprowadzenia`) and Nexo checks no
  branch or contractor when settling, so a head-office BP may settle an IT invoice. BP/BW keep refusing `branchSymbol`.
- `GET /api/documents/capabilities` → `bankSettlement` lists the two endpoints. An older bridge ignores `settlements`
  and saves an unsettled operation, so clients check it first.

### Fixed (2026-12-08) - bank operations read and written through members that exist
- `POST /api/payments/bank/bp|bw` set `Podmiot` and `Opis` (no such members on `OperacjaBankowa`), a negative `Kwota` for
  BW (the direction is `Wplyw`) and took the first bank account when `bankAccountSymbol` matched none. It now sets
  `Wplyw`, a positive `Kwota`, `Kontrahent`, `Rachunek`, `Tytul`, `Data`/`DataEfektywna`, typed.
- `GET /api/payments/bank` and `/bank/{id}` read `Podmiot`, `Numer`, `Opis`, `Rachunek.Symbol` and the sign of `Kwota`,
  loaded every operation into memory and never filled `settledDocuments` (always `[]` on prod). They are typed SQL reads
  now: `type` by `Wplyw`, `contractorId` by `Kontrahent`, `bankAccountSymbol` by account name or number, dates on
  `DataEfektywna` (else `Data`), paging in SQL, and `settledDocuments` from the operation's settlement
  (`Rozrachunek.Pozycje` → `Rozliczenia` → `Rozliczenie.Pozycje` → the other settlement's `Dokument`). `type=KP|KW`,
  `page < 1` and `pageSize` outside 1..500 are 400.
- BP/BW refuse fields a bank operation cannot hold instead of ignoring them: `notes`, `contractorName`,
  `cashRegisterId`/`cashRegisterSymbol`, and both `contractorId` and `contractorNIP` (or both account fields) at once. KP/KW
  refuse `settlements`, `externalReference` and `dryRun`.

### Added (2026-12-08) - one API key for several branches (`AllowedBranches`, `branchSymbol`)
- A document's branch came only from the API key (`DefaultBranch`), so issuing in branch IT took a second key. Now one key
  may name the branch per request.
- `ApiKeys:Keys:n:AllowedBranches` (array of branch symbols, optional): the branches a request with this key may name,
  besides its `DefaultBranch`. Without it a key may name only its `DefaultBranch`, and a key without a branch may name
  none, so every existing key works as before. Read at start-up like the other key settings (restart to change); the
  handler puts one `NexoAllowedBranch` claim per branch.
- `branchSymbol` on `POST /api/documents/sales-invoice`, `receipt`, `advance-invoice`, `vat-margin-invoice`,
  `purchase-invoice`, `customer-order` and `POST /api/warehouse-documents/wz`, `pz`, `rw`, `pw`. The branch is
  `branchSymbol` when the key may name it, else the key's `DefaultBranch`, else none (as before). A symbol the key may not
  name, an empty one, or one in another letter case is refused (400) before anything reaches Nexo, and the message lists
  the allowed branches. A symbol Nexo lacks is refused (400) with nothing saved.
- With a named branch the document is created in it outright: `Utworz(Konfiguracja, ParametryTworzeniaDokumentu)` with the
  endpoint's own default configuration (SDK 62: `UtworzParagon()` is `Utworz(DaneDomyslne.Paragon)`, and so on), `Oddzial`
  = the unit (head office first, then branches, exact symbol), `Magazyn` = the request's warehouse, else the key's
  `DefaultWarehouse`, and `StanowiskoKasowe` = the unit's main register. The sales invoice keeps its #100 path
  (`TenantBranch.CreateSalesInvoice`) with the resolved branch. Without `branchSymbol` every endpoint creates documents
  exactly as before.
- The named branch also replaces the key's `DefaultBranch` in `SferaServiceRouter` for that request only, so
  `ApplyRequestContext` switches the Sfera context to it, as it did for the separate IT key. The next request puts back
  its own branch (unchanged), and the tenant cache key carries the branch.
- The document's branch (`Dokument.MiejsceWprowadzenia`) is checked before a number is reserved and again before
  `Zapisz()`; another branch or none is refused (400) with nothing saved. The advance and VAT margin invoices get their
  number on save, so they are checked once, before `Zapisz()`.
- Corrections take no `branchSymbol`: setting the corrected document copies its `MiejsceWprowadzenia` (SDK 62
  `KorektaDokumentuSprzedazyBO`/`KorektaDokumentuZakupuBO` → `DokumentPart.PrzepiszDoKorekty`). A sales invoice
  correction or a receipt return of a stated document (also on a dry run) and a purchase invoice correction of a stated
  invoice are refused when the correction would be in another branch than the corrected document.
- Every other endpoint refuses `branchSymbol` (400, `RequestBranchFieldFilter`), like `documentNumberExtension`. A client
  that sent the field and had it ignored now gets 400.
- `GET /api/documents/capabilities` → `requestBranch` lists the endpoints as paths (they span two controllers).
- `TenantBranch.Parameters` holds the unit, warehouse and register lookup the sales invoice already used;
  `TenantBranch.Check` names the document in its refusal.
- Not run against nexo. The build and the pure tests ran on macOS. Not yet supported: MM, RW from an order, order
  realization (the document follows the order's branch), shop sale, supplier orders, offers, assembly, KP/KW/BP/BW and
  KSeF import.

### Added (2026-12-08) - the branch of a document; the head office in organization/branches
- WolfFire counts the sales of branch IT apart, but no document DTO said which branch a document belongs to, and
  `GET /api/organization/branches` listed only IT: no head office, `isActive` false and the address as an entity's
  ToString() ("Entity (of type AdresOddzialu) …").
- `DocumentListItemDto` (`GET /api/documents`, `GET /api/documents/{id}/associations`) and `DocumentDto` (detail,
  by-number, PATCH and created documents) have `branchId` and `branchSymbol`: the document's organisational unit
  (`Dokument.MiejsceWprowadzenia`), head office included. The list item also has `numberExtension`, as the detail does.
  Created purchase invoices and customer orders now carry `numberExtension` too. Each field is null when unknown, and
  reading it never fails the request.
- No per-row lookup: the list reads the mapped column `Dokument.MiejsceWprowadzeniaId` (`int?`, `EdmScalarProperty`,
  the getter only returns its field) from the rows it has already loaded. The symbols come from one read of the units per
  request: two projections (id, symbol) of `Centrale()` and `Oddzialy()`, made only when a row has a unit. A single
  document reads the navigation `MiejsceWprowadzenia`, at most one lookup.
- `GET /api/documents?branchId=` filters by that unit.
- `GET /api/organization/branches` and `/branches/{id}` read typed, the head office (`Centrale()`) first and then every
  `Oddzial`. They return `isHeadOffice`, `parentId` (`Oddzial.Centrala`) and `address` as one line (`Adres.LiniaCalosc`,
  else built from `AdresSzczegoly` or the address lines). The head office's name and address are my company's
  (`Centrala.MojaFirma.Podmiot`: short name, else `Firma.Nazwa`; `AdresPodstawowy`).
- `isActive`: Nexo has no active flag for organisational units (no column in `JednostkiOrganizacyjne*`, no member in
  SDK 62). The old value read the missing member `Aktywny` through dynamic access and was always false. It is now true,
  except a branch whose entity header has a deletion time (`Oddzial.Naglowek.Usunieto`); the head office is always true.
- `BranchDto` and `CostCenterDto` moved to `Models/Dto/OrganizationDto.cs`. The JSON names are unchanged.
- Not run against nexo. The build and the new pure tests ran on macOS. The actual head office symbol, the IT branch's
  `LiniaCalosc` and whether Nexo ever lists a branch with `Usunieto` set will be confirmed after deploy.

### Added (2026-12-07) - manual number extension on sales invoices ("/IT")
- After #100 the IT invoice was in branch IT, yet `ZarezerwujNumer(2)` still said "Żądany numer 2 jest już zajęty". The
  "/IT" in FS 2025/03/1/IT is not a branch series but the manual number extension
  (`Dokumenty.NumerWewnetrzny_RozszerzenieNumeru`, nvarchar(4), "Ręcznie nadane przez użytkownika rozszerzenie numeru").
  Nexo counts numbers per extension: FS 2025/03/1 (DMs) and FS 2025/03/1/IT both exist. This corrects the branch entry
  below, which took "/IT" for the branch series.
- `POST /api/documents/sales-invoice` takes `documentNumberExtension` next to `documentNumber` and reserves with
  `IObiektNumerowany.ZarezerwujNumer(int, string)`. Accepted: 1-4 letters or digits, upper case, as Nexo stores them
  (`ZrodloNumerow` trims, upper-cases and allows 4; `/` separates the extension in the number, `%` joins counter keys).
  400 and nothing created when it comes without `documentNumber`, is empty, longer, lower case or holds any other sign.
- Fails closed: a register without `MoznaRozszerzycNumer` is refused before anything is reserved; Nexo's warnings
  (`SprawdzOstrzezeniaRezerwacji`) and a reserved number without the extension (`PodgladNumeru.Rozszerzenie`, the text
  right after the number) give the number back and return 400. The number is never taken without the extension.
- The stated number, with its extension, is read back again last before `Zapisz()` (`ExplicitDocumentNumber.CheckBeforeSave`,
  logged); a different number or a missing extension returns 400 and nothing is saved. This also covers stated numbers
  without an extension on the sales invoice.
- Every other endpoint, `POST /api/documents/receipt` included, refuses `documentNumberExtension` with 400
  (`DocumentNumberExtensionFieldFilter`, `[AppliesDocumentNumberExtension]`).
- `GET /api/documents/{id}` and the created invoice show the extension as `numberExtension`
  (`NumerWewnetrzny.RozszerzenieNumeru`). `GET /api/documents/capabilities` lists `documentNumberExtension`
  (`sales-invoice`).
- Not run against nexo: the build and the pure tests ran on macOS. Whether the IT register allows extensions and the
  retry of FS 2025/03/2/IT come after deploy. The next-number preview still predicts the counter without an extension.

### Fixed (2026-12-07) - sales invoice of a branch key is created in that branch
- A key with `DefaultBranch` IT logged "Switched branch context to IT", yet `POST /api/documents/sales-invoice` with
  `documentNumber` 2 (issue date 2025-03-07) was refused with "Żądany numer 2 jest już zajęty": the number was reserved
  in the default branch's series, where FS 2025/03/2 (DMs) exists; IT numbers read FS 2025/03/1/IT. The branch log line
  before it failed too ("'DokumentDS' does not contain a definition for 'Oddzial'"), so nothing showed the invoice's
  branch.
- With a branch on the key the invoice is created through `DokumentySprzedazy().Utworz(Konfiguracja,
  ParametryTworzeniaDokumentu)` with the default FS configuration (`DaneDomyslne.FakturaVAT`, as
  `UtworzFaktureSprzedazy()`), `Oddzial` = the key's branch (head office first, then branches, exact symbol, as
  `UstawOddzialWedlugSymbolu`), `Magazyn` = the warehouse the invoice uses and `StanowiskoKasowe` = the branch's main
  register when it has one. A key without a branch creates the invoice as before.
- Fails closed: the invoice's branch (`Dokument.MiejsceWprowadzenia`, read typed) is compared with the key's before a
  number is reserved and again before `Zapisz()`; another branch, no branch, or a branch symbol Nexo lacks or has twice
  returns 400 and nothing is saved (a stated number is given back).
- A pooled connection now returns a key without a branch or warehouse to `Sfera:DefaultBranch` /
  `Sfera:DefaultWarehouse`, else to the branch and warehouse it started with (read from `IKontekstBiznesowy` after
  connect). Before, with the defaults empty, the next request after an IT key ran in IT. A failed switch, or a start
  that could not be read after another key moved the connection, fails the request instead of running it elsewhere
  (`WorkingContextSwitch`, unit tested).
- `GET /api/documents/capabilities` lists the endpoints under `tenantBranch` (`sales-invoice`).
- Not run against nexo: the build and the pure tests ran on macOS; the IT invoice is retried after deploy. Receipts
  (PA), corrections, order realization and the other creation paths still use the context branch only.

### Added (2026-12-05) - document associations ("Dokumenty skojarzone")
- The owner links a production RW with its PW as "Dokumenty skojarzone" (PW MG/2022/04/9 shows RW MG/2022/04/9) and
  wants the RW/PW moved from ILUO linked the same (COD-4014). That link is a `Skojarzenie` entity, which neither
  `DokumentyPowiazane` nor realization covers.
- `GET /api/documents/{id}` lists associations both ways in `relatedDocuments` (`associates`, `associated-by`).
- `POST /api/documents/{id}/associations` saves one through the `Skojarzenia()` manager. Dry run unless `apply`; an
  existing association either way round is reported and left alone; read back after the save. Neither document is
  opened for editing. `SkojarzenieExtensions.UstawGlownyObiekt` is not public in SDK 62, so the ends are set on the
  entity (`GlownyDokument`, `SkojarzonyDokument`).

### Fixed (2026-12-05) - document read lists the documents nexo links to it
- `GET /api/documents/{id}` always returned `relatedDocuments: null`: the field was never filled. Listing production
  RW/PW without a pair needs the links nexo keeps. The field now lists `DokumentyPowiazane` (`related`),
  `DokumentyRealizowane` (`realizes`) and `DokumentyRealizujace` (`realized-by`), read typed, one row per document and
  relation, without the document itself.

### Added (2026-12-05) - lot swap moves a fully returned issue with its return
- `POST /api/inventory/lot-swap` refused every issue a receipt points at ("The issue was returned or moved already").
  Dragon helmet KIXUDRH01372: WZ MG/2026/09/10 issued 3 from PZ MG/2024/11/32 and 4 from PZ MG/2026/08/47, and KWZ
  MG/2026/09/3 returned all 7. WZ MG/2026/09/23 reissued 4 from the return receipt of the 2026 piece, so the
  returned-reissue swap does not fit, and the 3 from 2024 stayed taken: the ILUO FS 24/12/00105 (27.12.2024) needs 6
  and finds 3 free.
- With `moveReturn: true` an issue returned in full by one return (one `Zwrot`, one day) whose return receipts nothing
  took from moves with its return: `IZwrot.Wycofaj` takes the return off, the issue moves as before
  (`IWydanie.Wycofaj` / `Zadysponuj`), and `IZwrot.DodajPrzychod` adds the return again on its day for the moved part
  and for the part that stays. One `Zapisz`. The issue and its return net to zero, so stock and quantities do not
  change; the warehouse costs of the WZ and its correction move by the same amount (cost-correction for the issue day
  and the return day afterwards).
- Refused (400, also in the dry run): a partial return, two returns or two days, a receipt without a return (e.g. a
  warehouse transfer), anything taken from the return receipts, KK rows on them. Without the flag a returned issue is
  refused as before, now with a hint. The result reports `returnReceiptIds`, `returnDocument`, `returnDate` and, after
  an apply, `movedReturn`.
- Not run on a database yet: Windows contract tests and a dry run on the helmet first.

### Fixed (2026-12-05) - returned-reissue swap handles a reissue that took the returned pieces back
- `POST /api/inventory/lot-swap/returned-reissue` moved one reissue row and refused when anything took from the
  return receipts. Silencer MSKSRWT01438: WZ MG/2026/11/39 issued 1 from PZ 2024/05/31 and 1 from PZ 2026/11/38, was
  returned in full by KWZ MG/2026/11/1, and WZ MG/2026/11/40 issued 1 from PZ 2026/11/38 and 1 from the return receipt
  of the 2026 piece. Refused with "Something already took from the return receipts; move that first", although only
  the reissue itself took from them; the ILUO FS 24/12/00102 (24.12.2024) needs PZ 2024/05/31 free.
- The swap now takes every row of the reissue position (`reissueIssueId` = any of its rows; `reissueIssueIds` in the
  result). Rows on this return's receipts give them back first, so they must be all that took from the return; the
  other rows take one delivery, and what they and the returned rows already on it give back must cover the returned
  quantity. Refused otherwise (rows of two positions or days, two deliveries, only return receipts, another issue on
  the return, a delivery too small).
### Fixed (2026-12-05) - the reservation check of a back-dated RW no longer counts the RW's own lines twice
- `POST /api/warehouse-documents/rw` dated before today read today's free stock (`IMagazynier.IloscWolna`) after the
  lines went in. Nexo disposes a line's stock as the line is added, so that read already lacked the RW's own quantity
  and the check took it off a second time. RW MG/24/12/000036 (ILUO, 23.12.2024): DMSUDKP00032_0117 has 12 free today
  (`GET /api/inventory/free-quantity`) and 1 reserved by quantity; the RW issues 10 (8 + 1 + 1), the check read 2 and
  refused with "issuing 10,0 leaves -8,000000 free today for 1,000000 reserved".
- Today's free stock and quantity reservations of the RW's products are now read before the lines go in
  (`QuantityReservationBypass.ReadStockToday`, products by id or symbol in one query, an EAN-only item as
  `FindAsortyment` finds it). A line whose product has no such read still refuses the document.

### Added (2026-12-05) - assemble a kit on a past day: assembly order realized into RW + PW
- `POST /api/assembly/realize` with `kitSymbol`, `quantity`, `warehouseSymbol`, `issueDate`, `notes`, `statusId`, `apply`
  (dry run by default). For the ILUO backfill: a 2024 document finds no stock of an in-house kit (embroidered caps,
  fleece jackets); the owner assembled it by hand in Subiekt, e.g. ZM MG/2024/11/1 (id 117570) with RW MG/2024/11/8
  (117572, the four components) and PW MG/2024/11/8 (117571, 10x DMSUMDP00107_01), all dated 17.11.2024.
- That order shows how Nexo realizes one: it is in status 35 "Przyjęty towar" and links its RW
  (`DokumentRozchodujacy`) and PW (`DokumentPrzychodujacyPW`); the SDK has no call that builds an RW or PW from an
  order. So the order is saved in a status that creates automatic documents (default 35), as an invoice in status 15
  makes its WZ, and one save makes the order, the RW and the PW. Typed SDK (`ZleceniaProdukcyjneMontowania()`,
  `Montuj`), no `dynamic`.
- The order's `DataWprowadzenia`, `DataWydaniaWystawienia`, `DataRozchodu` and `DataPrzychodu` are set to `issueDate`
  and read back before the save. Refused with nothing saved: a card without components, a status without automatic
  documents or with a reserve-only effect, a component short of free stock at the end of `issueDate` (`shortages`, with
  the needed and free quantities), components not scaled to the quantity, `MoznaZapisac` false. Unknown kit or
  warehouse: 404. The dry run reports the components, their free stock on the day, the number Nexo predicts and its
  errors, and disposes the order unsaved.
- After a save the order, the RW and the PW are read back: numbers, ids, entry and issue dates, the days of their stock
  rows, and their lines against the order. Anything missing or different answers 409 with `state`
  (`orderWithoutRw`, `orderWithoutPw`, `savedWithDifferences`, ...) and `stayedSaved`, the documents left in Nexo.
- Decisions in `AssemblyRealizationRules` (unit-tested). Only production can show that a save in status 35 makes the
  RW and PW with the requested dates: run the dry run first.
  
### Fixed (2026-12-05) - a back-dated RW is no longer blocked by today's quantity reservations
- ILUO RW MG/24/11/000010 (dated 20.11.2024) was refused with "Zadysponowano 0 szt." for `DMSUMDP02076_0712`
  with 1, and later 2, free on that day by Nexo's own `IloscWolna`. The card has 2 reserved by quantity today
  (`StanMagazynowy.IloscZarezerwowanaIlosciowo`, no open ZK reservation behind it in `GET /api/inventory/reservations`),
  and Nexo applies that block to the issue's own date. Moving the free piece to another delivery changed nothing.
- `POST /api/warehouse-documents/rw` dated before today sets
  `IDokumentRozchodujacy.WylaczBlokowanieStanowPrzezRezerwacjeIlosciowa` before the lines go in, then checks the
  document's own lines and warehouse (`QuantityReservationBypass`): each line in the card's base unit
  (`IloscWJednostceBazowej` for a line in another unit), today's free stock (`IMagazynier.IloscWolna`) minus what the
  document issues must still cover today's quantity reservations. A reservation that would lose its stock, or a line
  that cannot be read (no product, no warehouse, no base quantity), refuses the document with 400, nothing saved. No
  reserved product: the block is put back and read back. A lift is logged. Documents dated today or later keep
  Nexo's block.

### Fixed (2026-12-04) - an invoice correction defers its refund when Nexo leaves it unpaid
- ILUO KFS 24/10/000001 (full return of FS 24/01/00009 = FS 2024/01/9, Przelew, deferred, unpaid in INSERT) was
  refused: "PlatnosciDokumentow: Suma płatności (0,00 PLN) nie jest równa kwocie do zwrotu (2 500,00 PLN)" (the
  same message also listed the payer's overdue receivables). Nexo added no payment to the KFS.
- After `Przelicz()`, a KFS whose payments do not cover the amount to refund gets a deferred payment
  (`IPlatnosciNaDokumencie.DodajPlatnoscOdroczona(FormaPlatnosci)`) in the corrected invoice's form, read back
  against the amount like the receipt-return refund. Only when the invoice has one form and was deferred and the KFS
  has no payment yet; a KFS Nexo already covers, or with nothing to refund, is untouched; anything else is refused
  with the reason (`SalesCorrectionWriter.InvoiceRefundForm`). The dry run trace shows the `refund` step for KFS too.

### Added (2026-12-04) - move a purchase invoice (FZ) line to another product card
- `POST /api/documents/{id}/line-product`, same request, rules and response as the PZ endpoint from #89. A PZ linked
  to a purchase invoice cannot be edited: the dry run on PZ MG/2024/08/31 failed with "Nie można edytować dokumentu
  magazynowego powiązanego z dokumentem handlowym" (HTTP 500). Its invoice FZ 2024/08/28 (MBC, FVS/18/08/2024) has
  the same line 4 (4x `MBCUDRH02960_10` at 99.44 instead of `MBCUDRH02966_10`) and is corrected instead; Nexo is
  expected to carry the change to the PZ, which the response does not prove: read the PZ afterwards.
- The PZ endpoint returns that refusal as 400 with a pointer to the FZ endpoint instead of a 500.

### Added (2026-12-04) - move a PZ line to another product card
- `POST /api/warehouse-documents/{id}/line-product` with `lineId`, `expectedProductSymbol`, `newProductSymbol`,
  `apply` (dry run by default). For a receipt booked on the wrong card: PZ MG/2024/08/31 (MBC, FVS/18/08/2024) took
  4 pairs of KONG Original SDX2 size 10 in on KONG PRO SDX2P size 10 (`MBCUDRH02960_10` at the Original's price), so
  the ILUO transfer of RW MG/24/10/000002 found no `MBCUDRH02966_10` on 15.10.2024.
- Nexo has no call that changes a line's product: the line is removed (`Dokument.Pozycje.Remove`) and the new product
  added with the old quantity and net price, then `Przelicz()`. All or nothing: refused when the line holds another
  product than expected, the units differ, the line has a discount, or anything besides that line's product changes
  (other lines, the moved line's quantity, price and values, the receipt's net and gross totals). Nexo refuses the save
  itself when the old line's stock was already issued. The response lists every line before and after, and after a
  save the new line's id and the PZ's stock dates.

### Fixed (2026-12-04) - a correction edits the lines Nexo holds; dry run for corrections
- After #87 the receipt return of ILUO ZPA 24/09/000001 (full return of two positions) was refused by the new
  read-back: both positions stayed at 1. `WycofajKorekty` leaves Nexo's lines in place (unchanged) and
  `SprobujKorygowacPozycjeWedlugId` adds a line only for a position that has none, so the requested return never
  landed. Nothing was saved.
- The writer no longer calls `WycofajKorekty`. Every `PozycjaKorekty` Nexo holds is set to its target (the requested
  quantity, else its quantity before = no change), only a requested position without a line is added, then
  `Przelicz()`. The read-back from #87 stays as the guard.
- `dryRun: true` on `sales-invoice-correction` / `receipt-return` with `originalDocumentId` builds and checks the
  correction (refund included) and saves nothing. The response carries `trace`, the lines (corrected position,
  product, quantity before -> after, amount to pay) after each step. A refusal carries the same trace as `trace: ...`
  errors. On the paths without an original document `dryRun` is refused, not ignored.

### Fixed (2026-12-04) - a receipt return takes back only the named positions
- `POST` of a typed ZW (receipt return of a PA) corrected the named positions on top of Nexo's starting state, which
  is a return of the whole receipt. ILUO ZPA 24/08/000003 returned one of three positions of PA 24/07/000024;
  ZW 2024/08/3 took back all three (net 278.48 instead of 252.03, two extra items back in stock).
- The writer now withdraws Nexo's starting corrections (`IPozycjeKorektDokumentu.WycofajKorekty`) before it corrects
  the named positions, and before the save reads every correction line back (`PozycjaKorekty`: corrected position,
  quantity before and after). A named position must be held at its requested quantity and every other one unchanged;
  otherwise nothing is saved and the response names the positions. Applies to KFS too.

### Fixed (2026-12-04) - a refused warehouse document says why
- A refused save of WZ, PZ, RW, PW, MM (and of an edited warehouse document) returned only "Validation failed for:
  <symbol> (qty: n). Check product data, prices, and stock availability." The reader looked up the entity errors by
  reflection, but the entities implement `ITypedDataErrorInfo` explicitly, so it never found the message.
- The errors are now read typed first (`SdkErrors.Of`, as in the other controllers) and logged as "SDK validation
  error"; the list of refused positions follows them as before.
- Case: RW MG/24/07/000013 (ILUO, 30.07.2024) was refused for KWEUDRH02882_3 ×3 with 3 free on that day and no Braki.

### Added (2026-12-04) - lot swap moves a reservation row
- `POST /api/inventory/lot-swap` takes a reservation row (e.g. of a ZK, `IsReservation` in lot-trace) when the request
  says `moveReservation: true`. It goes through `IRezerwacja.Wycofaj` / `Zadysponuj(ilość, przychód, data)`: the
  reservation keeps its document position, quantity and date; only the delivery it holds changes. The same checks as
  for an issue apply (earlier target, enough left on it, same card and warehouse, no session disposition).
- Without the flag a reservation row is refused as before, and an issue that realizes a reservation (a WZ from a ZK)
  stays refused with it. The dry run reports `isReservation`.
- Case: ZK 2026/07/3 (16.07.2026, internal) reserved 17 of DMSUDKS00023_01GL on PW MG/2024/04/26, so a 2024 receipt
  (ILUO PA 24/07/000055) had none of the stock physically there.
### Fixed (2026-12-04) - a back-dated correction keeps its number period and KWZ day
- A typed KFS/ZW set only the issue date. Nexo numbers by the entry date (`DataWprowadzenia`) and dates the KWZ it
  makes by the warehouse date (`DataMagazynowa`, inherited from the corrected document): ILUO ZPA 24/06/000001
  (17.06.2024) became ZW 2026/12/1, entered and paid on 4.12.2026, with KWZ MG/2026/12/1 taking the goods back on
  18.04.2024, the day of the PA.
- With `issueDate`, the correction now sets the entry date and the warehouse date (date synchronisation off) to that
  day too, as the PA path does for the entry date. All three are read back before the save; a moved date refuses the
  save with its name.

### Fixed (2026-12-04) - a receipt return (ZW) pays its refund
- `POST /api/documents/receipt-return` with `originalDocumentId` was refused on save: "Suma płatności (0,00 PLN) nie
  jest równa kwocie do zwrotu (199,73 PLN) na dokumencie" (ILUO ZPA 24/06/000001). The return had no payment.
- The ZW now gets an immediate payment of the whole amount to refund, by the payment form the corrected PA was paid
  with (as ZW 2024/04/1 went back by Przelewy24 like PA 2024/02/23), or by `refundPaymentMethodId` when stated. A PA
  paid by several forms, or by none, needs `refundPaymentMethodId`. The payment is read back and must equal the amount
  to refund before the save; otherwise nothing is saved and the reason is returned.
- `refundPaymentMethodId` on an invoice correction (KFS) is refused by name.

### Fixed (2026-12-04) - lot swap takes the KK's correction out instead of re-pointing it
- Re-pointing a cost-correction row (previous entry) is refused by Nexo: only the KK's own business object may change
  `KorektaKosztowRuchuMagazynowego.Rozchod` ("Modyfikacja pola Rozchod encji KorektaKosztowRuchuMagazynowego nie
  powiodła się..."). Nothing was saved.
- `POST /api/inventory/lot-swap` now lists, in the dry run, the KK documents whose correction of the issue's document
  holds rows of the issue (`costCorrections`: number, dates, period, correction of goods issued, rows on the issue).
- An apply on such an issue needs `withdrawCostCorrections: true` (otherwise 409). It opens each KK
  (`IKorektyKosztow.Znajdz`), takes its correction of the document out (`IKorektaKosztow.Usun`), saves the KK, then
  moves the issue. Run cost-correction for the issue day afterwards: it corrects the document again against the new
  delivery. If the swap fails after a KK was saved, the bridge logs the period to recompute.

### Fixed (2026-12-04) - lot swap of an issue with a cost correction
- `POST /api/inventory/lot-swap` failed with 500 "Wystąpił błąd dostępu do danych" for an issue that a cost
  correction (KK) points at. `IWydanie.Wycofaj` deletes the issue row, and SQL refused that delete because of
  `FK_RozchodKorektaKosztowRuchuMagazynowego`. Example: issue 126249, the B4 line of WZ MG/2026/04/6, which
  RW MG/24/07/000020 needed.
- The swap now loads the issue's correction rows and points them at the row that replaces it, in the same `Zapisz`.
  The KK document keeps its amount, the correction stays on the same document position, and the cost correction for
  the issue day books the difference against the new delivery.
- The dry run reports `costCorrectionRows` and `costCorrectionAmount`. Moving only part of an issue that has
  corrections is refused (400): its corrections cannot be split, so move the whole issue.
- `POST /api/inventory/lot-swap/returned-reissue` does not move corrections. It now refuses with 400, in the dry run,
  when a row it would withdraw has one, instead of failing on save.

### Fixed (2026-12-04) - `receipt-date` only follows the stock date
- `POST /api/warehouse-documents/{id}/receipt-date` no longer claims to move stock: the PZ header date
  (`DataWydaniaWystawienia`) does not move Nexo's stock receipts (`Przychody.Data`) or the primary receipt cost
  (`KosztyPrzyjec.Data`), in the SDK or in Subiekt. PZ MG/2024/07/38 moved to 15.07.2024 kept its D4 in stock from
  16.07 only. The endpoint now accepts only the day the PZ's goods entered stock (`stockDates` in the answer), so it
  brings a drifted header back in line and never moves the two apart.

### Added (2026-12-04) - move a PZ to an earlier day of its month
- `POST /api/warehouse-documents/{id}/receipt-date` with `{date, apply}` sets `Dokument.DataWydaniaWystawienia` of a
  saved external receipt (PZ), so its goods are in stock from that day. Dry run unless `apply`. Refused for a later day
  (issues in between could lose their stock), another month (the number carries it) or a document other than PZ; the
  entry date stays. For PZ MG/2024/07/38 (16.07.2024), whose only D4 was sold on PA 24/07/000014 of 15.07.2024 (owner
  4.12.2026).

### Fixed (2026-12-04) - sales lines take the VAT rate the request names
- `POST /api/documents/sales-invoice` and `POST /api/documents/receipt` set each line's `vatRate`
  (`PozycjaDokumentu.StawkaVat`, before its price) instead of ignoring it. Nexo then used the product card's rate, so a
  historical document with another rate came out wrong. ILUO FS 24/06/00054 had every line at 8% and 13 of its cards are
  at 23% or 5%. FS 2024/06/54 kept the gross 6 160.30, but its net was 5 323.26 instead of 5 703.98.
- A `vatRate` that matches no `StawkaVat.Symbol` ("8%" is accepted as "8") refuses the document with 400 before anything
  is created.
- `POST /api/documents/{id}/recalculate-from-gross` takes an optional `vatRate` per line, so a saved document can get
  its rates back, and reports `vatRateBefore` / `vatRateAfter` per line.

### Fixed (2026-12-04) - `issue-stock` sees the WZ an invoice already has, and says why it cannot issue
- `alreadyIssued` also reads `Dokument.DokumentyPowiazane`: Nexo links the automatic WZ there, and
  `DokumentyRealizujace` came back empty for invoices that had one. FS 2024/06/27 (WZ MG/2024/06/43, warehouse cost 0)
  was reported as not issued, so an apply could have issued its goods twice.
- An invoice whose status already creates automatic documents but has no linked WZ is refused instead of saved again.
- `shortages` lists the cards whose free quantity on the invoice date (`IMagazynier.IloscWolna`) is below the invoice
  quantity, and refuses the issue up front, dry run included. Nexo refused FS 2024/06/16 with `Zapisz() = false` and no
  validation message.
- `warehouseDate` (optional) dates the WZ later than the invoice: `DokumentHandlowy.DataMagazynowa` with
  `SynchronizacjaDatyMagazynowej` = `Brak`; stock is checked on that day; not before the invoice date, not after today.
  For goods delivered after an invoice issued ahead (FS 2024/06/16: WZ on 19.06.2024, owner 4.12.2026).

### Fixed (2026-12-04) - every sales invoice issues its goods (WZ)
- Historical sales invoices (issue date over 30 days back) default to status 15 "Wydany towar i wykonane usługi" instead
  of 4 "Bez rezerwacji", and `PominAutomatyczny` / `WylaczKontroleRealizacji` are set only for a status without automatic
  documents. Nexo creates the WZ on save and refuses the invoice when that day's stock is short. Before, these invoices
  never issued stock (June 2024 ILUO imports: `goodsCostWarehouse` 0, no WZ). `statusId` 4/11/17 still skip the WZ on
  purpose.
- `PATCH /api/documents/{id}` with `statusId` sets `Dokument.StatusDokumentu`; it wrote a non-existent `Dokument.Status`.

### Added (2026-12-04) - WZ for a saved invoice, reservations of a saved order
- `POST /api/documents/{id}/issue-stock` (`statusId`, default 15; `apply`): moves a saved FS to a status that creates
  automatic documents, so Nexo issues the goods on save; reports the status, warehouse cost and realising documents before
  and after. Nothing changes for an invoice that already issued (`alreadyIssued`) or has only services
  (`nothingToIssue`), so a dry run also checks a new invoice.
- `GET /api/documents/capabilities` lists `stockIssue` (`sales-invoice`, `{id}/issue-stock`), so a client can refuse to
  create invoices on a bridge that still skips the WZ.
- `POST /api/documents/{id}/reservations` (`action` `release` | `restore`, optional `symbols`, `apply`): releases
  (`IDokumentRezerwujacy.ZwolnijRezerwacje`) or restores (`ZwiekszRezerwacjeDoMaksimum`) the reservations of a saved
  reserving document such as a ZK, for back-dated documents that need a delivery a later order holds.

### Fixed (2026-12-04) - edits of saved documents
- `PATCH /api/documents/{id}` opens the document through its business object (`IDokumenty.Znajdz`); it called a
  non-existent `Edytuj` and never edited anything ("'Dokumenty' does not contain a definition for 'Edytuj'"), and read a
  non-existent `.Dokument` (now `.Dane`). The business object is disposed after the call.

### Added (2026-12-04) - recalculation of a saved FS/PA from gross
- `POST /api/documents/{id}/recalculate-from-gross` (`lines` by LP with quantity and gross price, `expectedTotalNet`,
  `expectedTotalGross`, `apply`): sets `OperacjePrzeliczaniaPozycji.Brutto_ID` and the line gross prices, `Przelicz()`,
  moves a single payment to the new total (`Ustaw100Procent`), and saves only with `apply` when nothing is refused.
  Number, dates, lines, quantities and stock stay. For the June 2024 ILUO imports saved from net before the fix above.

### Fixed (2026-12-04) - sales documents calculated from gross
- `POST /api/documents/sales-invoice` and `POST /api/documents/receipt` with `calculatePricesFromGross` set the typed
  `Dokument.OperacjePrzeliczaniaPozycji = OperacjePrzeliczaniaPozycji.Brutto_ID` after the buyer (as the shop sale does)
  and refuse to save when Nexo does not keep it. The invoice path only tried guessed property names, which never
  existed, and the receipt had no such option: ILUO documents calculated from gross came out a few grosze off
  (FS 2024/06/32: 26 × 160,00 = 4160,00 gross in ILUO, 4159,96 from net).
- A receipt line with both prices takes the gross price when the receipt is calculated from gross.
- `GET /api/documents/capabilities` lists the endpoints under `grossCalculation`.

### Added (2026-12-04) - lot trace and lot swap for back-dated documents
- `GET /api/inventory/lot-trace?symbol=&warehouse=MG`: per receipt of a card, the document that brought it in and
  every issue or reservation that took from it (`Rozchody.PrzychodZrodlowy_Id`), read only.
- `POST /api/inventory/lot-swap`: moves part of an issue from its receipt to another receipt of the same card and
  warehouse through `IWydanie.Wycofaj` / `IWydanie.Zadysponuj` and `IMagazynier.Zapisz`; dry run unless `apply`.
  Refused for reservations, a larger quantity, another card or warehouse, the same receipt, or a later receipt.
- `POST /api/inventory/lot-swap/returned-reissue`: a position returned in full (e.g. a WZ corrected to zero) takes over
  the delivery of its reissue and keeps its return (same `Zwrot`); the reissue takes the new return receipt. One
  `IMagazynier`, one `Zapisz`; dry run unless `apply`.
- `POST /api/inventory/cost-correction`: Nexo's warehouse cost correction (KK) for a warehouse and date range.
- Writes only with `Inventory:LotSwapEnabled` and on databases listed in `Inventory:LotSwapDatabases` (empty by default).

### Added (2026-12-03) - shop sale document with an idempotency key
- `POST /api/documents/shop-sale`: one FS (`UtworzFaktureSprzedazy`) or PA (`UtworzParagon`) for one shop order,
  without a ZK, typed (lookups by id in SQL), in one work item on the SDK thread. `referenceKey` goes to
  `Dokument.NumerReferencyjny`; exactly the same key with the same type and buyer (none for PA) returns 200 with
  `replayed: true` and that document; another type or buyer, several documents with the key, or a key stored in another
  letter case (the collation ignores case) returns 409, and nothing is created.
- All-or-nothing: an unknown warehouse, buyer, product or payment form, a payment form that does not fit `paid`/`due`,
  another price or line value after `Przelicz()` (a discount, a promotion or a fixed price is refused, never zeroed),
  other document totals, missing free stock (`IMagazynier.IloscWolna`; service cards are not checked), not exactly one
  payment of the requested form for the whole amount, or a refused `Zapisz()` return 422 with every reason; nothing is
  saved and no number is used. The document is calculated from gross, lines are in the base unit of the card, and the
  sale date is not synchronised with the issue date. `issueDate` and `documentNumber` are refused (400).
- `GET /api/documents/by-reference/{key}`: the document with the key (type, buyer, `isCanceled`, lines with `itemRef`);
  404 only after a search that worked, 503 when the search or the read failed (no field falls back to a default), 409
  for several documents or a key in another letter case.
- No exception text in any response of the two routes; a `Zapisz()` that threw is a 500 pointing to the key read.
- `GET /api/documents/capabilities` lists `"invoiceForm": ["sales-invoice", "shop-sale"]`; the refusal on other routes
  names both and still starts with the old text.
- `sales-invoice`, `receipt` and the MCP tools are unchanged. Contract: `docs/shop-sale.md`.
- Why: WolfFire issues FS/PA for shop orders directly (ADR COD-3982, variant B). The old path needed a ZK push and
  `realize-orders`, had no idempotency key, and skipped unknown products without an error.

### Added (2026-11-30) - delivery method of a customer order (ZK) and the SposobyDostaw dictionary
- `GET /api/dictionary/delivery-methods`: `id`, `name`, `isActive` from `ISposobyDostaw` (typed). The entity has no active
  flag: a method deleted while used on documents goes to the recycle bin, so `isActive` = not in the recycle bin.
- `POST /api/customer-orders` takes an optional `deliveryMethodId`, set on `Dokument.SposobDostawy` after the customer and
  the recipient (setting the recipient puts its default method on the ZK, `DokumentPart.UstawDomyslnySposobDostawy`).
  An unknown or inactive id does not block the order: the ZK is created without a delivery method (the default is
  cleared) and the response `message` says so.
- `PUT /api/customer-orders/{id}` takes an optional `deliveryMethodId`. An unknown or inactive id returns 400 before any
  field is set, so nothing is saved. The update still sets only the fields sent; lines and amounts are not touched.
- ZK responses (`POST`, `PUT`, `GET /{id}`, `by-number`) carry `deliveryMethodId` and `deliveryMethodName`, always
  present (null = no method), read typed in `OrderReader.EnrichHeader`.
- Checked in the IL of SDK 62.0.0.9537, not against a database: a ZK carries a delivery method
  (`CzyDokumentOkreslaSposobDostawy`), a method with a required parcel number only warns on a ZK
  (`BrakNumeruPrzesylkiOstrzezenie`, not blocking), and no edit rule of an open ZK covers the field.
- All fields are optional; a client without them works as before. No configuration or environment change.

### Added (2026-11-20) - stock at a date, the next document number; free-quantity fixed
- `GET /api/inventory/stock-at-date?symbol=&warehouse=&date=` (read only): `IMagazynier.IloscWolna(D)`,
  `IloscWolna(D 23:59:59)`, `IloscDostepna(D)` and today's `StanyMagazynowe.IloscDostepna` (what the stock pre-check
  uses) for one card; 400 for a bad date, 404 for an unknown card or warehouse. Bound to the typed overloads.
- `GET /api/documents/next-number?type=&date=[&warehouse=]` (read only): the number Nexo would give the next FS, PA,
  KFS, ZW, RW or PW on that day, from `IZrodloNumerow.PodajPrzewidywanyNumer` on an in-memory document that is
  disposed unsaved; nothing is reserved. A prediction of another period, or without a number, is an error. The code
  calls no `ZarezerwujNumer`, `Zarezerwuj`, `ZatwierdzRezerwacje` or `Zapisz` (a test reads it). A KFS / ZW is
  previewed without its original (no real document loaded, no correction events): an approximation from the date
  and the warehouse, which `basis` says.
- `GET /api/inventory/free-quantity` called a 2-argument `IloscWolna` that SDK 62 does not have; the exception was
  swallowed and today's stock came back as the free quantity. It now calls `IloscWolna(DateTime?, Asortyment, Magazyn)`
  typed, takes an optional `date`, reports `source`, and a failure is a 500 (details in the log, no exception text in
  the response).
- `docs/stock-at-date.md`: the stock-at-date findings and the host checks. The stock pre-check itself is unchanged.
### Added (2026-11-19) - invoiceForm on sales-invoice (paper / KSeF form)
- `POST /api/documents/sales-invoice` takes an optional `invoiceForm`: `Papierowa` (a paper invoice, not sent to KSeF) or
  `KSEF`, case-insensitive. Applied to `Dokument.FormaFaktury` (SDK 62.0.0.9537: `byte?` of `FormaFaktury`) right before
  `Zapisz()` and read back. 400, nothing saved and a stated number given back, when the value is another one, when
  `KSeFExtensions.OkreslaFormeFaktury` is false, or when Nexo keeps another form. Not set: no change.
- `GET /api/documents/capabilities` lists it: `"invoiceForm": ["sales-invoice"]` (`explicitDocumentNumber` unchanged).
- Every other endpoint refuses a top-level `invoiceForm` value with 400 (`InvoiceFormFieldFilter`, like `documentNumber`);
  an explicit `"invoiceForm": null` asks for nothing and passes everywhere.
- A KFS made from a paper FS (`sales-invoice-correction` with `originalDocumentId`) is set to `Papierowa` before `Zapisz()`,
  guarded by `OkreslaFormeFaktury` and read back; a refusal or another form refuses the correction. The SDK docs do not say
  that `UtworzKorekteFakturySprzedazy(DokumentDS)` carries `FormaFaktury` over. A ZW (receipt return) is left as it is.
- Document responses (`POST` FS, `GET /api/documents/{id}`) carry `invoiceForm` and the KSeF status name
  (`KSeFExtensions.StatusKSeF`) in the existing `ksefStatus.status`; read-only, null when unavailable.

### Fixed (2026-11-19) - typed correction contract; GET /api/health/version
- A correction of an existing document (`originalDocumentId`) now refuses by name the fields the corrected document sets
  and the typed path would ignore: `customerId`, `customerNIP`, `warehouseSymbol`, `originalDocumentNumber`,
  `reserveNumber`. A stated `items[].productId` must be the product of the position (`AsortymentAktualny.Id`).
- The old dynamic path (no `originalDocumentId`) and `purchase-invoice-correction` refuse an empty `correctionReason`
  with 400 in the handler, as the request model did before #67 ("The CorrectionReason field is required.").
- A test that every optional reference property of the correction requests is nullable (`NullabilityInfoContext`): MVC
  treats a non-nullable one as required, which `Validator.TryValidateObject` does not show.
- `GET /api/health/version`: the git commit, dirty flag and UTC build time baked in at build (`AssemblyMetadata`, csproj
  target `BakeBuildInfo`; "unknown" without git), the SDK the bridge runs on and the installed Nexo version.
- README: where to see the versions on the host and the order of a Nexo upgrade (SDK → contract tests → Nexo → restart).
- RW from a customer order (`POST /api/warehouse-documents/rw/from-order`) no longer returns exception text: a failed
  `WypelnijNaPodstawieZK` returns the RW's validation messages (400) or a neutral 500, and the outer catch of that
  endpoint no longer lists `ex.Message`; the text stays in the log (review of #68).

### Fixed (2026-11-19) - save guard: SaveChanges in any form, FS/PA/RW save exceptions found by place
- `FiscalSaveGuardTests` forbids `SaveChanges…` in any form. `SaveChangesAsync().Wait()` passed the old `SaveChanges(`
  check. A method group, `nameof` and a name for reflection count too.
- In the FS, PA and RW write paths, the guard now finds the save exception by its place, not by its name. These paths are:
  - REST `sales-invoice`, `receipt`, `warehouse-documents/rw` and `rw/from-order`;
  - MCP `CreateSalesInvoice` and `CreateReceipt`.
- The rule for those paths:
  - The catch variables of the innermost `try` around `Zapisz()` may reach only log statements, whatever their names.
  - Copies of the exception are followed (`saveException = ex`, `inner = ex.InnerException`).
  - A `throw` in that catch counts too: the outer catches return `ex.Message`.
  - A `Zapisz()` outside a `try` fails the test, and so does a renamed path.
  - Why: the name rule (`save…Ex`) missed `detailErrors.Add(ex.Message)` in the FS catch.
- `logger.` (MCP tools, helpers) now counts as a log statement, like `_logger.`.
- MCP `CreateSalesInvoice` / `CreateReceipt` and `POST /api/warehouse-documents/rw/from-order` no longer return the
  exception text of a save that threw; the text stays in the log. Instead:
  - when Nexo has validation messages, they return those (REST: 400);
  - otherwise they return "… save failed; the bridge log has the details" (REST: 500).
- Targets SDK 62.0.0.9537; no SDK or package changes.
### Notes (2026-11-19) - Nexo 62.0.3 not supported yet
- The bridge targets **SDK 62.0.0.9537**, matching production Nexo 62.0.0. **Nexo 62.0.3 is not supported yet**: an upgrade
  needs an SDK swap and a contract run on Windows first. With `PreferDeploymentBinaries=true` the bridge loads the DLLs of
  the Nexo installation at start, so upgrading Nexo on the bridge host before that would run 62.0.3 binaries under code
  built on 62.0.0. No SDK or package reference changes in these releases.
### Fixed (2026-11-19) - correctionReason is optional
- `CreateCorrectionRequest.correctionReason` was `[Required]`. The typed correction of an existing document (#65) refuses a
  non-empty reason it cannot apply yet, so model validation refused every such request first ("The CorrectionReason field
  is required"). Found on the deployed bridge with a request that is refused before any write. The reason is now optional;
  the old dynamic path still applies it when given.

### Changed (2026-11-19) - typed correction of an existing FS / PA (sales-invoice-correction, receipt-return)
- With `originalDocumentId`, `POST /api/documents/sales-invoice-correction` (KFS of an FS) and `POST /api/documents/receipt-return`
  (ZW of a PA) run a typed path: `IKorektyDokumentowSprzedazy.UtworzKorekteFakturySprzedazy` / `UtworzZwrotDoParagonu`, then
  `IPozycjeKorektDokumentu.SprobujKorygowacPozycjeWedlugId` per line, all or nothing.
- A line names a position of the corrected document (`originalPositionId`, required) and its change (`quantityCorrection`);
  the quantity after the correction must not go below zero, and a stated `productSymbol` must be the product of that position.
- Fails loudly with the reasons (400), nothing saved:
  - a line Nexo does not accept (its `Komunikat`);
  - a moved issue date;
  - a refused `Zapisz()` (validation errors);
  - an original document of the other type.
  - Fields this path cannot apply yet are refused by name: `correctionReason`, `priceNetCorrection`, `unit`, `itemCorrectionReason`.
- `issueDate` is now applied to a receipt return (it was ignored, so the ZW took today's date and number), and `notes` are kept
  on both corrections (they were dropped without a word).
- Without `originalDocumentId` both endpoints behave as before.
- Why: the ILUO transfer must recreate 10 KFS and 12 ZPA (D7). ILUO keeps a correction line as the state after the correction,
  linked to the corrected position, and every one of them returns whole lines. The old dynamic path swallowed failed lines
  (`catch {}`), added receipt-return lines at the product's default price and skipped the corrected positions.

### Fixed (2026-11-19) - save failures: guard tests, RW leak, transient errors as 500
- `FiscalSaveGuardTests` now forbids every save past the validation:
  - `.Zatwierdz(` (the `Zatwierdz()` + `Zapisz()` retry) and `SaveChanges(` in any form;
  - the text of a save exception (`save…Ex.Message`, `?.Message`, `.ToString()`) outside a `_logger.` statement.
  - Scope: Controllers, Helpers, Services and Mcp. A self-test feeds it the review's mutants.
- RW (`WarehouseDocumentsController`) no longer returns the save exception and its stack trace (`saveEx.ToString()`). It
  returns the validation messages instead.
- A save that throws without validation messages (SQL timeout, deadlock) returns 500 instead of 400 for FS, PA and RW, so
  a client can tell a transient failure from a refusal.
- `PeriodMismatch` checks the issue date's period in every form first, so "number/month/year" with a number of 1000 or
  more ("FS 1234/06/2024") is not read as the year 1234. A mismatch counts only for years 2000-2099.

### Added (2026-11-19) - documentNumber refused where it is not applied
- A global resource filter (`DocumentNumberFieldFilter`) refuses a POST/PUT/PATCH JSON body with a top-level
  `documentNumber` (any letter case) on every action without `[AppliesDocumentNumber]` with 400: model binding would
  drop the field and the document would take the next free number. Only `sales-invoice` and `receipt` carry the
  attribute. The body is buffered and parsed only when its text contains `documentNumber`; nested fields and
  look-alikes (`relatedDocumentNumber`) do not count. It runs after authorization and the configuration-flag filters.
- Making another endpoint apply the field takes the request property, the code applying it, the attribute on the
  action, and the entry in `ExplicitDocumentNumber.SupportedEndpoints`.

### Fixed (2026-11-19) - stated numbers: date and period checks
- Sales invoices with `documentNumber` now refuse (400, the number is given back) when reserving the number moved the
  issue date, like receipts.
- The receipt check never ran: it read the date through a `dynamic` call, so `.HasValue` threw and the surrounding catch
  swallowed it. Both paths now read the date through a typed helper.
- `ExplicitDocumentNumber.Reserve` checks the period in the reserved number (yyyy/MM, MM/yyyy, yy/MM or a lone year in
  the preview) against the issue date and refuses a number from another month.

### Fixed (2026-11-19) - a refused FS/PA save is final
- `POST /api/documents/sales-invoice` and `POST /api/documents/receipt` no longer try other saves after `Zapisz()`
  refuses the document. `ZapiszBezWalidacji()`, `Zatwierdz()` + `Zapisz()`, `ZapiszZatwierdzone()` and the reflection
  `ObjectContext.SaveChanges()` are gone. The request returns 400 with the validation errors, and nothing is saved.
- A receipt whose `Zapisz()` throws returns the validation messages of the business object (`SdkErrors`) instead of the
  exception text; the exception stays in the log.
- Why: a fiscal document saved past its validation (a number Nexo refused, no buyer, broken totals) is worse than no
  document. The fallbacks broke the rule that fiscal writes are all-or-nothing and never retry. A guard test keeps them out.

### Added (2026-11-19) - documentNumber on POST /api/documents/sales-invoice and /receipt
- `documentNumber` (int, 1 or more) states the number of the invoice or receipt in its series instead of the next free
  one: typed Nexo manual numbering (`IObiektNumerowany.ZarezerwujNumer(int)`, after the dates are set). Takes precedence
  over `reserveNumber` and needs `issueDate`, because the series follows the date.
- Fails loudly, nothing is saved: 400 when the series does not allow manual numbers
  (`IZrodloNumerow.MoznaNadacNumerRecznie`), when Nexo refuses the number (a `NumeracjaException` message comes back, any
  other failure only in the log), reports reservation warnings, reserves a different number, or (receipt) moves the
  issue date while reserving. A number that is reserved but not saved is given back (`ZwolnijNumer`), so a refused save
  leaves no hole.
- With a stated number a refused `Zapisz()` returns its errors: the fallback saves (`ZapiszBezWalidacji`,
  `Zatwierdz` + `Zapisz`, `ZapiszZatwierdzone`, `ObjectContext.SaveChanges`) are skipped, because they could keep a number
  Nexo refused. Requests without `documentNumber` behave as before.
- `customer-order`, `purchase-invoice` and `vat-margin-invoice` refuse `documentNumber` with 400 instead of ignoring it.
- `GET /api/documents/capabilities` returns `{"explicitDocumentNumber": ["sales-invoice", "receipt"]}`. Clients send
  `documentNumber` only when the bridge lists the endpoint; an older bridge answers 404 and has silently ignored the field.
- Why: the ILUO → Nexo transfer must fill numbering gaps with the number the customer got (FS 24 and 27 of June 2024,
  below FS 28 that Nexo already has). Before this change the field was ignored and such a document took the next free
  number.

### Fixed (2026-11-19) - test project compiles
- `ApiSecurityTests` imports `Microsoft.AspNetCore.Http` (`DefaultHttpContext`, `StatusCodes`); the test project
  references `InsERT.Moria.API` for the numbering fakes.

### Fixed (2026-10-31) - corrected document for real correction symbols
- `DocumentDto.correction` is now set for `Symbol` KFS and KFZ. The first release checked FSK, FZK and PAK, the names of
  the document type dictionary, while `Dokument.Symbol` of a correction is KFS or KFZ (SDK `TypDokumentu`), so every
  correction returned `correction: null`. PAK is dropped: a receipt return is a separate document type (`ZW`).
- Why: WolfFire links a purchase invoice correction to its invoice only through this field (COD-1928).

### Added (2026-10-31) - corrected document in GET /api/documents/{id}
- `DocumentDto.correction` (`originalDocumentId`, `originalDocumentNumber`) from `Dokument.DokumentKorygowany`, the same
  reads as the correction creation endpoints. Set for KFS and KFZ (see the fix above); `null` for every other symbol, which skip the
  lookup. A correction without a known corrected document returns the object with null fields. Also in
  `GET /api/documents/by-number/{number}`. Lists are unchanged.
- Why: WolfFire could not link a purchase invoice correction (FZK) to its invoice, so the purchase price history could
  not tell the corrected price from a separate purchase (COD-1928). The name differs on purpose from the four fields
  WolfFire guesses today, so this release does not link sales corrections to commissions before WolfFire decides to.

### Added (2026-10-29) - PUT /api/dictionary/price-lists/by-id/{id}/items/price-lock
- Locks or unlocks the price on documents (`CenaSztywnaNaDokumencie`) of main price list positions through
  `ICennikPozycje.UstawBlokadeCen`: `{"productIds": [...], "locked": false, "dryRun": true}`. All-or-nothing, 1-200
  products, positions that already have the requested lock come back `unchanged`, and a sales price change refuses the save.
- Why: the bridge could switch the lock on (`lockPrices` in the cost refresh), but not off. Offers could not discount
  the embroidered sweatshirts the 22.10 cost refresh had locked.

### Changed (2026-10-29) - recalculate-costs no longer locks prices by default
- `lockPrices` now defaults to false, and mode `full` no longer requires it. `UstawBlokadeCen` is the price lock on
  documents, not a recalculation lock: it blocked price changes and discounts on offer, order and invoice lines. The
  sales price is kept by the existing check that refuses the save when Nexo would change it.
- `priceLocked` in the response reports the position's lock after the refresh, not the request flag.

### Added (2026-10-23) - kit cost from components in POST .../items/recalculate-costs
- `recordPriceFromComponents` sets each kit's registry price (`Asortyment.CenaEwidencyjna`) to the sum of quantity x
  registry price of its components (rounded to 2), before the price list refresh. A kit's base price is its registry
  price, so with `mode: calculation` the cost and margin follow the components. This replaces the client-side scripts.
- `componentProductIds` adds every kit that contains one of the given components (one SQL query). Example: all
  embroidered T-shirts after the blank T-shirt got a new purchase price.
- A kit is refused, or reported as `skipped` with `skipIncompleteKits`, when:
  - a component is counted in a unit other than its base unit;
  - a component has no registry price.
  
  In both cases the sum would understate the cost and give a false margin.
- Order: price list positions are checked first, then the kit cards are saved, and then the price list is opened again
  and refreshed, so it reads the new base prices. A refused card stops the request; the cards saved before it are named.
- Each change reports `oldRecordPrice`, `recordPrice` and `projectedMargin`, which is the margin at the current net
  price. In a dry run no card is saved.
- Why: the Codex catalogue report of 22.10 found 105 kits with cost 0, 79 with cost at or above the net price and 50
  with a margin below 20%. A component price change must move every affected kit's cost without a script.

### Fixed (2026-10-22) - variant number is LpWariantu
- The variant creator and mover set `Asortyment.Numer`. That is not the variant number: it is empty on every variant,
  and Nexo cleared it on save. The variant number is `LpWariantu`, which Nexo assigns itself when a card is created in
  a model or moved into one. Seen on 22 October: new ZOSP variants got 7 and up, and the first card moved into STRAŻ
  got 1.
- Both no longer set any number. `GET /api/product-models/{id}` returns `LpWariantu` as the variant number, which was
  empty before.
- Variant property values (`variantProperties` on a product, `values` of model variants) also carry `propertySymbol`
  (`Wlasciwosc.Symbol`: "Kolor", "RM", "RS"…). The full property name ("Rozmiar międzynarodowy (S,M,L)") is not a stable
  key for WolfFire to map colour and size; the symbol is what variant names show.

### Added (2026-10-22) - product models: list, details, and moving a card into a model
- `GET /api/product-models?search=` lists models, the Subiekt cards that group variants. Each model has its name,
  signature, properties and variant count.
- `GET /api/product-models/{id}` returns one model with every variant: symbol, name, number and property values.
- `PUT /api/products/{id}/model` with `{"modelId","values","symbol","dryRun"}` makes an existing card a variant of the
  target model:
  - sets the model and the next free number (counting the recycle bin);
  - sets the value of every property of the target model, by property name or symbol;
  - sets the new symbol, if given;
  - regenerates the name and description from the model.
  - Kind, group, components and prices stay as they are.
  - Refused with 400, nothing saved: an unknown property or value, a missing value, a value set another variant already
    has, a symbol of another card, or a property of the card that the target model does not have.
- Reads are SQL projections, which never lazy load untracked entities. The move opens the card as a business object, as
  `PUT .../variant-properties` does.
- Why: seven unused Coyote CY kits generated in the FLRA 340 model (`PMTPROD01391_CY12–CY18`) can be reused as variants
  of the embroidered T-shirt STRAŻ (`DMSUDKP00090`) instead of being deleted. The bridge also had no way to look at a
  model.

### Fixed (2026-10-22) - POST /api/products/{id}/variants failed on every request
- The first dry run (ZOSP T-shirts, template `DMSUDKP03820_0113`) failed with "When an object is returned with a
  NoTracking merge option, Load can only be called when the EntityCollection or EntityReference does not contain
  objects".
  - Cause: entities from `Dane.Wszystkie()` are not tracked. The model's variant list was already partly filled with the
    template by relationship fix-up, so lazy loading it threw.
- The model (properties, allowed values, existing variants, highest number) is now read once through a business object
  of the template, which is never saved. The same pattern is used by `PUT .../variant-properties`.
- The new card gets fresh untracked entities only: the template, the model, each property and each value.

### Fixed (2026-10-22) - kind change refused up front, primary supplier flag, variant errors
- `PUT /api/products/{id}` with `type` now returns 400 before touching Nexo. Nexo refuses to change the kind of an
  existing card ("Nie można zmieniać rodzaju asortymentu w kartotece"; seen on `PMTPROD01391_CY13`), so the write from
  #53 could never succeed. The message says how to recreate the card.
- `suppliers[].isPrimary` compares the primary supplier by id (`DostawcaPodstawowy()`, then
  `DaneAsortymentuDostawcyPodstawowego`). The reference comparison reported PROMOEFEKT on `PMTPROD01391_0113` as not
  primary.
- A 500 from the variant property endpoints now carries the exception and its root cause, as the other controllers do.
  The first dry run of `POST /api/products/{id}/variants` returned a bare "Error creating the variants".

### Added (2026-10-22) - new model variants through POST /api/products/{id}/variants
- `{id}` is an existing variant of the model. Each new variant is filled from it (`IAsortyment.WypelnijNaPodstawie`:
  kind, group, units, VAT, suppliers, model) and gets:
  - a value for every model property (`Asortyment.WlasciwosciAsortymentu`);
  - the next free variant number, counting variants in the recycle bin;
  - the given symbol, or `AutoSymbol()`;
  - a name and description generated from the model.
- Barcodes are never copied. Kit components are copied only with `copyComponents`.
- A value set the model already has is reported as `exists` and not created again, so a repeated request is safe.
- Every variant is validated before anything is saved. The save phase stops at the first variant Nexo refuses; the
  variants saved before it stay, and the rest are reported as `skipped`. `dryRun` validates only.
- Why: every new colour and size (DDP 04282, FLRA 340 Coyote CY, ZOSP T-shirts and polars) had to be generated by the
  owner in Subiekt, and the generated cards still needed their kind, group, supplier and price fixed.

### Added (2026-10-22) - variant property values and suppliers in GET /api/products/{id}
- `variantProperties`: the value of each model property of a variant, in model order (e.g. Kolor: Czarny, Rozmiar: S).
- `suppliers`: every supplier of the product, primary first, with the supplier's own product code
  (`DaneAsortymentuDlaPodmiotu.Symbol`) and the declared purchase price.
- Why: colour and size were read from variant names, and a supplier set through `supplierId` could not be checked.

### Added (2026-10-22) - product kind and primary supplier through PUT /api/products/{id}
- `type` (Goods, Service or Set) sets the card to the default Nexo kind of that type
  (`RodzajeAsortymentu().DaneDomyslne`). A kit that still has components cannot change; Material is refused.
- `supplierId` adds the contractor as a supplier (`IAsortyment.Dostawcy.Dodaj`) and makes it the primary supplier.
- Why: the Coyote CY variants of FLRA 340 (PMTPROD01391_CY12–CY18) were generated in Subiekt as kits, without a
  supplier. They must be goods from [PMT] PROMOEFEKT like the other FLRA colours, and the owner cannot change the kind in
  Subiekt.

### Added (2026-10-22) - variant properties: allowed values and the value of a variant
- `GET /api/product-properties`: every variant property (`Wlasciwosc`, e.g. "Kolor", "RM") with its allowed values
  (`Wlasciwosc.CechyAsortymentu`).
- `POST /api/product-properties/{id}/values` with `{"name"}` adds an allowed value to a property, e.g. a new colour.
  - A value of the same name already in the dictionary (`CechaAsortymentu`) is reused; otherwise it is created.
- `PUT /api/products/{id}/variant-properties` with `{"property","value","regenerateName"}` sets the value of one
  property on one variant, e.g. Kolor: Piaskowy → Beżowy.
  - It changes `Asortyment.WlasciwosciAsortymentu` of that product only.
  - It regenerates the variant name and description from the model (`WygenerujNazweWariantu` / `WygenerujOpisWariantu`).
  - A value that the property does not allow returns 400, and nothing is saved.
- Why: production polars sewn from beige fabric were named "Piaskowy". The global value "Piaskowy" stays, because
  it is also the real sand of other products. The owner needs to switch only those variants, and later add CY
  (coyote).

### Added (2026-10-22) - registry price of a product through PUT /api/products/{id}
- New field `recordPrice` (`Asortyment.CenaEwidencyjna`), rounded to 2 decimals and reported in `fieldResults`.
- Why: the dry runs of `recalculate-costs` showed where a kit's base price comes from.
  - With the function `WgCenyEwidencyjnej`, the price list takes the registry price of the kit card itself, not the
    value of its components. DMSUMDP02063_0808: 3.50, the card's registry price, while its components cost 10.15.
  - New kits have 0.
- To make the cost of a kit current: set `recordPrice` to the value of its components, then call
  `recalculate-costs` with `mode: calculation`. That mode keeps the sales price and recalculates the margin.
- `mode: full` changed the sales price despite the lock (DMSUMDP02063_0808: 38.00 → 40.67 gross). The guard refused
  it, and nothing was saved.

### Fixed (2026-10-22) - recalculate-costs did not refresh the base price
- In the first version, `POST .../items/recalculate-costs` ran only `AktualizujCeneKalkulacyjna`.
  - That method recalculates the calculation price from the current base price and leaves the base price as it is.
  - So a kit with base price 0 stayed at 0: the dry run on DMSUMDP04282_0108 returned cost 0, where the components
    give 12.34.
- New `mode` parameter:
  - `full` (default): locks the sales prices first (`UstawBlokadeCen`), then recalculates the whole position from the
    base price (`AktualizujPozycjeCennika`). It needs `lockPrices`.
  - `estimate`: switches on `SzacujKosztKompletuZeSkladnikow` for kits, then runs `PrzeliczSzacunkowyKoszt` and
    `AktualizujCeneKalkulacyjna`.
  - `calculation`: the previous behaviour.
- The sales price guard is unchanged: if a sales price would change, nothing is saved.
- The response now also has `oldEstimatedCost` / `estimatedCost`.

### Added (2026-10-22) - refresh the cost of price list positions and keep the sales price
- `POST /api/dictionary/price-lists/by-id/{id}/items/recalculate-costs` with `productIds` (1-200), `lockPrices`
  (default true) and `dryRun`.
  - It runs `ICennikPozycje.AktualizujCeneKalkulacyjna` on the main positions. The base and calculation price come
    from the price list defaults, which for a kit is the sum of its components. Nexo then recalculates the margin,
    markup and profit, and the sales price stays.
  - `lockPrices` locks the sales prices (`UstawBlokadeCen`), so a later cost change moves the margin and not the price.
- Why: a kit's cost is refreshed only when the price list is updated. After its components change, or for a new kit,
  the price list keeps the old cost or 0, and the margin looks like 100%.
  - On 2026-10-22: 36 new DMSUMDP04282 cards had cost 0.
  - 11 sand DMSUMDP02063 cards had 3.27 instead of 10.15.
- All-or-nothing, with one `ICennik.Zapisz()`. Nothing is saved, and the request returns 400, when:
  - the price list is closed;
  - a product or its single main position is missing;
  - a kit position is priced from its components (`WyliczCeneKompletuZeSkladnikow`);
  - Nexo would change a sales price.

### Fixed (2026-10-22) - discounts were never returned
- `GET /api/discounts`, `/{id}` and `/for-contractor/{id}` read the discount (`Rabat`) through members it does not have:
  `Aktywny`, `OdDaty` / `DoDaty`, `Symbol`, `Opis`, `Priorytet`, `ProcentRabatu`, `KwotaRabatu`. As a result:
  - the default `activeOnly=true` filtered every discount out;
  - without it, mapping threw ("Cannot perform runtime binding on a null reference");
  - the list never carried `subjects`, which the WolfFire discount sync needs to link a discount to contractors.
- The new typed `DiscountReader` runs two SQL queries per page (discounts, then their contractors):
  - `name` from `Nazwa`;
  - the new `kind` (`RodzajRabatu`: Procentowy, Kwotowy, KwotowyOdWartosci, ProcentowyOdWartosci);
  - `type` (Percentage / Amount), with `amountValue` from `Kwota`, `percentValue` from `Procent`, and
    `currencySymbol`. Nexo keeps `Procent` as a fraction ("Standardowy 5%" is 0.05), and `percentValue` reports it in
    percent (5), which is what the WolfFire `PriceResolver` expects;
  - `subjects` from `Podmioty`, now on list rows too.
- A Nexo discount has no symbol, validity period, priority or activity flag. `symbol`, `validFrom` / `validTo` and
  `priority` stay null, and `isActive` is true (the recycle bin is never listed). `activeOnly` and `validAt` filter
  nothing. `by-symbol` is unchanged and still finds nothing, because there is no symbol.
- `pageSize` above 500 or `page` below 1 return 400.

### Fixed (2026-10-22) - contractor create
- `POST /api/customers` always ended with 500. It created the card with the generic `Utworz()` and assigned members that
  do not exist on `Podmiot`: `Symbol`, `NazwaPelna`, `REGON`, `AdresGlowny`, `Kontakty.DodajEmail`. It also wrote the
  wrong `Typ` values (0/1 instead of `TypObiektu`). The address, e-mail, phone and bank account were dropped silently.
- The endpoint is now typed (`CustomerCreator`), following the SDK sample `ImportEksportPracownikow`:
  - the card is created with `UtworzFirme()` or `UtworzOsobe()`; a person needs the new `firstName` and `lastName`;
  - symbol through `Sygnatura.PelnaSygnatura`, or `AutoSymbol()` when it is omitted (`symbol` is no longer required);
  - NIP (Polish check digit validated), EU VAT number (`NIPUE` with `PodatnikUE`), REGON;
  - primary address through `DodajAdres(TypyAdresu.DaneDomyslne.Glowny)` with the country from the dictionary;
  - e-mail, phone and website as primary contacts of the default kinds;
  - `notes`, `isActive`, `isOneTime`, `isEuTaxpayer`, `documentBlock`, and the new `groupIds` (`Podmiot.Grupy`);
  - everything is saved with one `Zapisz()`.
- Responses:
  - 400 lists one message per invalid field. A refused save carries the Nexo errors, read typed through `SdkErrors`.
  - 409 when the symbol or NIP already belongs to a contractor, with that contractor in `data`. A retried request never
    creates a second card.
  - Fields the endpoint does not write (bank account, payment terms, credit limits, SUN, VAT flags other than EU, message)
    return 400 when set; before, they were dropped.
    
### Fixed (2026-10-22) - customer order (ZK) create
- `POST /api/customer-orders` is typed (`CustomerOrderCreator`). The late-bound version:
  - failed with 500 whenever `issueDate` was sent: it set `Dokument.DataWystawienia`, which does not exist; the date is
    `DataWydaniaWystawienia`. WolfFire `PushShopOrderToNexoJob` always sends it;
  - dropped line prices silently (`CenaNetto` / `CenaBrutto` inside `try/catch`);
  - dropped manual lines silently: `DodajUslugeJednorazowa(name, price, quantity)` was called, but the parameters are
    (name, quantity, unit symbol);
  - skipped unknown products and saved the ZK without the line;
  - read every product and contractor for each lookup.
- All-or-nothing:
  - validation first, then the customer (id, or exactly one contractor with the NIP raw or without separators), the
    recipient, the warehouse and every product are resolved in SQL;
  - any problem returns 400 with one message per field, and nothing is created;
  - a refused `Zapisz()` returns the Nexo errors.
- Line prices go to `PozycjaDokumentu.Cena` in the calculation mode of the order: `NettoPrzedRabatem` for net orders,
  `BruttoPrzedRabatem` for gross orders. A price of the other kind is converted with the line VAT rate and rounded to
  0.01. `discountPercent` (percent, 0-100) goes to `Cena.RabatProcent` as a fraction, because Nexo keeps 8.61 % as
  0.0861. Lines without a price keep the price list price.
- The document is created with `UtworzZamowienieOdKlienta()`. Before, it used the default configuration, or `Utworz()`,
  which always throws.
- Unchanged: the response shape (`CustomerOrderDto`, lines in request order). The reservation type, split payment and
  price level are still set late-bound, as before.
- Not applied, as before: item `unit` (products use the sale unit, services the template unit), item `vatRate`,
  `createReservation`, `currency` and `reserveNumber`.

### Fixed (2026-10-22) - refused saves report their errors
- The save error readers of the 13 write controllers read `InvalidData[].Errors` / `MemberErrors` late-bound. Nexo
  entities implement those members explicitly (`ITypedDataErrorInfo`), so the reads found nothing, and a refused
  `Zapisz()` returned 400 with an empty `errors` list.
- The readers now take the errors typed first, through `IObiektBiznesowy.Bledy` (`SdkErrors`, the same helper as #36 and
  #38), and keep the old read as a fallback.
- Affected: customers, customer orders, documents, warehouse documents, offers, orders, payments, products, product
  groups, attributes and templates, contractor groups, KSeF and assembly.
  
### Changed (2026-10-22) - document delta loads only the changed documents
- `GET /api/documents?modifiedSince=…` loads only the documents changed since then: header or settlement change time, the
  same condition as before, in one SQL query. Before, it loaded every document of the database on the SDK thread and
  then kept the changed ones. The other filters and the mapping run on those entities unchanged, so the result is the
  same.
- With `sortBy=modified_*`, a delta reads the stamps of the listed documents only (up to 2000 ids), instead of every
  document.
- Lists without `modifiedSince`, such as the nightly full pass, still scan; replacing that scan needs every list filter
  as SQL.
  
### Changed (2026-10-22) - lookups by id run in SQL
- `DynamicPropertyHelper.FindById` composes `Where(e => e.Id == @id)` on `Dane.Wszystkie()`, so the lookup runs as one
  SQL query. It used to enumerate `Wszystkie()`, materializing the whole entity set on the SDK thread until the id came
  up. Sets that are not a LINQ query, or whose element has no int `Id`, are still scanned.
- 53 hand-written copies of that scan in the controllers (`foreach SafeGetAll … if GetId == id … break`) now call
  `FindById`, with the same result. Among them are the details and write lookups of contractors, documents, customer
  orders, product groups, attributes and templates, KSeF, and `GET /api/products/{id}`.
  - The other product lookups are left to #38, and the ZK create lookups to #46; both rewrite them typed.
- The WolfFire product detail refresh calls `GET /api/products/{id}` once per product, so each call no longer reads the
  whole catalogue.
  
### Added (2026-10-22) - settlement state of many documents
- **`GET /api/documents/settlements`** returns documents with the state of their settlement (`Dokument.Rozrachunek`):
  `amount`, `remainingAmount`, `paidAmount`, `unsettledAmount`, `currency`, `dueDate`, `nextDueDate`, `overdueAmount`,
  `daysOverdue`, `installmentCount`, `isSettled`, `isOverdue`, `settlementModifiedAt`, plus the document number,
  contractor, gross value and `amountToPay`.
- It is one typed SQL query for the page and one count (`DocumentSettlementReader`). Every filter runs in SQL: `symbols`,
  `ids` (up to 200), `customerId`, `type`, `status` (same meaning as `/api/payments/receivables`), `open`, `overdue`,
  issue and due date ranges, `modifiedSince` (document or settlement changed, as in `GET /api/documents`), `isCanceled`
  and `includeWithoutSettlement`. Sort is `id`, `due_date`, `issue_date` or `issue_date_desc`. `pageSize` goes up to 1000.
- Overdue is decided per instalment of the payment schedule (`Rozrachunek.Pozycje`): `overdueAmount` is the remaining
  amount of the instalments past their due date, and `daysOverdue` counts from the earliest open one. A settlement without
  instalments uses `Rozrachunek.TerminPlatnosci`.
- Read only. The list and detail of `GET /api/documents` are unchanged.

### Changed (2026-10-22) - product list as one SQL query
- `GET /api/products` runs the filters (`search`, `type`, `activeOnly`, `modifiedSince`), the order and the page as one SQL
  query and projects only the list columns. Before, every request loaded every product card on the SDK thread
  (`Dane.Wszystkie()` materialized in memory) and filtered and paged it in memory: a 100-row page of a 6000-card
  catalogue cost 6000 entities, and all other bridge requests queued behind it.
- Same response and semantics. `search` still matches the symbol, the name or any unit barcode, now case-insensitive
  through the database collation and trimmed. The default order is explicitly by id; it was implicit before.

### Added (2026-10-22) - product delta and real kind/variant
- **`GET /api/products?modifiedSince=…&sortBy=modified_asc|modified_desc`**: only products whose card changed at or
  after the given time (`Asortyment.Naglowek.Zmieniono`, one SQL query). It is the same contract as the document delta.
  Every list row has `modifiedAt` and `createdAt`, so a client can detect bridges that support the delta.
  - Not covered: prices in price lists, stock levels, and products moved to the recycle bin (they leave
    `Dane.Wszystkie()`). They are not part of the card, so a periodic full pass stays.
- **Real product kind and variant**:
  - `type` in the list and the detail comes from `Asortyment.Rodzaj` through the SDK kind checks (`CzyKomplet`,
    `CzyUsluga`). Before, it was always `Goods`, because the mapper read `Rodzaj_Id`, which does not exist. Kinds that
    are neither goods, service nor set are still reported as `Goods`; the new `kindName` gives the Nexo name.
  - The `type` list filter, previously ignored, now filters. `Material` matches no Nexo kind.
  - `isVariant` / `modelId` come from `Asortyment.Model` (before: always `false` / `null`). `modelId` is the id of the
    Nexo model card (`Model`), not a product id.
  - The product detail has `kindName` and real `createdAt` / `modifiedAt` (local time, as for documents).
- `sortBy` other than `modified_asc` / `modified_desc`, and `page` / `pageSize` below 1, return 400.

### Fixed (2026-10-22) - contractor group membership
- Group membership is `Podmiot.Grupy` (a contractor belongs to any number of groups). The endpoints read and wrote
  `Podmiot.Grupa`, which does not exist:
  - `GET /api/contractor-groups/{id}/contractors` always returned an empty list, so the WolfFire group sync assigned no
    contractors;
  - member counts (`includeContractorCount`, `contractorCount` in the group detail) were always 0;
  - adding a member failed, and removing one always answered "not in this group".
- All of them now go through the typed `ContractorGroupMembers`:
  - the member list is one SQL query with paging, ordered by short name;
  - counts are one SQL query for all groups;
  - add and remove edit `Podmiot.Grupy` and keep the contractor's other groups.
- Behaviour changes:
  - adding a contractor that is already in the group answers 200 without saving;
  - `pageSize` above 500 or `page` below 1 returns 400;
  - the bulk add lists every contractor that was not added in `errors` (the count in `data` is unchanged in meaning).
- Members of subgroups are not included. The group hierarchy (`Grupa.KategoriaNadrzedna`) is not read yet.

### Fixed (2026-10-22) - kit components could not be added or removed
- **`POST /api/products/{id}/components`** and **`DELETE /api/products/{id}/components/{componentProductId}`** failed
  with 500 `'AsortymentKartotekowyBO' does not contain a definition for 'Dodaj'`. The business object implements the
  components interface explicitly, so the `dynamic` call never found `Dodaj`/`Usun`. Both now go through the typed
  `IAsortyment.Skladniki` (`ISkladnikiKompletu.Dodaj(symbol, quantity, unit)` / `Usun(productId)`).

### Added (2026-10-22) - fixed price for kits priced from components
- **`PUT /api/dictionary/price-lists/by-id/{id}/items`:** kit positions whose price is the sum of their components
  (`WyliczCeneKompletuZeSkladnikow`) are still refused by default. With `disableKitComponentPricing: true` on the item the
  flag is switched off and the sent price becomes the fixed kit price; the result reports `kitComponentPricingDisabled`.

### Fixed (2026-10-22) - stale SDK DLLs after a build against the same nexo version
- **SDK sync:** when the runtime `InsERT.Moria.Sfera.dll` matched the nexo deployment, the synchronizer only added
  missing DLLs and never replaced existing ones. MSBuild copies the dependency closure found in `src\lib\nexo-sdk`, and
  earlier runs leave files behind, so `bin` could mix SDK 62 Sfera with modules from an older SDK. Sfera then refused the
  up-to-date database with "baza zawiera oczekujące aktualizacje". With `PreferDeploymentBinaries` (the default), a hash
  match now re-aligns every DLL that differs from the deployment, the same way as after a version change. Identical
  files are skipped.
- **SDK sync, related directories:** the fill of DLLs missing from the deployment searched every nexo deployment and
  `.zip-cache` of every version (and Program Files) and copied any missing file, including InsERT modules from other
  versions (seen on 2026-10-22: `InsERT.Mox.VMPackage.55.0.1.8249.dll` from a 2025 deployment). InsERT assemblies are
  now taken only from the selected deployment; third-party DLLs are still filled from anywhere.

### Fixed (2026-10-22) - price list write did not build
- `PriceListWriter` called `ICennik.PodajBledy()`, which is not part of the compiled interface (CS1061). Save errors are
  now read late-bound and best effort (`InvalidData[].Errors` + `PodajBledy()`), the same way as in the other controllers.

### Added (2026-10-22) - price change and conditional price write
- **`POST /api/dictionary/price-lists/by-id/{id}/reprice`** runs Nexo's price change (Subiekt: Przecena,
  `ICennik.Przecen`) on the positions of 1-200 products: `kind` (`decreasePercent` / `increasePercent` /
  `decreaseAmount` / `increaseAmount`), `value` (percent as a fraction, 0.10 = 10%), optional `roundingFunction` (the
  names positions report, e.g. `WyrownywanieDoJednostek`), optional signed `priceCorrection` (-0.01 for .99 endings),
  `resetDefaultDiscount`, `mainOnly` (quantity tiers are repriced by default). All-or-nothing: a closed price list, an
  unknown product, a product without a position, a kit position priced from its components or any position Nexo cannot
  reprice returns 400 and nothing is saved. The response lists every position (`isMain`, `minQuantity`, old and new
  prices, `calculationParameter`, `status`).
- **`PUT /api/dictionary/price-lists/by-id/{id}/items` conditional write:** an item may carry `expectedPriceGross`
  and/or `expectedPriceNet`, the price the client last read. When the current price differs (after rounding to the
  currency precision), nothing is saved and the request returns **409** with one message per product. Items without
  expected prices behave as before. This is the precondition WolfFire's price push (F4b) waits for.

### Fixed (2026-10-22) - price write ignored a rejected position edit
- `PUT /api/dictionary/price-lists/by-id/{id}/items` ignored the result of `ZakonczEdycje()`. When Nexo rejected a
  position edit the other edits were still saved and the item was reported as `updated`. A rejected edit now returns
  400 and nothing is saved.
- Price list save errors were always empty, so a refused save only said "Nexo refused to save the price list". The
  late-bound reader looked up `Errors` on the entities, which implement `ITypedDataErrorInfo` explicitly, and called the
  `PodajBledy` extension method through `dynamic`, which never binds. New `SdkErrors` reads the typed
  `IObiektBiznesowy.Bledy` first. The other controllers still use their own late-bound readers.

### Added (2026-10-22) - price list price write
- **`PUT /api/dictionary/price-lists/by-id/{id}/items`** sets the gross or net price of main price list positions:
  `{"items": [{"productId": 105003, "priceGross": 38.00}]}`, 1-200 items, exactly one of `priceGross` / `priceNet` per
  item. Writes go through the price list business object (`ICennik.Pozycje`, typed `PriceListWriter`). Nexo derives
  the other price and the calculation parameter. The calculation method, rounding function and quantity tiers are not
  changed, so a later base price change recalculates the position like a price set in Subiekt.
- All-or-nothing. Unknown products, a missing or ambiguous main position, or a kit position priced from its components
  (`WyliczCeneKompletuZeSkladnikow`) return 400 before anything is edited, and the price list is saved once. The response
  lists `oldPriceNet/oldPriceGross`, the saved `priceNet/priceGross`, `calculationParameter` and `status`
  (`updated` / `unchanged`) per product.
- The `priceNet` refusal of `PUT /api/products/{id}` now points to this endpoint.

### Added (2026-10-22) - additional price lists and their status
- **`POST /api/dictionary/price-lists`** creates an additional price list supplementing a main one (Subiekt: "Dodaj
  cennik dodatkowy"; SDK `ICenniki.Utworz()` + `ICennik.UstawJakoDodatkowy`, as in the SDK sample
  `ObslugaCennikow.DodawanieCennikaDodatkowego`): `title`, optional `subtitle` / `description`, `mainPriceListId`,
  optional `productIds` (0-200; positions get the main price list's calculation parameters through
  `DodajIPrzepiszParametryPozycjiZGlownego`, so they start at the main prices) and `approve`. The new price list is
  **defined** (a draft that takes no part in pricing) unless `approve: true`. Returns 201 with the price list header.
  All-or-nothing: an unknown, non-main or closed main price list, an unknown product, a product without a main position
  in the main price list, or a refused save returns 400 and nothing is created. Main price lists (a new price level)
  are not created through the API.
- **`PUT /api/dictionary/price-lists/by-id/{id}/status`** sets `defined` / `approved` / `closed` on an additional price
  list (`ICennik.UstawStatus`). Main price lists are refused with 400. The status is set as the Nexo user the API is
  logged in as (`Uzytkownik.Login` = the API operator); when no such user exists the request returns 400.

### Added (2026-10-22) - product group change
- **`PUT /api/products/{id}` `groupId`** moves the product to an existing product group (`Asortyment.Grupa`, ids from
  `GET /api/product-groups`). An unknown group returns 400 (`groupId: product group 123 not found`). The change is
  reported in `fieldResults` with the old and new group names.

### Fixed (2026-10-22) - product create and delete are typed
- **`POST /api/products`** set every field on a `dynamic` and failed with 500 for `ean` (`Asortyment.EAN`), `pkWiU`
  (`PKWIU`), `weight` (`Masa`), `volume` (`Objetosc`) and `priceNet` (`CenaNetto`), none of which exist. It silently
  ignored `type`, `saleUnit`, `purchaseUnit` and `vatRate`, and applied `templateSymbol` only when it happened to equal
  a template's default product symbol. It is now typed and all-or-nothing (new `ProductCreator`), following the SDK
  sample `ObslugaKartotek`: `IAsortymenty.Utworz()` + `WypelnijNaPodstawieSzablonu`. The kind, base unit and VAT come
  from `templateId` (new), the legacy `templateSymbol` (must match exactly one template) or the default template of
  `type` (Goods / Service / Set = kit; default Goods, Material refused). `symbol` is optional (omitted:
  `AutoSymbol()`). New `baseUnit` (dictionary unit instead of the template's, `UstawPodstawowaJednostkeMiary`),
  `groupId` and `components` (kit only, typed `IAsortyment.Skladniki.Dodaj`). `vatRate` (a symbol as products report
  it) sets the sales and purchase VAT rate. `name`, `description`, `ean`, `pkWiU`, `weight`, `volume`, `groupId` and
  `symbol` go through the same `ProductWriter` as `PUT /api/products/{id}` (duplicate symbol and barcode checks
  included). `saleUnit` / `purchaseUnit` must be the base unit, `priceNet` returns 400. Any problem returns 400 with
  "field: reason" and nothing is created; save errors are read typed (`SdkErrors`, `IObiektBiznesowy.Bledy`) instead
  of the late-bound reader, which always came back empty. `saleUnit`, `vatRate` and `type` lost their implicit
  defaults ("szt.", "23%", Goods), which were never applied.
- **`DELETE /api/products/{id}`** loaded every product to find one and called `Usun()` on a `dynamic`. It now looks the
  product up by id, deletes it through the typed business object and says whether Nexo kept it in the recycle bin
  ("Product moved to the recycle bin" / "Product deleted"). A product already in the recycle bin returns 200 instead of
  404, so a retried DELETE is not reported as a missing product. Nexo's refusal reasons are returned with the 400.

### Fixed (2026-10-22) - product group id
- **Products, `groupId`** was always `null`: it was read from `Grupa_Id`, which `Asortyment` does not have. It now
  comes from the `Grupa` navigation, the same object that already gave `groupName`.

### Fixed (2026-10-22) - decimal range validation on a Polish Windows
- **`POST /api/products/{id}/components`** returned 400 `0.000001 is not a valid value for Decimal` for every request,
  and so did `POST /api/products/{id}/units` (same attribute on `newUnitCount`/`baseUnitCount`; `RangeAttribute` parses
  its limits before it checks for null, so the request fails even without those fields). `[Range(typeof(decimal), "0.000001",
  ...)]` parses its limits in the current culture, and on a pl-PL host `0.000001` is not a number (the separator is a
  comma). The limits are now parsed in the invariant culture (`ParseLimitsInInvariantCulture`). No other decimal
  `Range` uses string limits.
  
### Documentation (2026-10-22) - SDK coverage and roadmap
- New `docs/SDK-COVERAGE.md`: per area (products, groups, contractors, price lists, sales/purchase and warehouse
  documents, orders, line editing, settlements, KSeF, assembly, stocktaking) what SDK 62 offers (verified members), what
  the bridge exposes and whether it works, and what WolfFire uses. Ends with a prioritized roadmap. Cross-cutting
  findings: save errors were never returned (explicit `ITypedDataErrorInfo`), `dynamic` calls on explicit interface
  members, members that do not exist, false 200s and full-table scans under the SDK lock.

### Changed (2026-10-22) - SDK 62.0.0.9537
- **SDK reference bumped to nexo 62.0.0.9537** (README, `scripts/setup-sdk.ps1`, local-SDK fallback in `build.yml` and
  `release.yml`). Reviewed `ZmianyAPI_61.1.1_62.0.0.txt` and `ZmianyModeluDanych_61.1.1_62.0.0.txt`, and diffed the
  public metadata of the referenced assemblies between 61.1.0.9431 and 62.0.0.9537 (which also covers 61.1.1). The
  bridge uses none of the removed types or members. Removed in 62: online calendars, automatic action definitions,
  Portal Podatkowy VAT/NIP checks, the e-invoice generators FA1/FA2, `OperacjaSP.NumerKSeF` (now `NumeryKSeF`),
  `ZgloszenieKlienta.DataZakonczenia`, `Paczka` on courier shipment DTOs, the `Link*WSerwisieZewnetrznym` overloads
  without an integration account, and the old `IWydrukNaklejek.Drukuj` overloads. `OstrzegajOPowtorzonymNumerzeKSeF`
  changed from `bool` to `byte`; the bridge does not read it.
- SDK 62 adds standalone assemblies (`InsERT.Mox.DataModeling.Abstractions`,
  `InsERT.WebServices.Client.KSeF2.CollectiveIdentifiers`, `InsERT.WebServices.Extensions.Http`,
  `InsERT.Mox.Controls.TelerikUI`) and drops `CoreWCF.*`. The csproj references none of them; `NexoSdkSynchronizer`
  copies them from the nexo installation at startup. The SDK still targets .NET 8.
- **SDK 62.0.0 is now the minimum.** Production nexo runs 61.1.1 and is upgraded to 62, so the bridge no longer keeps
  building on 60.x/61.x. New members are read typed (`SdkMember.Read` on the entity), so a wrong name fails the build
  instead of returning `null`. `Adres.GLN` is typed again (the by-name read from 2026-10-10 existed only for 60.x).
  The last 61.x state of the code is tagged `sdk-61.1.0.9431`.
- **Deploy order:** upgrade nexo on the server first, then deploy this build. Against a 61.x installation the three new
  fields come back `null`, because the typed read guard swallows the missing member.

### Added (2026-10-22) - SDK 62.0.0 fields
- **E-commerce, `GET /api/ecommerce/shipping-orders` and `/{id}`:** `shipByDate` (`ZamowienieWysylkowe.WysylkaDoDnia`),
  the ship-by date set by the marketplace.
- **Payments, `GET /api/payments/receivables`, `/{id}`:** `ksefNumber` (`Rozrachunek.NumerKSeF`), the KSeF number of
  the settled invoice, for matching payments to e-invoices.
- **KSeF, `GET /api/ksef/documents`, `/{id}`, `/by-ksef-number/{ksefNumber}`, `/inbox`:** `deliveryOrServiceEndDate`
  (`DokumentElektroniczny.DataZakonczeniaDostawyLubUslug`).

### Added (2026-10-13) - product symbol change
- **Products, `PUT /api/products/{id}` `symbol`.** Changes `Asortyment.Symbol` in the same all-or-nothing update as the
  other fields, reported in `fieldResults` (`updated` / `unchanged`). Empty or whitespace symbols return 400, and so does
  a symbol already used by another product (`symbol: X already belongs to product(s) 123`); products in the recycle bin
  are not visible to that check and are left to Nexo's own validation on save. The card keeps its id, so documents,
  stock and price list positions stay attached. Used by WolfFire to renumber symbols that break its numbering (one
  number per product, supplier + group prefix) instead of editing them one by one in Subiekt.

### Fixed (2026-10-11) - failed reads no longer look like real values
- **Customers, contact kinds.** A failed read of the default contact kinds was cached for the tenant as "no kinds"
  until reconnect, so every customer came back with `email: null` and `emails: []`. WolfFire reads `null` as "e-mail
  removed in nexo" and clears the contact (and then Google Contacts). The lookup now throws, so nothing is cached and
  the request fails.
- **Customers, contacts.** A failed read of `Podmiot.Kontakty` was returned as an empty list. It now fails the card.
- **Customers, `full=true`.** A card that cannot be mapped is returned in the light list shape (`id`, `name`, `taxId`,
  `phone`, `isActive`, `contractorType`) instead of a full card with empty `email`, `regon`, `krs`, ... A client keeps
  the values it has.
- **Price lists, prices.** A failed read of `CenaNetto`/`CenaBrutto` became a valid `0.00`. The request now fails.

### Fixed (2026-10-10) - build against SDK 60.x
- **Customers, address `gln`.** `Adres.GLN` was read as a typed member, which exists only from SDK 61.0, so the bridge
  did not compile against a 60.x SDK (`CS1061: 'Adres' does not contain a definition for 'GLN'`). It is now read by
  name: the value on 61.x, `null` on 60.x. No other member added since #20 is missing in SDK 60.

### Fixed (2026-10-09) - SDK field mapping audit (members that do not exist in SDK 61.1)
All fixes use typed, compile-checked readers/writers (`Helpers/ProductReader`, `ProductWriter`, `CustomerReader`,
`OrderReader`, `DocumentReader`); old JSON fields keep their names, new fields are additive.
- **Products, EAN (H2).** `ean` was read from `Asortyment.EAN` (missing). It is now the primary barcode of the base unit
  (`JednostkiMiar[].PodstawowyKodKreskowy`), falling back to any base unit barcode, the sale unit, then the first unit
  with one. New `eanUnitSymbol`, `barcodes[]` (`code`, `unitSymbol`, `isPrimary`), `units[].primaryBarcode`,
  `units[].barcodes`. `units[].barcode` keeps its meaning: the collective package code (`KodKreskowyOpakowania`), not
  the EAN. `GET /products/by-ean/{ean}`, the list `search` and the MCP product tools match unit barcodes in one SQL
  query; inventory `productEan` (read `KodEan`, missing) is filled the same way.
- **Products, `isActive`** was false for every product (`Aktywny` is missing). The SDK has no activity flag on
  `Asortyment`; `isActive` is now `!IsInRecycleBin` (inactive = recycle bin, which `Dane.Wszystkie()` never returns).
- **Products, other reads:** `pkWiU` (member is `PKWiU`), `weight` in kg from the base unit `Masa` (+ `weightUnitSymbol`),
  `volume` + `volumeUnitSymbol` from the base unit, `saleUnit`/`purchaseUnit` symbols (`.JednostkaMiary.Symbol`), new
  `baseUnit`, `vatRate`/`vatRateSalesId` (`StawkaVatSprzedaz`). `priceNet`/`priceGross` stay null (prices live in price
  lists).
- **`PUT /api/products/{id}`** assigned missing members (`EAN`, `CenaNetto`, `Aktywny`, `PKWIU`, `Masa`, `Objetosc`) on a
  `dynamic`, so any update with those fields returned 500, name change included. Now typed and all-or-nothing:
  `name`, `description`, `ean` (+ optional `eanUnitSymbol`; a code of another product is refused), `pkWiU`, `weight`
  (kg), `volume`. `priceNet`, `vatRate` and `isActive` are rejected with 400 (`errors[]`: "field: reason"). The response
  `data` is the product plus `fieldResults[]` (`field`, `status` updated/unchanged, `oldValue`, `newValue`, `unit`).
- **Customers, `full=true` (C4)** was declared but ignored. It now returns the full card per item
  (`CustomerFullListItemDto` = `CustomerDto` + `name`), filters/order (by id)/paging in SQL, `pageSize` 1..200, duration
  logged. The card itself read missing members: `symbol` (now `Sygnatura.PelnaSygnatura`), `fullName` (`Firma.Nazwa`, or
  first + last name for persons), `regon` (`Firma.REGON`), `email` (contacts by `RodzajeKontaktu.DaneDomyslne.Email`;
  matched `Kontakt.Typ`, missing), `bankAccount`/`bankName` (`RachunekPodstawowy.Numer` / `PodmiotBankowy`), `type`
  (`Podmiot.Typ` is `TypObiektu`, Firma = 2: every company was reported as a person; the legacy list `type` filter is
  fixed too). New: `firstName`, `lastName`, `krs`, `emails[]`, `emailDomain` (`Domena`, the previous `website` value,
  kept as its fallback), `creditLimitCurrency`, `salesCreditLimit`, `deliveryCreditLimit`, `orderCreditLimit`,
  `deliveryAddress` (`DomyslnyAdresDostaw`), `address.countryEuCode`.
- **`PUT /api/customers/{id}`**: `fullName`/`regon` are written to `Firma` (they threw → 500); on a person they are
  rejected with 400. Every other request field PUT never wrote is now rejected with 400 instead of being ignored.
- **Customer orders**: lines read `IloscZrealizowana`/`Zarezerwowana`/`IloscZarezerwowana` (missing). Realization now
  comes from `StanRealizacjiZamowienia` (`ZrealizowanaIlosc` in the base unit, `ProcentowyStanRealizacji` as a fraction)
  and `IloscDoRealizacji.PozostalaIlosc`; reservations from `Rezerwacja` (`Ilosc - IloscZrealizowana`, stock unit).
  `quantityRealized`/`quantityRemaining`/`reservedQuantity` are in the line unit; new `*InBaseUnit`, `realizationPercent`,
  `lastRealizationDate`, `realizingDocumentNumbers`, `isRealizationBlocked`, `reservationKind`, `reservationExpiresAt`,
  `baseUnit`, `quantityInBaseUnit`. Lines also get the real product id, unit, prices, values and VAT; the header gets
  totals, currency, issue date, status, created/modified and `realizationPercent`. `GET .../{id}/realization` adds
  `lines[]`.
- **`GET /api/inventory/reservations`** scanned every order with the same missing members and returned nothing; it is
  now one SQL query over open `Rezerwacja` of ZK lines (new `reservationKind`, `totalReservedQuantity`,
  `consumedQuantity`).
- **Documents**: the list gains `isCanceled` (`StatusDokumentu.Uniewazniony`), `createdAt`/`modifiedAt`
  (`Naglowek.Utworzono/Zmieniono`) and `settlementModifiedAt` (`Rozrachunek.Naglowek.Zmieniono`); new `modifiedSince`
  filter (document or settlement changed) and `sortBy=modified_asc|modified_desc`; `isCanceled` filters on the real
  status. The detail's `isCanceled`/`createdAt`/`modifiedAt` read `Anulowany`/`DataUtworzenia`/`DataModyfikacji`
  (missing) and are now filled.
- **Payments (C6)**: `documentIdsToSettle` on KP/KW/BP/BW was accepted and ignored; a non-empty list now returns 400 and
  nothing is created.
- **`GET /api/inventory/stock`** scanned all products for every page: the sorted result is a snapshot per tenant and
  filter set, rebuilt on `page=1`, `refresh=true` or after 5 minutes (`X-Stock-Snapshot-At` header); warehouses are read
  once per scan instead of once per stock row.

### Security (2026-10-09)
- New `ISferaService.GetTenantState<T>`: cross-request state owned by the pooled connection and partitioned by
  `TenantCacheKey` (database, API key operator, warehouse, branch; never the password). Every cache of SDK data must use
  it instead of a static field. The first version of the stock snapshots (commit `e3ec236`) used a process-wide
  dictionary and could serve one company's stock to another; fixed in `e8f1a5a` before release. **Never install a build
  between those two commits.**

### Added (2026-10-08) - price lists by id (COD-995 F4a-R, read only)
- `GET /api/dictionary/price-lists/by-id/{id}` - price list header by `Cennik.Id` (price lists have no symbol in Nexo).
- `GET /api/dictionary/price-lists/by-id/{id}/items` - positions read through the price list business object
  (`ICenniki.Znajdz(Cennik)` -> `ICennik.Pozycje` = `ICennikPozycje`, items `IUproszczonaPozycjaCennika`) instead of the
  entity collection the SDK discourages. Query: `productIds` (comma-separated, max 200, looked up with
  `ZnajdzPozycjeCennika(Asortyment)`, unknown ids in `missingProductIds`), `mainOnly`, `activeProductsOnly`
  (`WszystkieAktywne`), `page`, `pageSize` (max 1000). Response = `PagedResponse` + `priceList` (header read in the same
  SDK call) + `missingProductIds`. Position fields: main flag and quantity tiers (`isMain`, `minQuantity`,
  `quantityTierCount`), net/gross price, currency, sales VAT (`vatRateSymbol`, `vatRate`, `vatRatePercent` from
  `StawkaVATSprzedaz`/`StawkaVATSprzedaz_Stawka`), base price, calculation price/parameter/method, base price function and
  source price list, rounding function and correction, price after calculation/rounding, estimated cost, minimum margin,
  `updatedAt` (`DataAktualizacji`), supplier/primary supplier/manufacturer ids.
- `PriceListDto` (also on `GET /api/dictionary/price-lists` and `.../price-lists/{symbol}`) gains `title`, `subtitle`,
  `status`/`statusCode`/`isApproved`, `isBase`, `priceLevelId/Symbol/Name`, `mainPriceListId` (base list of the same level
  for an additional list linked with `UstawJakoDodatkowy`), `currencyPricePrecision`, `calculatedPriceKind`,
  `dynamicPricing`, default calculation method/margin/markup/profit, default base price function + source price list,
  default rounding function, zero/below-margin policies, dates and the validity `schedule` (`HarmonogramWaznosci`).
- `PriceLevelDto` gains `currencySymbol`, `basePriceListId` + `basePriceListCount`, `priceListIds`,
  `basePriceSourcePriceListId` (`CennikCenyBazowejId`) and `basePriceFunctionId/basePriceFunction`.
- New `Helpers/PriceListReader` - typed (non-`dynamic`) reader, so every SDK member name is checked at compile time.

### Unchanged on purpose
- Legacy symbol routes (`price-lists/{symbol}`, `price-lists/{symbol}/items`) and the legacy fields of `PriceListDto`
  (`symbol`, `name`, `validFrom`, `validTo`, `isActive`, `itemCount`) and `PriceLevelDto` (`isDefault`, `isActive`,
  `priority`) keep their previous values. `PoziomCen` has no `Domyslny` member; `isDefault` stays `false` so consumers
  that derive a company default price level from it do not switch document pricing.

### Fixed (2026-10-09) - supplier ids of a price list position (COD-1146)
- `supplierIds` on price list positions is `null` when the SDK fails to read `IdDostawcowAsortymentu`, instead of `[]`.
  WolfFire reads `[]` as "the product has no suppliers" and removes its supplier links after a complete sync; `null`
  means "unknown" and leaves them. A product without suppliers still returns `[]`.


### Fixed (2026-09-04)
- Inventory `unit` was always "szt.": `JednostkaMagazynowa` is a `JednostkaMiaryAsortymentu` whose symbol lives in
  `JednostkaMiary.Symbol`. New `DynamicPropertyHelper.StockUnitSymbol/UnitSymbol` (warehouse unit → base unit →
  "szt.") used for stock rows and document positions in the inventory endpoints — threads now report `m`.
- **`GET /api/inventory/stock` (and `stock/low`, `stock/product/{id}`, MCP inventory tools) returned no rows**: products were
  filtered on `JestHandlowy`/`JestMagazynowy`, which do not exist on `Asortyment` (always false). New
  `DynamicPropertyHelper.TracksStock` uses the kind dictionary `Rodzaj.StanyMagazynowe` (false = service) with a fallback
  to existing stock rows. Warehouses are resolved from a dictionary built once per request instead of rescanning the
  manager for every stock row.
- Root cause of the empty unit conversions: `PrzelicznikJednostkiNadrzednej/Podrzednej` are `WrappedEntityCollection`s, not
  single references — `MapUnits` now iterates them (the SQL fallback stays as a safety net).
- **`ProductDto.Units` conversions were empty** (`toBaseFactor: null`, one all-null entry in `conversions`) on a live
  instance: the EF lazy proxies behind `PrzelicznikJednostkiNadrzednej/Podrzednej` do not expose their members through
  reflection. `MapUnits` now drops empty converter entries and, whenever a non-base unit has no factor, reads the rows of
  `ModelDanychContainer.PrzelicznikiJednostekMiarAsortymentu` directly (read-only SQL, unit ids only) — thread spool
  `szt` = 5000 `m` now yields `toBaseFactor: 5000`.
- `GET /api/products/debug/properties/{id}?path=JednostkiMiar.1.PrzelicznikJednostkiNadrzednej` (development only)
  walks properties / collection indexes before dumping — for diagnosing nested SDK objects without rebuilding.

### Changed (2026-09-04)
- **Upgraded to InsERT Nexo SDK 61.1.0.9431** (from 61.0.0.9362). Version strings bumped in `README.md`, `scripts/setup-sdk.ps1`,
  `.github/workflows/build.yml` + `release.yml` (via the `sync-sdk-version.ps1` logic); `/docs/nexoSDK_*/` now ignored by git as a pattern.
  61.1.0 adds no assemblies and removes no types; changes are e-commerce extension DTOs (pagination, photos, serial numbers,
  customs tariff code), `IZdjecie.WygenerowanePrzezAI`, `DokumentDane.WygenerowanePrzezAI`, 3 new `RodzajFakturyZaliczkowej` values
- **Verified SDK property names** (new `docs/SDK-ENTITY-REFERENCE.md`, extracted from the SDK assembly metadata) and fixed the mappers that
  read properties which do not exist on the SDK entities and therefore silently returned `0`/`null`:
  - Documents (list + detail + FS/FZ/ZK mappers): totals now from `Dokument.Wartosc.NettoPoRabacie/BruttoPoRabacie/VatPoRabacie`
    (previously `WartoscNetto`/`WartoscBrutto`/`WartoscVat` -> always 0); `SaleDate` from `DokumentHandlowy.DataSprzedazy` with fallback;
    `IssueDate` unified; **`DueDate`/`PaymentDate` now come from `PlatnosciDokumentow[].Termin` (else `Rozrachunek.TerminPlatnosci`)** -
    `Dokument.TerminPlatnosci` never existed, so due dates were always null; `PaymentDays` from `PlatnoscDokumentu.TerminDni`
  - Document lines: unit from `PozycjaDokumentu.JednostkaMiaryAs.JednostkaMiary.Symbol` (previously `Jednostka`/`JednostkaMiary` -> always "szt.");
    discounts from `Cena.RabatProcent/RabatWartosc`; new `QuantityInBaseUnit` (`IloscWJednostceBazowej`) and `BaseUnit`
  - Warehouse document lines (WZ/PZ/RW/PW/MM): product from `AsortymentAktualny` (previously `Asortyment` -> `ProductId`/`ProductSymbol` were null),
    unit from `JednostkaMiaryAs`, new `UnitId`, `QuantityInBaseUnit`, `BaseUnit`
  - Settlements (`PaymentsController` receivables/overdue/balance): `KwotaPozostala` instead of non-existent `KwotaDoRozliczenia`,
    `TerminPlatnosci` instead of `DataPlatnosci`, `DataPowstania`/`DataDokumentuZrodlowego` instead of `DataWystawienia`,
    `DocumentId` from `Rozrachunek.Dokument.Id` - status/overdue filters and `DaysOverdue` were computed from missing fields before
- **Units of measure honoured on document creation**: `CreateDocumentItemRequest.Unit` is now optional (`null` = product default unit;
  previously the hard-coded default `"szt."` was ignored anyway) and, when given, the line is added with
  `Pozycje.Dodaj(asortyment, qty, JednostkaMiaryAsortymentu)` for sales invoices, receipts, purchase docs, corrections and all
  warehouse documents (WZ/PZ/RW/PW/MM). Unknown units are rejected with HTTP 400 listing the product's available units
  (`ValidateRequestedUnits`) instead of silently posting the quantity in the base unit

### Added (2026-09-04)
- **Paid / unpaid state of invoices** - `DocumentDto` gains `Settlement` (`DocumentSettlementDto`: amount, remaining, unsettled, due date,
  last settlement date, days overdue, `IsSettled`/`IsOverdue`, from `Dokument.Rozrachunek`), `Payments` (`DocumentPaymentDto[]`: kind
  prepayment/immediate/deferred, form, amount, due date/days, cash/transfer, from `PlatnosciDokumentow`), `IsPaid`, `IsOverdue`;
  `DocumentListItemDto.IsPaid/IsOverdue/PaidAmount` now use the settlement's `KwotaPozostala` when present
- `GET /api/payments/receivables/by-document/{documentId}` - settlements linked to a document; `ReceivableDto` gains
  `IsOverdue`, `IsSettled`, `UnsettledAmount`, `VatAmount`, `DocumentDate`, `LastSettlementDate`, `Title`, `Subtype`, `IsCollectible`, `SplitPayment`
- **KSeF inbound (receiving purchase e-invoices)** in `KsefController`:
  - `POST /api/ksef/receive` (`{dateFrom?, dateTo?}`; empty body = incremental pull of everything new) and `POST /api/ksef/receive/{ksefNumber}` -
    pull e-invoices from KSeF into the Nexo buffer via `IKoordynatorOdbioruEFaktur.Pobierz(...)`
  - `GET /api/ksef/inbox` (`processingStatus`, `pendingOnly`, `dateFrom/To`, `sellerTaxId`, paging) - received e-invoices with processing status
  - `POST /api/ksef/inbox/{id}/import` (`{warehouseSymbol?}`) - import one received e-invoice as a purchase invoice (FZ) or purchase
    correction (KFZ) via `ObslugaImportuEFaktur.WypelnijNaPodstawieDokumentuElektronicznego`; `POST /api/ksef/inbox/import-pending`
    (`maxCount`, `warehouseSymbol`) - import every e-invoice waiting "do przetworzenia w Subiekcie" (for scheduled automation together with `receive`)
  - `ElectronicDocumentDto` gains `Direction`, `ProcessingStatus(+Code)`, `InvoiceKind`, `IsCorrection`, `MyCompanyRole`, `CustomerId`,
    `CustomerMatchStatus`, `WarehouseId/Symbol`, `CurrencySymbol`, `ManuallyLinkedDocumentNumbers`
- `POST /api/warehouse-documents/rw/from-order` - RW realizing a customer order (whole order or selected `LineIds`, consolidation method,
  warehouse override) via `IRozchodWewnetrzny.WypelnijNaPodstawieZK` so the ZK realization state is updated
- `DynamicPropertyHelper.FindProductUnit / GetLineUnitSymbol / GetProductBaseUnitSymbol` helpers (unit lookup by symbol, name or alias)
- SferaService manager names: `KoordynatorOdbioruEFaktur`, `MenedzerImportuEFaktur`, `ZleceniaProdukcyjneMontowania`,
  `ZleceniaProdukcyjneRozkompletowania`, `OperacjeRozrachunkowe`
- `docs/SDK-ENTITY-REFERENCE.md` - verified entity/enum reference for SDK 61.1 (what exists, what does not, numeric enum values)
- **Product units of measure & kit composition** (`ProductsController`): `GET/POST /api/products/{id}/units`, `DELETE .../units/{unitSymbol}`,
  `PUT .../units/base`, `PUT .../units/defaults` (SDK `IAsortyment.JednostkiMiary.DodajJednostkeMiary/UsunJednostkeMiary/UstawPodstawowaJednostkeMiary`,
  conversion factors `newUnitCount`/`baseUnitCount`, optional set-as-sale/purchase unit); `GET/POST /api/products/{id}/components`,
  `DELETE .../components/{componentProductId}` (SDK `IAsortyment.Skladniki`); `ProductDto.IsKit` (SDK `RodzajeAsortymentowExtensions.CzyKomplet`)
  and `ProductDto.Components` (`ProductComponentDto`); requests in `ProductUnitRequest.cs`
- **Production orders (ZPM/ZPR) reworked** (`AssemblyController`): English aliases `POST /api/assembly/assemble` / `disassemble`
  (Polish `montaz`/`demontaz` kept), shared creation path (`Utworz(konfiguracja)`, `Montuj`/`Rozkompletuj` called directly, kit qty via
  `PozycjaKomplet.Ilosc` + `Przelicz()`, components warehouse `Dane.MagazynSkladnikow`, optional unit on kit and component lines, `IssueDate`,
  `ReserveNumber`); new `GET /api/assembly/max-quantity` (transient ZPM + `PodajMaksymalnaIloscKompletu()` + per-component available stock),
  `GET /api/assembly/{id}/shortages` (`Braki.Lista` with stock-comparison fallback), `POST /api/assembly/from-order-line` (`WypelnijnaPodstawieZK`),
  `DELETE /api/assembly/{id}`; list filters fixed (`dateFrom/To` used non-existent `DataDokumentu`, `warehouseSymbol` was ignored), `type` accepts
  `assemble|disassemble|all`; DTO exposes units, `QuantityInBaseUnit`, costs, auto PW/RW document refs, component cost share
- **E-commerce shipping orders** (read-only): `GET /api/ecommerce/shipping-orders` (filters `integrationId`, `status`, `externalId`, paging) and
  `GET /api/ecommerce/shipping-orders/{id}` with lines incl. `CustomsTariffCode` (SDK 61.1 `PozycjaZamowieniaWysylkowego.KodTaryfyCelnej`)
- **Photo gallery**: `PhotoDto.IsAiGenerated` (SDK 61.1 `IZdjecie.WygenerowanePrzezAI`), `FileType`, `SortOrder`; `PUT /api/photo-gallery/{id}/ai-generated`
  (`IGaleriaZdjec.UstawWygenerowanePrzezAI`, 501 on older SDK)
- SferaService manager name `ZamowieniaWysylkowe`

### Fixed (2026-09-04)
- **`NexoSdkSynchronizer` picked a stale deployment**: candidates were ranked by DLL size/write time, so on a machine with several nexo
  deployments it selected a 61.0.0.9362 `Binaries` folder while the database was already 61.1.0.9431 (`Podana baza danych jest w innej wersji
  niż użyte biblioteki sferyczne`). Candidates are now ranked by the file version of `InsERT.Moria.Sfera.dll`, then DLL count, then write time
- `PhotoGalleryController` GET endpoints enumerated the gallery manager via `Dane.Wszystkie()` which `IGaleriaZdjec` does not have (always empty) -
  now `WszystkieZdjecia()`; photo fields mapped from the real `IZdjecie` members (`Nazwa`, `RozmiarBajty`, `CzyGlowneZdjecie`) with legacy fallbacks
- `AssemblyController`: `PozycjeSkladniki.Dodaj(asortyment)` (non-existent overload), `PozycjaKomplet.Asortyment` writes, forced
  `ZlecenieProdukcyjne_DoRealizacji` status and the reflection-based `Rozkompletuj` call removed; manager resolved via `GetManager` with
  `PodajObiektTypu` fallback (calling the extension method on a `dynamic` handle never bound)
- `CreateDocumentItemRequest.Unit` default `"szt."` removed (was ignored; now null = product default)
- **17 `GetManager` keys pointed at extension methods that do not exist in the SDK** (verified by scanning every SDK assembly), so
  Archives, AuditTrail, CustomFields, AccountingImport, Contracts, Payroll, Devices, VatRegistry, exchange rates and the employee lookup in
  Documents/WarehouseDocuments always failed with 500. Remapped via new `GetFirstExtensionManager(...)` fallback chains
  (`Archiwa`, `ZdarzeniaSladuRewizyjnego`, `KonfiguracjePolWlasnych`, `SchematyImportu`, `UmowyPracowniczeGr/MGr`, `ListyPlacGr/MGr`,
  `RachunkiDoUmowPracowniczychGr/MGr`, `UrzadzeniaZewnetrzne`, `ZapisyWEwidencjiVAT`, `TabeleKursowWalut`, `Podmioty`, ...). `Absencje`,
  `Kurierzy`, `GaleriaZdjec`, `CentraKosztow` have no SDK accessor at all and still resolve to null - documented in `docs/AUDIT-2026-09-04.md`
- `docs/AUDIT-2026-09-04.md` - root-cause audit, SDK coverage (83 of 587 accessors used), full list of unused managers by domain, open items


### Added (2026-09-03)
- **`ProductDto.Units`** (`ProductUnitDto[]`): all units of measure of a product from `Asortyment.JednostkiMiar`
  with `IsBase/IsSale/IsPurchase/IsWarehouse`, precision, package barcode, weight/volume and the conversion to the
  base unit (`ToBaseFactor`, `BaseUnitSymbol`, raw `Conversions` from `PrzelicznikJednostekMiarAsortymentu`).
  Needed by WolfFireApp to interpret stock levels kept in the base unit (embroidery thread: "szt" = 5000 "m").

### Added (2026-06-26)
- **SDK 61.0.0 fields exposed in DTOs** (all dynamic, null-safe, backward-compatible with older SDKs):
  - `AddressDto.GLN` (Global Location Number, `Adres.GLN`) - mapped in `CustomersController` from the address entity with fallback to `Szczegoly`
  - `ElectronicDocumentDto`: `IsCostInvoice` (`DokumentElektroniczny.Kosztowa`), `PaymentStatus` (`StanOplacenia`), `PaymentDueDate` (`TerminPlatnosci`), `IsSynchronized` (`Zsynchronizowany`) - mapped in `KsefController.MapElectronicDocument`
  - `ProductDto.ExternalStocks` + `ExternalWarehouseStockDto` (e-commerce external warehouse stock, `Asortyment.StanyMagazynoweZewnetrzne`) - mapped in the product detail mapper only (list view unaffected). The `StanMagazynowyZewnetrzny` field names (`Ilosc`, `MagazynZewnetrzny.Nazwa`/`IdZewnetrzny`) are best-effort and need confirmation against a live 61.0.0 instance via `debug/item-properties`
- **`scripts/sync-sdk-version.ps1`** - single-source-of-truth SDK version bumper: derives the version from the newest `docs/nexoSDK_<ver>` folder and rewrites it across `README.md` (badge + path), `scripts/setup-sdk.ps1`, and both CI workflows. Supports `-DryRun`, `-Version`, `-Tag` (creates the `sdk-<ver>` bookmark tag)

### Changed (2026-06-26)
- **Upgraded to InsERT Nexo SDK 61.0.0.9362** (from 60.1.1.9292). Verified all 64 required DLLs are present; the API/model changes (186 added / 11 removed / 80 changed API types; 12/1/70 model types) are contained within `InsERT.Moria.API.dll` and `InsERT.Moria.ModelDanych.dll` - no new standalone assemblies, so the required-DLL list and `.csproj` references are unchanged
  - Reviewed every removed / signature-changed / `[Obsolete]` SDK member against the codebase: zero usages - no breaking changes for our endpoints
  - Bumped version paths in `scripts/setup-sdk.ps1`, `.github/workflows/build.yml` + `release.yml` (replaced the stale `nexoSDK_58.0.2.8985` local fallback), and the README SDK badge
- Tagged the aligned commit as `sdk-61.0.0.9362` (bookmark tag for diffing across SDK versions; does not trigger the release pipeline)

### Added (2026-06-12)
- **True multi-company support** - new `SferaConnectionPool` (one SDK connection with its own STA thread per Nexo database) and `SferaServiceRouter` (routes every `ISferaService` call to the tenant's connection based on API key claims). Per-key `Database`, `NexoLogin`/`NexoPassword`, `DefaultWarehouse`, `DefaultBranch` are now enforced on EVERY request across all 61 controllers - previously operator switching worked only in 2 controllers and `Database` was ignored. Keys without an operator override are forced back to the default operator (no tenant leakage). Requires verification on Windows: multiple `Uchwyt` connections in one process.
  - Behavior changes: reconnect endpoints (`/api/health/reconnect`, `/api/settings/connection/reconnect`) now reconnect only the calling key's database connection; failed per-key operator login now surfaces as HTTP 500 with a clear message (previously a 4xx-ish error shaped per endpoint); the duplicated operator-switching helpers were removed from DocumentsController and WarehouseDocumentsController (the router owns switching now)
- **SDK DLLs removed from git entirely** - legacy root `lib/nexo-sdk/` deleted; `src/lib/nexo-sdk` stays the (untracked) build location, filled by `scripts/setup-sdk.ps1` locally or the `NEXO_SDK_URL` download step in CI (`.github/workflows/build.yml`)
- **Client-machine-first SDK binaries** - `Sfera:PreferDeploymentBinaries` (default `true`): when the client's nexo deployment (`%LocalAppData%\InsERT\Deployments\Nexo\*\Binaries`) differs from the build-shipped DLLs, the deployment's full consistent set now OVERWRITES the runtime DLLs (previously only missing DLLs were filled, leaving a version mix); `Sfera:SdkFallbackUrl`/`SdkFallbackToken` - when no nexo exists on the machine and the build shipped no DLLs, the SDK zip is downloaded at startup (same package as CI). `setup-sdk.ps1` also probes deployment Binaries now

### Security (2026-06-12)
- **MCP endpoint now requires authorization** - `/mcp` exposed write tools (invoices, receipts, customers) without any auth; now protected by the same API key scheme as REST
- **Secrets untracked from git** - `src/appsettings.json` (API key + Nexo credentials) removed from tracking; rotate the exposed keys
- **Debug endpoints gated to Development** - `debug/*` endpoints and `DiagnosticsController` return 404 outside the Development environment

### Fixed (2026-06-12)
- **Thread safety completed across all 61 controllers** - wrapped the last 22 unlocked endpoints (DocumentsController ×10 incl. `GET /api/documents`, corrections, advance/VAT-margin invoices, associations; CustomersController debug ×8; DiagnosticsController ×4) in `ExecuteWithLockAsync`
- **Reconnect actually reconnects** - new `ReinitializeAsync()` disposes the stale SDK handle and reconnects on the STA thread; previously `POST /api/health/reconnect` was a no-op and `POST /api/settings/connection/reconnect` disposed the singleton service permanently
- **Operator restore after failed switch** - previous operator is restored with its own tracked password (was: always the default password), with fallback to the default operator
- **Async `ExecuteWithLockAsync` deadlock risk** - now pumps WinForms messages while waiting so continuations posted to the STA synchronization context can run
- **Failed login no longer leaves a half-initialized connection** - `IsConnected` reflects a fully usable connection
- **Manager-unavailable no longer masked as 404** - `GET /api/documents/{id}` and `by-number` return 500 when the SDK manager cannot be obtained

### Removed (2026-06-12)
- Stale work logs (`FIXES_SUMMARY.md`, `IMPLEMENTATION_SUMMARY.md`, `RECEIPT_FIX_SUMMARY.md`, `SERVICE_VALIDATION_FIX.md`, `API-COMPLETION-PLAN.md`, `sdk-structure.md`), ghost dirs (`src/src/`, empty `src/scripts/`)
- Untracked from git: `src/lib/nexo-sdk/` DLL mirror (canonical copy stays in `lib/nexo-sdk/`), `.idea/`, auto-generated `CLAUDE.md` stubs

### Docs (2026-06-12)
- README rewritten: full module map (61 controllers), API conventions (response envelope, pagination, STA concurrency), Laravel integration example, honest multi-tenant status; audit report at `docs/AUDIT-2026-06-12.md` with SDK 60.1.1 coverage roadmap

### Added
- **Service-type product detection in stock validation** - Added `IsService()` method to `StockValidationHelper` that identifies service products by checking `Rodzaj_Id = 1`
- **Automatic stock validation skip for services** - Services no longer trigger "insufficient stock" errors since they don't require physical inventory
- **StatusSymbol in document DTOs** - Added `StatusSymbol` field to all document mapping methods for better status tracking
- **Enhanced error diagnostics for receipts** - Improved `GetBusinessObjectErrors()` to properly extract validation errors from SDK's `InvalidData` collection
- **Comprehensive receipt item logging** - Added detailed logging to `AddReceiptItemsById()` to track item addition and diagnose issues

### Changed
- **Stock validation logic** - Modified `ValidateStock()` in `StockValidationHelper` to skip stock checks for service-type items (Rodzaj_Id = 1)
- Stock validation now logs debug messages when skipping services: `"Skipping stock validation for service: {Symbol} (Rodzaj_Id=1)"`
- **IsService() method improvements** - Now prioritizes reliable `Rodzaj_Id` FK check over navigation property access, with multiple fallback mechanisms
- **Receipt creation simplified** - Removed problematic status manipulation that was causing validation failures; now follows minimal SDK pattern

### Fixed
- **Stock validation errors for services** - Services no longer fail with "insufficient stock" errors when creating sales documents (invoices, receipts)
- **Document status in API responses** - Status information now properly included in all document DTOs (StatusId, Status, StatusSymbol)
- **Receipt validation failures** - Fixed MoznaZapisac=false issue by removing direct StatusDokumentuId manipulation that put receipts in invalid state
- **IsService() null reference exceptions** - Fixed exceptions when Rodzaj navigation property is null; now handles null values gracefully
- **Receipt creation for historical dates** - Simplified historical document handling to use minimal flags instead of status manipulation

### Verified
- **Import remarks handling** - Confirmed that invoices and receipts skip "Import ILUO" type notes via `ShouldSkipImportRemarks()` and `ShouldSkipImportRemarksForContext()` methods
- **Multi-tenant authentication** - Verified that per-API-key Nexo credentials (NexoLogin/NexoPassword) work correctly via claims-based authentication

## Technical Details

### Stock Validation for Services
Previously, service items (like "DMSUSGI00081") would fail stock validation with errors like:
```
Sales invoice creation failed - insufficient stock: Insufficient stock for 'DMSUSGI00081': 
requested 1,0, available 0 (shortage: 1,0)
```

Now, the system detects services by checking:
1. `Rodzaj_Id = 1` (primary check - Service type in Nexo)
2. `Rodzaj.Symbol = "Usluga"` or `"U"` (fallback check)

Services are marked as available without checking stock levels:
- `HasSufficientStock = true`
- `AvailableQuantity = 0` (services don't track inventory)

### Document Status Enhancement
All document mapping methods now include:
- `StatusId` - Numeric status identifier
- `Status` - Status name (e.g., "W realizacji", "Zrealizowano")
- `StatusSymbol` - Status symbol for programmatic checks

This applies to:
- `MapSalesDocumentToDto()` - Sales invoices, receipts
- `MapPurchaseDocumentToDto()` - Purchase invoices
- `MapOrderToDto()` - Customer orders

### Authentication Architecture
The API supports multi-tenant scenarios where different API keys can use different Nexo operators:

1. **API Key Configuration** (`appsettings.json`):
   ```json
   {
     "ApiKeys": {
       "Keys": [
         {
           "Key": "api-key-1",
           "Name": "Company A",
           "NexoLogin": "operator1",
           "NexoPassword": "password1"
         },
         {
           "Key": "api-key-2",
           "Name": "Company B",
           "NexoLogin": "operator2",
           "NexoPassword": "password2"
         }
       ]
     }
   }
   ```

2. **Authentication Flow**:
   - API key is validated by `ApiKeyAuthenticationHandler`
   - NexoLogin/NexoPassword are added as claims if configured
   - Controllers call `GetOperatorCredentialsFromClaims()` to retrieve credentials
   - `SwitchToRequestOperator()` switches Nexo operator context before document operations

3. **Usage**:
   ```bash
   curl -X POST http://localhost:5000/api/documents/sales-invoice \
     -H "Authorization: Bearer api-key-1" \
     -H "Content-Type: application/json" \
     -d '{ ... }'
   ```

This allows the same API instance to serve multiple companies/operators with proper data isolation.

---

## Previous Releases

See git history for changes prior to this changelog.
