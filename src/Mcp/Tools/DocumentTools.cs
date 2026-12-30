using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.ModelDanych;
using InsERT.Mox.ObiektyBiznesowe;
using ModelContextProtocol.Server;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using NexoSferaApi.Services;

namespace NexoSferaApi.Mcp.Tools;

[McpServerToolType]
public class DocumentTools(ISferaService sferaService, ILogger<DocumentTools> logger, IHttpContextAccessor httpContextAccessor)
{
    [McpServerTool, Description("Search documents (invoices, receipts, orders) with filters. Types: FS (sales invoice), FZ (purchase invoice), PA (receipt), ZK (customer order), ZD (supplier order).")]
    public async Task<string> SearchDocuments(
        [Description("Document type filter: FS, FZ, PA, ZK, ZD")] string? type = null,
        [Description("Filter by customer name (partial match)")] string? customerName = null,
        [Description("Start date filter (YYYY-MM-DD)")] string? dateFrom = null,
        [Description("End date filter (YYYY-MM-DD)")] string? dateTo = null,
        [Description("Show only unpaid documents")] bool unpaidOnly = false,
        [Description("Maximum number of results")] int limit = 20)
    {
        try
        {
            return await sferaService.ExecuteWithLockAsync(() =>
            {
                var managerNames = GetManagersForType(type);
                var allDocs = new List<object>();

                foreach (var managerName in managerNames)
                {
                    try
                    {
                        var manager = sferaService.GetManager(managerName);
                        if (manager != null)
                        {
                            var docs = DynamicPropertyHelper.SafeGetAll((object)manager);
                            allDocs.AddRange(docs);
                        }
                    }
                    catch { }
                }

                IEnumerable<object> filtered = allDocs;

                // Date filters
                DateTime? dtFrom = null, dtTo = null;
                if (!string.IsNullOrEmpty(dateFrom) && DateTime.TryParse(dateFrom, out var parsedFrom))
                    dtFrom = parsedFrom;
                if (!string.IsNullOrEmpty(dateTo) && DateTime.TryParse(dateTo, out var parsedTo))
                    dtTo = parsedTo;

                if (dtFrom.HasValue)
                {
                    filtered = filtered.Where(d =>
                    {
                        var data = DynamicPropertyHelper.GetDateTime(d, "DataWydaniaWystawienia")
                            ?? DynamicPropertyHelper.GetDateTime(d, "DataWystawienia");
                        return data.HasValue && data.Value >= dtFrom.Value;
                    });
                }

                if (dtTo.HasValue)
                {
                    filtered = filtered.Where(d =>
                    {
                        var data = DynamicPropertyHelper.GetDateTime(d, "DataWydaniaWystawienia")
                            ?? DynamicPropertyHelper.GetDateTime(d, "DataWystawienia");
                        return data.HasValue && data.Value <= dtTo.Value;
                    });
                }

                // Customer name filter
                if (!string.IsNullOrEmpty(customerName))
                {
                    var nameL = customerName.ToLowerInvariant();
                    filtered = filtered.Where(d =>
                    {
                        var podmiot = DynamicPropertyHelper.GetProperty(d, "Podmiot");
                        if (podmiot == null) return false;
                        var nazwa = (DynamicPropertyHelper.GetString(podmiot, "NazwaSkrocona") ?? "").ToLowerInvariant();
                        return nazwa.Contains(nameL);
                    });
                }

                // Unpaid filter
                if (unpaidOnly)
                {
                    filtered = filtered.Where(d =>
                    {
                        var doZaplaty = DynamicPropertyHelper.GetDecimal(d, "DoZaplaty");
                        if (doZaplaty > 0) return true;
                        var pozostalo = DynamicPropertyHelper.GetDecimal(d, "PozostaloDoZaplaty");
                        return pozostalo > 0;
                    });
                }

                var results = filtered
                    .OrderByDescending(d =>
                        DynamicPropertyHelper.GetDateTime(d, "DataWydaniaWystawienia")
                        ?? DynamicPropertyHelper.GetDateTime(d, "DataWystawienia")
                        ?? DateTime.MinValue)
                    .Take(limit)
                    .Select(d => MapDocumentBasic(d))
                    .ToList();

                return McpToolHelper.Success(results, $"Found {results.Count} documents");
            });
        }
        catch (Exception ex)
        {
            return ServerError.Mcp(httpContextAccessor, logger, ex, "Search failed");
        }
    }

