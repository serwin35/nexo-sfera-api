using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The checks of <c>POST /api/ksef/inbox/{id}/link</c> that need no SDK: the request, the received e-invoice and the
/// purchase document as read from Nexo (<see cref="EInvoiceFacts"/>, <see cref="DocumentFacts"/>), whether they already
/// name each other, every refusal at once, and what the read-back after a save must find. The SDK side is
/// <see cref="KsefInboxLinkWriter"/>.
/// </summary>
/// <remarks>
/// Nexo's own preconditions of <c>KoordynatorImportuEFaktur.PowiazRecznie</c> (SDK 63.0.0.9652, IL) are repeated here so a
/// dry run states them without opening the document: a received e-invoice (<c>Rodzaj</c> 1), not to be processed in
/// accounting (1), undefined (5) or rejected (6), not processed (3) into another document; Subiekt's own dialog also asks
/// before it links an e-invoice from outside the production KSeF (<c>SerwisWysylki</c> other than 2). The bridge adds what
/// makes the link the right one: FZ/KFZ, not cancelled, the same seller NIP, invoice number, gross and currency, and
/// nothing else linked on either side.
/// </remarks>
public static class KsefInboxLinkRules
{
    /// <summary>The setting that turns the endpoint on; off (404) unless true.</summary>
    public const string EnabledKey = "Ksef:InboxLinkEnabled";

    public static bool Enabled(IConfiguration configuration) => configuration.GetValue<bool>(EnabledKey);

    /// <summary>The largest difference between the e-invoice's gross and the document's that still matches.</summary>
    public const decimal GrossTolerance = 0.01m;

    public const int MaxNumberLength = 100;
    public const int MaxKsefNumberLength = 64;

    /// <summary>The request fields, as a refusal of an unknown field lists them.</summary>
    public static readonly IReadOnlyList<string> SupportedFields = new[]
    {
        "documentId", "expectedDocumentNumber", "expectedKsefNumber", "apply", "validateOnly",
    };

    /// <summary><c>RodzajDokumentuElektronicznego.Importowany</c>: received from KSeF.</summary>
    public const byte Received = 1;

    /// <summary><c>StatusPrzetworzeniaEFaktury</c> values.</summary>
    public const byte ToProcessInAccounting = 1;
    public const byte ToProcessInSubiekt = 2;
    public const byte Processed = 3;
    public const byte ProcessedManually = 4;
    public const byte Undefined = 5;
    public const byte Rejected = 6;

    /// <summary><c>RodzajSerwisuKsef.Produkcyjny</c>.</summary>
    public const byte ProductionService = 2;

    /// <summary><c>FormaFakturyZakupu.KSEF</c>: what Nexo gives the document when it links an e-invoice.</summary>
    public const byte KsefInvoiceForm = 1;

    /// <summary><c>RodzajEFaktury</c> of a correction: KOR (1), KOR_ZAL (5), KOR_ROZ (6).</summary>
    public static readonly IReadOnlyList<byte> CorrectionKinds = new byte[] { 1, 5, 6 };

    /// <summary><c>DokumentDoKsiegowania.StatusKsiegowy</c> of a document the accountant is booking or has booked.</summary>
    public static IReadOnlyList<byte> BookedStatuses => DocumentDatesRules.LockingBookingStatuses;

    public enum Mode
    {
        /// <summary>Reads and checks; opens nothing.</summary>
        DryRun,

        /// <summary>Nexo links in its own memory and validates; nothing is saved.</summary>
        ValidateOnly,

        /// <summary>Nexo links, validates and saves.</summary>
        Apply,
    }

    public static Mode ModeOf(KsefInboxLinkRequest request) =>
        request.Apply == true ? Mode.Apply : request.ValidateOnly ? Mode.ValidateOnly : Mode.DryRun;

    public static string ModeName(Mode mode) => mode switch
    {
        Mode.Apply => "apply",
        Mode.ValidateOnly => "validateOnly",
        _ => "dryRun",
    };

