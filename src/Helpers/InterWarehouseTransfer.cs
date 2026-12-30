using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using Rules = NexoSferaApi.Helpers.InterWarehouseTransferRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Creates an inter-warehouse transfer (MM) in one step: the receipt (MMP) and the issue (MMW) it realizes, saved by one
/// <c>Zapisz()</c>, so the goods leave the source warehouse and reach the target one together, or nothing is saved.
/// </summary>
/// <remarks>
/// <para>
/// SDK 63.0.0.9652, <c>InsERT.Moria.Logistyka</c> IL (COD-5232): <c>PrzyjeciaMiedzymagazynowe().Utworz()</c> is
/// <c>Utworz(DaneDomyslne.PrzyjecieMiedzymagazynowe)</c> followed at once by <c>UtworzJakoPrzesuniecieJednokrokowe()</c>,
/// which marks the MMP one-step (<c>PrzesuniecieJednokrokowe</c>) and creates its MMW through a locator bound to the
/// MMP's own <c>UnitOfWork</c> (<c>KoordynatorMMP.UtworzMMWPowiazaneZMMP</c>). From then on every change on the MMP, header
/// or line, is copied to the MMW in that <c>UnitOfWork</c> (<c>EdytujPowiazanaMMW</c> → <c>ZaktualizujPowiazaneMMW</c>:
/// <c>Magazyn</c> → <c>MagazynDocelowy</c>, lines through <c>ZaktualizujPozycjeMMW</c>). The source warehouse is the
/// MMW's <c>Magazyn</c> (<c>WalidujMagazynWydan</c>). <c>Zapisz()</c> calls one <c>UnitOfWork.SaveChanges()</c> for every
/// participant, and a business object that does not own the <c>UnitOfWork</c> cannot save on its own.
/// </para>
/// <para>
/// Before the save the pair is checked against the request (warehouses, lines per product, notes, both dates of both
/// documents, the MMW present and the MMP one-step); after it both documents are read back from the database and checked
/// again. A difference before the save saves nothing; one after it is answered as saved but not as requested.
/// </para>
/// </remarks>
public static class InterWarehouseTransfer
{
    /// <summary>What happened, for the HTTP status.</summary>
    public enum Outcome
    {
        /// <summary>Saved and read back as requested (201).</summary>
        Created,

        /// <summary>The request, a line or Nexo's validation refused it; nothing saved (422).</summary>
        Refused,

        /// <summary>The pair Nexo built before the save is not the one requested; nothing saved (500).</summary>
        NotSaved,

        /// <summary>Saved, but the pair read back differs from the request, or could not be read (500).</summary>
        SavedWithDifferences,
    }

    public sealed class Result
    {
        public Outcome Outcome { get; init; }
        public string Message { get; init; } = string.Empty;
        public List<string> Errors { get; init; } = new();
        public InterWarehouseTransferDto? Data { get; init; }
        public bool Saved => Outcome is Outcome.Created or Outcome.SavedWithDifferences;
    }

    private const string NothingSaved = "nothing was saved";

