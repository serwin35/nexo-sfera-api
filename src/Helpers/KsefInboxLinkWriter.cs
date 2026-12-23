using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using InsERT.Mox.ObiektyBiznesowe;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using Rules = NexoSferaApi.Helpers.KsefInboxLinkRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Links one e-invoice received from KSeF (the buffer's <c>DokumentElektroniczny</c>) to the FZ or KFZ that already holds
/// it, the way Subiekt's "Powiąż ręcznie" does: Nexo's own link on the document's business object, Nexo's validation and
/// one <c>Zapisz()</c>, then the read-back in SQL.
/// </summary>
/// <remarks>
/// <para>
/// Members, SDK 63.0.0.9652 (IL): <c>DokumentyZakupu()</c> / <c>KorektyDokumentowZakupu()</c> → <c>Znajdz(entity)</c> →
/// <c>IDokumentZakupu</c> / <c>IKorektaDokumentuZakupu</c>, each with <c>ObslugaImportuEFaktur</c> →
/// <c>IDokumentImportowanyEFaktury.Powiaz(DokumentElektroniczny dokumentElektroniczny, out string komunikat) : bool</c>
/// ("Dodaje ręczne powiązanie z e-Fakturą"). <c>DokumentZakupuBO.Powiaz</c> and <c>KorektaDokumentuZakupuBO.Powiaz</c> run
/// <c>KoordynatorImportuEFaktur.PowiazRecznie(UnitOfWork, …, Dane, dokumentElektroniczny)</c> inside the document's unit
/// of work: it enlists the e-invoice's business object in it, sets its status to "processed by hand" (4) when it was
/// "to process in Subiekt" (2), clears the document's typed KSeF number, gives it the KSeF invoice form, sets
/// <c>Dokument.ReczniePowiazanyDokumentElektroniczny</c>, and validates the amount to pay, the buyer's NIP and the VAT
/// table against the e-invoice. Exceptions are not caught there (a licence without the KSeF subscription, a status Nexo
/// does not link); the bridge refuses with them. One <c>Zapisz()</c> saves the document and the e-invoice together
/// (<c>UnitOfWork.SaveChanges()</c>), as Subiekt's <c>MenedzerImportuEFakturUI.PowiazRecznie</c> does.
/// <c>DokumentyElektroniczne().PobierzDane(entity)</c> → <c>IDaneEFaktury</c> gives the e-invoice's total (P_15) and
/// currency from its XML.
/// </para>
/// <para>Must run on the SDK thread.</para>
/// </remarks>
public static class KsefInboxLinkWriter
{
    public enum Status
    {
        Ok,
        NotFound,
        Refused,
        NotAsExpected,

        /// <summary><c>Zapisz()</c> threw: the outcome is unknown to the bridge (500).</summary>
        SaveFailed,

        /// <summary>Saved, but the read-back does not find the link as planned, or could not read it (500).</summary>
        NotKept,
    }

    /// <summary>Result of <see cref="Link"/>.</summary>
    public sealed class Outcome
    {
        public Status Status { get; init; }
        public string Message { get; init; } = string.Empty;
        public List<string> Errors { get; } = new();
        public KsefInboxLinkDto? Result { get; init; }
    }

    /// <summary>
    /// <c>saved</c> as the response states it: true once <c>Zapisz()</c> succeeded (also when the read-back finds the link
    /// not kept), false when nothing was saved, null (absent) when <c>Zapisz()</c> threw and the outcome is unknown.
    /// </summary>
    public static bool? SavedOf(Outcome outcome) =>
        outcome.Status == Status.SaveFailed ? null : outcome.Result?.Saved ?? false;

    public static Outcome Link(
        Uchwyt sfera,
        int eInvoiceId,
        KsefInboxLinkRequest request,
        IReadOnlyCollection<string> grantedBranches,
        ILogger logger)
    {
        var mode = Rules.ModeOf(request);
        var documentId = request.DocumentId!.Value;
        var result = new KsefInboxLinkDto { Mode = Rules.ModeName(mode) };

        var document = ReadDocument(sfera, documentId);
        if (document == null || !Visible(grantedBranches, document.Branch))
        {
            return new Outcome { Status = Status.NotFound, Message = RequestBranch.NotAccessible("documentId", documentId) };
        }

        result.Document = DocumentDto(document);
        var read = ReadEInvoice(sfera, eInvoiceId, result.Warnings, logger);
        var eInvoice = read != null && Visible(grantedBranches, read.Branch) ? read : null;
        if (eInvoice != null)
        {
            result.EInvoice = EInvoiceDto(eInvoice);
        }
        else
        {
            result.Warnings.Clear();
        }

        var name = Rules.DocumentName(document);
        var conflicts = Rules.Conflicts(request, eInvoice, document);
        if (conflicts.Count > 0)
        {
            return Answer(Status.NotAsExpected, $"e-invoice {eInvoiceId} or {name} is not as expected; nothing was changed", result, conflicts);
        }

        if (eInvoice != null && Rules.IsAlreadyLinked(eInvoice, document))
        {
            result.AlreadyLinked = true;
            return Answer(Status.Ok, $"e-invoice {eInvoiceId} already names {name}; nothing was changed", result);
        }

        result.Refusals.AddRange(Rules.Refusals(eInvoiceId, eInvoice, document));
        if (result.Refusals.Count > 0)
        {
            return Answer(Status.Refused, $"e-invoice {eInvoiceId} was not linked to {name}; nothing was saved", result, result.Refusals);
        }

        result.Warnings.AddRange(Rules.Warnings(eInvoice!, document));
        if (mode == Rules.Mode.DryRun)
        {
            return Answer(Status.Ok,
                $"Dry run: e-invoice {eInvoiceId} passes every check for {name}; nothing was opened or saved " +
                "(validateOnly lets Nexo check the link, apply saves it)", result);
        }

        return LinkWithNexo(sfera, eInvoice!, document, mode, result, logger);
    }

    private static Outcome LinkWithNexo(
        Uchwyt sfera,
        Rules.EInvoiceFacts eInvoice,
        Rules.DocumentFacts document,
        Rules.Mode mode,
        KsefInboxLinkDto result,
        ILogger logger)
    {
        var name = Rules.DocumentName(document);
        var entity = sfera.DokumentyElektroniczne().Dane.Wszystkie().FirstOrDefault(e => e.Id == eInvoice.Id);
        if (entity == null)
        {
            return Refuse(result, $"e-invoice {eInvoice.Id} was not linked to {name}; nothing was saved",
                $"e-invoice {eInvoice.Id}: no longer in the KSeF buffer.");
        }

        // Nexo decides from the entity it is given (its status, its link); the bridge's shared context may hold an older copy.
        if (entity.StatusPrzetworzenia != eInvoice.ProcessingStatus || entity.DokumentPowiazanyId != eInvoice.LinkedDocumentId)
        {
            return Refuse(result, $"e-invoice {eInvoice.Id} was not linked to {name}; nothing was saved",
                $"e-invoice {eInvoice.Id}: the bridge's copy (status {Rules.StatusName(entity.StatusPrzetworzenia)}, document " +
                $"{entity.DokumentPowiazanyId?.ToString() ?? "(none)"}) differs from the database (status " +
                $"{Rules.StatusName(eInvoice.ProcessingStatus)}, document {eInvoice.LinkedDocumentId?.ToString() ?? "(none)"}); " +
                "try again after the bridge reconnects to Nexo.");
        }

        Opened? opened;
        try
        {
            opened = Open(sfera, document);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Znajdz locks the document; another user editing it, or Nexo's own edit rules, refuse here.
            logger.LogWarning(ex, "[KsefInboxLink] Nexo did not open document {Id} for editing", document.Id);
            return Refuse(result, $"{name} was not changed", $"{name}: Nexo did not open it for editing: " +
                SdkRejection.Text(ex, logger, $"[KsefInboxLink] Opening document {document.Id} for editing"));
        }

        if (opened == null)
        {
            return Refuse(result, $"{name} was not changed", $"{name}: Nexo does not open it as an FZ or KFZ.");
        }

        try
        {
            var answer = Apply(opened, entity, eInvoice, document, mode, result, logger);
            if (answer != null)
            {
                return answer;
            }
        }
        finally
        {
            Discard(opened, document.Id, logger);
        }

        return Saved(sfera, eInvoice, document, result, logger);
    }

    /// <summary>Nexo links in the document's unit of work and validates; saves unless validate only. Null: saved.</summary>
    private static Outcome? Apply(
        Opened opened,
        DokumentElektroniczny entity,
        Rules.EInvoiceFacts eInvoice,
        Rules.DocumentFacts document,
        Rules.Mode mode,
        KsefInboxLinkDto result,
        ILogger logger)
    {
        var name = Rules.DocumentName(document);
        var refused = $"e-invoice {eInvoice.Id} was not linked to {name}; nothing was saved";
        bool linked;
        string? message;
        try
        {
            linked = opened.Link.Powiaz(entity, out message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "[KsefInboxLink] Nexo refused to link e-invoice {EInvoiceId} to document {Id}", eInvoice.Id, document.Id);
            return Refuse(result, refused, "Nexo refused to link it: " +
                SdkRejection.Text(ex, logger, $"[KsefInboxLink] Linking e-invoice {eInvoice.Id} to document {document.Id}"));
        }

        result.NexoMessage = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
        if (!linked)
        {
            var reasons = new List<string> { $"Nexo did not link it: {result.NexoMessage ?? "no reason given"}." };
            reasons.AddRange(SdkErrors.Of(opened.BusinessObject));
            return Refuse(result, refused, reasons.ToArray());
        }

        var canSave = SdkMember.Read<bool?>(() => opened.BusinessObject.MoznaZapisac, null);
        if (canSave == null)
        {
            var reasons = new List<string>
            {
                $"{name}: Nexo's MoznaZapisac could not be read, so it is not known whether Nexo accepts the link.",
            };
            reasons.AddRange(SdkErrors.Of(opened.BusinessObject));
            return Refuse(result, refused, reasons.ToArray());
        }

        if (canSave == false)
        {
            var reasons = SdkErrors.Of(opened.BusinessObject);
            return Refuse(result, refused, reasons.Count > 0 ? reasons.ToArray() : new[] { $"{name}: Nexo says it cannot be saved without naming a reason." });
        }

        result.NexoMessages.AddRange(SdkErrors.Notes(opened.BusinessObject));
        if (mode == Rules.Mode.ValidateOnly)
        {
            return Answer(Status.Ok, $"Validate only: Nexo links e-invoice {eInvoice.Id} to {name}; nothing was saved", result);
        }

        logger.LogWarning(
            "[KsefInboxLink] Linking e-invoice {EInvoiceId} ({KsefNumber}, {Number}) to {Symbol} {DocumentNumber} (id {DocumentId}); status {Status}",
            eInvoice.Id, eInvoice.KsefNumber, eInvoice.Number, document.Symbol, document.Number, document.Id,
            Rules.StatusName(eInvoice.ProcessingStatus));
        bool saved;
        try
        {
            saved = opened.BusinessObject.Zapisz();
        }
        catch (Exception ex)
        {
            // Not retried: a fiscal write whose outcome is unknown.
            logger.LogError(ex, "[KsefInboxLink] Zapisz() threw linking e-invoice {EInvoiceId} to document {Id}", eInvoice.Id, document.Id);
            result.Saved = null;
            return Answer(Status.SaveFailed,
                $"Saving {name} failed; read GET /api/ksef/inbox and GET /api/documents/{document.Id} before trying again",
                result, new List<string> { "Zapisz() threw; the details are in the bridge log." });
        }

        if (!saved)
        {
            var reasons = SdkErrors.Of(opened.BusinessObject);
            if (reasons.Count == 0) reasons.Add("Nexo refused the save without naming a reason.");
            return Refuse(result, $"Nexo refused to save {name}; nothing was saved", reasons.ToArray());
        }

        return null;
    }

    /// <summary>Reads the e-invoice and the document back in SQL. Anything that fails here still answers that it was saved.</summary>
    private static Outcome Saved(
        Uchwyt sfera,
        Rules.EInvoiceFacts eInvoice,
        Rules.DocumentFacts document,
        KsefInboxLinkDto result,
        ILogger logger)
    {
        var name = Rules.DocumentName(document);
        result.Saved = true;
        Rules.ReadBack? after;
        try
        {
            after = ReadBack(sfera, eInvoice.Id, document);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "[KsefInboxLink] Reading back e-invoice {EInvoiceId} and document {Id} failed", eInvoice.Id, document.Id);
            after = null;
        }

        if (after == null)
        {
            result.NotKept.Add("The e-invoice and the document could not be read back after the save.");
            return Answer(Status.NotKept, $"{name} was saved, but the link could not be read back; check it in Subiekt", result, result.NotKept);
        }

        result.EInvoice!.StatusAfter = Rules.StatusName(after.ProcessingStatus);
        result.Document!.ManualEInvoiceIdAfter = after.ManualEInvoiceId;
        result.Document.InvoiceFormAfter = after.InvoiceForm;
        result.NotKept.AddRange(Rules.NotKept(eInvoice, document, after));
        if (result.NotKept.Count > 0)
        {
            logger.LogError("[KsefInboxLink] e-invoice {EInvoiceId} linked to document {Id}, but not kept: {NotKept}",
                eInvoice.Id, document.Id, string.Join(" | ", result.NotKept));
            return Answer(Status.NotKept, $"{name} was saved, but the link is not as planned; check it in Subiekt", result, result.NotKept);
        }

        result.Applied = true;
        logger.LogWarning("[KsefInboxLink] Linked e-invoice {EInvoiceId} ({KsefNumber}) to {Symbol} {DocumentNumber} (id {DocumentId}); status {Status}",
            eInvoice.Id, eInvoice.KsefNumber, document.Symbol, document.Number, document.Id, result.EInvoice.StatusAfter);
        return Answer(Status.Ok, $"e-invoice {eInvoice.Id} linked to {name}", result);
    }

    private static Opened? Open(Uchwyt sfera, Rules.DocumentFacts document)
    {
        if (document.IsPurchaseInvoice)
        {
            var all = sfera.DokumentyZakupu();
            var entity = all.Dane.Wszystkie().FirstOrDefault(d => d.Id == document.Id);
            if (entity == null) return null;
            var opened = all.Znajdz(entity);
            return new Opened(opened, opened, opened.ObslugaImportuEFaktur);
        }

        if (document.IsPurchaseCorrection)
        {
            var all = sfera.KorektyDokumentowZakupu();
            var entity = all.Dane.Wszystkie().FirstOrDefault(d => d.Id == document.Id);
            if (entity == null) return null;
            var opened = all.Znajdz(entity);
            return new Opened(opened, opened, opened.ObslugaImportuEFaktur);
        }

        return null;
    }

    private static void Discard(Opened opened, int id, ILogger logger)
    {
        try
        {
            opened.Dispose();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "[KsefInboxLink] Discarding the business object of document {Id} failed", id);
        }
    }

    /// <summary>The purchase document's facts in SQL; null when Nexo holds no document with this id.</summary>
    private static Rules.DocumentFacts? ReadDocument(Uchwyt sfera, int id)
    {
        var row = ReadDocumentRow(sfera, id);
        if (row == null) return null;

        var invoice = sfera.DokumentyZakupu().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new BookingRow
            {
                Status = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusKsiegowy,
                Sent = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusWysylki,
            })
            .FirstOrDefault();
        var correction = invoice != null
            ? null
            : sfera.KorektyDokumentowZakupu().Dane.Wszystkie()
                .Where(d => d.Id == id)
                .Select(d => new BookingRow
                {
                    Status = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusKsiegowy,
                    Sent = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusWysylki,
                })
                .FirstOrDefault();
        var madeWith = sfera.DokumentyElektroniczne().Dane.Wszystkie()
            .Where(e => e.DokumentPowiazanyId == id)
            .Select(e => e.Id)
            .ToList();
        var booking = invoice ?? correction;
        return new Rules.DocumentFacts(
            row.Id,
            row.Symbol,
            row.Number,
            row.Branch,
            IsPurchaseInvoice: invoice != null,
            IsPurchaseCorrection: correction != null,
            row.Canceled,
            row.SupplierNip,
            row.ExternalNumber,
            Gross(row, correction != null),
            row.Currency,
            row.ManualEInvoiceId,
            madeWith,
            row.HasEInvoiceAssociation,
            row.AssociatedEInvoiceId,
            row.TypedKsefNumber,
            booking?.Status,
            booking?.Sent);
    }

    /// <summary>
    /// FZ: the gross after discounts. KFZ: the gross change, the sum of its VAT table (what a correction e-invoice's P_15
    /// holds, and what <see cref="PurchaseCorrectionWriter"/> reads as the change); null without one.
    /// </summary>
    private static decimal? Gross(DocumentRow row, bool correction) =>
        correction ? (row.VatTables > 0 ? row.VatGross : null) : row.Gross;

    private static DocumentRow? ReadDocumentRow(Uchwyt sfera, int id) =>
        sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new DocumentRow
            {
                Id = d.Id,
                Symbol = d.Symbol,
                Number = d.NumerWewnetrzny.PelnaSygnatura,
                Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
                Canceled = d.StatusDokumentu != null && d.StatusDokumentu.Uniewazniony,
                SupplierNip = d.PodmiotWybrany == null ? null : d.PodmiotWybrany.NIP,
                ExternalNumber = d.NumerZewnetrzny,
                Gross = d.Wartosc.BruttoPoRabacie,
                VatTables = d.TabeleVat.Count(),
                VatGross = d.TabeleVat.Sum(t => (decimal?)t.WartoscBrutto),
                Currency = d.Waluta == null ? null : d.Waluta.Symbol,
                ManualEInvoiceId = d.ReczniePowiazanyDokumentElektroniczny == null ? (int?)null : d.ReczniePowiazanyDokumentElektroniczny.Id,
                HasEInvoiceAssociation = d.PowiazanieZDokumentemElektronicznym != null,
                AssociatedEInvoiceId = d.PowiazanieZDokumentemElektronicznym == null
                    ? (int?)null
                    : d.PowiazanieZDokumentemElektronicznym.DokumentElektronicznyId,
                TypedKsefNumber = d.NumerKSeFDokumentu == null ? null : d.NumerKSeFDokumentu.Numer,
                InvoiceForm = d.FormaFaktury,
            })
            .FirstOrDefault();

    /// <summary>
    /// The e-invoice's facts in SQL, its total and currency from its XML (<c>PobierzDane</c>; the SQL value when the XML
    /// cannot be read, with a warning); null when the buffer holds no e-document with this id.
    /// </summary>
    private static Rules.EInvoiceFacts? ReadEInvoice(Uchwyt sfera, int id, List<string> warnings, ILogger logger)
    {
        var buffer = sfera.DokumentyElektroniczne();
        var row = buffer.Dane.Wszystkie()
            .Where(e => e.Id == id)
            .Select(e => new EInvoiceRow
            {
                Id = e.Id,
                Kind = e.Rodzaj,
                Status = e.StatusPrzetworzenia,
                LinkedDocumentId = e.DokumentPowiazanyId,
                ServiceType = e.SerwisWysylki,
                InvoiceKind = e.RodzajFaktury,
                Number = e.NumerDokumentu,
                KsefNumber = e.NumerKSeF,
                SellerNip = e.NIPSprzedawcy,
                Value = e.Wartosc,
                Currency = e.Waluta == null ? null : e.Waluta.Symbol,
                Branch = e.Oddzial == null ? null : e.Oddzial.Symbol,
                HasXml = e.Xml != null,
            })
            .FirstOrDefault();
        if (row == null) return null;

        var manual = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.ReczniePowiazanyDokumentElektroniczny != null && d.ReczniePowiazanyDokumentElektroniczny.Id == id)
            .Select(d => d.Id)
            .ToList();

        decimal? gross = row.Value;
        var currency = row.Currency;
        bool? correction = row.InvoiceKind.HasValue ? Rules.IsCorrectionKind(row.InvoiceKind) : null;
        if (row.HasXml)
        {
            try
            {
                var entity = buffer.Dane.Wszystkie().First(e => e.Id == id);
                var data = buffer.PobierzDane(entity);
                gross = data.KwotaNaleznosciOgolem;
                currency = string.IsNullOrWhiteSpace(data.KodWaluty) ? currency : data.KodWaluty;
                correction ??= data.Korekta;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                warnings.Add($"e-invoice {id}: its XML could not be read (" +
                             ServerError.Logged(logger, ex, $"[KsefInboxLink] Reading the XML of e-invoice {id}") +
                             "); the gross is DokumentElektroniczny.Wartosc and the currency its Waluta.");
            }
        }

        return new Rules.EInvoiceFacts(
            row.Id,
            row.Kind,
            row.Status,
            row.LinkedDocumentId,
            manual,
            row.ServiceType,
            correction,
            row.InvoiceKind,
            row.Number,
            row.KsefNumber,
            row.SellerNip,
            gross,
            currency,
            row.Branch,
            row.HasXml);
    }

    private static Rules.ReadBack? ReadBack(Uchwyt sfera, int eInvoiceId, Rules.DocumentFacts document)
    {
        var status = sfera.DokumentyElektroniczne().Dane.Wszystkie()
            .Where(e => e.Id == eInvoiceId)
            .Select(e => (byte?)e.StatusPrzetworzenia)
            .FirstOrDefault();
        var row = ReadDocumentRow(sfera, document.Id);
        return row == null
            ? null
            : new Rules.ReadBack(status, row.ManualEInvoiceId, row.Number, Gross(row, document.IsPurchaseCorrection), row.InvoiceForm);
    }

    private static bool Visible(IReadOnlyCollection<string> grantedBranches, string? branch) =>
        RequestBranch.Grants(grantedBranches, OrganizationUnits.Symbol(branch));

    private static KsefInboxLinkDocumentDto DocumentDto(Rules.DocumentFacts document) => new()
    {
        Id = document.Id,
        Symbol = document.Symbol,
        FullNumber = document.Number,
        SupplierNip = document.SupplierNip,
        ExternalNumber = document.ExternalNumber,
        GrossTotal = document.Gross ?? 0m,
        Currency = document.Currency,
        ManualEInvoiceId = document.ManualEInvoiceId,
        BranchSymbol = document.Branch,
    };

    private static KsefInboxLinkEInvoiceDto EInvoiceDto(Rules.EInvoiceFacts eInvoice) => new()
    {
        Id = eInvoice.Id,
        Number = eInvoice.Number,
        KsefNumber = eInvoice.KsefNumber,
        SellerNip = eInvoice.SellerNip,
        GrossTotal = eInvoice.Gross,
        Currency = eInvoice.Currency,
        InvoiceKind = Rules.InvoiceKindName(eInvoice.InvoiceKind),
        IsCorrection = eInvoice.IsCorrection,
        ServiceType = Rules.ServiceName(eInvoice.ServiceType),
        StatusBefore = Rules.StatusName(eInvoice.ProcessingStatus),
        LinkedDocumentId = eInvoice.LinkedDocumentId,
        ManuallyLinkedDocumentIds = eInvoice.ManuallyLinkedDocumentIds.OrderBy(id => id).ToList(),
        BranchSymbol = eInvoice.Branch,
    };

    private static Outcome Refuse(KsefInboxLinkDto result, string message, params string[] reasons)
    {
        result.Refusals.AddRange(reasons);
        return Answer(Status.Refused, message, result, result.Refusals);
    }

    private static Outcome Answer(Status status, string message, KsefInboxLinkDto result, List<string>? errors = null)
    {
        var outcome = new Outcome { Status = status, Message = message, Result = result };
        if (errors != null)
        {
            outcome.Errors.AddRange(errors);
        }

        return outcome;
    }

    private sealed class Opened(IDisposable owner, IObiektBiznesowy businessObject, IDokumentImportowanyEFaktury link) : IDisposable
    {
        public IObiektBiznesowy BusinessObject { get; } = businessObject;
        public IDokumentImportowanyEFaktury Link { get; } = link;

        public void Dispose() => owner.Dispose();
    }

    private sealed class DocumentRow
    {
        public int Id { get; set; }
        public string? Symbol { get; set; }
        public string? Number { get; set; }
        public string? Branch { get; set; }
        public bool Canceled { get; set; }
        public string? SupplierNip { get; set; }
        public string? ExternalNumber { get; set; }
        public decimal Gross { get; set; }
        public int VatTables { get; set; }
        public decimal? VatGross { get; set; }
        public string? Currency { get; set; }
        public int? ManualEInvoiceId { get; set; }
        public bool HasEInvoiceAssociation { get; set; }
        public int? AssociatedEInvoiceId { get; set; }
        public string? TypedKsefNumber { get; set; }
        public byte? InvoiceForm { get; set; }
    }

    private sealed class BookingRow
    {
        public byte? Status { get; set; }
        public byte? Sent { get; set; }
    }

    private sealed class EInvoiceRow
    {
        public int Id { get; set; }
        public byte Kind { get; set; }
        public byte Status { get; set; }
        public int? LinkedDocumentId { get; set; }
        public byte? ServiceType { get; set; }
        public byte? InvoiceKind { get; set; }
        public string? Number { get; set; }
        public string? KsefNumber { get; set; }
        public string? SellerNip { get; set; }
        public decimal Value { get; set; }
        public string? Currency { get; set; }
        public string? Branch { get; set; }
        public bool HasXml { get; set; }
    }
}