    /// <summary>The received e-invoice as the KSeF buffer holds it, read in SQL (gross and currency from its XML).</summary>
    public sealed record EInvoiceFacts(
        int Id,
        byte Kind,
        byte ProcessingStatus,
        int? LinkedDocumentId,
        IReadOnlyList<int> ManuallyLinkedDocumentIds,
        byte? ServiceType,
        bool? IsCorrection,
        byte? InvoiceKind,
        string? Number,
        string? KsefNumber,
        string? SellerNip,
        decimal? Gross,
        string? Currency,
        string? Branch,
        bool HasXml);

    /// <summary>The purchase document, read in SQL.</summary>
    public sealed record DocumentFacts(
        int Id,
        string? Symbol,
        string? Number,
        string? Branch,
        bool IsPurchaseInvoice,
        bool IsPurchaseCorrection,
        bool Canceled,
        string? SupplierNip,
        string? ExternalNumber,
        decimal? Gross,
        string? Currency,
        int? ManualEInvoiceId,
        IReadOnlyList<int> EInvoicesMadeWith,
        bool HasEInvoiceAssociation,
        int? AssociatedEInvoiceId,
        string? TypedKsefNumber,
        byte? BookingStatus,
        byte? BookingSendStatus);

    /// <summary>What the read-back after a save finds.</summary>
    public sealed record ReadBack(
        byte? ProcessingStatus,
        int? ManualEInvoiceId,
        string? Number,
        decimal? Gross,
        byte? InvoiceForm);

    /// <summary>Request problems, each one a message; empty when the request may go to Nexo.</summary>
    public static List<string> CheckRequest(KsefInboxLinkRequest request)
    {
        var errors = new List<string>();
        errors.AddRange((request.UnknownFields ?? new Dictionary<string, JsonElement>()).Keys
            .OrderBy(key => key, StringComparer.Ordinal)
            .Select(key => $"{key}: not applied by this endpoint (fields: {string.Join(", ", SupportedFields)})."));

        if (request.DocumentId is not int documentId)
        {
            errors.Add("documentId: required (the FZ or KFZ the e-invoice belongs to).");
        }
        else if (documentId <= 0)
        {
            errors.Add("documentId: must be a positive document id.");
        }

        if (request.Apply == true && request.ValidateOnly)
        {
            errors.Add("apply and validateOnly: choose one; validateOnly never saves.");
        }

        var apply = request.Apply == true;
        CheckText(errors, "expectedDocumentNumber", request.ExpectedDocumentNumber, MaxNumberLength, apply,
            "the document's current full number, e.g. \"FZ 2026/12/73\"");
        CheckText(errors, "expectedKsefNumber", request.ExpectedKsefNumber, MaxKsefNumberLength, apply,
            "the e-invoice's KSeF number");
        return errors;
    }

    /// <summary>
    /// 409 conflicts: <c>expectedDocumentNumber</c> against the document's number (whitespace and case ignored),
    /// <c>expectedKsefNumber</c> against the e-invoice's (<see cref="NormalizeKsefNumber"/>). Checked before anything
    /// else is said about the pair.
    /// </summary>
    public static List<string> Conflicts(KsefInboxLinkRequest request, EInvoiceFacts? eInvoice, DocumentFacts document)
    {
        var conflicts = new List<string>();
        if (request.ExpectedDocumentNumber is { } number && !string.IsNullOrWhiteSpace(number)
            && !DocumentDatesRules.SameNumber(number, document.Number))
        {
            conflicts.Add($"expectedDocumentNumber: the document is {document.Number ?? "(no number)"}, not {number.Trim()}.");
        }

        if (eInvoice != null && request.ExpectedKsefNumber is { } ksef && !string.IsNullOrWhiteSpace(ksef)
            && NormalizeKsefNumber(ksef) != NormalizeKsefNumber(eInvoice.KsefNumber))
        {
            conflicts.Add($"expectedKsefNumber: e-invoice {eInvoice.Id} has KSeF number {eInvoice.KsefNumber ?? "(none)"}, not {ksef.Trim()}.");
        }

        return conflicts;
    }