    [McpServerTool, Description("Get full details of a document by ID, including line items and payment info.")]
    public async Task<string> GetDocumentDetails(
        [Description("Document ID")] int documentId,
        [Description("Document type to search in: FS, FZ, PA, ZK, ZD (optional, searches all if omitted)")] string? type = null)
    {
        try
        {
            return await sferaService.ExecuteWithLockAsync(() =>
            {
                var managerNames = GetManagersForType(type);

                dynamic? doc = null;
                foreach (var managerName in managerNames)
                {
                    try
                    {
                        var manager = sferaService.GetManager(managerName);
                        if (manager != null)
                        {
                            doc = DynamicPropertyHelper.FindById((object)manager, documentId);
                            if (doc != null) break;
                        }
                    }
                    catch { }
                }

                if (doc == null)
                    return McpToolHelper.Error($"Document {documentId} not found");

                // Get line items
                var items = new List<object>();
                try
                {
                    var pozycje = DynamicPropertyHelper.GetCollection((object)doc, "Pozycje");
                    foreach (var poz in pozycje)
                    {
                        var pozDane = DynamicPropertyHelper.GetDane(poz);
                        var cena = DynamicPropertyHelper.GetProperty(pozDane, "Cena");
                        var wartosc = DynamicPropertyHelper.GetProperty(pozDane, "Wartosc");

                        items.Add(new
                        {
                            productId = DynamicPropertyHelper.GetNullableInt(pozDane, "AsortymentAktualny", "Id"),
                            productSymbol = DynamicPropertyHelper.GetString(pozDane, "AsortymentAktualny", "Symbol")
                                ?? DynamicPropertyHelper.GetString(pozDane, "AsortymentWybrany", "Symbol"),
                            productName = DynamicPropertyHelper.GetString(pozDane, "AsortymentAktualny", "Nazwa")
                                ?? DynamicPropertyHelper.GetString(pozDane, "AsortymentWybrany", "Nazwa"),
                            quantity = DynamicPropertyHelper.GetDecimal(pozDane, "Ilosc"),
                            unit = DynamicPropertyHelper.GetString(pozDane, "Jednostka", "Symbol"),
                            priceNet = DynamicPropertyHelper.GetDecimal(cena, "NettoPoRabacie"),
                            priceGross = DynamicPropertyHelper.GetDecimal(cena, "BruttoPoRabacie"),
                            valueNet = DynamicPropertyHelper.GetDecimal(wartosc, "NettoPoRabacie"),
                            valueGross = DynamicPropertyHelper.GetDecimal(wartosc, "BruttoPoRabacie"),
                            vatRate = DynamicPropertyHelper.GetString(pozDane, "StawkaVat", "Wartosc"),
                        });
                    }
                }
                catch { }

                var basic = MapDocumentBasic(doc);
                var detail = new
                {
                    basic,
                    notes = DynamicPropertyHelper.GetString(doc, "Uwagi"),
                    paymentMethod = DynamicPropertyHelper.GetString(doc, "FormaPlatnosci", "Nazwa")
                        ?? DynamicPropertyHelper.GetNestedString(doc, "FormaPlatnosci", "Nazwa"),
                    dueDate = DynamicPropertyHelper.GetDateTime(doc, "TerminPlatnosci"),
                    status = DynamicPropertyHelper.GetString(doc, "StatusDokumentu", "Nazwa"),
                    items,
                };

                return McpToolHelper.Success(detail);
            });
        }
        catch (Exception ex)
        {
            return ServerError.Mcp(httpContextAccessor, logger, ex, "Failed to get document details");
        }
    }

