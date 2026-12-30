using System.Text.RegularExpressions;
using Xunit;

namespace NexoSferaApi.PortableTests;

/// <summary>
/// An unknown warehouse, contractor or product, and a line Nexo does not take, refuse the document before
/// <c>Zapisz()</c>: they used to be logged, and the document was saved without them. Whether Nexo knows a symbol only shows
/// on a live Nexo, so this reads in the source that every endpoint resolves what the request names and returns on an error.
/// The refusals that need no Nexo are in <c>NexoSferaApi.Tests/RefusedRequestContractTests</c>.
/// </summary>
public sealed class RefusedBeforeSaveTests
{
    private const string Documents = "Controllers/DocumentsController.cs";
    private const string Warehouse = "Controllers/WarehouseDocumentsController.cs";
    private const string Orders = "Controllers/OrdersController.cs";
    private const string Offers = "Controllers/OffersController.cs";
    private const string Ksef = "Controllers/KsefController.cs";
    private const string Tools = "Mcp/Tools/DocumentTools.cs";

    /// <summary>The warehouse the request names (not the "MG" or order's warehouse some endpoints fall back to when it names none).</summary>
    private static readonly Regex RequestedWarehouse = new(
        @"\bResolveWarehouse\((?:_sferaService\.GetSfera\(\)|sfera),\s*(?:request\??\.WarehouseSymbol|warehouseSymbol),\s*(?<errors>[\w.]+)\)",
        RegexOptions.CultureInvariant);

    private static readonly Regex RequestedContractor = new(
        @"\bContractorByIdOrNip\(sfera,[^;]*,\s*(?<errors>\w+)\);", RegexOptions.CultureInvariant);

    private static readonly Regex AddedLines = new(
        @"\bvar (?<errors>\w+) = (?:AddItemsToDocumentById|DocumentLineProducts\.Add)\(|\bAddWarehouseDocumentItemsById\([^;]*\b(?<errors>failures)\b",
        RegexOptions.CultureInvariant);

    private static readonly Regex Save = new(@"\.\s*Zapisz\s*\(", RegexOptions.CultureInvariant);

    [Theory]
    [InlineData(Documents, "CreateSalesInvoice")]
    [InlineData(Documents, "CreateReceipt")]
    [InlineData(Documents, "CreateCustomerOrder")]
    [InlineData(Documents, "CreatePurchaseInvoice")]
    [InlineData(Documents, "CreateAdvanceInvoice")]
    [InlineData(Documents, "CreateVatMarginInvoice")]
    [InlineData(Documents, "RealizeOrders")]
    [InlineData(Warehouse, "CreateWZ")]
    [InlineData(Warehouse, "CreatePZ")]
    [InlineData(Warehouse, "CreateRW")]
    [InlineData(Warehouse, "CreateRWFromOrder")]
    [InlineData(Warehouse, "CreatePW")]
    [InlineData(Orders, "CreateSupplierOrder")]
    [InlineData(Ksef, "ImportFromInbox")]
    [InlineData(Ksef, "ImportPendingFromInbox")]
    [InlineData("Helpers/TenantBranch.cs", "Parameters")]
    public void AnUnknownWarehouseRefusesTheRequest(string file, string method) =>
        AssertRefusedBeforeTheSave(file, method, RequestedWarehouse);

    [Theory]
    [InlineData(Orders, "CreateSupplierOrder")]
    [InlineData(Orders, "CreateCommercialOffer")]
    [InlineData(Offers, "CreateOffer")]
    public void AnUnknownContractorRefusesTheRequest(string file, string method) =>
        AssertRefusedBeforeTheSave(file, method, RequestedContractor);

    [Theory]
    [InlineData(Documents, "CreateSalesInvoice")]
    [InlineData(Documents, "CreateReceipt")]
    [InlineData(Documents, "CreateCustomerOrder")]
    [InlineData(Documents, "CreatePurchaseInvoice")]
    [InlineData(Documents, "CreateAdvanceInvoice")]
    [InlineData(Documents, "CreateVatMarginInvoice")]
    [InlineData(Warehouse, "CreateWZ")]
    [InlineData(Warehouse, "CreatePZ")]
    [InlineData(Warehouse, "CreateRW")]
    [InlineData(Warehouse, "CreatePW")]
    [InlineData(Orders, "CreateSupplierOrder")]
    [InlineData(Orders, "CreateCommercialOffer")]
    [InlineData(Offers, "CreateOffer")]
    public void ALineNexoDoesNotTakeRefusesTheDocument(string file, string method) =>
        AssertRefusedBeforeTheSave(file, method, AddedLines);

