using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.EgzekutorMagazynowy;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using Rules = NexoSferaApi.Helpers.ReceiptLinesRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Line operations on one saved external receipt (PZ): change a line's quantity and/or net price, add a line, remove a
/// line, applied together on Nexo's copy and saved in one <c>Zapisz()</c>. Every check runs before the save; any refusal
/// saves nothing. For a placeholder PZ (supplier "[DMS]", placeholder prices) turned into the real delivery once the
/// supplier's invoice is in.
/// </summary>
/// <remarks>
/// <para>
/// Members, SDK 63.0.0.9652: <c>PrzyjeciaZewnetrzne()</c> → <c>Znajdz(DokumentPZ)</c> → <c>IPrzyjecieZewnetrzne</c> (its own
/// copy until <c>Zapisz()</c>); <c>PozycjaDokumentu.Ilosc</c>, <c>Cena.NettoPrzedRabatem</c>; <c>Dokument.Pozycje.Remove</c>
/// (as <c>line-product</c> removes a PZ line); <c>IPozycjeDokumentu.Dodaj(Asortyment, decimal, JednostkaMiaryAsortymentu)</c>;
/// <c>IPrzelicz.Przelicz()</c>; <c>IDokumentPrzyjmujacy.PodajIloscNierozchodowana(PozycjaDokumentu)</c> (the line's
/// not-issued quantity in the base unit); <c>IObiektBiznesowy.MoznaZapisac</c>, <c>Bledy</c>, <c>Zapisz()</c>.
/// </para>
/// <para>
/// Order: the document and its branch (404), its type, its facts in SQL (cancelled, currency, calculation, VAT and amount
/// to pay calculated, booking and sending to the office, corrections, links, payments, period lock), <c>expectedNumber</c>
/// (409), the lines in SQL with what was taken from each line's delivery, the stock of the lines (lots, receipts, issues,
/// reservations, costs; <see cref="ReadStock"/>), <c>expectedLines</c> (409), the plan (<see cref="Rules.MakePlan"/>: a line
/// with anything taken keeps its price, cannot be removed and cannot go below what was taken), the stock of each changed
/// line (<see cref="Rules.CheckStockBefore"/>), the products of new lines, free stock and quantity reservations for what
/// goes out; then the copy is opened, its lines, links, corrections and payments must be the ones read, Nexo's own
/// not-issued figure is taken into account, the operations are applied, Nexo recalculates, and its copy must hold exactly
/// the plan (net, gross, totals, amount to pay) with the header unchanged before <c>MoznaZapisac</c>. The stock is read
/// again and the plan made again with it (<see cref="Rules.CheckStockAgain"/>); <c>validateOnly</c> stops there. After
/// <c>Zapisz()</c> the lines, totals, header and stock are read back in SQL (<see cref="Rules.CheckStockSaved"/>).
/// </para>
/// <para>
/// Any exception before <c>Zapisz()</c> answers 500 with <c>saved</c> false; one in <c>Zapisz()</c> leaves it unknown; one
/// after it answers that the receipt was saved (<see cref="Change"/>).
/// </para>
/// <para>Must run on the SDK thread.</para>
/// </remarks>
public static class ReceiptLinesWriter
{
    private const string Tag = "[ReceiptLines]";

    private const string CostCorrectionNote =
        "The issues listed keep their warehouse cost. A line with issues keeps its price here: move the issues to another "
        + "delivery first (POST /api/inventory/lot-swap), change the price, then run POST /api/inventory/cost-correction "
        + "with this warehouse and date range, as a dry run first. This endpoint runs neither.";

    /// <summary>How the change ended; the controller maps it to the HTTP status.</summary>
    public enum Status
    {
        /// <summary>Saved, or checked (<c>validateOnly</c>).</summary>
        Ok,
        NotFound,

        /// <summary>Refused, nothing saved (400).</summary>
        Refused,

        /// <summary>The receipt's number or lines are not the expected ones (409), nothing opened.</summary>
        NotAsExpected,

        /// <summary><c>Zapisz()</c> threw: the outcome is unknown to the bridge (500).</summary>
        SaveFailed,

        /// <summary>Saved, but Nexo did not keep the change as checked or reading it back failed (500).</summary>
        NotKept,

        /// <summary>A read or a check failed before <c>Zapisz()</c> (500); nothing was saved.</summary>
        Failed,
    }

    /// <summary>Result of <see cref="Change"/>.</summary>
    public sealed class Outcome
    {
        public Status Status { get; init; }
        public string Message { get; init; } = string.Empty;
        public List<string> Errors { get; } = new();
        public ReceiptLinesDto? Result { get; init; }
    }

    /// <summary>
    /// <c>saved</c> as the response states it: true once <c>Zapisz()</c> succeeded (also when the read-back finds the
    /// change not kept), false when nothing was saved, null (absent) when <c>Zapisz()</c> threw and the outcome is unknown.
    /// </summary>
    public static bool? SavedOf(Outcome outcome) =>
        outcome.Status == Status.SaveFailed ? null : outcome.Result?.Saved ?? false;

    /// <summary>
    /// Checks and applies <paramref name="request"/> (already checked by <see cref="Rules.CheckRequest"/>) on receipt
    /// <paramref name="id"/>. An exception says whether anything was saved: before <c>Zapisz()</c> nothing was
    /// (<see cref="Status.Failed"/>), in it the outcome is unknown (<see cref="Status.SaveFailed"/>), after it the receipt was
    /// saved (<see cref="Status.NotKept"/>).
    /// </summary>
    public static Outcome Change(Uchwyt sfera, int id, ReceiptLinesRequest request, IReadOnlyCollection<string> grantedBranches, ILogger logger)
    {
        var result = new ReceiptLinesDto { Id = id, ValidateOnly = request.ValidateOnly, Saved = false };
        try
        {
            return ChangeCore(sfera, id, request, grantedBranches, result, logger);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var name = Rules.Name(id, result.FullNumber);
            var error = ServerError.Logged(logger, ex, $"{Tag} Changing the lines of receipt {id}");
            var (status, message) = result.Saved switch
            {
                false => (Status.Failed, $"Checking the change of {name} failed; nothing was saved"),
                null => (Status.SaveFailed, $"Saving {name} failed; read GET /api/documents/{id} before trying again"),
                true => (Status.NotKept, $"{name} was saved, but reading it back failed; read GET /api/documents/{id} before anything else"),
            };
            var failed = new Outcome { Status = status, Message = message, Result = result };
            failed.Errors.Add(error);
            if (status == Status.NotKept)
            {
                result.NotKept.Add(error);
            }

            return failed;
        }
    }

    private static Outcome ChangeCore(Uchwyt sfera, int id, ReceiptLinesRequest request, IReadOnlyCollection<string> grantedBranches,
        ReceiptLinesDto result, ILogger logger)
    {
        var head = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new
            {
                d.Id,
                d.Symbol,
                Number = d.NumerWewnetrzny.PelnaSygnatura,
                HasUnit = d.MiejsceWprowadzeniaId != null,
                Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
            })
            .FirstOrDefault();
        if (head == null || !RequestBranch.Grants(grantedBranches, head.HasUnit ? OrganizationUnits.Symbol(head.Branch) : null))
        {
            var missing = new Outcome { Status = Status.NotFound, Message = RequestBranch.NotAccessible("Document", id) };
            missing.Errors.Add(missing.Message);
            return missing;
        }

        result.FullNumber = head.Number;
        var name = Rules.Name(id, head.Number);
        if (Rules.DocumentTypeRefusal(id, head.Symbol) is { } typeRefusal)
        {
            return Refused($"{name} is not changed here; nothing was opened", new List<string> { typeRefusal }, result);
        }

        var facts = ReadFacts(sfera, id, grantedBranches);
        if (facts == null)
        {
            return Refused($"{name} could not be read; nothing was opened",
                new List<string> { $"The facts of {name} could not be read in SQL; nothing was opened." }, result);
        }

