using System.Text.RegularExpressions;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.PortableTests;

/// <summary>
/// No response of the bridge carries the text of a technical exception (COD-3133). Reads all of <c>src</c>: the text of an
/// exception goes to the log, to <see cref="ServerError"/> (which logs it and gives an error id) or, for a refusal written
/// for the user, to <see cref="SdkRejection"/> at one of the <see cref="RejectionSites"/>.
/// </summary>
public sealed class ExceptionLeakGuardTests
{
    /// <summary>
    /// The methods that give the client the text of a refusal from Nexo, or of the bridge's own argument check. A new one
    /// needs a reason: the <c>catch</c> holds one operation Nexo can refuse, not a whole action. A method stands here once for
    /// each of its calls, so another one in a listed method shows too.
    /// </summary>
    private static readonly (string File, string[] Methods)[] RejectionSites =
    {
        ("Controllers/AssemblyController.cs", new[]
        {
            "CreateProductionOrderAsync", "CreateAssemblyFromOrderLine", "GetAssemblies", "GetMaxQuantity", "GetMaxQuantity",
            "DeleteAssembly", "ReplaceComponents", "ReplaceComponents", "SaveBusinessObject",
        }),
        ("Controllers/ContractorGroupsController.cs", new[] { "BulkAddContractorsToGroup" }),
        ("Controllers/DocumentsController.cs", new[] { "CreateSalesInvoice", "RealizeOrders", "RealizeOrders" }),
        ("Controllers/KsefController.cs", new[] { "ImportElectronicDocument" }),
        ("Controllers/ProductsController.cs", new[] { "AddProductUnit", "RemoveProductUnit", "SetProductBaseUnit", "AddProductComponent", "RemoveProductComponent" }),
        ("Controllers/WarehouseDocumentsController.cs", new[] { "SetWZContractor", "SetPZContractor" }),
        ("Helpers/AssemblyProduction.cs", new[] { "Attempt" }),
        ("Helpers/AssemblyRealization.cs", new[] { "Realize" }),
        ("Helpers/BankSettlementWriter.cs", new[] { "Settle" }),
        ("Helpers/CustomerCardFieldWriter.cs", new[] { "Apply", "ApplyBankAccount", "Set" }),
        ("Helpers/CustomerCreator.cs", new[] { "Set" }),
        ("Helpers/CustomerUpdater.cs", new[] { "Update", "Set" }),
        ("Helpers/DocumentDatesWriter.cs", new[] { "Change", "Set", "Reserve", "Reserve" }),
        ("Helpers/DocumentHeaderWriter.cs", new[] { "Open", "Finish" }),
        ("Helpers/DocumentPartyWriter.cs", new[] { "Change", "Apply", "KeepCustomerBankAccount" }),
        ("Helpers/DocumentPaymentTermsWriter.cs", new[] { "Change" }),
        ("Helpers/DocumentRemovalWriter.cs", new[] { "Run", "ApplyCancel", "ApplyCancel", "ApplyDelete", "ApplyDelete", "ApplyDelete", "ApplyDelete" }),
        ("Helpers/DocumentReservations.cs", new[] { "Change", "Change", "SetStatus", "ChangeLines" }),
        ("Helpers/DocumentSettlementWriter.cs", new[] { "Compensate", "Compensate", "SettleCorrection" }),
        ("Helpers/DocumentSkojarzenie.cs", new[] { "Associate", "Remove" }),
        ("Helpers/ExplicitDocumentNumber.cs", new[] { "Reserve" }),
        ("Helpers/KsefInboxLinkWriter.cs", new[] { "LinkWithNexo", "Apply" }),
        ("Helpers/PriceListCreator.cs", new[] { "TrySetStatus" }),
        ("Helpers/ProductCreator.cs", new[] { "AddComponents" }),
        ("Helpers/ProductWriter.cs", new[] { "SetText", "ApplyEan", "ApplyWeight", "ApplySupplier", "ApplyRecordPrice", "ApplyVolume" }),
        ("Helpers/PurchaseCorrectionWriter.cs", new[] { "Create", "Correct", "Check", "SetLines" }),
        ("Helpers/PurchaseInvoiceFromReceipts.cs", new[] { "Create", "Create", "Create", "AddPayment" }),
        ("Helpers/ReceiptLinePrice.cs", new[] { "Change", "Change" }),
        ("Helpers/ReceiptLineProduct.cs", new[] { "Replace", "ReplaceOnPurchaseInvoice" }),
        ("Helpers/ReceiptLinesWriter.cs", new[] { "ChangeCore", "Apply", "Apply" }),
        ("Helpers/RequestedPayment.cs", new[] { "Add" }),
        ("Helpers/VariantCreator.cs", new[] { "Create" }),
        ("Helpers/VatTransferWriter.cs", new[] { "Create" }),
        ("Mcp/Tools/DocumentTools.cs", new[] { "AssignCustomer" }),
        ("Middleware/ErrorHandlingMiddleware.cs", new[] { "HandleExceptionAsync" }),
    };

