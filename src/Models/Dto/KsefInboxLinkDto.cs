using System.Text.Json.Serialization;

namespace NexoSferaApi.Models.Dto;

/// <summary>Outcome of <c>POST /api/ksef/inbox/{id}/link</c>: the e-invoice, the purchase document and what happened.</summary>
public class KsefInboxLinkDto
{
    /// <summary><c>dryRun</c> (read only), <c>validateOnly</c> (Nexo linked in memory, nothing saved) or <c>apply</c>.</summary>
    public string Mode { get; set; } = string.Empty;

    /// <summary>true once the link was saved and read back from the database.</summary>
    public bool Applied { get; set; }

    /// <summary>The e-invoice already names this document (by hand or as the document made from it); nothing to do.</summary>
    public bool AlreadyLinked { get; set; }

    /// <summary>
    /// true once <c>Zapisz()</c> succeeded (also with 500 <c>notKept</c>); false when nothing was saved; absent when
    /// <c>Zapisz()</c> threw and the outcome is unknown (read the e-invoice and the document before retrying).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Saved { get; set; } = false;

    public KsefInboxLinkEInvoiceDto? EInvoice { get; set; }
    public KsefInboxLinkDocumentDto? Document { get; set; }

    /// <summary>Why the e-invoice is not linked to the document, every reason at once.</summary>
    public List<string> Refusals { get; set; } = new();

    /// <summary>What does not stop the link but someone should know.</summary>
    public List<string> Warnings { get; set; } = new();

    /// <summary>Nexo's own message from <c>Powiaz</c> (<c>komunikat</c>), when it gave one.</summary>
    public string? NexoMessage { get; set; }

    /// <summary>Nexo's warnings and information after linking (the business objects of its unit of work).</summary>
    public List<string> NexoMessages { get; set; } = new();

    /// <summary>After a save: what the read-back found not as planned (500 <c>notKept</c>).</summary>
    public List<string> NotKept { get; set; } = new();
}

/// <summary>The received e-invoice (<c>DokumentElektroniczny</c>) as the KSeF buffer holds it.</summary>
public class KsefInboxLinkEInvoiceDto
{
    public int Id { get; set; }

    /// <summary>The seller's invoice number (<c>NumerDokumentu</c>).</summary>
    public string? Number { get; set; }

    public string? KsefNumber { get; set; }

    /// <summary>The seller's NIP (<c>NIPSprzedawcy</c>).</summary>
    public string? SellerNip { get; set; }

    /// <summary>
    /// The amount due in total (<c>P_15</c>, <c>IDaneEFaktury.KwotaNaleznosciOgolem</c>); for a correction the change.
    /// Falls back to <c>DokumentElektroniczny.Wartosc</c> when the XML cannot be read.
    /// </summary>
    public decimal? GrossTotal { get; set; }

    public string? Currency { get; set; }

    /// <summary><c>RodzajFaktury</c>: VAT, KOR, ZAL, ROZ, UPR, KOR_ZAL, KOR_ROZ.</summary>
    public string? InvoiceKind { get; set; }

    public bool? IsCorrection { get; set; }

    /// <summary>The KSeF environment it came from (<c>SerwisWysylki</c>): Test, Demo, Production, DemoNexo.</summary>
    public string? ServiceType { get; set; }

    /// <summary><c>StatusPrzetworzenia</c> before the request, e.g. <c>ToProcessInSubiekt</c>.</summary>
    public string? StatusBefore { get; set; }

    /// <summary><c>StatusPrzetworzenia</c> read back after a save, e.g. <c>ProcessedManually</c>; null otherwise.</summary>
    public string? StatusAfter { get; set; }

    /// <summary>The document made from it, or it from (<c>DokumentPowiazanyId</c>).</summary>
    public int? LinkedDocumentId { get; set; }

    /// <summary>Documents linked to it by hand (<c>DokumentyPowiazaneRecznie</c>), before the request.</summary>
    public List<int> ManuallyLinkedDocumentIds { get; set; } = new();

    public string? BranchSymbol { get; set; }
}

/// <summary>The purchase document the e-invoice is linked to.</summary>
public class KsefInboxLinkDocumentDto
{
    public int Id { get; set; }
    public string? Symbol { get; set; }
    public string? FullNumber { get; set; }

    /// <summary>The supplier's NIP on the document (<c>PodmiotWybrany.NIP</c>).</summary>
    public string? SupplierNip { get; set; }

    /// <summary>The supplier's invoice number (<c>NumerZewnetrzny</c>).</summary>
    public string? ExternalNumber { get; set; }

    /// <summary>
    /// FZ: the gross total after discounts (<c>Wartosc.BruttoPoRabacie</c>); KFZ: the gross change, the sum of its VAT
    /// table (<c>TabeleVat.WartoscBrutto</c>).
    /// </summary>
    public decimal GrossTotal { get; set; }

    public string? Currency { get; set; }

    /// <summary>The e-invoice linked to it by hand (<c>ReczniePowiazanyDokumentElektronicznyId</c>), before the request.</summary>
    public int? ManualEInvoiceId { get; set; }

    /// <summary>The same, read back after a save.</summary>
    public int? ManualEInvoiceIdAfter { get; set; }

    /// <summary><c>FormaFaktury</c> read back after a save: 1 = KSEF.</summary>
    public byte? InvoiceFormAfter { get; set; }

    public string? BranchSymbol { get; set; }
}