    /// <summary>
    /// The e-invoice already names this document: Nexo linked it by hand (<c>ReczniePowiazanyDokumentElektronicznyId</c>)
    /// or made the document from it (<c>DokumentPowiazanyId</c>). Nothing to do; answered 200 <c>alreadyLinked</c>.
    /// </summary>
    public static bool IsAlreadyLinked(EInvoiceFacts eInvoice, DocumentFacts document) =>
        document.ManualEInvoiceId == eInvoice.Id || eInvoice.LinkedDocumentId == document.Id;

    /// <summary>
    /// Every reason the e-invoice is not linked to the document. <paramref name="eInvoice"/> null: not in the buffer, or
    /// in a branch the API key was not granted (one message for both).
    /// </summary>
    public static List<string> Refusals(int eInvoiceId, EInvoiceFacts? eInvoice, DocumentFacts document)
    {
        var errors = new List<string>();
        var name = DocumentName(document);
        var invoice = $"e-invoice {eInvoiceId}";

        if (eInvoice == null)
        {
            errors.Add($"{invoice}: not in the KSeF buffer, or not in a branch this API key was granted.");
        }
        else
        {
            EInvoiceRefusals(errors, invoice, eInvoice, document);
        }

        DocumentRefusals(errors, name, eInvoiceId, document);

        if (eInvoice != null)
        {
            MatchRefusals(errors, invoice, name, eInvoice, document);
        }

        return errors;
    }

    /// <summary>What does not stop the link but someone should know.</summary>
    public static List<string> Warnings(EInvoiceFacts eInvoice, DocumentFacts document)
    {
        var warnings = new List<string>();
        var name = DocumentName(document);
        if (document.BookingStatus is byte status && BookedStatuses.Contains(status))
        {
            warnings.Add($"{name} is booked or being booked (DokumentDoKsiegowania.StatusKsiegowy {status}); linking gives it " +
                         "the KSeF number and the KSeF invoice form, tell the accountant.");
        }
        else if (document.BookingSendStatus == DocumentDatesRules.SentToOffice)
        {
            warnings.Add($"{name} was already sent to the accounting office (DokumentDoKsiegowania.StatusWysylki = " +
                         $"{DocumentDatesRules.SentToOffice}); after the link it carries the KSeF number, tell the office.");
        }

        if (eInvoice.Gross is decimal gross && document.Gross is decimal held && gross != held
            && Math.Abs(gross - held) <= GrossTolerance)
        {
            warnings.Add($"The gross differs by {Money(Math.Abs(gross - held))} (e-invoice {Money(gross)}, {name} {Money(held)}); " +
                         "within the tolerance, Nexo checks the VAT table itself.");
        }

        return warnings;
    }

    /// <summary>
    /// The read-back after a save: the document names the e-invoice by hand, the e-invoice's status is what Nexo sets
    /// (<see cref="ExpectedStatusAfter"/>), the document kept its number and gross, and its invoice form is KSeF.
    /// </summary>
    public static List<string> NotKept(EInvoiceFacts before, DocumentFacts document, ReadBack after)
    {
        var errors = new List<string>();
        var name = DocumentName(document);
        if (after.ManualEInvoiceId != before.Id)
        {
            errors.Add($"{name} names e-invoice {after.ManualEInvoiceId?.ToString() ?? "(none)"} by hand " +
                       $"(ReczniePowiazanyDokumentElektronicznyId), not {before.Id}.");
        }

        var status = ExpectedStatusAfter(before.ProcessingStatus);
        if (after.ProcessingStatus != status)
        {
            errors.Add($"e-invoice {before.Id} has StatusPrzetworzenia {StatusName(after.ProcessingStatus)}, not {StatusName(status)}.");
        }

        if (!string.Equals(after.Number, document.Number, StringComparison.Ordinal))
        {
            errors.Add($"{name} is now numbered {after.Number ?? "(none)"}.");
        }

        if (after.Gross != document.Gross)
        {
            errors.Add($"{name} now has the gross {Money(after.Gross)}, not {Money(document.Gross)}.");
        }

        if (after.InvoiceForm != KsefInvoiceForm)
        {
            errors.Add($"{name} has FormaFaktury {after.InvoiceForm?.ToString() ?? "(none)"}, not {KsefInvoiceForm} (KSEF).");
        }

        return errors;
    }