    /// <summary>The MCP tools that tell the agent what is wrong with the JSON it sent (<c>JsonException</c> only).</summary>
    private static readonly (string File, string[] Methods) JsonInputSites =
        ("Mcp/Tools/DocumentTools.cs", new[] { "CreateSalesInvoice", "CreateReceipt", "CreateCustomerOrder" });

    /// <summary>The SDK's refusals named in a <c>catch</c> without their namespace.</summary>
    private static readonly string[] SdkRefusals = { "NumeracjaException" };

    private static readonly Lazy<Dictionary<string, SourceCode>> Sources = new(() =>
    {
        var root = SourceRoot();
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .Where(file => !file.StartsWith("bin/", StringComparison.Ordinal) && !file.StartsWith("obj/", StringComparison.Ordinal))
            .ToDictionary(file => file, file => new SourceCode(file, File.ReadAllText(Path.Combine(root, file))));
    });

    private static readonly Lazy<HashSet<string>> Takers = new(() => Sources.Value.Values.SelectMany(ExceptionLeaks.Takers).ToHashSet());

    [Fact]
    public void TheTextOfAnExceptionStaysInTheLog()
    {
        // SdkRejection is the one place that reads it.
        var offenders = Sources.Value
            .Where(source => source.Key != "Helpers/SdkRejection.cs")
            .SelectMany(source => Leaks(source.Key, source.Value).Offenders().Select(offender => $"{source.Key}:{offender}"))
            .ToList();

        Assert.True(offenders.Count == 0, $"{offenders.Count} uses of an exception outside the log. A technical error: ServerError.Details in a "
            + "controller's catch, ServerError.Logged elsewhere. A refusal written for the user: SdkRejection.Text.\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void OnlyTheListedMethodsGiveTheTextOfARefusal()
    {
        var unlisted = Rejections().Select(rejection => $"{rejection.File} {rejection.Use.Method}").ToList();
        var gone = new List<string>();
        foreach (var site in RejectionSites.SelectMany(site => site.Methods.Select(method => $"{site.File} {method}")))
        {
            if (!unlisted.Remove(site)) gone.Add(site);
        }

        Assert.True(unlisted.Count == 0, "SdkRejection.Text outside RejectionSites:\n" + string.Join("\n", unlisted));
        Assert.True(gone.Count == 0, "In RejectionSites, but gone from the source:\n" + string.Join("\n", gone));
    }

    /// <summary>
    /// The text without a logger is for a <c>catch</c> of refusals only, and every type such a <c>catch</c> names is a refusal
    /// for <see cref="SdkRejection"/> too. Else the client loses the text it has had, or the log misses a technical error.
    /// </summary>
    [Fact]
    public void ARefusalWithoutALoggerComesFromACatchOfRefusals()
    {
        var offenders = new List<string>();
        foreach (var (file, rejection) in Rejections().Where(rejection => !rejection.Use.Logs))
        {
            var types = CaughtTypes(Sources.Value[file], rejection.Exception);
            if (types.Count == 0)
            {
                offenders.Add($"{file}:{rejection.Line}: the catch takes any exception; pass the logger");
            }

            offenders.AddRange(types.Where(type => !IsRefusal(type)).Select(type => $"{file}:{rejection.Line}: SdkRejection does not give the text of {type}"));
        }

        Assert.True(offenders.Count == 0, string.Join("\n", offenders));
    }

    [Theory]
    [InlineData("return StatusCode(500, ApiResponse<object>.Error(\"X\", new List<string> { ex.Message }));")]
    [InlineData("return (false, null, \"X\", new List<string> { ex.ToString() });")]
    [InlineData("result.Errors.Add(ex.ToString());")]
    [InlineData("errors.Add($\"Inner: {ex.InnerException.Message}\");")]
    [InlineData("errors.Add($\"Inner: {ex.InnerException?.Message ?? \"none\"}\");")]
    [InlineData("var root = ex.GetBaseException();\n return StatusCode(500, root.Message);")]
    [InlineData("var inner = ex.InnerException;\n while (inner != null) { errors.Add(inner.Message); inner = inner.InnerException; }")]
    [InlineData("failure = ex; }\n if (failure != null) { errors.Add(failure.Message);")]
    [InlineData("errors.Add($\"Zapisz() threw: {ex}\");")]
    [InlineData("errors.Add($\"{string.Join(\"; \", names)} {{x}} {ex.Message}\");")]
    [InlineData("errors.Add($\"\"\"X \"quoted\" {ex.Message}\"\"\");")]
    [InlineData("errors.Add(\"Zapisz() threw: \" + ex);")]
    [InlineData("errors.Add(string.Format(\"{0}\", ex));")]
    [InlineData("return new ObjectResult(new { error = ex });")]
    [InlineData("errors.Add(ex.StackTrace);")]
    [InlineData("errors.Add(ex.Data.ToString());")]
    [InlineData("throw new InvalidOperationException($\"failed: {ex.Message}\", ex);")]
    [InlineData("_logger.LogError(ex, \"X\"); errors.Add(ex.Message);")]
    [InlineData("Describe(ex); }\n catch { }\n }\n string Describe(Exception problem) { try { return problem.Message;")]
    [InlineData("errors.Add(task.Exception?.Message);")]
    [InlineData("var fault = task.Exception;\n errors.Add(fault.Message);")]
    [InlineData("if (ex.InnerException is SqlException { Number: 547 } sql) errors.Add(sql.Message);")]
    [InlineData("if (ex.InnerException is SqlException sql) { errors.Add(sql.Message); }")]
    [InlineData("errors.Add((saved ? ex : null).Message);")]
    [InlineData("return StatusCode(500, ApiResponse<object>.Error(\"X\", ServerError.Details(HttpContext)));")]
    [InlineData("_logger.LogError(\"X: {Message}\", ex.Message); return StatusCode(500, ApiResponse<object>.Error(\"X\", ServerError.Details(HttpContext)));")]
    public void AMutantIsCaught(string mutant)
    {
        Assert.NotEmpty(Action(mutant).Offenders());
    }

    [Theory]
    [InlineData("_logger.LogError(ex, \"X {Message}\", ex.Message);\n return StatusCode(500, ApiResponse<object>.Error(\"X\", ServerError.Details(HttpContext)));")]
    [InlineData("logger?.LogWarning(\n ex,\n $\"X {ex.Message}\");")]
    [InlineData("Console.Error.WriteLine($\"[EF6] {ex}\");")]
    [InlineData("errors.Add($\"name: {SdkRejection.Text(ex, _logger, $\"Setting {name}\")}\");")]
    [InlineData("return ServerError.Mcp(httpContext, _logger, ex, \"X\");")]
    [InlineData("if (ex.ToString().Contains(\"TransakcjaVAT\") || ex.Message.Contains(\"x\")) { errors.Add(\"VAT\"); }")]
    [InlineData("result.Errors.Add(ex.GetType().Name);")]
    [InlineData("failure = ex; }\n if (failure != null) { throw new SaveOutcomeUnknownException(\"x\", null, errors, failure);")]
    [InlineData("throw;")]
    [InlineData("if (ex.InnerException is SqlException sql) { errors.Add($\"SQL error {sql.Number}, {ex.HResult}\"); }")]
    [InlineData("completion.TrySetException(ex);")]
    [InlineData("this.Describe(ex); }\n catch { }\n }\n string Describe(Exception problem) { try { return problem.GetType().Name;")]
    [InlineData("var status = ex switch { ArgumentException when names.Length > 0 => 400, TimeoutException or IOException => 504, _ => 500 };")]
    [InlineData("errors.Add(\"ex.Message\"); // ex.Message")]
    public void AnAllowedUseIsNotCaught(string use)
    {
        Assert.Empty(Action(use).Offenders());
    }

    [Fact]
    public void ARefusalInAnUnlistedMethodIsSeenWithItsMethodAndCatch()
    {
        var rejection = Assert.Single(Action("errors.Add(SdkRejection.Text(ex));").Rejections());

        Assert.Equal("Post", rejection.Method);
        Assert.False(rejection.Logs);
        Assert.Empty(CaughtTypes(new SourceCode("X.cs", string.Empty), rejection.Exception));
    }

    /// <summary>A controller action with <paramref name="body"/> in its <c>catch</c>.</summary>
    private static ExceptionLeaks Action(string body)
    {
        var source = new SourceCode("X.cs", $$"""
            namespace X;

            #region Can't be read as a character literal
            public class XController : ControllerBase
            {
                /* { */ private const char Brace = '{';

                [HttpPost("{id}/x")]
                public async Task<(bool Saved, List<string> Errors)> Post([FromBody] Request request, int id = 0)
                {
                    var names = new[] { "a", @"C:\" };
                    Exception? failure = null;
                    try
                    {
                        Run();
                    }
                    catch (Exception ex)
                    {
                        {{body}}
                    }
                }
            }
            #endregion
            """);
        return new ExceptionLeaks(source, new HashSet<string>(ExceptionLeaks.Takers(source)) { "SaveOutcomeUnknownException" }, new HashSet<string>());
    }

    private static ExceptionLeaks Leaks(string file, SourceCode source) =>
        new(source, Takers.Value, file == JsonInputSites.File ? JsonInputSites.Methods.ToHashSet() : new HashSet<string>());

    private static IEnumerable<(string File, ExceptionLeaks.Rejection Use)> Rejections() =>
        Sources.Value.SelectMany(source => Leaks(source.Key, source.Value).Rejections().Select(use => (source.Key, use)));

    /// <summary>The types the <c>catch</c> or pattern of <paramref name="exception"/> takes; empty for any exception.</summary>
    private static List<string> CaughtTypes(SourceCode source, ExceptionLeaks.Variable exception)
    {
        if (exception.Type is not ("Exception" or "System.Exception")) return new List<string> { exception.Type };

        var filter = exception.Filter;
        if (Regex.Match(filter, @"\bIsRefusal\(") is { Success: true })
        {
            filter = Regex.Match(source.Code, @"\bbool IsRefusal\(Exception \w+\)\s*=>([^;]+);").Groups[1].Value;
        }

        return filter.Contains(" is not ", StringComparison.Ordinal)
            ? new List<string>()
            : Regex.Matches(filter, @"\b(?:is|or)\s+([\w.]+)").Select(type => type.Groups[1].Value).ToList();
    }

    private static bool IsRefusal(string type)
    {
        if (type.StartsWith("InsERT.", StringComparison.Ordinal)) return !type.StartsWith("InsERT.Mox.DataAccess.", StringComparison.Ordinal);

        return SdkRefusals.Contains(type)
            || SdkRejection.AllowedTypes.Any(allowed => allowed.IsAssignableFrom(Type.GetType($"System.{type}") ?? typeof(object)));
    }

    /// <summary><c>src</c> of this repository; <c>NEXO_SOURCE_ROOT</c> points the guard at another one.</summary>
    internal static string SourceRoot()
    {
        if (Environment.GetEnvironmentVariable("NEXO_SOURCE_ROOT") is { Length: > 0 } configured) return configured;

        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "src", "NexoSferaApi.csproj"))) return Path.Combine(current.FullName, "src");
        }

        throw new DirectoryNotFoundException("Could not find the NexoSferaApi source directory.");
    }
}
