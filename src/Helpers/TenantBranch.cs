using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The branch (oddział) of the API key (<c>DefaultBranch</c>, claim <c>NexoBranch</c>) on a new sales invoice (FS): the
/// invoice is created in that branch and refused, with nothing saved, when Nexo would put it in another one.
/// </summary>
/// <remarks>
/// <para>
/// Production, SDK 62.0.0.9537: a key with <c>DefaultBranch</c> IT switched the Sfera context to IT
/// (<c>UstawOddzialWedlugSymbolu</c>), yet <c>UtworzFaktureSprzedazy()</c> reserved number 2 in the default branch's
/// series ("Żądany numer 2 jest już zajęty": FS 2025/03/2 exists in DMs, FS 2025/03/2/IT does not). That call is
/// <c>Utworz(FakturaVAT)</c> and takes the branch from the business context the document is created with, which the
/// bridge does not control. <c>Utworz(Konfiguracja, ParametryTworzeniaDokumentu)</c> sets it outright:
/// <c>Dokument.MiejsceWprowadzenia</c> = <c>Oddzial</c>, the point of sale = the branch's first, <c>Magazyn</c> and
/// <c>StanowiskoKasowe</c> from the parameters (the operator's defaults when null).
/// </para>
/// <para>
/// The document's branch is <c>Dokument.MiejsceWprowadzenia</c> ("Miejsce z modelu organizacyjnego mojej firmy"); the
/// number series follows it. <c>DokumentDS</c> has no <c>Oddzial</c>. <see cref="Check"/> compares it with the key's
/// branch before a number is reserved and again before <c>Zapisz()</c>.
/// </para>
/// <para>
/// The branch is looked up as <c>KonfiguratorKontekstu.UstawOddzialWedlugSymbolu</c> does (SDK 62): the head office
/// (<c>Centrale()</c>) first, then the branches (<c>Oddzialy()</c>), exact symbol. The cash register is the branch's main
/// one (<c>GlowneStanowiskoKasowe</c>) when it has one: Nexo refuses a register of another unit
/// (<c>StanowiskoKasoweZInnejJednostkiOrganizacyjnejBlad</c>), and without a value it would take the operator's.
/// </para>
/// </remarks>
public static class TenantBranch
{
    /// <summary>Endpoints (relative to <c>/api/documents</c>) that create the document in the key's branch; <c>GET /api/documents/capabilities</c> → <c>tenantBranch</c>.</summary>
    public static readonly IReadOnlyList<string> SupportedEndpoints = new[] { "sales-invoice" };

    /// <summary>A sales invoice created in a branch, or the refusal (nothing created).</summary>
    public sealed record Creation(IDokumentSprzedazy? Invoice, string? Refusal, string? CashRegister);

    /// <summary>
    /// Creates a sales invoice (default FS configuration, as <c>UtworzFaktureSprzedazy()</c>) in <paramref name="branchSymbol"/>
    /// with <paramref name="warehouseSymbol"/> (null: the operator's default; unknown: the refusal). Must run on the SDK
    /// thread; the caller disposes the invoice.
    /// </summary>
    public static Creation CreateSalesInvoice(Uchwyt sfera, string branchSymbol, string? warehouseSymbol)
    {
        var (parameters, branchRefusal) = Parameters(sfera, branchSymbol, warehouseSymbol);
        if (parameters == null)
        {
            return new Creation(null, branchRefusal, null);
        }

        Konfiguracja? configuration = sfera.Konfiguracje().DaneDomyslne.FakturaVAT;
        if (configuration == null)
        {
            return new Creation(null, $"Branch {branchSymbol} of this API key: Nexo has no default sales invoice configuration (FakturaVAT); nothing saved.", null);
        }

        IDokumentSprzedazy invoice = sfera.DokumentySprzedazy().Utworz(configuration, parameters);
        return new Creation(invoice, null, SdkMember.Text(() => parameters.StanowiskoKasowe?.Symbol));
    }