    [McpServerTool, Description("Create a sales invoice (Faktura Sprzedazy - FS). Items format: [{\"productSymbol\":\"ABC\",\"quantity\":10,\"priceNet\":100.00}]. All or nothing: an unknown product, another item field or an unknown payment method refuses the invoice and nothing is saved.")]
    public async Task<string> CreateSalesInvoice(
        [Description("Customer ID")] int? customerId = null,
        [Description("Customer NIP (tax number) - used to find customer")] string? customerNip = null,
        [Description("Invoice items as JSON array: [{\"productSymbol\":\"...\",\"quantity\":1,\"priceNet\":100}]")] string items = "[]",
        [Description("Exact name of the payment form in Nexo, letter case ignored (e.g. 'Przelew', 'Gotówka')")] string? paymentMethod = null,
        [Description("Notes/remarks for the invoice")] string? notes = null)
    {
        const string notCreated = "Sales invoice not created; nothing was saved";
        if (customerId == null && string.IsNullOrEmpty(customerNip))
            return McpToolHelper.Error("Provide either customerId or customerNip");

        List<ItemInput>? parsedItems;
        try
        {
            parsedItems = JsonSerializer.Deserialize<List<ItemInput>>(items,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (parsedItems == null || parsedItems.Count == 0)
                return McpToolHelper.Error("Items array is empty");
        }
        catch (JsonException ex)
        {
            return McpToolHelper.Error("Invalid items JSON format", ex.Message);
        }
        catch (Exception ex)
        {
            return ServerError.Mcp(httpContextAccessor, logger, ex, "Invalid items JSON format");
        }

        var requested = Requested(parsedItems!);
        var invalid = DocumentLineProducts.CheckRequest(requested, nameof(CreateSalesInvoice));
        if (invalid.Count > 0) return McpToolHelper.Error(notCreated, string.Join(" ", invalid));

        try
        {
            return await sferaService.ExecuteWithLockAsync(() =>
            {
                var customer = ResolveCustomer(customerId, customerNip, out var customerError);
                if (customer == null) return McpToolHelper.Error(notCreated, customerError);

                var dokumentySprzedazy = sferaService.GetManager("DokumentySprzedazy");
                if (dokumentySprzedazy == null)
                    return McpToolHelper.Error("DokumentySprzedazy manager unavailable");

                var (payment, paymentRefusal) = ResolvePayment(paymentMethod);
                if (paymentRefusal != null) return McpToolHelper.Error(notCreated, paymentRefusal);

                var unresolved = new List<string>();
                var lines = DocumentLineProducts.Resolve(sferaService.GetSfera(), requested, unresolved);
                if (lines == null) return McpToolHelper.Error(notCreated, string.Join(" ", unresolved));

                using var faktura = dokumentySprzedazy.UtworzFaktureSprzedazy();
                dynamic dane = faktura.Dane;

                // The buyer as the REST FS sets it (PodmiotyDokumentu.UstawNabywceWedlugId); refused: nothing is saved.
                var buyerRefused = AssignCustomer(customerId, customer, () => faktura.PodmiotyDokumentu.UstawNabywceWedlugId(customer.Id));
                if (buyerRefused != null) return McpToolHelper.Error("Sales invoice not created", buyerRefused);

                // Set notes
                if (!string.IsNullOrEmpty(notes)) dane.Uwagi = notes;

                // The lines with their prices, then the payment; anything Nexo does not take: nothing is saved
                var refused = Fill((object)faktura, lines, payment);
                if (refused.Count > 0) return McpToolHelper.Error(notCreated, string.Join(" ", refused));

                // Save; a save that throws stays in the log (see SaveFailed)
                bool saved;
                try
                {
                    saved = (bool)faktura.Zapisz();
                }
                catch (Exception saveEx)
                {
                    logger.LogError(saveEx, "MCP CreateSalesInvoice: Zapisz() threw");
                    return SaveFailed("Sales invoice", (object)faktura);
                }

                if (saved)
                {
                    var result = new
                    {
                        id = DynamicPropertyHelper.GetId(dane),
                        number = DynamicPropertyHelper.GetString(dane, "NumerPelny")
                            ?? DynamicPropertyHelper.GetString(dane, "NumerDokumentu"),
                        totalNet = DynamicPropertyHelper.GetDecimal(dane, "WartoscNetto"),
                        totalGross = DynamicPropertyHelper.GetDecimal(dane, "WartoscBrutto"),
                        date = DynamicPropertyHelper.GetDateTime(dane, "DataWydaniaWystawienia")
                            ?? DynamicPropertyHelper.GetDateTime(dane, "DataWystawienia"),
                    };
                    return McpToolHelper.Success(result, "Sales invoice created successfully");
                }

                var errors = CollectErrors(faktura);
                return McpToolHelper.Error("Failed to create sales invoice", string.Join("; ", errors));
            });
        }
        catch (Exception ex)
        {
            return ServerError.Mcp(httpContextAccessor, logger, ex, "Failed to create sales invoice");
        }
    }

    [McpServerTool, Description("Create a receipt (Paragon - PA). Items format: [{\"productSymbol\":\"ABC\",\"quantity\":1,\"priceNet\":100}]. All or nothing: an unknown product, another item field or an unknown payment method refuses the receipt and nothing is saved.")]
    public async Task<string> CreateReceipt(
        [Description("Receipt items as JSON array: [{\"productSymbol\":\"...\",\"quantity\":1,\"priceNet\":100}]")] string items = "[]",
        [Description("Exact name of the payment form in Nexo, letter case ignored (e.g. 'Gotówka', 'Karta')")] string? paymentMethod = null)
    {
        const string notCreated = "Receipt not created; nothing was saved";
        List<ItemInput>? parsedItems;
        try
        {
            parsedItems = JsonSerializer.Deserialize<List<ItemInput>>(items,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (parsedItems == null || parsedItems.Count == 0)
                return McpToolHelper.Error("Items array is empty");
        }
        catch (JsonException ex)
        {
            return McpToolHelper.Error("Invalid items JSON format", ex.Message);
        }
        catch (Exception ex)
        {
            return ServerError.Mcp(httpContextAccessor, logger, ex, "Invalid items JSON format");
        }

        var requested = Requested(parsedItems!);
        var invalid = DocumentLineProducts.CheckRequest(requested, nameof(CreateReceipt));
        if (invalid.Count > 0) return McpToolHelper.Error(notCreated, string.Join(" ", invalid));

        try
        {
            return await sferaService.ExecuteWithLockAsync(() =>
            {
                var dokumentySprzedazy = sferaService.GetManager("DokumentySprzedazy");
                if (dokumentySprzedazy == null)
                    return McpToolHelper.Error("DokumentySprzedazy manager unavailable");

                var (payment, paymentRefusal) = ResolvePayment(paymentMethod);
                if (paymentRefusal != null) return McpToolHelper.Error(notCreated, paymentRefusal);

                var unresolved = new List<string>();
                var lines = DocumentLineProducts.Resolve(sferaService.GetSfera(), requested, unresolved);
                if (lines == null) return McpToolHelper.Error(notCreated, string.Join(" ", unresolved));

                using dynamic paragon = dokumentySprzedazy.UtworzParagon();
                dynamic dane = paragon.Dane;

                // The lines with their prices, then the payment; anything Nexo does not take: nothing is saved
                var refused = Fill((object)paragon, lines, payment);
                if (refused.Count > 0) return McpToolHelper.Error(notCreated, string.Join(" ", refused));

                bool saved;
                try
                {
                    saved = (bool)paragon.Zapisz();
                }
                catch (Exception saveEx)
                {
                    logger.LogError(saveEx, "MCP CreateReceipt: Zapisz() threw");
                    return SaveFailed("Receipt", (object)paragon);
                }

                if (saved)
                {
                    var result = new
                    {
                        id = DynamicPropertyHelper.GetId(dane),
                        number = DynamicPropertyHelper.GetString(dane, "NumerPelny")
                            ?? DynamicPropertyHelper.GetString(dane, "NumerDokumentu"),
                        totalGross = DynamicPropertyHelper.GetDecimal(dane, "WartoscBrutto"),
                    };
                    return McpToolHelper.Success(result, "Receipt created successfully");
                }

                var errors = CollectErrors(paragon);
                return McpToolHelper.Error("Failed to create receipt", string.Join("; ", errors));
            });
        }
        catch (Exception ex)
        {
            return ServerError.Mcp(httpContextAccessor, logger, ex, "Failed to create receipt");
        }
    }

    [McpServerTool, Description("Create a customer order (Zamówienie od Klienta - ZK). Items format: [{\"productSymbol\":\"ABC\",\"quantity\":10,\"priceNet\":100}]. All or nothing: an unknown product or another item field refuses the order and nothing is saved.")]
    public async Task<string> CreateCustomerOrder(
        [Description("Customer ID")] int? customerId = null,
        [Description("Customer NIP (tax number)")] string? customerNip = null,
        [Description("Order items as JSON array: [{\"productSymbol\":\"...\",\"quantity\":1,\"priceNet\":100}]")] string items = "[]",
        [Description("Notes/remarks for the order")] string? notes = null)
    {
        const string notCreated = "Customer order not created; nothing was saved";
        if (customerId == null && string.IsNullOrEmpty(customerNip))
            return McpToolHelper.Error("Provide either customerId or customerNip");

        List<ItemInput>? parsedItems;
        try
        {
            parsedItems = JsonSerializer.Deserialize<List<ItemInput>>(items,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (parsedItems == null || parsedItems.Count == 0)
                return McpToolHelper.Error("Items array is empty");
        }
        catch (JsonException ex)
        {
            return McpToolHelper.Error("Invalid items JSON format", ex.Message);
        }
        catch (Exception ex)
        {
            return ServerError.Mcp(httpContextAccessor, logger, ex, "Invalid items JSON format");
        }

        var requested = Requested(parsedItems!);
        var invalid = DocumentLineProducts.CheckRequest(requested, nameof(CreateCustomerOrder));
        if (invalid.Count > 0) return McpToolHelper.Error(notCreated, string.Join(" ", invalid));

        try
        {
            return await sferaService.ExecuteWithLockAsync(() =>
            {
                var customer = ResolveCustomer(customerId, customerNip, out var customerError);
                if (customer == null) return McpToolHelper.Error(notCreated, customerError);

                var zamowieniaManager = sferaService.GetManager("ZamowieniaOdKlientow");
                if (zamowieniaManager == null)
                    return McpToolHelper.Error("ZamowieniaOdKlientow manager unavailable");

                var unresolved = new List<string>();
                var lines = DocumentLineProducts.Resolve(sferaService.GetSfera(), requested, unresolved);
                if (lines == null) return McpToolHelper.Error(notCreated, string.Join(" ", unresolved));

                using var zamowienie = zamowieniaManager.Utworz();
                dynamic dane = zamowienie.Dane;

                // The customer as POST /api/orders sets it (Dokument.Podmiot); refused: nothing is saved.
                var customerRefused = AssignCustomer(customerId, customer, () => dane.Podmiot = customer);
                if (customerRefused != null) return McpToolHelper.Error("Customer order not created", customerRefused);

                if (!string.IsNullOrEmpty(notes)) dane.Uwagi = notes;

                // A line Nexo does not take: nothing is saved
                var refused = Fill((object)zamowienie, lines, null);
                if (refused.Count > 0) return McpToolHelper.Error(notCreated, string.Join(" ", refused));

                if ((bool)zamowienie.Zapisz())
                {
                    var result = new
                    {
                        id = DynamicPropertyHelper.GetId(dane),
                        number = DynamicPropertyHelper.GetString(dane, "NumerPelny")
                            ?? DynamicPropertyHelper.GetString(dane, "NumerDokumentu"),
                        totalNet = DynamicPropertyHelper.GetDecimal(dane, "WartoscNetto"),
                        totalGross = DynamicPropertyHelper.GetDecimal(dane, "WartoscBrutto"),
                    };
                    return McpToolHelper.Success(result, "Customer order created successfully");
                }

                var errors = CollectErrors(zamowienie);
                return McpToolHelper.Error("Failed to create customer order", string.Join("; ", errors));
            });
        }
        catch (Exception ex)
        {
            return ServerError.Mcp(httpContextAccessor, logger, ex, "Failed to create customer order");
        }
    }

    // --- Helpers ---

    private static object MapDocumentBasic(dynamic doc)
    {
        var podmiot = DynamicPropertyHelper.GetProperty(doc, "Podmiot");
        return new
        {
            id = DynamicPropertyHelper.GetId(doc),
            number = DynamicPropertyHelper.GetString(doc, "NumerPelny")
                ?? DynamicPropertyHelper.GetString(doc, "NumerDokumentu"),
            date = DynamicPropertyHelper.GetDateTime(doc, "DataWydaniaWystawienia")
                ?? DynamicPropertyHelper.GetDateTime(doc, "DataWystawienia"),
            customerName = podmiot != null ? DynamicPropertyHelper.GetString(podmiot, "NazwaSkrocona") : null,
            customerNip = podmiot != null ? DynamicPropertyHelper.GetString(podmiot, "NIP") : null,
            totalNet = DynamicPropertyHelper.GetDecimal(doc, "WartoscNetto"),
            totalGross = DynamicPropertyHelper.GetDecimal(doc, "WartoscBrutto"),
            remaining = DynamicPropertyHelper.GetDecimal(doc, "DoZaplaty") > 0
                ? DynamicPropertyHelper.GetDecimal(doc, "DoZaplaty")
                : DynamicPropertyHelper.GetDecimal(doc, "PozostaloDoZaplaty"),
            status = DynamicPropertyHelper.GetString(doc, "StatusDokumentu", "Nazwa"),
        };
    }

    private static string[] GetManagersForType(string? type)
    {
        return type?.ToUpperInvariant() switch
        {
            "FS" => ["DokumentySprzedazy"],
            "FZ" => ["DokumentyZakupu"],
            "PA" => ["DokumentySprzedazy"],
            "ZK" => ["ZamowieniaOdKlientow"],
            "ZD" => ["ZamowieniaDoDostawcow"],
            _ => ["DokumentySprzedazy", "DokumentyZakupu", "ZamowieniaOdKlientow"],
        };
    }

    /// <summary>
    /// The customer of an MCP document, resolved before the document is created, as the REST endpoints resolve it
    /// (<see cref="CustomerReader.ContractorByIdOrNip"/>): by id, else by NIP normalised on both sides; several cards with
    /// the NIP give the active one, else a refusal naming them. With both, the id's card must hold that NIP (checked by
    /// the shared resolver, as on REST). Null with <paramref name="error"/> when there is none.
    /// </summary>
    private Podmiot? ResolveCustomer(int? customerId, string? customerNip, out string error)
    {
        var errors = new List<string>();
        var customer = CustomerReader.ContractorByIdOrNip(sferaService.GetSfera(), customerId, customerNip, "customerId", "customerNip", errors);
        error = errors.Count > 0 ? string.Join("; ", errors) : "Provide either customerId or customerNip";
        return customer;
    }

    /// <summary>
    /// Puts the resolved customer on the document; Nexo's refusal (an inactive card, a card blocked for documents) is
    /// returned instead of saving the document without its customer.
    /// </summary>
    private string? AssignCustomer(int? customerId, Podmiot customer, Action assign)
    {
        try
        {
            assign();
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var refused = CustomerNipRules.RefusedOnDocumentMessage(customerId.HasValue ? "customerId" : "customerNip", customer.Id,
                SdkRejection.Text(ex, logger, $"MCP: setting customer {customer.Id}"));
            logger.LogWarning(ex, "MCP {Refusal}", refused);
            return refused;
        }
    }

    /// <summary>The payment form a tool call names, as <see cref="RequestedPayment.Resolve"/> found it.</summary>
    private sealed record Payment(FormaPlatnosci Form, RequestedPaymentRules.Form Facts, RequestedPaymentRules.Request Request);

    /// <summary>
    /// The payment form with exactly that name, before the document is created (<see cref="RequestedPayment.Resolve"/>, as
    /// the REST FS and PA): the tools used to take the first form whose name contained the text, or none. Both null: the
    /// call names no form.
    /// </summary>
    private (Payment? Payment, string? Refusal) ResolvePayment(string? paymentMethod)
    {
        var request = new RequestedPaymentRules.Request(null, paymentMethod, null, null, null);
        if (!request.Named) return (null, null);

        var (form, facts, refusal) = RequestedPayment.Resolve(sferaService.GetSfera(), request, DateTime.Today);
        return form != null && facts != null && refusal == null
            ? (new Payment(form, facts, request), null)
            : (null, refusal ?? $"paymentMethod: {paymentMethod} could not be read from Nexo.");
    }

    /// <summary>The items of a tool call as the document lines <see cref="DocumentLineProducts"/> checks and matches.</summary>
    private static List<CreateDocumentItemRequest> Requested(List<ItemInput> items) =>
        items.Select(item => item == null ? null! : new CreateDocumentItemRequest
        {
            ProductSymbol = item.ProductSymbol,
            Quantity = item.Quantity,
            PriceNet = item.PriceNet,
        }).ToList();

    /// <summary>
    /// Adds the lines (<see cref="DocumentLineProducts.Add"/>), recalculates and adds the requested payment for the total.
    /// Returns why the document may not be saved; empty when it holds everything the call asked for. A price used to go to
    /// <c>PozycjaDokumentu.Dane</c>, which does not exist: the line stayed on the document with the card's price.
    /// </summary>
    private List<string> Fill(object document, List<DocumentLineProducts.Line> lines, Payment? payment)
    {
        var refused = DocumentLineProducts.Add(document, lines);
        if (refused.Count > 0) return refused;

        try
        {
            ((dynamic)document).Przelicz();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "MCP: Przelicz() failed");
        }

        if (payment == null) return refused;

        var (added, refusal) = RequestedPayment.Add(document, payment.Form, payment.Facts, payment.Request, logger, "MCP");
        return refusal != null
            ? new List<string> { refusal }
            : RequestedPayment.CheckBeforeSave(((IDokumentSprzedazy)document).Dane, added, payment.Facts, payment.Request);
    }

    /// <summary>
    /// Answer to a save that threw: the validation messages of the document when Nexo has any, otherwise a pointer to
    /// the bridge log. The exception text (SDK internals, SQL) stays in the log.
    /// </summary>
    private static string SaveFailed(string document, object businessObject)
    {
        var errors = businessObject is IObiektBiznesowy typed ? SdkErrors.Of(typed) : new List<string>();
        return McpToolHelper.Error($"{document} save failed; the bridge log has the details",
            errors.Count > 0 ? string.Join("; ", errors) : null);
    }

    private static List<string> CollectErrors(dynamic document)
    {
        var errors = new List<string>();
        try
        {
            foreach (var err in document.WypiszBledy())
                errors.Add(err.ToString());
        }
        catch { }
        return errors;
    }

    /// <summary>One item of a tool call. Any other field (a unit, a discount) refuses the call: it would be left out.</summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private record ItemInput
    {
        public string ProductSymbol { get; init; } = "";
        public decimal Quantity { get; init; } = 1;
        public decimal? PriceNet { get; init; }
    }
}
