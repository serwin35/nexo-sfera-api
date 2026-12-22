using InsERT.Moria.Dokumenty.Logistyka;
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
/// Order: the document and its branch (404), its type, its facts in SQL (cancelled, currency, calculation, booking,
/// corrections, links, payments, period lock), <c>expectedNumber</c> (409), the lines in SQL with what was taken from each
/// line's delivery, <c>expectedLines</c> (409), the plan (<see cref="Rules.MakePlan"/>: a line with anything taken keeps its
/// price, cannot be removed and cannot go below what was taken), the products of new lines, free stock and quantity
/// reservations for what goes out; then the copy is opened, its lines must be the ones read, Nexo's own not-issued figure
/// is taken into account, the operations are applied, Nexo recalculates, and its copy must hold exactly the plan with the
/// header unchanged before <c>MoznaZapisac</c>. <c>validateOnly</c> stops there. After <c>Zapisz()</c> the lines, totals
/// and header are read back in SQL.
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
    /// <paramref name="id"/>.
    /// </summary>
    public static Outcome Change(Uchwyt sfera, int id, ReceiptLinesRequest request, IReadOnlyCollection<string> grantedBranches, ILogger logger)
    {
        var result = new ReceiptLinesDto { Id = id, ValidateOnly = request.ValidateOnly, Saved = false };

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
        checks.AddRange(PurchaseCorrectionRules.CheckLock(name, PeriodLock.Read(sfera, facts.Entity), facts.IssueDate, facts.EntryDate, corrected: true));

        var lines = ReadLines(sfera, id, logger);
        if (lines == null)
        {
            checks.Add($"The lines of {name}, or what was taken from their deliveries, could not be read; nothing was opened.");
            return Refused($"{name} cannot be changed; nothing was opened", checks, result);
        }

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
                adds.Add(add with { ProductId = product.Id, ProductSymbol = product.Symbol, Unit = productFacts!.Unit });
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
            return Apply(sfera, document, request, facts, lines, plan, products, result, name, logger);
        }
    }

    private static Outcome Apply(
        Uchwyt sfera,
        IPrzyjecieZewnetrzne document,
        ReceiptLinesRequest request,
        Facts facts,
        IReadOnlyList<Rules.LineFacts> lines,
        Rules.Plan plan,
        IReadOnlyDictionary<int, (Asortyment Product, JednostkaMiaryAsortymentu Unit)> products,
        ReceiptLinesDto result,
        string name,
        ILogger logger)
    {
        var header = document.Dane;

        // The copy must hold the lines the plan was made against: a change between the SQL read and the opening refuses.
        var copyErrors = CopyErrors(header, lines, name, logger);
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
        applyErrors.AddRange(Rules.CheckResult(plan, lines, after));
        applyErrors.AddRange(Rules.HeaderErrors(headerBefore, Header(header)));
        if (Rules.TotalError(result.TotalNetAfter.Value, after) is { } totalError)
        {
            applyErrors.Add(totalError);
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
        try
        {
            saved = document.Zapisz();
        }
        catch (Exception ex)
        {
            // Not retried: a write whose outcome is unknown.
            result.Saved = null;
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
            var reasons = SdkErrors.Of(document);
            if (reasons.Count == 0)
            {
                reasons.Add("Nexo refused the save without naming a reason.");
            }

            return Refused($"Nexo refused to save {name}; nothing was saved", reasons, result);
        }

        result.Saved = true;
        return ReadBack(sfera, facts, lines, after, result.TotalNetAfter.Value, result.TotalGrossAfter.Value, headerBefore, plan, result, name, logger);
    }

    /// <summary>
    /// Reads the saved receipt back in SQL (a projection, not the cached entities) against what was checked on the copy.
    /// Anything that fails here still answers that the receipt was saved.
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
        ReceiptLinesDto result,
        string name,
        ILogger logger)
    {
        var errors = new List<string>();
        try
        {
            var saved = sfera.Dokumenty().Dane.Wszystkie()
                .Where(d => d.Id == facts.Id)
                .SelectMany(d => d.Pozycje)
                .Select(p => new
                {
                    p.Id,
                    Symbol = p.AsortymentAktualny == null ? null : p.AsortymentAktualny.Symbol,
                    p.Ilosc,
                    Unit = p.JednostkaMiaryAs == null ? null : p.JednostkaMiaryAs.JednostkaMiary.Symbol,
                    Vat = p.StawkaVat == null ? null : p.StawkaVat.Symbol,
                    Price = (decimal?)p.Cena.NettoPrzedRabatem,
                    ValueNet = (decimal?)p.Wartosc.NettoPoRabacie,
                    ValueGross = (decimal?)p.Wartosc.BruttoPoRabacie,
                })
                .ToList()
                .Select(p => new Rules.LineState(p.Id, p.Symbol, p.Ilosc, p.Unit, p.Vat, p.Price ?? 0m, p.ValueNet ?? 0m, p.ValueGross ?? 0m))
                .OrderBy(l => l.Id)
                .ToList();
            var totals = ReadHeader(sfera, facts.Id);
            result.LinesAfter = saved.Select(l => LineDto(l, OperationSaved(l, before, plan))).ToList();
            result.TotalNetAfter = totals?.Net;
            result.TotalGrossAfter = totals?.Gross;
            if (totals == null)
            {
                errors.Add($"The saved header of {name} could not be read back.");
            }
            else
            {
                errors.AddRange(Rules.CheckSaved(planned, plannedNet, plannedGross, saved, totals.Net, totals.Gross, before.Select(l => l.Id).ToList()));
                errors.AddRange(Rules.HeaderErrors(headerBefore, totals.Header).Select(e => "saved: " + e));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            errors.Add($"{name} could not be read back: " + ServerError.Logged(logger, ex, $"{Tag} Reading back receipt {facts.Id}"));
        }

        if (errors.Count > 0)
        {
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

    /// <summary>
    /// The receipt's facts in SQL, its links (<see cref="DocumentPartyWriter.ReadLinks"/>, purchase invoices recognised by
    /// type) and the entity to open. Null when the receipt cannot be read.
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
                BookingStatus = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusKsiegowy,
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

        int? payments = null;
        int? settlements = null;
        try
        {
            var money = sfera.Dokumenty().Dane.Wszystkie()
                .Where(d => d.Id == id)
                .Select(d => new
                {
                    Payments = d.PlatnosciDokumentow.Count(),
                    Settlements = (d.Rozrachunek == null ? 0 : 1) + d.PlatnosciDokumentow.Count(p => p.Rozrachunek != null),
                })
                .FirstOrDefault();
            payments = money?.Payments;
            settlements = money?.Settlements;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Unreadable: CheckDocument refuses.
        }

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
            links,
            payments,
            settlements);
        return new Facts(id, entity, document, header.Header.IssueDate, header.Header.EntryDate, header.Header.Warehouse, header.Net, header.Gross);
    }

    /// <summary>The receipt's header fields and totals in SQL; null when it cannot be read.</summary>
    private static HeaderRead? ReadHeader(Uchwyt sfera, int id)
    {
        var row = sfera.Dokumenty().Dane.Wszystkie()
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
                Net = (decimal?)d.Wartosc.NettoPoRabacie,
                Gross = (decimal?)d.Wartosc.BruttoPoRabacie,
            })
            .FirstOrDefault();
        return row == null
            ? null
            : new HeaderRead(
                new Rules.HeaderState(row.Number, row.DataWydaniaWystawienia, row.DataWprowadzenia, row.Warehouse,
                    row.StatusDokumentuId, row.PodmiotId, row.Currency),
                row.Net ?? 0m,
                row.Gross ?? 0m);
    }

    /// <summary>
    /// The documents linked with the receipt (<see cref="DocumentPartyWriter.ReadLinks"/>), each with how it bears on the
    /// lines and whether the key may see it. Null when they cannot be read.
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
            var ids = links.Documents.Select(l => l.Id).Distinct().ToList();
            var documents = sfera.Dokumenty().Dane.Wszystkie();
            var invoices = documents.OfType<DokumentDZ>().Where(d => ids.Contains(d.Id)).Select(d => d.Id).ToList()
                .Concat(documents.OfType<DokumentKDZ>().Where(d => ids.Contains(d.Id)).Select(d => d.Id).ToList())
                .ToHashSet();
            var units = documents
                .Where(d => ids.Contains(d.Id))
                .Select(d => new { d.Id, HasUnit = d.MiejsceWprowadzeniaId != null, Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol })
                .ToList()
                .ToDictionary(d => d.Id, d => DocumentUnit.Of(d.HasUnit, d.Branch));
            return links.Documents
                .Select(l => new Rules.Linked(l.Id, l.Symbol, l.Number, l.Relation, KindOf(l.Relation, invoices.Contains(l.Id)),
                    units.TryGetValue(l.Id, out var unit) && DocumentReadScope.Readable(grantedBranches, unit)))
                .ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// How a linked document bears on the receipt's lines: a purchase invoice or its correction (<c>DokumentDZ</c>,
    /// <c>DokumentKDZ</c>) in any relation; otherwise by the relation.
    /// </summary>
    private static Rules.LinkKind KindOf(string relation, bool purchaseInvoice) =>
        purchaseInvoice
            ? Rules.LinkKind.Invoice
            : relation switch
            {
                DocumentLinks.Realizes or DocumentLinks.RealizedBy => Rules.LinkKind.Realization,
                DocumentPartyRules.Automatic or DocumentPartyRules.AutomaticOf => Rules.LinkKind.Automatic,
                DocumentPartyRules.AddsCostTo => Rules.LinkKind.CostLine,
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
    /// Products whose stock the plan takes out (lines lowered or removed, base unit, stock-kept products only) against
    /// free stock on the receipt's day and now and quantity reservations now. Lines of the receipt are in its warehouse.
    /// </summary>
    private static List<string> StockErrors(Uchwyt sfera, Facts facts, IReadOnlyList<Rules.LineFacts> lines, Rules.Plan plan, ILogger logger)
    {
        var byId = lines.ToDictionary(l => l.Id);
        var takenOut = new Dictionary<int, decimal>();
        void TakeOut(Rules.LineFacts line, decimal quantity)
        {
            if (line.ProductId is int product && quantity > 0m)
            {
                takenOut[product] = (takenOut.TryGetValue(product, out var sum) ? sum : 0m) + quantity;
            }
        }

        foreach (var change in plan.Changes.Where(c => c.QuantityChanges))
        {
            var line = byId[change.LineId];
            TakeOut(line, line.BaseQuantity - Rules.BaseQuantity(line, change.Quantity));
        }

        foreach (var removed in plan.Removed)
        {
            TakeOut(byId[removed], byId[removed].BaseQuantity);
        }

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
                SdkMember.Read(() => p.Wartosc.BruttoPoRabacie, 0m)))
            .ToList();
    }

    private static Rules.HeaderState Header(DokumentPZ header) => new(
        SdkMember.Text(() => header.NumerWewnetrzny.PelnaSygnatura),
        SdkMember.Read<DateTime?>(() => header.DataWydaniaWystawienia, null),
        SdkMember.Read<DateTime?>(() => header.DataWprowadzenia, null),
        SdkMember.Text(() => header.Magazyn.Symbol),
        SdkMember.Read<int?>(() => header.StatusDokumentuId, null),
        SdkMember.Read<int?>(() => header.PodmiotId, null),
        SdkMember.Text(() => header.Waluta.Symbol));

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
        DateTime? IssueDate,
        DateTime? EntryDate,
        string? Warehouse,
        decimal Net,
        decimal Gross);

    private sealed record HeaderRead(Rules.HeaderState Header, decimal Net, decimal Gross);
}
