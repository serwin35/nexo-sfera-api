using System.Text.RegularExpressions;
using Xunit;

namespace NexoSferaApi.PortableTests;

/// <summary>
/// Every endpoint that reserves the next number (<c>reserveNumber</c>, <c>ZarezerwujNumer()</c>) gives it back when the
/// document is refused after that, and keeps it when the document is saved or <c>Zapisz()</c> threw. Only a live Nexo
/// shows a gap in the numbering, so this reads in the source that each of them drives a <c>NumberReservation</c>; what that
/// does with the number is in <c>NumberReservationTests</c>. A number stated in the request (<c>documentNumber</c>) has its
/// own guard, <c>ExplicitDocumentNumber</c>.
/// </summary>
public sealed class ReservedNumberTests
{
    private const string Documents = "Controllers/DocumentsController.cs";
    private const string Warehouse = "Controllers/WarehouseDocumentsController.cs";
    private const string Assembly = "Controllers/AssemblyController.cs";

    private static readonly (string File, string Method)[] Sites =
    {
        (Documents, "CreateSalesInvoice"),
        (Documents, "CreateReceipt"),
        (Documents, "CreateCustomerOrder"),
        (Documents, "CreatePurchaseInvoice"),
        (Documents, "RealizeOrders"),
        (Warehouse, "CreateWZ"),
        (Warehouse, "CreatePZ"),
        (Warehouse, "CreateRW"),
        (Warehouse, "CreateRWFromOrder"),
        (Warehouse, "CreatePW"),
        ("Controllers/OffersController.cs", "CreateOffer"),
        ("Helpers/InterWarehouseTransfer.cs", "Fill"),
    };

    private static readonly Regex Reserve = Pattern(@"\b(?<document>\w+)\.ZarezerwujNumer\(\);");

    /// <summary>The reservation, giving back the number of <c>document</c>.</summary>
    private static readonly Regex Held = Pattern(
        @"\busing var reservation = new NumberReservation\(\(\) => (?:ReleaseReservedNumber|ReservedNumberRelease\.Release)\((?:\(object\))?(?<document>\w+),");

    private static readonly Regex Reserved = Pattern(@"\breservation\.Reserved\(\);");
    private static readonly Regex SaveAttempted = Pattern(@"\breservation\.SaveAttempted\(\);");
    private static readonly Regex Saved = Pattern(@"\breservation\.Saved\(\);");
    private static readonly Regex NotSaved = Pattern(@"\breservation\.NotSaved\(\);");
    private static readonly Regex Save = Pattern(@"\b(?<document>\w+)\.Zapisz\(");

    public static IEnumerable<object[]> Endpoints => Sites.Select(site => new object[] { site.File, site.Method });

    [Theory]
    [MemberData(nameof(Endpoints))]
    public void ARefusalAfterTheReservationGivesTheNumberBackAndASaveKeepsIt(string file, string method)
    {
        var source = Read(file);

        var held = One(source, method, Held);
        var reserve = AssertReservedAtOnce(source, method);
        var save = AssertTheSaveDecides(source, method);

        AssertInOrder(source, held, reserve, save);
        Assert.Equal(held.Groups["document"].Value, reserve.Groups["document"].Value);
        Assert.Equal(held.Groups["document"].Value, save.Groups["document"].Value);
    }

    /// <summary>The assembly endpoints hold the number; one helper reserves it, another one saves.</summary>
    [Theory]
    [InlineData("CreateProductionOrderAsync")]
    [InlineData("CreateAssemblyFromOrderLine")]
    public void AnAssemblyOrderGivesItsNumberBackToo(string method)
    {
        var source = Read(Assembly);

        AssertInOrder(source,
            One(source, method, Held),
            One(source, method, Pattern(@"\bApplyHeader\([^;]*, reservation\);")),
            One(source, method, Pattern(@"\bSaveBusinessObject\([^;]*, reservation\);")));
        AssertReservedAtOnce(source, "ApplyHeader");
        AssertTheSaveDecides(source, "SaveBusinessObject");
    }