    [Theory]
    [InlineData("CreateWZ", "SetWZContractor", "UstawOdbiorceWedlugId")]
    [InlineData("CreatePZ", "SetPZContractor", "UstawDostawceWedlugId")]
    public void AWarehouseDocumentIsNotSavedPastNexosRefusalOfTheContractor(string action, string setter, string sdkMethod)
    {
        var source = Read(Warehouse);
        var declaration = Assert.Single(Regex.Matches(source.Code, $@"\bprivate string\? {setter}\(").ToArray());
        var (start, end) = source.BodyAfter(declaration.Index)!.Value;
        var body = source.Code[start..end];

        Assert.Contains("ResolveContractor(", body);
        Assert.Contains($".PodmiotyDokumentu.{sdkMethod}(contractor.Id)", body);
        // Dokument.Podmiot takes a card Nexo has just refused.
        Assert.DoesNotMatch(@"\.\s*Podmiot\s*=[^=]", body);

        var call = Assert.Single(Regex.Matches(source.Code, $@"\bif \({setter}\([^;]*?\) is \{{ \}} (?<refusal>\w+)\)\s*\{{\s*return\b[^;]*\k<refusal>")
            .ToArray());
        Assert.Equal(action, source.MethodAt(call.Index));
        AssertBeforeTheSave(source, call.Index);
    }

    [Theory]
    [InlineData("CreateSalesInvoice")]
    [InlineData("CreateReceipt")]
    [InlineData("CreateCustomerOrder")]
    public void AnMcpToolChecksAndMatchesEveryLineBeforeItCreatesTheDocument(string tool)
    {
        var source = Read(Tools);
        int[] steps = new[] { @"\bDocumentLineProducts\.CheckRequest\(", @"\bDocumentLineProducts\.Resolve\(", @"\.\s*Utworz\w*\(", @"\bFill\(", @"\.\s*Zapisz\s*\(" }
            .Select(step => Assert.Single(Regex.Matches(source.Code, step), match => source.MethodAt(match.Index) == tool).Index)
            .ToArray();

        Assert.Equal(steps.Order(), steps);
    }

    [Fact]
    public void NoMcpToolSkipsAProductOrWritesAPriceTheSdkDoesNotHave()
    {
        var root = ExceptionLeakGuardTests.SourceRoot();
        var files = Directory.EnumerateFiles(Path.Combine(root, "Mcp"), "*.cs", SearchOption.AllDirectories).ToList();
        Assert.Contains(files, file => Path.GetFileName(file) == "DocumentTools.cs");

        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            var code = new SourceCode(Path.GetFileName(file), text).Code;

            // PozycjaDokumentu has no Dane: the assignment threw, was caught, and the line kept the card's price.
            Assert.DoesNotMatch(@"\.\s*Dane\s*\.\s*CenaNetto\b", code);
            Assert.DoesNotMatch(@"(?i)product not found[^;]*;\s*continue\b", text);
        }

        // Lines go in only through DocumentLineProducts.Add, which reports each one Nexo did not take.
        Assert.DoesNotMatch(@"\bPozycje\s*\.\s*Dodaj\w*\(", Read(Tools).Code);
    }

    /// <summary>
    /// The one call of <paramref name="lookup"/> in <paramref name="method"/> collects errors, and those errors make the
    /// method return before it saves.
    /// </summary>
    private static void AssertRefusedBeforeTheSave(string file, string method, Regex lookup)
    {
        var source = Read(file);
        var call = Assert.Single(lookup.Matches(source.Code), match => source.MethodAt(match.Index) == method);
        var errors = Regex.Escape(call.Groups["errors"].Value);

        // Either the errors are read at once, or the lines are matched with the same list: Resolve gives null when it holds any.
        var refusal = new Regex(
            $@"(?:\bif \({errors}\.Count > 0\)|\bDocumentLineProducts\.Resolve\([^;]*,\s*{errors}(?:,\s*anyLetterCase: true)?\);\s*if \((?:\w+ == null \|\| )?lines == null\))\s*"
            + @"\{(?:[^{}]|\{[^{}]*\})*\breturn\b",
            RegexOptions.CultureInvariant).Match(source.Code, call.Index);
        Assert.True(refusal.Success && source.MethodAt(refusal.Index) == method,
            $"{file}:{source.LineOf(call.Index)}: {method} does not return on the errors of this call");
        AssertBeforeTheSave(source, refusal.Index);
    }

    private static void AssertBeforeTheSave(SourceCode source, int refusal)
    {
        var (start, end) = source.MethodBodyAt(refusal);
        var save = Save.Match(source.Code, start);
        Assert.True(!save.Success || save.Index > end || refusal < save.Index,
            $"{source.Name}: {source.MethodAt(refusal)} saves on line {source.LineOf(save.Index)}, before the refusal on line {source.LineOf(refusal)}");
    }

    private static SourceCode Read(string file) =>
        new(file, File.ReadAllText(Path.Combine(ExceptionLeakGuardTests.SourceRoot(), file)));
}