    /// <summary>
    /// The status Nexo gives the e-invoice: "to process in Subiekt" (2) becomes "processed by hand" (4), any other is
    /// left as it is (<c>PowiazRecznie</c> calls <c>WykonajWewnetrznaZmianeStatusuPrzetworzenia(PrzetworzonaRecznie)</c>
    /// only for 2).
    /// </summary>
    public static byte ExpectedStatusAfter(byte before) => before == ToProcessInSubiekt ? ProcessedManually : before;

    /// <summary>
    /// The comparison key of a KSeF number: trimmed, upper case, every dash-like character as '-' (as Nexo 63's
    /// <c>WalidatorNumeruKsef.NormalizujNumerKsef</c> does with dashes), whitespace removed. Empty for none.
    /// </summary>
    public static string NormalizeKsefNumber(string? number) =>
        new string((number ?? string.Empty)
            .Where(c => !char.IsWhiteSpace(c))
            .Select(c => IsDash(c) ? '-' : char.ToUpperInvariant(c))
            .ToArray());

    /// <summary>The comparison key of an invoice number: whitespace removed, upper case.</summary>
    public static string NormalizeInvoiceNumber(string? number) => DocumentDatesRules.NormalizeExternalNumber(number);

    /// <summary>The comparison key of a NIP (<see cref="CustomerNipRules.Normalize"/>: separators and a "PL" prefix dropped).</summary>
    public static string? NormalizeNip(string? nip) => CustomerNipRules.Normalize(nip);

    /// <summary>A currency code trimmed and upper case; null for none.</summary>
    public static string? NormalizeCurrency(string? currency) =>
        string.IsNullOrWhiteSpace(currency) ? null : currency.Trim().ToUpperInvariant();

    public static bool IsCorrectionKind(byte? kind) => kind is byte k && CorrectionKinds.Contains(k);

    public static string StatusName(byte? status) => status switch
    {
        ToProcessInAccounting => "ToProcessInAccounting",
        ToProcessInSubiekt => "ToProcessInSubiekt",
        Processed => "Processed",
        ProcessedManually => "ProcessedManually",
        Undefined => "Undefined",
        Rejected => "Rejected",
        null => "(none)",
        _ => $"Unknown({status})",
    };

    /// <summary><c>RodzajSerwisuKsef</c>: 0 Testowy, 1 Demo, 2 Produkcyjny, 3 DemoNexo.</summary>
    public static string? ServiceName(byte? service) => service switch
    {
        0 => "Test",
        1 => "Demo",
        2 => "Production",
        3 => "DemoNexo",
        null => null,
        _ => $"Unknown({service})",
    };

    /// <summary><c>RodzajEFaktury</c>: 0 VAT, 1 KOR, 2 ZAL, 3 ROZ, 4 UPR, 5 KOR_ZAL, 6 KOR_ROZ.</summary>
    public static string? InvoiceKindName(byte? kind) => kind switch
    {
        0 => "VAT",
        1 => "KOR",
        2 => "ZAL",
        3 => "ROZ",
        4 => "UPR",
        5 => "KOR_ZAL",
        6 => "KOR_ROZ",
        null => null,
        _ => $"Unknown({kind})",
    };

    public static string DocumentName(DocumentFacts document) =>
        $"{document.Symbol ?? "document"} {document.Number ?? "(no number)"} (id {document.Id})";