        result.Warehouse = facts.Warehouse;
        result.IssueDate = facts.IssueDate;
        result.EntryDate = facts.EntryDate;
        result.TotalNetBefore = facts.Net;
        result.TotalGrossBefore = facts.Gross;
        result.LinkedDocuments.AddRange(facts.Document.Links?
            .Where(l => l.Kind == Rules.LinkKind.Other)
            .Select(l => l.Visible ? $"{l.Number ?? l.Symbol} ({l.Id}, {l.Relation})" : $"a document in another branch ({l.Relation})")
            ?? Enumerable.Empty<string>());

        if (Rules.CheckExpectedNumber(request.ExpectedNumber, id, head.Number) is { } numberConflict)
        {
            var conflict = new Outcome { Status = Status.NotAsExpected, Message = $"{name} is not the expected receipt; nothing was opened", Result = result };
            conflict.Errors.Add(numberConflict);
            return conflict;
        }

        var checks = Rules.CheckDocument(facts.Document);
        checks.AddRange(CheckLock(name, PeriodLock.Read(sfera, facts.Entity), facts.IssueDate, facts.EntryDate));

        var lines = ReadLines(sfera, id, logger);
        var stock = lines == null ? null : ReadStock(sfera, id, grantedBranches, logger);
        if (lines == null || stock == null)
        {
            checks.Add($"The lines of {name}, or their stock (lots, receipts, issues, costs), could not be read; nothing was opened.");
            return Refused($"{name} cannot be changed; nothing was opened", checks, result);
        }

        // What was taken from each line: the larger of the receipts' sum and the stock records, each Rozchod once.
        lines = lines.Select(l => l with { Taken = l.Taken is decimal taken ? Math.Max(taken, Rules.TakenOf(stock, l.Id)) : null }).ToList();
        result.StockBefore = MapStock(stock);
        Describe(result, lines, request.Operations!, sfera, grantedBranches, facts);
        var lineConflicts = Rules.CheckExpectedLines(request.ExpectedLines, lines, name);
        if (lineConflicts.Count > 0)
        {
            var conflict = new Outcome { Status = Status.NotAsExpected, Message = $"The lines of {name} are not the expected ones; nothing was opened", Result = result };
            conflict.Errors.AddRange(lineConflicts);
            return conflict;
        }

        if (checks.Count > 0)
        {
            return Refused($"{name} cannot be changed; nothing was opened", checks, result);
        }

        var (plan, planErrors) = Rules.MakePlan(request.Operations!, lines, name);
        if (planErrors.Count > 0)
        {
            return Refused($"The operations do not fit {name}; nothing was opened", planErrors, result);
        }

        var stockBefore = Rules.CheckStockBefore(plan, lines, stock);
        if (stockBefore.Count > 0)
        {
            return Refused($"The stock of {name} does not match its lines; nothing was opened", stockBefore, result);
        }

        var products = new Dictionary<int, (Asortyment Product, JednostkaMiaryAsortymentu Unit)>();
        var productErrors = new List<string>();
        var adds = new List<Rules.PlannedAdd>();
        foreach (var add in plan.Adds)
        {
            var (product, ambiguous) = FindProduct(sfera, add);
            if (ambiguous)
            {
                productErrors.Add($"operations[{add.Index}].productSymbol: {add.ProductSymbol} names more than one product; send productId.");
                continue;
            }

            var (unit, units) = product == null ? ((JednostkaMiaryAsortymentu?)null, new List<string>()) : FindUnit(product, add.Unit);
            var productFacts = product == null ? null : new Rules.ProductFacts(
                product.Id,
                product.Symbol,
                SdkMember.Read(() => product.Rodzaj?.StanyMagazynowe ?? false, false),
                SdkMember.Read(() => product.IsInRecycleBin, false),
                unit == null ? null : SdkMember.Text(() => unit.JednostkaMiary.Symbol),
                units);
            var errors = Rules.CheckProduct(add, productFacts);
            productErrors.AddRange(errors);
            if (errors.Count == 0 && product != null && unit != null)
            {
                products[add.Index] = (product, unit);
                var inBaseUnit = SdkMember.Read(() => product.PodstawowaJednostkaMiaryAsortymentu.Id == unit.Id, false);
                adds.Add(add with
                {
                    ProductId = product.Id,
                    ProductSymbol = product.Symbol,
                    Unit = productFacts!.Unit,
                    BaseQuantity = inBaseUnit ? add.Quantity : null,
                });
            }
        }

        if (productErrors.Count > 0)
        {
            return Refused($"The new lines do not fit {name}; nothing was opened", productErrors, result);
        }

        plan = plan with { Adds = adds };
        var stockErrors = StockErrors(sfera, facts, lines, plan, logger);
        if (stockErrors.Count > 0)
        {
            return Refused($"The change would take stock {name} no longer has free; nothing was opened", stockErrors, result);
        }

        IPrzyjecieZewnetrzne document;
        try
        {
            document = sfera.PrzyjeciaZewnetrzne().Znajdz(facts.Entity);
        }
        catch (Exception ex)
        {
            return Refused($"Nexo will not open {name} for editing; nothing was saved",
                new List<string> { $"Nexo will not open {name} for editing: " + SdkRejection.Text(ex, logger, $"{Tag} Opening receipt {id} for editing") },
                result);
        }

