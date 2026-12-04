using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.ModelDanych;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Calculation from gross on a sales document (FS, PA): the gross price times the quantity is the line value and the net
/// follows from it, as in ILUO documents with <c>SposobLiczeniaCen = brutto</c>.
/// </summary>
/// <remarks>
/// The same gross prices calculated from net give totals a few grosze off: FS 2024/06/32 is 26 × 160,00 = 4160,00 gross in
/// ILUO and was 4159,96 from net. The switch is <c>Dokument.OperacjePrzeliczaniaPozycji</c> (the line calculation plugin);
/// <c>Dokument.WyliczenieVAT</c> is read-only and follows it. Same setting as <see cref="ShopSaleCreator"/>.
/// </remarks>
public static class SalesCalculation
{
    /// <summary>Endpoints that honour <c>calculatePricesFromGross</c> (listed by GET /api/documents/capabilities).</summary>
    public static readonly string[] SupportedEndpoints = { "sales-invoice", "receipt" };

    public const string NotKept =
        "calculatePricesFromGross: Nexo did not keep the calculation from gross (Dokument.OperacjePrzeliczaniaPozycji); nothing saved.";

    /// <summary>
    /// Puts the calculation from gross on the document header (<c>IDokumentSprzedazy.Dane</c>). Call it after the buyer is
    /// set, because the buyer may bring its own default calculation, and before the lines are added.
    /// </summary>
    public static void UseGross(object header) =>
        AsDocument(header).OperacjePrzeliczaniaPozycji = OperacjePrzeliczaniaPozycji.Brutto_ID;

    /// <summary>Whether the header still calculates from gross; read after <c>Przelicz()</c>, before <c>Zapisz()</c>.</summary>
    public static bool KeptGross(object header) =>
        AsDocument(header).OperacjePrzeliczaniaPozycji == OperacjePrzeliczaniaPozycji.Brutto_ID;

    private static Dokument AsDocument(object header) =>
        header as Dokument
        ?? throw new InvalidOperationException($"Expected the document header (Dokument), got {header.GetType().FullName}");
}