    private static void EInvoiceRefusals(List<string> errors, string invoice, EInvoiceFacts eInvoice, DocumentFacts document)
    {
        if (eInvoice.Kind != Received)
        {
            errors.Add($"{invoice}: issued by this company (DokumentElektroniczny.Rodzaj {eInvoice.Kind}), not received " +
                       "from KSeF; only a received e-invoice is linked to a purchase document.");
        }

        if (!eInvoice.HasXml)
        {
            errors.Add($"{invoice}: holds no XML, so Nexo cannot read it.");
        }

        switch (eInvoice.ProcessingStatus)
        {
            case ToProcessInAccounting:
                errors.Add($"{invoice}: its status is {StatusName(ToProcessInAccounting)} (to be processed in accounting); " +
                           "Nexo links only an e-invoice to be processed in Subiekt. Change the status in Subiekt first.");
                break;
            case Undefined:
            case Rejected:
                errors.Add($"{invoice}: its status is {StatusName(eInvoice.ProcessingStatus)}; Nexo does not link it.");
                break;
            case Processed when eInvoice.LinkedDocumentId is int linked && linked != document.Id:
                errors.Add($"{invoice}: already processed into document {linked} (DokumentPowiazanyId); a second document " +
                           "would book the same invoice twice.");
                break;
        }

        if (eInvoice.ProcessingStatus != Processed && eInvoice.LinkedDocumentId is int other && other != document.Id)
        {
            errors.Add($"{invoice}: already linked to document {other} (DokumentPowiazanyId).");
        }

        var manual = eInvoice.ManuallyLinkedDocumentIds.Where(id => id != document.Id).OrderBy(id => id).ToList();
        if (manual.Count > 0)
        {
            errors.Add($"{invoice}: already linked by hand to document {string.Join(", ", manual)}; unlink it in Subiekt first " +
                       "(Nexo would keep both links and skip its VAT table check).");
        }

        if (eInvoice.ServiceType is byte service && service != ProductionService)
        {
            errors.Add($"{invoice}: comes from the KSeF {ServiceName(service)} environment, not production; Subiekt asks " +
                       "before it links one, the bridge does not link it.");
        }

        if (eInvoice.IsCorrection is not bool correction)
        {
            errors.Add($"{invoice}: its kind (RodzajFaktury) cannot be read, so it is not known whether it is a correction.");
        }
        else if (correction && !document.IsPurchaseCorrection && document.IsPurchaseInvoice)
        {
            errors.Add($"{invoice}: a correction ({InvoiceKindName(eInvoice.InvoiceKind) ?? "KOR"}) is linked to a KFZ, not to an FZ.");
        }
        else if (!correction && document.IsPurchaseCorrection)
        {
            errors.Add($"{invoice}: not a correction ({InvoiceKindName(eInvoice.InvoiceKind) ?? "VAT"}); it is linked to an FZ, not to a KFZ.");
        }
    }

    private static void DocumentRefusals(List<string> errors, string name, int eInvoiceId, DocumentFacts document)
    {
        if (!document.IsPurchaseInvoice && !document.IsPurchaseCorrection)
        {
            errors.Add($"{name}: not a purchase invoice (FZ) or its correction (KFZ); only those hold a received e-invoice.");
        }

        if (document.Canceled)
        {
            errors.Add($"{name}: cancelled.");
        }

        if (document.ManualEInvoiceId is int manual && manual != eInvoiceId)
        {
            errors.Add($"{name}: already linked by hand to e-invoice {manual}; unlink it in Subiekt first.");
        }

        var madeWith = document.EInvoicesMadeWith.Where(id => id != eInvoiceId).OrderBy(id => id).ToList();
        if (madeWith.Count > 0)
        {
            errors.Add($"{name}: made from e-invoice {string.Join(", ", madeWith)} (DokumentPowiazanyId).");
        }

        if (document.HasEInvoiceAssociation && document.AssociatedEInvoiceId != eInvoiceId)
        {
            errors.Add(document.AssociatedEInvoiceId is int associated
                ? $"{name}: associated with e-invoice {associated} (PowiazanieZDokumentemElektronicznym)."
                : $"{name}: associated with a deleted e-invoice (PowiazanieZDokumentemElektronicznym).");
        }
    }