    /// <summary>
    /// FS and PA catch what <c>Zapisz()</c> throws and go on, so <c>false</c> alone does not tell a refusal from an unknown
    /// outcome there: without <c>saveException == null</c> the number of an invoice that may be saved goes back to the series.
    /// </summary>
    [Theory]
    [InlineData("CreateSalesInvoice")]
    [InlineData("CreateReceipt")]
    public void AnInvoiceOrAReceiptWhoseSaveThrewKeepsItsNumber(string method)
    {
        var source = Read(Documents);

        AssertInOrder(source,
            One(source, method, Save),
            One(source, method, Pattern(@"\bcatch \(Exception (?<caught>\w+)\)\s*\{\s*saveException = \k<caught>;")),
            One(source, method, Pattern(
                @"\bif \(!isSaved && saveException == null\)\s*\{\s*reservation\.NotSaved\(\);\s*explicitNumber\.MarkNotSaved\(\);")));
        One(source, method, NotSaved);
        One(source, method, Pattern(@"\bexplicitNumber\.MarkNotSaved\(\);"));
    }

    /// <summary>A new endpoint that reserves a number belongs in <see cref="Sites"/>.</summary>
    [Fact]
    public void NothingElseReservesTheNextNumber()
    {
        var root = ExceptionLeakGuardTests.SourceRoot();
        var found = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .Where(file => !file.StartsWith("bin/", StringComparison.Ordinal) && !file.StartsWith("obj/", StringComparison.Ordinal))
            // Its trial documents are never saved, and it is off outside a test installation.
            .Where(file => file != "Controllers/DiagnosticsController.cs")
            .Where(file => File.ReadAllText(Path.Combine(root, file)).Contains("ZarezerwujNumer", StringComparison.Ordinal))
            .Select(Read)
            .SelectMany(source => Reserve.Matches(source.Code).Select(match => $"{source.Name} {source.MethodAt(match.Index)}"));

        Assert.Equal(
            Sites.Append((File: Assembly, Method: "ApplyHeader")).Select(site => $"{site.File} {site.Method}").Order(StringComparer.Ordinal),
            found.Order(StringComparer.Ordinal));
    }

    /// <summary>Nothing runs between the reservation and <c>Reserved()</c>: a throw there would leave the number behind.</summary>
    private static Match AssertReservedAtOnce(SourceCode source, string method)
    {
        var reserve = One(source, method, Reserve);
        var reserved = One(source, method, Reserved);

        AssertInOrder(source, reserve, reserved);
        Assert.Equal(string.Empty, Between(source, reserve, reserved).Trim());
        return reserve;
    }

    /// <summary>
    /// From right before <c>Zapisz()</c> the number is kept; only <c>false</c> frees it again, and a saved document keeps it
    /// before the method answers.
    /// </summary>
    private static Match AssertTheSaveDecides(SourceCode source, string method)
    {
        var attempted = One(source, method, SaveAttempted);
        var save = One(source, method, Save);
        var saved = One(source, method, Saved);

        AssertInOrder(source, attempted, save, saved);
        AssertInOrder(source, save, One(source, method, NotSaved));
        Assert.DoesNotMatch(@"\breturn\b", Between(source, attempted, save));
        Assert.DoesNotMatch(@"\breturn \(true\b", Between(source, save, saved));
        return save;
    }

    private static Match One(SourceCode source, string method, Regex call) =>
        Assert.Single(call.Matches(source.Code), match => source.MethodAt(match.Index) == method);

    private static string Between(SourceCode source, Match first, Match second) =>
        source.Code[(first.Index + first.Length)..second.Index];

    private static void AssertInOrder(SourceCode source, params Match[] steps)
    {
        for (var i = 1; i < steps.Length; i++)
        {
            Assert.True(steps[i - 1].Index < steps[i].Index,
                $"{source.Name}: {steps[i].Value} on line {source.LineOf(steps[i].Index)} comes before {steps[i - 1].Value} on line {source.LineOf(steps[i - 1].Index)}");
        }
    }

    private static Regex Pattern(string pattern) => new(pattern, RegexOptions.CultureInvariant);

    private static SourceCode Read(string file) =>
        new(file, File.ReadAllText(Path.Combine(ExceptionLeakGuardTests.SourceRoot(), file)));
}