    /// <summary>
    /// Creates and saves the transfer. <paramref name="requested"/>: the request's lines by exact product symbol;
    /// <paramref name="addLines"/> adds every request line to the MMP and returns those Nexo did not add. Runs on the SDK
    /// thread.
    /// </summary>
    public static Result Create(
        Uchwyt sfera,
        CreateWarehouseDocumentRequest request,
        RequestBranch.Resolution branch,
        IReadOnlyList<Rules.Line> requested,
        Func<IPrzyjecieMiedzymagazynowe, List<Rules.ItemFailure>> addLines,
        ILogger logger)
    {
        string sourceSymbol = request.WarehouseSymbol;
        string targetSymbol = request.TargetWarehouseSymbol!;
        var source = FindWarehouse(sfera, sourceSymbol);
        var target = FindWarehouse(sfera, targetSymbol);
        if (source == null || target == null)
        {
            return Refused($"Unknown warehouse; {NothingSaved}", UnknownWarehouses(sfera, sourceSymbol, targetSymbol));
        }

        // A named branch: the MMP is created in it (its warehouse is the target one) and made one-step here, as Utworz()
        // does; the MMW takes the MMP's branch when it is created. Utworz(konfiguracja, parametry) is not overridden by
        // PrzyjeciaMiedzymagazynowe (SDK 63 IL), so it should return an MMP without an MMW; the guard keeps
        // UtworzJakoPrzesuniecieJednokrokowe() from refusing one that already has it, and PairError still checks the pair.
        var inBranch = RequestBranch.Create(sfera, branch, targetSymbol, RequestBranch.Kind.InterWarehouseTransfer);
        if (inBranch.Refusal != null)
        {
            return Refused(inBranch.Refusal, new List<string> { inBranch.Refusal });
        }

        var receipt = inBranch.Document != null
            ? (IPrzyjecieMiedzymagazynowe)inBranch.Document
            : sfera.PrzyjeciaMiedzymagazynowe().Utworz();
        using (receipt)
        {
            if (inBranch.Document != null && receipt.Dane.DokumentMMW == null)
            {
                receipt.UtworzJakoPrzesuniecieJednokrokowe();
            }

            return Fill(sfera, receipt, request, branch, source, target, requested, addLines, logger);
        }
    }

    /// <summary>
    /// The refusals for warehouse symbols Nexo does not hold (exact symbols); empty when both exist. Runs on the SDK
    /// thread.
    /// </summary>
    public static List<string> UnknownWarehouses(Uchwyt sfera, string sourceSymbol, string targetSymbol)
    {
        var unknown = new List<string>();
        if (FindWarehouse(sfera, sourceSymbol) == null) unknown.Add(Rules.UnknownWarehouse("warehouseSymbol", sourceSymbol));
        if (FindWarehouse(sfera, targetSymbol) == null) unknown.Add(Rules.UnknownWarehouse("targetWarehouseSymbol", targetSymbol));
        return unknown;
    }