    private static void MatchRefusals(List<string> errors, string invoice, string name, EInvoiceFacts eInvoice, DocumentFacts document)
    {
        var typed = NormalizeKsefNumber(document.TypedKsefNumber);
        if (typed.Length > 0 && typed != NormalizeKsefNumber(eInvoice.KsefNumber))
        {
            errors.Add($"{name}: carries the KSeF number {document.TypedKsefNumber!.Trim()} typed by hand, not " +
                       $"{eInvoice.KsefNumber ?? "(none)"}; Nexo would replace it.");
        }

        var sellerNip = NormalizeNip(eInvoice.SellerNip);
        var supplierNip = NormalizeNip(document.SupplierNip);
        if (sellerNip == null)
        {
            errors.Add($"{invoice}: has no seller NIP (NIPSprzedawcy).");
        }

        if (supplierNip == null)
        {
            errors.Add($"{name}: its supplier has no NIP.");
        }

        if (sellerNip != null && supplierNip != null && sellerNip != supplierNip)
        {
            errors.Add($"{invoice}: the seller's NIP is {eInvoice.SellerNip!.Trim()}, the supplier's on {name} is {document.SupplierNip!.Trim()}.");
        }

        var number = NormalizeInvoiceNumber(eInvoice.Number);
        var external = NormalizeInvoiceNumber(document.ExternalNumber);
        if (number.Length == 0)
        {
            errors.Add($"{invoice}: has no invoice number (NumerDokumentu).");
        }

        if (external.Length == 0)
        {
            errors.Add($"{name}: has no supplier invoice number (NumerZewnetrzny).");
        }

        if (number.Length > 0 && external.Length > 0 && number != external)
        {
            errors.Add($"{invoice}: its number is {eInvoice.Number!.Trim()}, {name} holds the supplier invoice number {document.ExternalNumber!.Trim()}.");
        }

        if (eInvoice.Gross is not decimal gross)
        {
            errors.Add($"{invoice}: its gross total cannot be read.");
        }
        else if (document.Gross is not decimal held)
        {
            errors.Add(document.IsPurchaseCorrection
                ? $"{name}: its gross change cannot be read (no VAT table)."
                : $"{name}: its gross total cannot be read.");
        }
        else if (Math.Abs(gross - held) > GrossTolerance)
        {
            errors.Add($"{invoice}: its gross is {Money(gross)}, {name} {(document.IsPurchaseCorrection ? "changes the gross by" : "has")} " +
                       $"{Money(held)} (difference {Money(Math.Abs(gross - held))}, more than {Money(GrossTolerance)}).");
        }

        var currency = NormalizeCurrency(eInvoice.Currency);
        var documentCurrency = NormalizeCurrency(document.Currency);
        if (currency == null)
        {
            errors.Add($"{invoice}: its currency cannot be read.");
        }

        if (documentCurrency == null)
        {
            errors.Add($"{name}: its currency cannot be read.");
        }

        if (currency != null && documentCurrency != null && currency != documentCurrency)
        {
            errors.Add($"{invoice}: in {currency}, {name} in {documentCurrency}.");
        }
    }

    private static void CheckText(List<string> errors, string field, string? value, int maxLength, bool required, string what)
    {
        if (value is null)
        {
            if (required)
            {
                errors.Add($"{field}: required with apply ({what}).");
            }

            return;
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"{field}: must not be blank.");
        }
        else if (value.Length > maxLength)
        {
            errors.Add($"{field}: at most {maxLength} characters.");
        }
    }

    /// <summary>An amount in a message: two decimals, a dot, whatever the culture; "(none)" for none.</summary>
    public static string Money(decimal? value) =>
        value is decimal amount ? amount.ToString("0.00", CultureInfo.InvariantCulture) : "(none)";

    private static bool IsDash(char c) => c is '-' or '\u2010' or '\u2011' or '\u2012' or '\u2013' or '\u2014' or '\u2015' or '\u2212' or '\uFE58' or '\uFE63' or '\uFF0D';
}