        using (document)
        {
            return Apply(sfera, document, request, facts, lines, stock, plan, products, grantedBranches, result, name, logger);
        }
    }

    private static Outcome Apply(
        Uchwyt sfera,
        IPrzyjecieZewnetrzne document,
        ReceiptLinesRequest request,
        Facts facts,
        IReadOnlyList<Rules.LineFacts> lines,
        IReadOnlyList<Rules.StockRecord> stock,
        Rules.Plan plan,
        IReadOnlyDictionary<int, (Asortyment Product, JednostkaMiaryAsortymentu Unit)> products,
        IReadOnlyCollection<string> grantedBranches,
        ReceiptLinesDto result,
        string name,
        ILogger logger)
    {
        var header = document.Dane;

        // The copy must hold the lines, links, corrections and payments the plan was made against: a change between the
        // SQL read and the opening refuses.
        var copyErrors = CopyErrors(header, lines, name, logger);
        copyErrors.AddRange(Rules.CheckCopyLinks(facts.Counts, CopyCounts(header, name, logger), name));
        if (copyErrors.Count > 0)
        {
            return Refused($"Nexo's copy of {name} is not what was read; nothing was saved", copyErrors, result);
        }

        // Nexo's own figure of what was taken from each touched line's delivery; the larger of it and the SQL sum counts.
        var touched = plan.TouchedLines.ToHashSet();
        var nexoTaken = new List<string>();
        foreach (var line in header.Pozycje.Where(p => touched.Contains(p.Id)).ToList())
        {
            var known = lines.First(l => l.Id == line.Id);
            try
            {
                var notIssued = document.ObslugaPrzyjecia.PodajIloscNierozchodowana(line);
                var taken = known.BaseQuantity - notIssued;
                if (known.Received > 0m && taken > (known.Taken ?? 0m))
                {
                    nexoTaken.Add($"line {line.Id}: Nexo counts {Rules.Number(taken)} taken from its delivery, the SQL sum {Rules.Number(known.Taken)}.");
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result.Warnings.Add($"Line {line.Id}: Nexo's own not-issued quantity (PodajIloscNierozchodowana) could not be read (" +
                    ServerError.Logged(logger, ex, $"{Tag} PodajIloscNierozchodowana on line {line.Id}") + "); the SQL sum of what was taken counts.");
            }
        }

        if (nexoTaken.Count > 0)
        {
            nexoTaken.Add("Nexo's figure is larger: something was taken that the bridge does not see; nothing was saved. Check GET " +
                          $"/api/documents/{facts.Id}/line-links.");
            return Refused($"What was taken from {name} is not certain; nothing was saved", nexoTaken, result);
        }

        var headerBefore = Header(header);
        var added = new List<PozycjaDokumentu>();
        var applyErrors = new List<string>();
        var operations = request.Operations!;
        for (var i = 0; i < operations.Count; i++)
        {
            var operation = operations[i];
            var at = $"operations[{i}]";
            try
            {
                switch (Rules.OpOf(operation))
                {
                    case Rules.Change:
                        var change = plan.Changes.First(c => c.LineId == operation.LineId);
                        var line = header.Pozycje.First(p => p.Id == change.LineId);
                        if (change.QuantityChanges)
                        {
                            line.Ilosc = change.Quantity;
                        }

                        if (change.PriceChanges)
                        {
                            line.Cena.NettoPrzedRabatem = change.PriceNet;
                        }

                        break;
                    case Rules.Remove:
                        header.Pozycje.Remove(header.Pozycje.First(p => p.Id == operation.LineId));
                        break;
                    case Rules.Add:
                        var add = plan.Adds.First(a => a.Index == i);
                        var (product, unit) = products[i];
                        var position = document.Pozycje.Dodaj(product, add.Quantity, unit);
                        position.Cena.NettoPrzedRabatem = add.PriceNet;
                        added.Add(position);
                        break;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                applyErrors.Add($"{at}: Nexo refused it: {SdkRejection.Text(ex, logger, $"{Tag} {at} on receipt {facts.Id}")}");
            }
        }

        if (applyErrors.Count == 0)
        {
            try
            {
                (document as IPrzelicz)?.Przelicz();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                applyErrors.Add($"Nexo refused to recalculate {name}: {SdkRejection.Text(ex, logger, $"{Tag} Przelicz on receipt {facts.Id}")}");
            }
        }

        if (applyErrors.Count > 0)
        {
            return Refused($"Nexo refused the operations on {name}; nothing was saved", applyErrors, result);  // disposed unsaved
        }

        foreach (var position in added)
        {
            var discount = SdkMember.Read(() => position.Cena.RabatProcent, 0m);
            var discountValue = SdkMember.Read(() => position.Cena.RabatWartosc, 0m);
            if (discount != 0m || discountValue != 0m)
            {
                applyErrors.Add($"Nexo gave the new line of {SdkMember.Text(() => position.AsortymentAktualny.Symbol)} a discount " +
                                $"({Rules.Number(discount)}%, {Rules.Number(discountValue)}); the bridge adds lines without one.");
            }
        }

        var after = CopyStates(header, added);
        result.LinesAfter = after.Select(l => LineDto(l, OperationAfter(l, plan))).ToList();
        result.TotalNetAfter = SdkMember.Read(() => header.Wartosc.NettoPoRabacie, 0m);
        result.TotalGrossAfter = SdkMember.Read(() => header.Wartosc.BruttoPoRabacie, 0m);
        var amountToPay = SdkMember.Read<decimal?>(() => header.KwotaDoZaplaty, null);
        applyErrors.AddRange(Rules.CheckResult(plan, lines, after));
        applyErrors.AddRange(Rules.HeaderErrors(headerBefore, Header(header)));
        if (amountToPay is decimal pay)
        {
            applyErrors.AddRange(Rules.TotalErrors(headerBefore.Totals, result.TotalNetAfter.Value, result.TotalGrossAfter.Value, pay, after));
        }
        else
        {
            applyErrors.Add($"The amount to pay of Nexo's copy of {name} (KwotaDoZaplaty) could not be read.");
        }

        if (applyErrors.Count > 0)
        {
            return Refused($"Nexo would change {name} other than planned; nothing was saved", applyErrors, result);  // disposed unsaved
        }

        result.CanSave = SdkMember.Read<bool?>(() => document.MoznaZapisac, null);
        if (result.CanSave != true)
        {
            var reasons = SdkErrors.Of(document);
            if (reasons.Count == 0)
            {
                reasons.Add($"{name}: Nexo says it cannot be saved without naming a reason.");
            }

            return Refused($"Nexo will not save {name}; nothing was saved", reasons, result);  // disposed unsaved
        }

        result.NexoMessages.AddRange(SdkErrors.Notes(document));

        // The stock again, right before the save: an issue entered in Subiekt since the first read is a warning, but the plan
        // must still fit what is taken now; this read is what the read-back compares with.
        var stockNow = ReadStock(sfera, facts.Id, grantedBranches, logger);
        if (stockNow == null)
        {
            return Refused($"{name} was not changed", new List<string> { $"The stock of {name} could not be read again right before the " +
                "save; nothing was saved." }, result);
        }

        result.StockBefore = MapStock(stockNow);
        var (stockErrors, stockWarnings) = Rules.CheckStockAgain(request.Operations!, lines, plan, stock, stockNow, name);
        result.Warnings.AddRange(stockWarnings);
        if (stockErrors.Count > 0)
        {
            return Refused($"The stock of {name} changed while it was being changed; nothing was saved", stockErrors, result);
        }

        if (request.ValidateOnly)
        {
            return new Outcome
            {
                Status = Status.Ok,
                Message = $"Validate only: {name} passes every check and Nexo can save it; nothing was saved",
                Result = result,
            };
        }

        bool saved;
        result.Saved = null;  // unknown from here until Zapisz() answers
        try
        {
            saved = document.Zapisz();
        }
        catch (Exception ex)
        {
            // Not retried: a write whose outcome is unknown.
            var failed = new Outcome
            {
                Status = Status.SaveFailed,
                Message = $"Saving {name} failed; read GET /api/documents/{facts.Id} before trying again",
                Result = result,
            };
            failed.Errors.Add("Zapisz() threw: " + ServerError.Logged(logger, ex, $"{Tag} Zapisz() threw for receipt {facts.Id}"));
            return failed;
        }

        if (!saved)
        {
            result.Saved = false;
            var reasons = SdkErrors.Of(document);
            if (reasons.Count == 0)
            {
                reasons.Add("Nexo refused the save without naming a reason.");
            }

            return Refused($"Nexo refused to save {name}; nothing was saved", reasons, result);
        }

        result.Saved = true;
        return ReadBack(sfera, facts, lines, after, result.TotalNetAfter.Value, result.TotalGrossAfter.Value, headerBefore, plan, stockNow,
            grantedBranches, result, name, logger);
    }

    /// <summary>
    /// The period lock against the receipt: unlike a correction, a change of its lines is refused by the accounting lock
    /// (<c>Do</c>) too. No SDK here.
    /// </summary>
    public static List<string> CheckLock(string name, PeriodLock.State state, DateTime? issueDate, DateTime? entryDate) =>
        PurchaseCorrectionRules.CheckLock(name, state, issueDate, entryDate, corrected: true, accounting: true);

    /// <summary>
    /// Reads the saved receipt back in SQL (a projection, not the cached entities) against what was checked on the copy:
    /// its lines, totals, amount to pay and header, and its stock against <paramref name="stockBefore"/>, read right before
    /// the save (<see cref="Rules.CheckStockSaved"/>). Anything that fails here still answers that the receipt was saved.
    /// </summary>
    private static Outcome ReadBack(
        Uchwyt sfera,
        Facts facts,
        IReadOnlyList<Rules.LineFacts> before,
        IReadOnlyList<Rules.LineState> planned,
        decimal plannedNet,
        decimal plannedGross,
        Rules.HeaderState headerBefore,
        Rules.Plan plan,
        IReadOnlyList<Rules.StockRecord> stockBefore,
        IReadOnlyCollection<string> grantedBranches,
        ReceiptLinesDto result,
        string name,
        ILogger logger)
    {
        var errors = new List<string>();
        try
        {
            var rows = sfera.Dokumenty().Dane.Wszystkie()
                .Where(d => d.Id == facts.Id)
                .SelectMany(d => d.Pozycje)
                .Select(p => new
                {
                    p.Id,
                    Symbol = p.AsortymentAktualny == null ? null : p.AsortymentAktualny.Symbol,
                    p.Ilosc,
                    p.IloscWJednostceBazowej,
                    Unit = p.JednostkaMiaryAs == null ? null : p.JednostkaMiaryAs.JednostkaMiary.Symbol,
                    Vat = p.StawkaVat == null ? null : p.StawkaVat.Symbol,
                    VatRate = p.StawkaVat == null ? (decimal?)null : p.StawkaVat.Stawka,
                    Price = (decimal?)p.Cena.NettoPrzedRabatem,
                    ValueNet = (decimal?)p.Wartosc.NettoPoRabacie,
                    ValueGross = (decimal?)p.Wartosc.BruttoPoRabacie,
                })
                .ToList();
            var saved = rows
                .Select(p => new Rules.LineState(p.Id, p.Symbol, p.Ilosc, p.Unit, p.Vat, p.Price ?? 0m, p.ValueNet ?? 0m, p.ValueGross ?? 0m)
                {
                    VatRate = p.VatRate,
                })
                .OrderBy(l => l.Id)
                .ToList();
            var totals = ReadHeader(sfera, facts.Id);
            result.LinesAfter = saved.Select(l => LineDto(l, OperationSaved(l, before, plan))).ToList();
            result.TotalNetAfter = totals?.Net;
            result.TotalGrossAfter = totals?.Gross;
            var idsBefore = before.Select(l => l.Id).ToList();
            if (totals == null)
            {
                errors.Add($"The saved header of {name} could not be read back.");
            }
            else
            {
                errors.AddRange(Rules.CheckSaved(planned, plannedNet, plannedGross, saved, totals.Net, totals.Gross, idsBefore));
                errors.AddRange(Rules.TotalErrors(totals.Header.Totals, totals.Net, totals.Gross, totals.AmountToPay, saved)
                    .Select(e => "saved: " + e));
                errors.AddRange(Rules.HeaderErrors(headerBefore, totals.Header).Select(e => "saved: " + e));
            }

            // The stock: every issue as it was, each changed or new line received and costed as saved, removed lines gone.
            var stockAfter = ReadStock(sfera, facts.Id, grantedBranches, logger);
            if (stockAfter == null)
            {
                errors.Add($"The stock of {name} (lots, receipts, issues, costs) could not be read back.");
            }
            else
            {
                result.StockAfter = MapStock(stockAfter);
                var removedReceipts = stockBefore
                    .Where(r => r.Kind == Rules.StockReceipt && plan.Removed.Contains(r.LineId))
                    .Select(r => r.Id)
                    .ToList();
                var stock = Rules.CheckStockSaved(
                    plan,
                    stockBefore,
                    stockAfter,
                    rows.Select(p => new Rules.SavedLine(p.Id, p.IloscWJednostceBazowej, p.ValueNet ?? 0m)).ToList(),
                    idsBefore,
                    ReceiptsStillThere(sfera, removedReceipts),
                    facts.Warehouse);
                errors.AddRange(stock.Changed);
                result.Warnings.AddRange(stock.TakenMeanwhile);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            errors.Add($"{name} could not be read back: " + ServerError.Logged(logger, ex, $"{Tag} Reading back receipt {facts.Id}"));
        }

        if (errors.Count > 0)
        {
            result.NotKept.AddRange(errors);
            var notKept = new Outcome
            {
                Status = Status.NotKept,
                Message = $"{name} was saved, but Nexo holds other figures than were checked; read GET /api/documents/{facts.Id} before anything else",
                Result = result,
            };
            notKept.Errors.AddRange(errors);
            return notKept;
        }

        var message = $"{name}: lines saved";
        if (result.CostCorrection != null)
        {
            message += "; issues of the lines named keep their cost (see costCorrection)";
        }

        return new Outcome { Status = Status.Ok, Message = message, Result = result };
    }

    /// <summary>The receipts of <paramref name="ids"/> still in stock after the save, by id (those of removed lines must be gone).</summary>
    private static List<int> ReceiptsStillThere(Uchwyt sfera, IReadOnlyCollection<int> ids)
    {
        if (ids.Count == 0)
        {
            return new List<int>();
        }

        var wanted = ids.ToList();
        return sfera.PodajObiektTypu<IMagazynier>().Dane.Przychody()
            .Where(p => wanted.Contains(p.Id))
            .Select(p => p.Id)
            .ToList();
    }

    /// <summary>
    /// The receipt's facts in SQL, its links (<see cref="DocumentPartyWriter.ReadLinks"/>, trade documents recognised by
    /// type, documents adding cost to its lines), what links it as Nexo's copy counts it (<see cref="Rules.LinkCounts"/>)
    /// and the entity to open. Null when the receipt cannot be read.
    /// </summary>
    private static Facts? ReadFacts(Uchwyt sfera, int id, IReadOnlyCollection<string> grantedBranches)
    {
        var receipts = sfera.PrzyjeciaZewnetrzne().Dane.Wszystkie();
        var row = receipts
            .Where(d => d.Id == id)
            .Select(d => new
            {
                Canceled = d.StatusDokumentu != null && d.StatusDokumentu.Uniewazniony,
                Currency = d.Waluta == null ? null : d.Waluta.Symbol,
                d.OperacjePrzeliczaniaPozycji,
                d.WyliczVAT,
                d.WyliczKwoteDoZaplaty,
                BookingStatus = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusKsiegowy,
                BookingSendStatus = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusWysylki,
                Source = d.DokumentZrodlowy == null ? 0 : 1,
                Corrections = d.DokumentyKPZ.Select(k => new
                {
                    k.Id,
                    k.Symbol,
                    Number = k.NumerWewnetrzny.PelnaSygnatura,
                    HasUnit = k.MiejsceWprowadzeniaId != null,
                    Branch = k.MiejsceWprowadzenia == null ? null : k.MiejsceWprowadzenia.Symbol,
                }),
            })
            .FirstOrDefault();
        var header = ReadHeader(sfera, id);
        var entity = receipts.FirstOrDefault(d => d.Id == id);
        if (row == null || header == null || entity == null)
        {
            return null;
        }

        var counts = ReadCounts(sfera, id, row.Source, row.Corrections.Count());
        var links = ReadLinks(sfera, id, grantedBranches);
        var document = new Rules.DocumentFacts(
            id,
            "PZ",
            header.Header.Number,
            row.Canceled,
            row.Currency,
            row.OperacjePrzeliczaniaPozycji == OperacjePrzeliczaniaPozycji.Brutto_ID,
            row.BookingStatus,
            row.BookingStatus is byte status && DocumentDatesRules.LockingBookingStatuses.Contains(status),
            row.Corrections
                .Select(k => new Rules.Linked(k.Id, k.Symbol, k.Number, "correction", Rules.LinkKind.Other,
                    DocumentReadScope.Readable(grantedBranches, DocumentUnit.Of(k.HasUnit, k.Branch))))
                .ToList(),
            counts == null ? null : links,
            counts?.Payments,
            counts?.Settlements)
        {
            BookingSendStatus = row.BookingSendStatus,
            CalculatesVat = row.WyliczVAT,
            CalculatesAmountToPay = row.WyliczKwoteDoZaplaty,
            Totals = header.Header.Totals,
        };
        return new Facts(id, entity, document, counts ?? Unread, header.Header.IssueDate, header.Header.EntryDate, header.Header.Warehouse,
            header.Net, header.Gross);
    }

    /// <summary>Counts that never match a copy: the facts refuse first (links unreadable), this only keeps the record whole.</summary>
    private static readonly Rules.LinkCounts Unread = new(-1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1);

    /// <summary>
    /// What links the receipt, counted in SQL as <see cref="CopyCounts"/> counts it on Nexo's copy; null when unreadable
    /// (the facts then refuse).
    /// </summary>
    private static Rules.LinkCounts? ReadCounts(Uchwyt sfera, int id, int source, int corrections)
    {
        try
        {
            var row = sfera.Dokumenty().Dane.Wszystkie()
                .Where(d => d.Id == id)
                .Select(d => new
                {
                    LinkedTo = d.DokumentPowiazany == null ? 0 : 1,
                    Related = d.DokumentyPowiazane.Count(),
                    Realizes = d.DokumentyRealizowane.Count(),
                    RealizedBy = d.DokumentyRealizujace.Count(),
                    Associates = d.SkojarzeniaWKtorychGlowny.Count(),
                    AssociatedBy = d.SkojarzeniaWKtorychSkojarzony.Count(),
                    WarehouseDocuments = d.DokumentyRW.Count() + d.DokumentyDS.Count(),
                    CostLine = d.PozycjaDlaKtorejDokumentZwiekszaKoszt == null ? 0 : 1,
                    SalePickup = d.OdbiorSprzedazy == null ? 0 : 1,
                    CostsAdded = d.Pozycje.SelectMany(p => p.DokumentyZwiekszajaceKoszty).Count(),
                    Payments = d.PlatnosciDokumentow.Count(),
                    Settlements = (d.Rozrachunek == null ? 0 : 1) + d.PlatnosciDokumentow.Count(p => p.Rozrachunek != null),
                })
                .FirstOrDefault();
            return row == null
                ? null
                : new Rules.LinkCounts(row.LinkedTo, row.Related, row.Realizes, row.RealizedBy, row.Associates, row.AssociatedBy,
                    row.WarehouseDocuments, row.CostLine, row.SalePickup, source, row.CostsAdded, corrections, row.Payments, row.Settlements);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>The same counts on Nexo's opened copy, before any operation; null when they cannot be read (refused).</summary>
    private static Rules.LinkCounts? CopyCounts(DokumentPZ data, string name, ILogger logger)
    {
        try
        {
            return new Rules.LinkCounts(
                data.DokumentPowiazany != null ? 1 : 0,
                data.DokumentyPowiazane.Count,
                data.DokumentyRealizowane.Count,
                data.DokumentyRealizujace.Count,
                data.SkojarzeniaWKtorychGlowny.Count,
                data.SkojarzeniaWKtorychSkojarzony.Count,
                data.DokumentyRW.Count + data.DokumentyDS.Count,
                data.PozycjaDlaKtorejDokumentZwiekszaKoszt != null ? 1 : 0,
                data.OdbiorSprzedazy != null ? 1 : 0,
                data.DokumentZrodlowy != null ? 1 : 0,
                data.Pozycje.Sum(p => p.DokumentyZwiekszajaceKoszty.Count),
                data.DokumentyKPZ.Count,
                data.PlatnosciDokumentow.Count,
                (data.Rozrachunek != null ? 1 : 0) + data.PlatnosciDokumentow.Count(p => p.Rozrachunek != null));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ServerError.Logged(logger, ex, $"{Tag} Reading the links of Nexo's copy of {name}");
            return null;
        }
    }

    /// <summary>
    /// The receipt's header fields, totals and amount to pay in SQL (typed as a PZ: <c>WyliczVAT</c>,
    /// <c>WyliczKwoteDoZaplaty</c>); null when it cannot be read.
    /// </summary>
    private static HeaderRead? ReadHeader(Uchwyt sfera, int id)
    {
        var row = sfera.PrzyjeciaZewnetrzne().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new
            {
                Number = d.NumerWewnetrzny.PelnaSygnatura,
                d.DataWydaniaWystawienia,
                d.DataWprowadzenia,
                Warehouse = d.Magazyn == null ? null : d.Magazyn.Symbol,
                d.StatusDokumentuId,
                d.PodmiotId,
                Currency = d.Waluta == null ? null : d.Waluta.Symbol,
                d.WyliczVAT,
                d.WyliczKwoteDoZaplaty,
                Totals = (Guid?)d.OperacjePrzeliczaniaDokumentu,
                Net = (decimal?)d.Wartosc.NettoPoRabacie,
                Gross = (decimal?)d.Wartosc.BruttoPoRabacie,
                AmountToPay = (decimal?)d.KwotaDoZaplaty,
            })
            .FirstOrDefault();
        return row == null
            ? null
            : new HeaderRead(
                new Rules.HeaderState(row.Number, row.DataWydaniaWystawienia, row.DataWprowadzenia, row.Warehouse,
                    row.StatusDokumentuId, row.PodmiotId, row.Currency, row.WyliczVAT, row.WyliczKwoteDoZaplaty)
                {
                    Totals = TotalsOf(row.Totals),
                },
                row.Net ?? 0m,
                row.Gross ?? 0m,
                row.AmountToPay ?? 0m);
    }

    /// <summary>
    /// The documents linked with the receipt (<see cref="DocumentPartyWriter.ReadLinks"/>, and the documents that add cost
    /// to its lines, <c>PozycjaDokumentu.DokumentyZwiekszajaceKoszty</c>), each with how it bears on the lines and whether
    /// the key may see it. Null when they cannot be read.
    /// </summary>
    private static List<Rules.Linked>? ReadLinks(Uchwyt sfera, int id, IReadOnlyCollection<string> grantedBranches)
    {
        var links = DocumentPartyWriter.ReadLinks(sfera, id);
        if (links == null)
        {
            return null;
        }

        try
        {
            var documents = sfera.Dokumenty().Dane.Wszystkie();
            var costsAdded = documents.Where(d => d.Id == id)
                .SelectMany(d => d.Pozycje)
                .SelectMany(p => p.DokumentyZwiekszajaceKoszty)
                .Select(d => new { d.Id, d.Symbol, Number = d.NumerWewnetrzny.PelnaSygnatura })
                .ToList()
                .Select(d => (d.Id, Symbol: (string?)d.Symbol, Number: (string?)d.Number, Relation: Rules.CostAddedBy));
            var all = links.Documents.Select(l => (l.Id, l.Symbol, l.Number, l.Relation))
                .Concat(costsAdded)
                .GroupBy(l => (l.Id, l.Relation))
                .Select(g => g.First())
                .ToList();
            var ids = all.Select(l => l.Id).Distinct().ToList();

            // Every trade document is an invoice here: FZ and KFZ, and FW, KFW or any other DokumentHandlowy.
            var trade = documents.OfType<DokumentHandlowy>().Where(d => ids.Contains(d.Id)).Select(d => d.Id).ToList()
                .Concat(documents.OfType<DokumentDZ>().Where(d => ids.Contains(d.Id)).Select(d => d.Id).ToList())
                .Concat(documents.OfType<DokumentKDZ>().Where(d => ids.Contains(d.Id)).Select(d => d.Id).ToList())
                .ToHashSet();
            var units = documents
                .Where(d => ids.Contains(d.Id))
                .Select(d => new { d.Id, HasUnit = d.MiejsceWprowadzeniaId != null, Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol })
                .ToList()
                .ToDictionary(d => d.Id, d => DocumentUnit.Of(d.HasUnit, d.Branch));
            return all
                .Select(l => new Rules.Linked(l.Id, l.Symbol, l.Number, l.Relation, KindOf(l.Relation, trade.Contains(l.Id)),
                    units.TryGetValue(l.Id, out var unit) && DocumentReadScope.Readable(grantedBranches, unit)))
                .ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// How a linked document bears on the receipt's lines: any trade document (<c>DokumentHandlowy</c>: FZ, KFZ, FW, KFW…)
    /// in any relation is an invoice; otherwise by the relation.
    /// </summary>
    private static Rules.LinkKind KindOf(string relation, bool tradeDocument) =>
        tradeDocument
            ? Rules.LinkKind.Invoice
            : relation switch
            {
                DocumentLinks.Realizes or DocumentLinks.RealizedBy => Rules.LinkKind.Realization,
                DocumentPartyRules.Automatic or DocumentPartyRules.AutomaticOf => Rules.LinkKind.Automatic,
                DocumentPartyRules.AddsCostTo or Rules.CostAddedBy => Rules.LinkKind.CostLine,
                _ => Rules.LinkKind.Other,
            };

    /// <summary>
    /// The receipt's lines in SQL, with what was taken from each line's delivery: every receipt of its lots
    /// (<c>Przyjecie.Partie[].Przychody</c>) and every quantity taken from them (<c>Przychod.Rozchody</c>, issues and
    /// dispositions), as <c>GET {id}/line-links</c> counts them. Null when unreadable.
    /// </summary>
    private static List<Rules.LineFacts>? ReadLines(Uchwyt sfera, int id, ILogger logger)
    {
        try
        {
            var positions = sfera.Dokumenty().Dane.Wszystkie()
                .Where(d => d.Id == id)
                .SelectMany(d => d.Pozycje);
            var rows = positions
                .Select(p => new
                {
                    p.Id,
                    p.LP,
                    ProductId = p.AsortymentAktualny == null ? (int?)null : p.AsortymentAktualny.Id,
                    Symbol = p.AsortymentAktualny == null ? null : p.AsortymentAktualny.Symbol,
                    p.Ilosc,
                    p.IloscWJednostceBazowej,
                    Unit = p.JednostkaMiaryAs == null ? null : p.JednostkaMiaryAs.JednostkaMiary.Symbol,
                    Vat = p.StawkaVat == null ? null : p.StawkaVat.Symbol,
                    VatRate = p.StawkaVat == null ? (decimal?)null : p.StawkaVat.Stawka,
                    Price = (decimal?)p.Cena.NettoPrzedRabatem,
                    DiscountPercent = (decimal?)p.Cena.RabatProcent,
                    DiscountValue = (decimal?)p.Cena.RabatWartosc,
                    ValueNet = (decimal?)p.Wartosc.NettoPoRabacie,
                    ValueGross = (decimal?)p.Wartosc.BruttoPoRabacie,
                    Realization = p.PozycjeRealizowane.Count() + p.PozycjeRealizujace.Count(),
                })
                .ToList();
            var receipts = positions
                .Where(p => p.Przyjecie != null)
                .SelectMany(p => p.Przyjecie.Partie.SelectMany(lot => lot.Przychody.Select(r => new
                {
                    LineId = p.Id,
                    r.Ilosc,
                    IsReturn = r.Zwrot != null,
                    Taken = r.Rozchody.Sum(x => (decimal?)x.Ilosc),
                    Issues = r.Rozchody.Count(x => x.Wydanie != null),
                })))
                .ToList()
                .GroupBy(r => r.LineId)
                .ToDictionary(g => g.Key, g => (
                    Received: g.Where(r => !r.IsReturn).Sum(r => r.Ilosc),
                    Taken: g.Sum(r => r.Taken ?? 0m),
                    Issues: g.Sum(r => r.Issues)));
            return rows
                .Select(r =>
                {
                    receipts.TryGetValue(r.Id, out var stock);
                    return new Rules.LineFacts(r.Id, r.LP, r.ProductId, r.Symbol, r.Ilosc, r.IloscWJednostceBazowej, r.Unit, r.Vat,
                        r.Price ?? 0m, r.DiscountPercent ?? 0m, r.DiscountValue ?? 0m, r.ValueNet ?? 0m, r.ValueGross ?? 0m,
                        stock.Taken, stock.Issues, r.Realization)
                    {
                        Received = stock.Received,
                        VatRate = r.VatRate,
                    };
                })
                .OrderBy(l => l.Position)
                .ThenBy(l => l.Id)
                .ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ServerError.Logged(logger, ex, $"{Tag} Reading the lines of receipt {id}");
            return null;
        }
    }

    /// <summary>
    /// The stock of the receipt's lines, read in SQL in the shapes of <c>DocumentPartyWriter.ReadStock</c> (PR #148) and
    /// <c>GET {id}/line-links</c>: the lots (<c>Przyjecie.Partie</c>), the receipts into them (<c>Partia.Przychody</c>; a
    /// return or a transfer's receipt is <see cref="Rules.StockRecord.Return"/>), every <c>Rozchod</c> taken from them through
    /// the receipts and the lots, each once, with the document that issued it, and the delivery's cost: its original cost and
    /// corrections (<c>Przyjecie.KosztPierwotny</c>, <c>KorektyKosztow</c>) and costs added (<c>KosztyDodatkowe</c>). Null
    /// when any of it cannot be read.
    /// </summary>
    private static List<Rules.StockRecord>? ReadStock(Uchwyt sfera, int id, IReadOnlyCollection<string> grantedBranches, ILogger logger)
    {
        try
        {
            var lines = sfera.Dokumenty().Dane.Wszystkie()
                .Where(d => d.Id == id)
                .SelectMany(d => d.Pozycje)
                .Where(p => p.Przyjecie != null);
            var lots = lines
                .SelectMany(p => p.Przyjecie.Partie.Select(lot => new { LineId = p.Id, lot.Id, lot.Ilosc }))
                .ToList()
                .Select(l => new Rules.StockRecord(Rules.StockLot, l.Id, l.LineId, l.Id, null, l.Ilosc, null, null, null, null, null));
            var receipts = lines
                .SelectMany(p => p.Przyjecie.Partie.SelectMany(lot => lot.Przychody.Select(r => new
                {
                    LineId = p.Id,
                    LotId = lot.Id,
                    r.Id,
                    r.Ilosc,
                    r.Data,
                    Warehouse = r.Magazyn.Symbol,
                    Derived = r.Zwrot != null || r.RozchodZrodlowy != null,
                })))
                .ToList()
                .Select(r => new Rules.StockRecord(Rules.StockReceipt, r.Id, r.LineId, r.LotId, r.Id, r.Ilosc, r.Data, r.Warehouse, null, null, null)
                {
                    Return = r.Derived,
                });
            var takenFromReceipts = lines
                .SelectMany(p => p.Przyjecie.Partie.SelectMany(lot => lot.Przychody.SelectMany(r => r.Rozchody.Select(x => new StockTakenRow
                {
                    LineId = p.Id,
                    LotId = (int?)x.Partia.Id,
                    ReceiptId = (int?)x.PrzychodZrodlowy.Id,
                    Id = x.Id,
                    Quantity = x.Ilosc,
                    Date = x.Data,
                    Warehouse = x.Magazyn.Symbol,
                    Cost = x.KosztMagazynowy,
                    DocumentId = (int?)x.Wydanie.PozycjaDokumentu.Dokument.Id,
                    DocumentNumber = x.Wydanie.PozycjaDokumentu.Dokument.NumerWewnetrzny.PelnaSygnatura,
                    DocumentBranch = x.Wydanie.PozycjaDokumentu.Dokument.MiejsceWprowadzenia.Symbol,
                    DocumentHasUnit = x.Wydanie.PozycjaDokumentu.Dokument.MiejsceWprowadzeniaId != null,
                    Issued = x.Wydanie != null,
                }))))
                .ToList();
            var takenFromLots = lines
                .SelectMany(p => p.Przyjecie.Partie.SelectMany(lot => lot.Rozchody.Select(x => new StockTakenRow
                {
                    LineId = p.Id,
                    LotId = (int?)x.Partia.Id,
                    ReceiptId = (int?)x.PrzychodZrodlowy.Id,
                    Id = x.Id,
                    Quantity = x.Ilosc,
                    Date = x.Data,
                    Warehouse = x.Magazyn.Symbol,
                    Cost = x.KosztMagazynowy,
                    DocumentId = (int?)x.Wydanie.PozycjaDokumentu.Dokument.Id,
                    DocumentNumber = x.Wydanie.PozycjaDokumentu.Dokument.NumerWewnetrzny.PelnaSygnatura,
                    DocumentBranch = x.Wydanie.PozycjaDokumentu.Dokument.MiejsceWprowadzenia.Symbol,
                    DocumentHasUnit = x.Wydanie.PozycjaDokumentu.Dokument.MiejsceWprowadzeniaId != null,
                    Issued = x.Wydanie != null,
                })))
                .ToList();
            var taken = takenFromReceipts.Concat(takenFromLots)
                .GroupBy(x => x.Id)
                .Select(g => g.First())
                .Select(x => new Rules.StockRecord(x.Issued ? Rules.StockIssue : Rules.StockReservation, x.Id, x.LineId, x.LotId, x.ReceiptId,
                    x.Quantity, x.Date, x.Warehouse, x.Issued ? x.DocumentId : null, x.Issued ? x.DocumentNumber : null, x.Cost)
                {
                    IssuerVisible = !x.Issued || x.DocumentId == null
                                    || DocumentReadScope.Readable(grantedBranches, DocumentUnit.Of(x.DocumentHasUnit, x.DocumentBranch)),
                });
            var costs = lines
                .SelectMany(p => p.Przyjecie.KorektyKosztow.Select(k => new CostRow
                {
                    LineId = p.Id,
                    Id = k.Id,
                    Order = k.Lp,
                    Quantity = k.Ilosc,
                    Value = k.Wartosc,
                    Date = k.Data,
                }))
                .ToList()
                .Concat(lines
                    .Where(p => p.Przyjecie.KosztPierwotny != null)
                    .Select(p => new CostRow
                    {
                        LineId = p.Id,
                        Id = p.Przyjecie.KosztPierwotny.Id,
                        Order = p.Przyjecie.KosztPierwotny.Lp,
                        Quantity = p.Przyjecie.KosztPierwotny.Ilosc,
                        Value = p.Przyjecie.KosztPierwotny.Wartosc,
                        Date = p.Przyjecie.KosztPierwotny.Data,
                    })
                    .ToList())
                .GroupBy(c => c.Id)
                .Select(g => g.First())
                .Select(c => new Rules.StockRecord(Rules.StockCost, c.Id, c.LineId, null, null, c.Quantity, c.Date, null, null, null, c.Value)
                {
                    Order = c.Order,
                });
            var extra = lines
                .SelectMany(p => p.Przyjecie.KosztyDodatkowe.Select(k => new CostRow
                {
                    LineId = p.Id,
                    Id = k.Id,
                    Value = k.Wartosc,
                    Date = k.Data,
                }))
                .ToList()
                .Select(c => new Rules.StockRecord(Rules.StockExtraCost, c.Id, c.LineId, null, null, 0m, c.Date, null, null, null, c.Value));
            return lots.Concat(receipts).Concat(taken).Concat(costs).Concat(extra)
                .OrderBy(r => r.LineId)
                .ThenBy(r => r.Kind, StringComparer.Ordinal)
                .ThenBy(r => r.Id)
                .ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "{Tag} Reading the stock of receipt {Id} failed", Tag, id);
            return null;
        }
    }

    /// <summary>
    /// The stock records as answered to the API key: an issuing document in a branch it was not granted loses its id,
    /// number and the issue's cost (<see cref="Rules.RedactStock"/>), as in <c>GET {id}/line-links</c> and PR #148.
    /// </summary>
    private static List<ReceiptLineStockDto> MapStock(IEnumerable<Rules.StockRecord> records) =>
        records.Select(Rules.RedactStock).Select(r => new ReceiptLineStockDto
            {
                Kind = r.Kind,
                Id = r.Id,
                LineId = r.LineId,
                LotId = r.LotId,
                ReceiptId = r.ReceiptId,
                Quantity = r.Quantity,
                Date = r.Date,
                WarehouseSymbol = r.Warehouse,
                DocumentId = r.DocumentId,
                DocumentNumber = r.DocumentNumber,
                Cost = r.Cost,
                DocumentAccessible = r.Withheld ? false : r.DocumentId != null ? true : null,
                Return = r.Kind == Rules.StockReceipt ? r.Return : null,
                Order = r.Order,
            })
            .ToList();

    /// <summary>
    /// Products whose stock the plan takes out (<see cref="Rules.StockTakenOut"/>: lines lowered or removed less lines of the
    /// same product raised or added, base unit, stock-kept products only) against free stock on the receipt's day and now and
    /// quantity reservations now. Lines of the receipt are in its warehouse.
    /// </summary>
    private static List<string> StockErrors(Uchwyt sfera, Facts facts, IReadOnlyList<Rules.LineFacts> lines, Rules.Plan plan, ILogger logger)
    {
        var takenOut = Rules.StockTakenOut(plan, lines);
        if (takenOut.Count == 0)
        {
            return new List<string>();
        }

        try
        {
            var ids = takenOut.Keys.ToList();
            var products = sfera.Asortymenty().Dane.Wszystkie().Where(a => ids.Contains(a.Id)).ToList()
                .Where(a => SdkMember.Read(() => a.Rodzaj.StanyMagazynowe, true))
                .ToList();
            if (products.Count == 0)
            {
                return new List<string>();
            }

            var warehouse = facts.Entity.Magazyn;
            var today = QuantityReservationBypass.ReadStockToday(sfera, facts.Entity, products.Select(p => p.Id), Array.Empty<string>());
            var magazynier = sfera.PodajObiektTypu<InsERT.Moria.EgzekutorMagazynowy.IMagazynier>();
            var day = facts.EntryDate?.Date;
            var needs = products.Select(p =>
            {
                today.TryGetValue(p.Id, out var now);
                var onDay = day is DateTime d ? StockAtDate.Free(magazynier, StockAtDate.EndOfDay(d), p, warehouse) : (decimal?)null;
                return new Rules.StockNeed(p.Symbol, takenOut[p.Id], onDay,
                    today.ContainsKey(p.Id) ? now.Free : null, today.ContainsKey(p.Id) ? now.Reserved : null);
            });
            return Rules.CheckStock(needs, day);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new List<string> { "The free stock of the products the change takes out could not be read (" +
                ServerError.Logged(logger, ex, $"{Tag} Reading free stock for receipt {facts.Id}") + "); nothing was opened." };
        }
    }

    /// <summary>Nexo's copy against the lines read in SQL: the same lines with the same product, quantity and price.</summary>
    private static List<string> CopyErrors(DokumentPZ header, IReadOnlyList<Rules.LineFacts> lines, string name, ILogger logger)
    {
        try
        {
            var copy = header.Pozycje
                .Select(p => (p.Id, Symbol: SdkMember.Text(() => p.AsortymentAktualny.Symbol), p.Ilosc,
                    Price: SdkMember.Read(() => p.Cena.NettoPrzedRabatem, 0m)))
                .OrderBy(p => p.Id)
                .ToList();
            var read = lines.Select(l => (l.Id, l.Symbol, l.Quantity, l.PriceNet)).OrderBy(l => l.Id).ToList();
            return copy.SequenceEqual(read)
                ? new List<string>()
                : new List<string> { $"{name} changed while it was read: Nexo's copy holds {string.Join("; ", copy)}, SQL held {string.Join("; ", read)}. Read it again." };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new List<string> { $"The lines of Nexo's copy of {name} could not be read (" +
                ServerError.Logged(logger, ex, $"{Tag} Reading the copy of {name}") + ")." };
        }
    }

    /// <summary>The lines on Nexo's copy: those it had (by id) and the new ones in the order they were added, then any other new line.</summary>
    private static List<Rules.LineState> CopyStates(DokumentPZ header, IReadOnlyList<PozycjaDokumentu> added)
    {
        var all = header.Pozycje.ToList();
        var fresh = all.Where(p => p.Id <= 0).ToList();
        var ordered = all.Where(p => p.Id > 0).OrderBy(p => p.Id)
            .Concat(added.Where(fresh.Contains))
            .Concat(fresh.Where(p => !added.Contains(p)));
        return ordered.Select(p => new Rules.LineState(
                p.Id > 0 ? p.Id : null,
                SdkMember.Text(() => p.AsortymentAktualny.Symbol),
                p.Ilosc,
                SdkMember.Text(() => p.JednostkaMiaryAs.JednostkaMiary.Symbol),
                SdkMember.Text(() => p.StawkaVat.Symbol),
                SdkMember.Read(() => p.Cena.NettoPrzedRabatem, 0m),
                SdkMember.Read(() => p.Wartosc.NettoPoRabacie, 0m),
                SdkMember.Read(() => p.Wartosc.BruttoPoRabacie, 0m))
            {
                VatRate = SdkMember.Read<decimal?>(() => p.StawkaVat.Stawka, null),
            })
            .ToList();
    }

    private static Rules.HeaderState Header(DokumentPZ header) => new(
        SdkMember.Text(() => header.NumerWewnetrzny.PelnaSygnatura),
        SdkMember.Read<DateTime?>(() => header.DataWydaniaWystawienia, null),
        SdkMember.Read<DateTime?>(() => header.DataWprowadzenia, null),
        SdkMember.Text(() => header.Magazyn.Symbol),
        SdkMember.Read<int?>(() => header.StatusDokumentuId, null),
        SdkMember.Read<int?>(() => header.PodmiotId, null),
        SdkMember.Text(() => header.Waluta.Symbol),
        SdkMember.Read<bool?>(() => header.WyliczVAT, null),
        SdkMember.Read<bool?>(() => header.WyliczKwoteDoZaplaty, null))
    {
        Totals = TotalsOf(SdkMember.Read<Guid?>(() => header.OperacjePrzeliczaniaDokumentu, null)),
    };

    /// <summary>
    /// How Nexo totals the receipt, from its plug-in id (<c>Dokument.OperacjePrzeliczaniaDokumentu</c>): from the lines
    /// (<c>OdPozycji_ID</c>) or per VAT rate (<c>WStawkach_ID</c>); anything else is unknown (refused).
    /// </summary>
    private static Rules.TotalsMethod TotalsOf(Guid? plugin) =>
        plugin == OperacjePrzeliczaniaDokumentu.OdPozycji_ID ? Rules.TotalsMethod.Lines
        : plugin == OperacjePrzeliczaniaDokumentu.WStawkach_ID ? Rules.TotalsMethod.PerRate
        : Rules.TotalsMethod.Unknown;

    /// <summary>The lines before, the expected-lines snapshot, and the issues of lines with anything taken.</summary>
    private static void Describe(ReceiptLinesDto result, IReadOnlyList<Rules.LineFacts> lines, IReadOnlyList<ReceiptLineOperation> operations,
        Uchwyt sfera, IReadOnlyCollection<string> grantedBranches, Facts facts)
    {
        var named = operations
            .Where(o => o?.LineId != null && Rules.OpOf(o) is Rules.Change or Rules.Remove)
            .GroupBy(o => o.LineId!.Value)
            .ToDictionary(g => g.Key, g => Rules.OpOf(g.First()));
        var intakes = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == facts.Id)
            .SelectMany(d => d.Pozycje)
            .Where(p => p.Przyjecie != null)
            .Select(p => new { p.Id, IntakeId = p.Przyjecie.Id })
            .ToList()
            .ToDictionary(p => p.Id, p => p.IntakeId);
        var issueDays = new List<DateTime>();
        DateTime? receiptDay = null;
        foreach (var line in lines)
        {
            var dto = LineDto(Rules.StateOf(line), named.TryGetValue(line.Id, out var op) ? op : null);
            dto.Taken = line.Taken;
            if (line.Issues > 0 && intakes.TryGetValue(line.Id, out var intakeId))
            {
                dto.Issues = ReceiptLinePrice.Issues(sfera, intakeId, grantedBranches);
                if (named.ContainsKey(line.Id))
                {
                    issueDays.AddRange(dto.Issues.Select(i => i.Date));
                    var day = ReceiptLinePrice.ReceiptDay(sfera, intakeId);
                    receiptDay = receiptDay == null || day < receiptDay ? day : receiptDay;
                }
            }

            if (line.Taken is decimal taken && taken > (dto.Issues?.Sum(i => i.Quantity) ?? 0m))
            {
                result.Warnings.Add($"Line {line.Id}: {Rules.Number(taken - (dto.Issues?.Sum(i => i.Quantity) ?? 0m))} of its delivery is " +
                                    "held by dispositions (reservations of this delivery), not issues; it counts as taken.");
            }

            result.LinesBefore.Add(dto);
            result.ExpectedLines.Add(new ReceiptLineSnapshotDto
            {
                LineId = line.Id,
                ProductSymbol = line.Symbol,
                Quantity = line.Quantity,
                PriceNet = line.PriceNet,
            });
        }

        if (ReceiptLinePriceRules.CostCorrectionRange(receiptDay, issueDays) is { } range)
        {
            result.CostCorrection = new CostCorrectionHintDto
            {
                Warehouse = facts.Warehouse,
                DateFrom = range.From,
                DateTo = range.To,
                Note = CostCorrectionNote,
            };
        }
    }

    private static ReceiptLineEditDto LineDto(Rules.LineState line, string? operation) => new()
    {
        LineId = line.Id,
        ProductSymbol = line.Symbol,
        Quantity = line.Quantity,
        Unit = line.Unit,
        Vat = line.Vat,
        PriceNet = line.PriceNet,
        ValueNet = line.ValueNet,
        ValueGross = line.ValueGross,
        Operation = operation,
    };

    private static string? OperationAfter(Rules.LineState line, Rules.Plan plan) =>
        line.Id is not int id ? Rules.Add : plan.Changes.Any(c => c.LineId == id) ? Rules.Change : null;

    private static string? OperationSaved(Rules.LineState line, IReadOnlyList<Rules.LineFacts> before, Rules.Plan plan) =>
        line.Id is int id && before.All(l => l.Id != id) ? Rules.Add : OperationAfter(line, plan);

    /// <summary>The product of a new line: by id, else by symbol (exactly one card).</summary>
    private static (Asortyment? Product, bool Ambiguous) FindProduct(Uchwyt sfera, Rules.PlannedAdd add)
    {
        var products = sfera.Asortymenty().Dane.Wszystkie();
        if (add.ProductId is int productId)
        {
            return (products.FirstOrDefault(a => a.Id == productId), false);
        }

        var symbol = add.ProductSymbol;
        var matches = products.Where(a => a.Symbol == symbol).Take(2).ToList();
        return matches.Count switch
        {
            1 => (matches[0], false),
            0 => (null, false),
            _ => (null, true),
        };
    }

    /// <summary>
    /// The card's unit a new line takes: its base unit when none was named, else the unit whose symbol or name matches
    /// (case ignored); null when the card has no such unit. With the card's unit symbols, for the message.
    /// </summary>
    private static (JednostkaMiaryAsortymentu? Unit, List<string> Units) FindUnit(Asortyment product, string? wanted)
    {
        var units = SdkMember.Read(() => product.JednostkiMiar.ToList(), new List<JednostkaMiaryAsortymentu>());
        var symbols = units.Select(u => SdkMember.Text(() => u.JednostkaMiary.Symbol) ?? "?").ToList();
        if (wanted == null)
        {
            return (SdkMember.Read<JednostkaMiaryAsortymentu?>(() => product.PodstawowaJednostkaMiaryAsortymentu, null), symbols);
        }

        var unit = units.FirstOrDefault(u =>
            string.Equals(SdkMember.Text(() => u.JednostkaMiary.Symbol), wanted, StringComparison.OrdinalIgnoreCase)
            || string.Equals(SdkMember.Text(() => u.JednostkaMiary.Nazwa), wanted, StringComparison.OrdinalIgnoreCase));
        return (unit, symbols);
    }

    private static Outcome Refused(string message, List<string> errors, ReceiptLinesDto result)
    {
        var refused = new Outcome { Status = Status.Refused, Message = message, Result = result };
        refused.Errors.AddRange(errors);
        return refused;
    }

    private sealed record Facts(
        int Id,
        DokumentPZ Entity,
        Rules.DocumentFacts Document,
        Rules.LinkCounts Counts,
        DateTime? IssueDate,
        DateTime? EntryDate,
        string? Warehouse,
        decimal Net,
        decimal Gross);

    private sealed record HeaderRead(Rules.HeaderState Header, decimal Net, decimal Gross, decimal AmountToPay);

    private sealed class StockTakenRow
    {
        public int LineId { get; set; }
        public int? LotId { get; set; }
        public int? ReceiptId { get; set; }
        public int Id { get; set; }
        public decimal Quantity { get; set; }
        public DateTime Date { get; set; }
        public string? Warehouse { get; set; }
        public decimal Cost { get; set; }
        public bool Issued { get; set; }
        public int? DocumentId { get; set; }
        public string? DocumentNumber { get; set; }
        public string? DocumentBranch { get; set; }
        public bool DocumentHasUnit { get; set; }
    }

    private sealed class CostRow
    {
        public int LineId { get; set; }
        public int Id { get; set; }
        public int Order { get; set; }
        public decimal Quantity { get; set; }
        public decimal Value { get; set; }
        public DateTime? Date { get; set; }
    }
}