    /// <summary>
    /// The parameters of <c>Utworz(Konfiguracja, ParametryTworzeniaDokumentu)</c> for a document in
    /// <paramref name="branchSymbol"/>: the unit (<see cref="FindBranch"/>), <paramref name="warehouseSymbol"/> (null: the
    /// operator's default) and the unit's main cash register when it has one. Null with the refusal when the unit or the
    /// named warehouse is not found: an unknown warehouse used to become the operator's default. Must run on the SDK thread.
    /// </summary>
    /// <remarks>
    /// SDK 62 (<c>BazowyManagerDokumentow.WypelnijDanymi</c>): <c>MiejsceWprowadzenia</c> = <c>Oddzial</c> ??
    /// <c>Uzytkownik.DomyslnyOddzial</c> ?? the head office; <c>Magazyn</c> and <c>StanowiskoKasowe</c> likewise from the
    /// parameters, else the operator's defaults.
    /// </remarks>
    public static (ParametryTworzeniaDokumentu? Parameters, string? Refusal) Parameters(Uchwyt sfera, string branchSymbol, string? warehouseSymbol)
    {
        var (branch, branchRefusal) = FindBranch(sfera, branchSymbol);
        if (branch == null)
        {
            return (null, branchRefusal);
        }

        var warehouseErrors = new List<string>();
        var warehouse = CustomerOrderCreator.ResolveWarehouse(sfera, warehouseSymbol, warehouseErrors);
        if (warehouseErrors.Count > 0)
        {
            return (null, warehouseErrors[0]);
        }

        StanowiskoKasowe? cashRegister = SdkMember.Read(() => branch.GlowneStanowiskoKasowe, null);

        return (new ParametryTworzeniaDokumentu
        {
            Oddzial = branch,
            Magazyn = warehouse,
            StanowiskoKasowe = cashRegister
        }, null);
    }

    /// <summary>
    /// The organisational unit with <paramref name="symbol"/>: the head office, else exactly one branch. Null with the
    /// refusal when there is none or more than one.
    /// </summary>
    public static (JednostkaOrganizacyjna? Unit, string? Refusal) FindBranch(Uchwyt sfera, string symbol)
    {
        JednostkaOrganizacyjna? headOffice = sfera.Centrale().Dane.Wszystkie()
            .AsEnumerable()
            .FirstOrDefault(c => string.Equals(c.Symbol, symbol, StringComparison.Ordinal));
        if (headOffice != null)
        {
            return (headOffice, null);
        }

        var branches = sfera.Oddzialy().Dane.Wszystkie()
            .AsEnumerable()
            .Where(o => string.Equals(o.Symbol, symbol, StringComparison.Ordinal))
            .ToList();
        return branches.Count switch
        {
            1 => (branches[0], null),
            0 => (null, $"Branch {symbol} of this API key not found in Nexo; nothing saved."),
            _ => (null, $"Branch {symbol} of this API key matches {branches.Count} branches in Nexo; nothing saved.")
        };
    }

    /// <summary>
    /// The symbol of the branch a document is entered in (<c>Dokument.MiejsceWprowadzenia</c>), from the document header
    /// (<c>IDokumentSprzedazy.Dane</c>). Null when it has none or it cannot be read.
    /// </summary>
    public static string? Read(object? header) =>
        header is Dokument dokument ? SdkMember.Read(() => dokument.MiejsceWprowadzenia?.Symbol, null) : null;

    /// <summary>
    /// Null when the document may go on: the key has no branch, or the document is in the key's branch (same symbol,
    /// exact as Nexo's lookup). Otherwise the refusal for the client (400, nothing saved). <paramref name="document"/>
    /// names the document in the refusal.
    /// </summary>
    public static string? Check(string? keyBranch, string? documentBranch, string document = "invoice")
    {
        if (string.IsNullOrEmpty(keyBranch))
        {
            return null;
        }

        if (string.IsNullOrEmpty(documentBranch))
        {
            return $"Branch {keyBranch} of this API key: the {document} has no branch (Dokument.MiejsceWprowadzenia); nothing saved.";
        }

        return string.Equals(keyBranch, documentBranch, StringComparison.Ordinal)
            ? null
            : $"Branch {keyBranch} of this API key: Nexo put the {document} in branch {documentBranch}; nothing saved.";
    }
}