    private static Result Fill(
        Uchwyt sfera,
        IPrzyjecieMiedzymagazynowe receipt,
        CreateWarehouseDocumentRequest request,
        RequestBranch.Resolution branch,
        Magazyn source,
        Magazyn target,
        IReadOnlyList<Rules.Line> requested,
        Func<IPrzyjecieMiedzymagazynowe, List<Rules.ItemFailure>> addLines,
        ILogger logger)
    {
        DokumentMMP header = receipt.Dane;
        header.Magazyn = target;
        DokumentMMW? issue = header.DokumentMMW;
        if (issue == null)
        {
            return NotSaved(new List<string> { Rules.PairError(false, hasIssue: false)! });
        }

        issue.Magazyn = source;

        foreach (var (document, name) in new (object Document, string Name)[] { (header, "MMP"), (issue, "MMW") })
        {
            if (RequestBranch.Check(branch, document, RequestBranch.Kind.InterWarehouseTransfer, $"{name} before the number", logger) is { } refusal)
            {
                return Refused(refusal, new List<string> { refusal });
            }
        }

        // Both dates, on both documents, before the number, as WZ/PZ/RW/PW do. DataWprowadzenia is the date Nexo issues,
        // numbers and books the MM by (SDK 63 InsERT.Moria.ModelDanych.XML); DataWydaniaWystawienia is the date of an
        // outside original. KoordynatorMMP.UtworzMMWPowiazaneZMMP copies DataWprowadzenia to the MMW only when it creates
        // it (the run day here), and neither date is on its list of header changes it copies later
        // (CzyIstotnaModyfikacjaNaglowkow), so each document gets them here.
        if (request.IssueDate is { } issueDate)
        {
            SetDates(header, issueDate);
            SetDates(issue, issueDate);
        }

        // Given back on every way out that surely saved nothing; kept when Zapisz() threw (NumberReservation).
        using var reservation = new NumberReservation(() => ReservedNumberRelease.Release(receipt, "MM", logger));
        if (request.ReserveNumber)
        {
            receipt.ZarezerwujNumer();
            reservation.Reserved();
        }

        if (!string.IsNullOrEmpty(request.Notes))
        {
            header.Uwagi = request.Notes;
        }

        var failures = addLines(receipt);
        if (failures.Count > 0)
        {
            logger.LogWarning("MM refused: Nexo did not add {Count} line(s)", failures.Count);
            return Refused($"Nexo did not add {failures.Count} line(s); {NothingSaved}", Rules.ItemErrors(failures));
        }

        // The pair Nexo built, before the save: the MMW present, one-step, from the source to the target, with the
        // requested lines and notes on both documents.
        var before = new List<string>();
        if (Rules.PairError(header.PrzesuniecieJednokrokowe, header.DokumentMMW != null) is { } pairError)
        {
            before.Add(pairError);
        }

        before.AddRange(Rules.WarehouseDifferences(source.Symbol, target.Symbol,
            SdkMember.Text(() => issue.Magazyn.Symbol), SdkMember.Text(() => issue.MagazynDocelowy.Symbol),
            SdkMember.Text(() => header.Magazyn.Symbol)));
        before.AddRange(Rules.LineDifferences(requested, Lines(header), "requested", "MMP"));
        before.AddRange(Rules.LineDifferences(requested, Lines(issue), "requested", "MMW"));
        AddNotesDifference(before, request.Notes, header.Uwagi, "MMP");
        AddNotesDifference(before, request.Notes, issue.Uwagi, "MMW");
        before.AddRange(DateDifferences(request.IssueDate, header, "MMP"));
        before.AddRange(DateDifferences(request.IssueDate, issue, "MMW"));
        if (before.Count > 0)
        {
            logger.LogError("MM not saved, the pair differs from the request: {Differences}", string.Join("; ", before));
            return NotSaved(before);
        }

        foreach (var (document, name) in new (object Document, string Name)[] { (header, "MMP"), (issue, "MMW") })
        {
            if (RequestBranch.Check(branch, document, RequestBranch.Kind.InterWarehouseTransfer, $"{name} before Zapisz()", logger) is { } refusal)
            {
                return Refused(refusal, new List<string> { refusal });
            }
        }

        var nexoMessages = SdkErrors.Notes(receipt);
        reservation.SaveAttempted();
        if (!receipt.Zapisz())
        {
            reservation.NotSaved();
            var errors = SdkErrors.Of(receipt);
            logger.LogWarning("MM refused by Nexo: {Errors}", string.Join("; ", errors));
            return Refused($"Nexo refused the MM; {NothingSaved}", errors.Count > 0
                ? errors
                : new List<string> { "Nexo says the MM cannot be saved without naming a reason." });
        }

        reservation.Saved();
        int receiptId = header.Id;
        int? issueId = SdkMember.Read<int?>(() => header.DokumentMMW.Id, null);
        logger.LogInformation("Saved MM: MMP {ReceiptId}, MMW {IssueId}", receiptId, issueId);
        try
        {
            return ReadBack(sfera, receiptId, issueId, request, source.Symbol, target.Symbol, requested, nexoMessages);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "MM saved (MMP {ReceiptId}, MMW {IssueId}) but could not be read back", receiptId, issueId);
            return new Result
            {
                Outcome = Outcome.SavedWithDifferences,
                Message = $"MM saved (MMP id {receiptId}, MMW id {issueId?.ToString() ?? "unknown"}) but not read back; "
                    + "read both documents before anything else",
                Errors = new List<string> { "The saved documents could not be read back; the bridge log has the details." },
            };
        }
    }

    /// <summary>Both documents as the database holds them after the save, compared with the request.</summary>
    private static Result ReadBack(
        Uchwyt sfera,
        int receiptId,
        int? issueId,
        CreateWarehouseDocumentRequest request,
        string source,
        string target,
        IReadOnlyList<Rules.Line> requested,
        List<string> nexoMessages)
    {
        var pair = sfera.PrzyjeciaMiedzymagazynowe().Dane.Wszystkie()
            .Where(d => d.Id == receiptId)
            .Select(d => new { d.PrzesuniecieJednokrokowe, IssueId = (int?)d.DokumentMMW.Id })
            .FirstOrDefault();
        int? savedIssueId = pair?.IssueId ?? issueId;
        var ids = savedIssueId.HasValue ? new[] { receiptId, savedIssueId.Value } : new[] { receiptId };
        var documents = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => ids.Contains(d.Id))
            .Select(d => new
            {
                d.Id,
                Number = d.NumerWewnetrzny.PelnaSygnatura,
                d.Symbol,
                Warehouse = d.Magazyn.Symbol,
                Branch = d.MiejsceWprowadzenia.Symbol,
                EntryDate = (DateTime?)d.DataWprowadzenia,
                IssueDate = (DateTime?)d.DataWydaniaWystawienia,
                d.Uwagi,
            })
            .ToList();
        var lines = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => ids.Contains(d.Id))
            .SelectMany(d => d.Pozycje.Select(p => new { DocumentId = d.Id, Symbol = p.AsortymentAktualny.Symbol, p.Ilosc }))
            .ToList();
        string? issueTarget = savedIssueId.HasValue
            ? sfera.WydaniaMiedzymagazynowe().Dane.Wszystkie()
                .Where(d => d.Id == savedIssueId.Value)
                .Select(d => d.MagazynDocelowy.Symbol)
                .FirstOrDefault()
            : null;

        InterWarehouseDocumentDto? Describe(int? id, string? targetWarehouse)
        {
            var row = id == null ? null : documents.FirstOrDefault(d => d.Id == id);
            return row == null
                ? null
                : new InterWarehouseDocumentDto
                {
                    Id = row.Id,
                    Number = row.Number,
                    Symbol = row.Symbol,
                    WarehouseSymbol = row.Warehouse,
                    TargetWarehouseSymbol = targetWarehouse,
                    BranchSymbol = row.Branch,
                    EntryDate = row.EntryDate,
                    IssueDate = row.IssueDate,
                    Notes = row.Uwagi,
                    Lines = ToDto(lines.Where(l => l.DocumentId == row.Id).Select(l => new Rules.Line(l.Symbol ?? string.Empty, l.Ilosc))),
                };
        }

        var receipt = Describe(receiptId, null);
        var issue = Describe(savedIssueId, issueTarget);
        var data = new InterWarehouseTransferDto
        {
            Receipt = receipt,
            Issue = issue,
            OneStep = pair?.PrzesuniecieJednokrokowe == true,
            WarehouseSymbol = issue?.WarehouseSymbol,
            TargetWarehouseSymbol = receipt?.WarehouseSymbol,
            EntryDate = receipt?.EntryDate,
            IssueDate = receipt?.IssueDate,
            Notes = receipt?.Notes,
            RequestedLines = ToDto(requested),
            NexoMessages = nexoMessages,
        };

        var differences = new List<string>();
        if (receipt == null)
        {
            differences.Add($"MMP {receiptId} is not in the database after the save.");
        }

        if (Rules.PairError(data.OneStep, issue != null) is { } pairError)
        {
            differences.Add(pairError);
        }

        differences.AddRange(Rules.WarehouseDifferences(source, target, issue?.WarehouseSymbol, issueTarget, receipt?.WarehouseSymbol));
        differences.AddRange(Rules.LineDifferences(requested, FromDto(receipt), "requested", "MMP"));
        differences.AddRange(Rules.LineDifferences(requested, FromDto(issue), "requested", "MMW"));
        AddNotesDifference(differences, request.Notes, receipt?.Notes, "MMP");
        AddNotesDifference(differences, request.Notes, issue?.Notes, "MMW");
        differences.AddRange(Rules.DateDifferences(request.IssueDate, receipt?.EntryDate, receipt?.IssueDate, "MMP"));
        differences.AddRange(Rules.DateDifferences(request.IssueDate, issue?.EntryDate, issue?.IssueDate, "MMW"));

        data.Differences = differences;

        string numbers = $"{receipt?.Number ?? $"MMP id {receiptId}"} and {issue?.Number ?? "no MMW"}";
        return differences.Count == 0
            ? new Result { Outcome = Outcome.Created, Message = $"MM created: {numbers}", Data = data }
            : new Result
            {
                Outcome = Outcome.SavedWithDifferences,
                Message = $"MM saved, but not as requested: {numbers}; stop and read both documents before anything else",
                Errors = differences,
                Data = data,
            };
    }

    /// <summary>The warehouse with exactly this symbol, or null.</summary>
    private static Magazyn? FindWarehouse(Uchwyt sfera, string symbol) =>
        sfera.Magazyny().Dane.Wszystkie()
            .Where(m => m.Symbol == symbol)
            .AsEnumerable()
            .FirstOrDefault(m => string.Equals(m.Symbol, symbol, StringComparison.Ordinal));

    /// <summary>
    /// Puts the requested day in both dates of the document. A date already on that day keeps its time (the default is
    /// the moment of creation), so a request for the run day changes nothing.
    /// </summary>
    private static void SetDates(Dokument document, DateTime issueDate)
    {
        if (SdkMember.Read<DateTime?>(() => document.DataWprowadzenia, null)?.Date != issueDate.Date)
        {
            document.DataWprowadzenia = issueDate;
        }

        if (SdkMember.Read<DateTime?>(() => document.DataWydaniaWystawienia, null)?.Date != issueDate.Date)
        {
            document.DataWydaniaWystawienia = issueDate;
        }
    }

    /// <summary>Both dates of a document Nexo holds in memory, against the requested day.</summary>
    private static List<string> DateDifferences(DateTime? requested, Dokument document, string name) =>
        Rules.DateDifferences(
            requested,
            SdkMember.Read<DateTime?>(() => document.DataWprowadzenia, null),
            SdkMember.Read<DateTime?>(() => document.DataWydaniaWystawienia, null),
            name);

    private static List<Rules.Line> Lines(Dokument document) => document.Pozycje
        .Select(p => new Rules.Line(SdkMember.Text(() => p.AsortymentAktualny.Symbol) ?? string.Empty, p.Ilosc))
        .ToList();

    private static void AddNotesDifference(List<string> differences, string? requested, string? saved, string document)
    {
        if (Rules.NotesDifference(requested, saved, document) is { } difference)
        {
            differences.Add(difference);
        }
    }

    private static List<InterWarehouseTransferLineDto> ToDto(IEnumerable<Rules.Line> lines) => lines
        .GroupBy(l => l.Symbol, StringComparer.Ordinal)
        .OrderBy(g => g.Key, StringComparer.Ordinal)
        .Select(g => new InterWarehouseTransferLineDto { ProductSymbol = g.Key, Quantity = g.Sum(l => l.Quantity) })
        .ToList();

    private static IEnumerable<Rules.Line> FromDto(InterWarehouseDocumentDto? document) =>
        document?.Lines.Select(l => new Rules.Line(l.ProductSymbol, l.Quantity)) ?? Enumerable.Empty<Rules.Line>();

    private static Result Refused(string message, List<string> errors) =>
        new() { Outcome = Outcome.Refused, Message = message, Errors = errors };

    private static Result NotSaved(List<string> differences) => new()
    {
        Outcome = Outcome.NotSaved,
        Message = $"Nexo would not save the MM as requested; {NothingSaved}",
        Errors = differences,
    };
}
