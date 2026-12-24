using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NexoSferaApi.Filters;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using NexoSferaApi.Models.Responses;
using NexoSferaApi.Services;
using NexoSferaApi.Helpers;

namespace NexoSferaApi.Controllers;

/// <summary>
/// Commercial documents (Faktury, Paragony, Korekty) management endpoints
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize]
[Tags("Documents")]
public class DocumentsController : ControllerBase
{
    private readonly ISferaService _sferaService;
    private readonly ILogger<DocumentsController> _logger;
    private readonly StockValidationHelper _stockHelper;
    private readonly IConfiguration _configuration;

    public DocumentsController(
        ISferaService sferaService,
        ILogger<DocumentsController> logger,
        StockValidationHelper stockHelper,
        IConfiguration configuration)
    {
        _sferaService = sferaService;
        _logger = logger;
        _stockHelper = stockHelper;
        _configuration = configuration;
    }

    /// <summary>
    /// Determines if a document type should NOT have import remarks added.
    /// Only standard invoices and receipts should skip "Import ILUO" remarks.
    /// </summary>
    private bool ShouldSkipImportRemarks(DocumentType documentType)
    {
        return documentType == DocumentType.SalesInvoice ||
               documentType == DocumentType.PurchaseInvoice ||
               documentType == DocumentType.Receipt ||
               documentType == DocumentType.SalesInvoiceCorrection ||
               documentType == DocumentType.PurchaseInvoiceCorrection;
    }

    /// <summary>
    /// Determines if import remarks should be skipped for specialized invoice and receipt types.
    /// Used for document types like advance invoices, VAT margin invoices, and receipt returns
    /// that don't have a direct DocumentType enum value but should still skip import remarks.
    /// </summary>
    private bool ShouldSkipImportRemarksForContext(string context)
    {
        // Skip remarks only for specialized invoice and receipt types
        return context.Contains("Invoice", StringComparison.OrdinalIgnoreCase) ||
               context.Contains("Receipt", StringComparison.OrdinalIgnoreCase) ||
               context.Contains("Paragon", StringComparison.OrdinalIgnoreCase) ||
               context.Contains("Faktura", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Explore properties of a single Document entity (debug endpoint)
    /// </summary>
    [HttpGet("debug/properties/{id}")]
    [DevelopmentOnly]
    public async Task<ActionResult<object>> GetDocumentProperties(int id)
    {
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var dokumentyManager = _sferaService.GetManager("Dokumenty");
                if (dokumentyManager == null)
                {
                    return (object)new { ManagerMissing = true, NotFound = false, Id = id };
                }

                dynamic? dokument = DynamicPropertyHelper.FindById(dokumentyManager, id);

                if (dokument == null)
                {
                    return (object)new { ManagerMissing = false, NotFound = true, Id = id };
                }

                Type dokumentType = dokument.GetType();
                var properties = new Dictionary<string, object>();

                foreach (var prop in dokumentType.GetProperties())
                {
                    try
                    {
                        var value = prop.GetValue(dokument);
                        var valueType = value?.GetType().Name ?? "null";

                        if (value != null && value.GetType().Name.Contains("Collection"))
                        {
                            try
                            {
                                int count = 0;
                                foreach (var _ in (dynamic)value) count++;
                                properties[prop.Name] = new { Type = valueType, Count = count };
                            }
                            catch
                            {
                                properties[prop.Name] = new { Type = valueType, Value = "Collection (error reading)" };
                            }
                        }
                        else if (value != null && !prop.PropertyType.IsPrimitive && prop.PropertyType != typeof(string)
                                 && prop.PropertyType != typeof(DateTime) && prop.PropertyType != typeof(decimal)
                                 && !prop.PropertyType.IsEnum && prop.PropertyType != typeof(Guid))
                        {
                            properties[prop.Name] = new { Type = valueType, Value = "Complex object" };
                        }
                        else
                        {
                            properties[prop.Name] = new { Type = valueType, Value = value?.ToString() ?? "null" };
                        }
                    }
                    catch (Exception ex)
                    {
                        properties[prop.Name] = new { Error = "Diagnostic operation failed." };
                    }
                }

                return (object)new
                {
                    ManagerMissing = false,
                    NotFound = false,
                    Id = id,
                    EntityType = dokumentType.FullName,
                    PropertyCount = properties.Count,
                    Properties = properties.OrderBy(x => x.Key).ToDictionary(x => x.Key, x => x.Value)
                };
            });

            dynamic r = result!;
            if (r.ManagerMissing == true)
                return StatusCode(500, new { Error = "Failed to get Dokumenty manager" });
            if (r.NotFound == true)
                return NotFound(new { Error = $"Document {id} not found" });

            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError("Document diagnostic endpoint failed with exception type {ExceptionType}", ex.GetType().Name);
            return StatusCode(500, new { Error = "Diagnostic operation failed." });
        }
    }

    /// <summary>
    /// Debug: Discover all properties and their values on line items (Pozycje) of a document.
    /// Searches across all document managers (FS, FZ, ZK, ZD, WZ, PZ, Oferty, etc.)
    /// Use this to find the correct property names for item mapping.
    /// </summary>
    [HttpGet("debug/item-properties/{id}")]
    [DevelopmentOnly]
    public async Task<ActionResult<object>> GetDocumentItemProperties(int id, [FromQuery] string? manager = null)
    {
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                // Search across all manager types to find the document
                var managerNames = !string.IsNullOrEmpty(manager)
                    ? new[] { manager }
                    : new[] { "DokumentySprzedazy", "DokumentyZakupu", "ZamowieniaOdKlientow",
                              "ZamowieniaDoDostawcow", "Oferty", "WydaniaZewnetrzne",
                              "PrzyjeciaZewnetrzne", "RozchodyWewnetrzne", "PrzychodyWewnetrzne",
                              "WydaniaMiedzymagazynowe" };

                dynamic? dokument = null;
                string? foundInManager = null;

                foreach (var mgrName in managerNames)
                {
                    try
                    {
                        var mgr = _sferaService.GetManager(mgrName);
                        if (mgr == null) continue;
                        var found = DynamicPropertyHelper.FindById((object)mgr, id);
                        if (found != null)
                        {
                            dokument = found;
                            foundInManager = mgrName;
                            break;
                        }
                    }
                    catch { }
                }

                if (dokument == null)
                    return (object)new { Error = $"Document {id} not found in any manager", NotFound = true };

                // Get Pozycje collection
                var pozycje = DynamicPropertyHelper.GetCollection((object)dokument, "Pozycje");
                if (pozycje.Count == 0)
                    return new { Id = id, Manager = foundInManager, ItemCount = 0, Message = "No line items found", NotFound = false };

                // Inspect first item's properties with values
                var firstItem = pozycje[0];
                Type itemType = firstItem.GetType();
                var props = new Dictionary<string, object>();

                // Check direct properties
                foreach (var prop in itemType.GetProperties())
                {
                    try
                    {
                        var value = prop.GetValue(firstItem);
                        var valueType = value?.GetType().Name ?? "null";

                        if (value == null)
                        {
                            props[prop.Name] = new { Type = prop.PropertyType.Name, Value = (string?)null, Source = "direct" };
                        }
                        else if (value.GetType().Name.Contains("Collection"))
                        {
                            try
                            {
                                int count = 0;
                                foreach (var _ in (dynamic)value) count++;
                                props[prop.Name] = new { Type = valueType, Count = count, Source = "direct" };
                            }
                            catch
                            {
                                props[prop.Name] = new { Type = valueType, Value = "Collection (error)", Source = "direct" };
                            }
                        }
                        else if (prop.PropertyType.IsPrimitive || prop.PropertyType == typeof(string)
                                 || prop.PropertyType == typeof(DateTime) || prop.PropertyType == typeof(DateTime?)
                                 || prop.PropertyType == typeof(decimal) || prop.PropertyType == typeof(decimal?)
                                 || prop.PropertyType == typeof(Guid) || prop.PropertyType.IsEnum)
                        {
                            props[prop.Name] = new { Type = valueType, Value = value.ToString(), Source = "direct" };
                        }
                        else
                        {
                            // For complex objects, try to extract useful sub-properties
                            var subProps = new Dictionary<string, string?>();
                            try
                            {
                                var subType = value.GetType();
                                foreach (var subProp in subType.GetProperties())
                                {
                                    if (subProp.PropertyType.IsPrimitive || subProp.PropertyType == typeof(string)
                                        || subProp.PropertyType == typeof(decimal) || subProp.PropertyType == typeof(decimal?)
                                        || subProp.PropertyType == typeof(DateTime) || subProp.PropertyType == typeof(DateTime?)
                                        || subProp.PropertyType.IsEnum || subProp.PropertyType == typeof(Guid))
                                    {
                                        try
                                        {
                                            var subVal = subProp.GetValue(value);
                                            subProps[subProp.Name] = subVal?.ToString();
                                        }
                                        catch { subProps[subProp.Name] = "(error)"; }
                                    }
                                }
                            }
                            catch { }

                            props[prop.Name] = new { Type = valueType, SubProperties = subProps, Source = "direct" };
                        }
                    }
                    catch (Exception ex)
                    {
                        props[prop.Name] = new { Error = "Diagnostic operation failed.", Source = "direct" };
                    }
                }

                // Also check .Dane sub-object properties
                var daneProps = new Dictionary<string, object>();
                try
                {
                    var daneObj = DynamicPropertyHelper.GetProperty(firstItem, "Dane");
                    if (daneObj != null)
                    {
                        Type daneType = ((object)daneObj).GetType();
                        foreach (var prop in daneType.GetProperties())
                        {
                            try
                            {
                                var value = prop.GetValue(daneObj);
                                if (value != null && (prop.PropertyType.IsPrimitive || prop.PropertyType == typeof(string)
                                    || prop.PropertyType == typeof(decimal) || prop.PropertyType == typeof(decimal?)
                                    || prop.PropertyType == typeof(DateTime) || prop.PropertyType == typeof(DateTime?)
                                    || prop.PropertyType.IsEnum))
                                {
                                    daneProps[prop.Name] = new { Type = value.GetType().Name, Value = value.ToString() };
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch { }

                return (object)new
                {
                    DocumentId = id,
                    Manager = foundInManager,
                    ItemCount = pozycje.Count,
                    FirstItemType = itemType.FullName,
                    PropertyCount = props.Count,
                    Properties = props.OrderBy(x => x.Key).ToDictionary(x => x.Key, x => x.Value),
                    DaneProperties = daneProps.Count > 0 ? daneProps.OrderBy(x => x.Key).ToDictionary(x => x.Key, x => x.Value) : null,
                    NotFound = false
                };
            });

            if (result is { } r && DynamicPropertyHelper.GetBool(r, "NotFound"))
                return NotFound(result);

            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError("Document diagnostic endpoint failed with exception type {ExceptionType}", ex.GetType().Name);
            return StatusCode(500, new { Error = "Diagnostic operation failed." });
        }
    }

    /// <summary>
    /// Get documents with filtering (lightweight list view)
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<PagedResponse<DocumentListItemDto>>> GetDocuments([FromQuery] DocumentQueryRequest query)
    {
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var dokumentyManager = _sferaService.GetManager("Dokumenty");
                if (dokumentyManager == null)
                {
                    return (PagedResponse<DocumentListItemDto>?)null;
                }

                var sfera = _sferaService.GetSfera();

                // Delta sync: only the changed documents are loaded (one SQL query over the header and settlement change
                // times) instead of the whole table; the filters below run on them unchanged. The dynamic members
                // DataModyfikacji/Anulowany do not exist.
                var allDokumenty = query.ModifiedSince.HasValue
                    ? DocumentReader.ChangedDocuments(sfera, query.ModifiedSince.Value).Cast<object>().ToList()
                    : DynamicPropertyHelper.SafeGetAll((object)dokumentyManager);

                if (query.IsCanceled.HasValue)
                {
                    var canceled = DocumentReader.CanceledIds(sfera);
                    allDokumenty = allDokumenty.Where(d => canceled.Contains(DynamicPropertyHelper.GetId(d)) == query.IsCanceled.Value).ToList();
                }

                // Apply filters
                allDokumenty = ApplyDocumentFilters(allDokumenty, query);

                var totalCount = allDokumenty.Count;

                // Sort and paginate
                var sortBy = query.SortBy?.ToLowerInvariant();
                var sortedItems = sortBy is "modified_asc" or "modified_desc"
                    ? SortByModification(allDokumenty, ModificationStamps(sfera, allDokumenty, query.ModifiedSince.HasValue), sortBy == "modified_desc")
                    : ApplyDocumentSorting(allDokumenty, query.SortBy);
                var items = sortedItems
                    .Skip((query.Page - 1) * query.PageSize)
                    .Take(query.PageSize)
                    .ToList();

                var mappedItems = new List<DocumentListItemDto>();
                foreach (var item in items)
                {
                    try
                    {
                        if (item != null)
                        {
                            mappedItems.Add(MapToListItemDto(item));
                        }
                    }
                    catch (Exception mapEx)
                    {
                        _logger.LogWarning(mapEx, "Failed to map document, skipping");
                    }
                }

                try
                {
                    DocumentReader.ApplyStamps(mappedItems, DocumentReader.Stamps(sfera, mappedItems.Select(i => i.Id).ToList()));
                }
                catch (Exception stampEx)
                {
                    // Stamps are additive; leave them null rather than failing the list.
                    _logger.LogWarning(stampEx, "Could not read document header stamps");
                }

                FillBranchSymbols(sfera, mappedItems);

                return (PagedResponse<DocumentListItemDto>?)new PagedResponse<DocumentListItemDto>
                {
                    Data = mappedItems,
                    Page = query.Page,
                    PageSize = query.PageSize,
                    TotalCount = totalCount
                };
            });

            if (result == null)
            {
                return StatusCode(500, ApiResponse<object>.Error("Failed to get Dokumenty manager"));
            }

            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting documents");
            return StatusCode(500, ApiResponse<object>.Error("Error retrieving documents", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// branchSymbol of list rows from one read of the organisational units (DocumentBranch); additive like the stamps, so a
    /// failure leaves the symbols null instead of failing the list.
    /// </summary>
    private void FillBranchSymbols(InsERT.Moria.Sfera.Uchwyt sfera, List<DocumentListItemDto> items)
    {
        try
        {
            DocumentBranch.FillSymbols(sfera, items);
        }
        catch (Exception branchEx)
        {
            _logger.LogWarning(branchEx, "Could not read the organisational units for the documents' branch symbols");
        }
    }

    private static List<object> ApplyDocumentFilters(List<object> documents, DocumentQueryRequest query)
    {
        // Symbol filter
        if (!string.IsNullOrEmpty(query.Symbol))
        {
            documents = documents.Where(d =>
            {
                var symbol = DynamicPropertyHelper.GetString(d, "Symbol");
                return symbol != null && symbol.Equals(query.Symbol, StringComparison.OrdinalIgnoreCase);
            }).ToList();
        }

        // Branch filter: the document's organisational unit (Dokument.MiejsceWprowadzeniaId, a column of the loaded row)
        if (query.BranchId.HasValue)
        {
            documents = documents.Where(d => DocumentBranch.Id(d) == query.BranchId.Value).ToList();
        }

        // Search filter
        if (!string.IsNullOrEmpty(query.Search))
        {
            var search = query.Search.ToLower();
            documents = documents.Where(d =>
            {
                var symbol = DynamicPropertyHelper.GetString(d, "Symbol")?.ToLower() ?? "";
                var numer = DynamicPropertyHelper.GetString(d, "NumerWewnetrzny", "PelnaSygnatura")?.ToLower() ?? "";
                var numerZew = DynamicPropertyHelper.GetString(d, "NumerZewnetrzny")?.ToLower() ?? "";
                var klient = DynamicPropertyHelper.GetString(d, "Podmiot", "NazwaSkrocona")?.ToLower() ?? "";
                var nip = DynamicPropertyHelper.GetString(d, "Podmiot", "NIP")?.ToLower() ?? "";

                return symbol.Contains(search) || numer.Contains(search) ||
                       numerZew.Contains(search) || klient.Contains(search) || nip.Contains(search);
            }).ToList();
        }

        // Issue date range filter
        if (query.DateFrom.HasValue)
        {
            documents = documents.Where(d =>
            {
                var data = DynamicPropertyHelper.GetDateTime(d, "DataWydaniaWystawienia") ??
                           DynamicPropertyHelper.GetDateTime(d, "DataWystawienia");
                return data.HasValue && data.Value >= query.DateFrom.Value;
            }).ToList();
        }

        if (query.DateTo.HasValue)
        {
            documents = documents.Where(d =>
            {
                var data = DynamicPropertyHelper.GetDateTime(d, "DataWydaniaWystawienia") ??
                           DynamicPropertyHelper.GetDateTime(d, "DataWystawienia");
                return data.HasValue && data.Value <= query.DateTo.Value;
            }).ToList();
        }

        // Sale date range filter
        if (query.SaleDateFrom.HasValue)
        {
            documents = documents.Where(d =>
            {
                var data = DynamicPropertyHelper.GetDateTime(d, "DataSprzedazy");
                return data.HasValue && data.Value >= query.SaleDateFrom.Value;
            }).ToList();
        }

        if (query.SaleDateTo.HasValue)
        {
            documents = documents.Where(d =>
            {
                var data = DynamicPropertyHelper.GetDateTime(d, "DataSprzedazy");
                return data.HasValue && data.Value <= query.SaleDateTo.Value;
            }).ToList();
        }

        // Due date range filter
        if (query.DueDateFrom.HasValue)
        {
            documents = documents.Where(d =>
            {
                var data = GetDocumentDueDate(d);
                return data.HasValue && data.Value >= query.DueDateFrom.Value;
            }).ToList();
        }

        if (query.DueDateTo.HasValue)
        {
            documents = documents.Where(d =>
            {
                var data = GetDocumentDueDate(d);
                return data.HasValue && data.Value <= query.DueDateTo.Value;
            }).ToList();
        }

        // Customer filters
        if (query.CustomerId.HasValue)
        {
            documents = documents.Where(d =>
            {
                var podmiotId = DynamicPropertyHelper.GetNullableInt(d, "PodmiotId") ??
                                DynamicPropertyHelper.GetNullableInt(d, "Podmiot", "Id");
                return podmiotId == query.CustomerId.Value;
            }).ToList();
        }

        if (!string.IsNullOrEmpty(query.CustomerNIP))
        {
            documents = documents.Where(d =>
            {
                var nip = DynamicPropertyHelper.GetString(d, "Podmiot", "NIP");
                return nip != null && nip.Equals(query.CustomerNIP, StringComparison.OrdinalIgnoreCase);
            }).ToList();
        }

        // Status filters
        if (query.StatusId.HasValue)
        {
            documents = documents.Where(d =>
            {
                var statusId = DynamicPropertyHelper.GetNullableInt(d, "StatusDokumentuId") ??
                               DynamicPropertyHelper.GetNullableInt(d, "Status", "Id");
                return statusId == query.StatusId.Value;
            }).ToList();
        }

        if (!string.IsNullOrEmpty(query.Status))
        {
            documents = documents.Where(d =>
            {
                var status = DynamicPropertyHelper.GetString(d, "StatusDokumentu", "Symbol");
                return status != null && status.Equals(query.Status, StringComparison.OrdinalIgnoreCase);
            }).ToList();
        }

        // Warehouse filters
        if (query.WarehouseId.HasValue)
        {
            documents = documents.Where(d =>
            {
                var magId = DynamicPropertyHelper.GetNullableInt(d, "MagazynId") ??
                            DynamicPropertyHelper.GetNullableInt(d, "Magazyn", "Id");
                return magId == query.WarehouseId.Value;
            }).ToList();
        }

        if (!string.IsNullOrEmpty(query.WarehouseSymbol))
        {
            documents = documents.Where(d =>
            {
                var symbol = DynamicPropertyHelper.GetString(d, "Magazyn", "Symbol");
                return symbol != null && symbol.Equals(query.WarehouseSymbol, StringComparison.OrdinalIgnoreCase);
            }).ToList();
        }

        // Currency filter
        if (!string.IsNullOrEmpty(query.Currency))
        {
            documents = documents.Where(d =>
            {
                var currency = DynamicPropertyHelper.GetString(d, "Waluta", "Symbol") ?? "PLN";
                return currency.Equals(query.Currency, StringComparison.OrdinalIgnoreCase);
            }).ToList();
        }

        // Amount range filters
        if (query.MinAmount.HasValue)
        {
            documents = documents.Where(d =>
            {
                var amount = DynamicPropertyHelper.GetDecimal(d, "WartoscBrutto");
                return amount >= query.MinAmount.Value;
            }).ToList();
        }

        if (query.MaxAmount.HasValue)
        {
            documents = documents.Where(d =>
            {
                var amount = DynamicPropertyHelper.GetDecimal(d, "WartoscBrutto");
                return amount <= query.MaxAmount.Value;
            }).ToList();
        }

        // Payment status filters
        if (query.PaidOnly)
        {
            documents = documents.Where(d =>
            {
                var amountToPay = DynamicPropertyHelper.GetDecimal(d, "KwotaDoZaplaty");
                return amountToPay <= 0;
            }).ToList();
        }

        if (query.UnpaidOnly)
        {
            documents = documents.Where(d =>
            {
                var amountToPay = DynamicPropertyHelper.GetDecimal(d, "KwotaDoZaplaty");
                return amountToPay > 0;
            }).ToList();
        }

        if (query.OverdueOnly)
        {
            documents = documents.Where(d =>
            {
                var amountToPay = DynamicPropertyHelper.GetDecimal(d, "KwotaDoZaplaty");
                var dueDate = GetDocumentDueDate(d);
                return amountToPay > 0 && dueDate.HasValue && dueDate.Value < DateTime.Today;
            }).ToList();
        }

        // Canceled filter: applied in GetDocuments from StatusDokumentu.Uniewazniony (one SQL query).

        // KSeF status filter
        if (!string.IsNullOrEmpty(query.KsefStatus))
        {
            documents = documents.Where(d =>
            {
                var ksefNumber = DynamicPropertyHelper.GetString(d, "NumerKSeF");
                var ksefStatus = DynamicPropertyHelper.GetString(d, "StatusKSeF");

                return query.KsefStatus.ToLower() switch
                {
                    "sent" => !string.IsNullOrEmpty(ksefNumber),
                    "not_sent" => string.IsNullOrEmpty(ksefNumber),
                    "error" => ksefStatus?.ToLower().Contains("error") == true ||
                               ksefStatus?.ToLower().Contains("blad") == true,
                    _ => true
                };
            }).ToList();
        }

        return documents;
    }

    /// <summary>Largest delta result whose stamps are read by id; a bigger one reads the stamps of every document.</summary>
    private const int MaxStampIdsPerQuery = 2000;

    /// <summary>
    /// Stamps for sorting: of the listed documents only when the list is a delta (usually a handful), otherwise of every
    /// document (one projection over the id and header columns).
    /// </summary>
    private static IReadOnlyDictionary<int, DocumentReader.Stamp> ModificationStamps(InsERT.Moria.Sfera.Uchwyt sfera, List<object> documents, bool isDelta) =>
        isDelta && documents.Count <= MaxStampIdsPerQuery
            ? DocumentReader.Stamps(sfera, documents.Select(d => (int)DynamicPropertyHelper.GetId(d)).ToList())
            : DocumentReader.AllStamps(sfera);

    /// <summary>Orders by the latest of the document and settlement change times (documents without stamps last).</summary>
    private static IEnumerable<object> SortByModification(List<object> documents, IReadOnlyDictionary<int, DocumentReader.Stamp> stamps, bool descending)
    {
        DateTimeOffset Key(object d)
        {
            if (!stamps.TryGetValue(DynamicPropertyHelper.GetId(d), out var s)) return DateTimeOffset.MinValue;
            var document = s.ModifiedAt ?? DateTimeOffset.MinValue;
            var settlement = s.SettlementModifiedAt ?? DateTimeOffset.MinValue;
            return document > settlement ? document : settlement;
        }

        return descending
            ? documents.OrderByDescending(Key).ThenByDescending(d => (int)DynamicPropertyHelper.GetId(d))
            : documents.OrderBy(Key).ThenBy(d => (int)DynamicPropertyHelper.GetId(d));
    }

    private static IEnumerable<object> ApplyDocumentSorting(List<object> documents, string sortBy)
    {
        return sortBy?.ToLower() switch
        {
            "date_asc" => documents.OrderBy(d =>
                DynamicPropertyHelper.GetDateTime(d, "DataWydaniaWystawienia") ??
                DynamicPropertyHelper.GetDateTime(d, "DataWystawienia") ?? DateTime.MinValue),

            "amount_desc" => documents.OrderByDescending(d =>
                DynamicPropertyHelper.GetDecimal(d, "WartoscBrutto")),

            "amount_asc" => documents.OrderBy(d =>
                DynamicPropertyHelper.GetDecimal(d, "WartoscBrutto")),

            "number_desc" => documents.OrderByDescending(d =>
                DynamicPropertyHelper.GetString(d, "NumerWewnetrzny", "PelnaSygnatura") ?? ""),

            "number_asc" => documents.OrderBy(d =>
                DynamicPropertyHelper.GetString(d, "NumerWewnetrzny", "PelnaSygnatura") ?? ""),

            "customer_asc" => documents.OrderBy(d =>
                DynamicPropertyHelper.GetString(d, "Podmiot", "NazwaSkrocona") ?? ""),

            "customer_desc" => documents.OrderByDescending(d =>
                DynamicPropertyHelper.GetString(d, "Podmiot", "NazwaSkrocona") ?? ""),

            _ => documents.OrderByDescending(d =>
                DynamicPropertyHelper.GetDateTime(d, "DataWydaniaWystawienia") ??
                DynamicPropertyHelper.GetDateTime(d, "DataWystawienia") ?? DateTime.MinValue)
        };
    }

    /// <summary>
    /// Settlement state of many documents: paid, remaining, due date and overdue instalments (Dokument.Rozrachunek)
    /// </summary>
    /// <remarks>
    /// One SQL query for the page and one count; every filter runs in SQL. Read only.
    /// Example: <c>GET /api/documents/settlements?symbols=FS,KFS&amp;type=Receivable&amp;overdue=true&amp;sortBy=due_date</c>
    /// </remarks>
    [HttpGet("settlements")]
    public async Task<ActionResult<PagedResponse<DocumentSettlementStateDto>>> GetDocumentSettlements([FromQuery] DocumentSettlementQueryRequest query)
    {
        var errors = DocumentSettlementReader.Validate(query, out var ids);
        if (errors.Count > 0)
        {
            return BadRequest(ApiResponse<object>.Error("Invalid settlement query", errors));
        }

        try
        {
            var response = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var (totalCount, items) = DocumentSettlementReader.Read(_sferaService.GetSfera(), query, ids, DateTime.Today);
                return new PagedResponse<DocumentSettlementStateDto>
                {
                    Data = items,
                    Page = query.Page,
                    PageSize = query.PageSize,
                    TotalCount = totalCount
                };
            });

            return Ok(response);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading document settlements");
            return StatusCode(500, ApiResponse<object>.Error("Error reading document settlements", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>Issue date the document data shows now. Typed on purpose: a <c>dynamic</c> argument makes the result dynamic.</summary>
    private static DateTime? ReadIssueDate(object dane) =>
        DynamicPropertyHelper.GetDateTime(dane, "DataWydaniaWystawienia")
        ?? DynamicPropertyHelper.GetDateTime(dane, "DataWystawienia")
        ?? DynamicPropertyHelper.GetDateTime(dane, "DataDokumentu");

    /// <summary>The error when reserving a stated number moved the issue date away from the requested one; else null.</summary>
    private static string? IssueDateMoved(ExplicitDocumentNumber explicitNumber, object dane, DateTime requested)
    {
        var current = ReadIssueDate(dane);
        return current.HasValue && current.Value.Date != requested.Date
            ? $"{ExplicitDocumentNumber.Field} {explicitNumber.Number}: Nexo moved the issue date to {current.Value:yyyy-MM-dd} while reserving the number"
            : null;
    }

    /// <summary>
    /// What the document write endpoints of this bridge apply, so clients do not send a field an older bridge would ignore.
    /// </summary>
    /// <remarks>
    /// <c>explicitDocumentNumber</c> lists the endpoints (relative to <c>/api/documents</c>) that apply <c>documentNumber</c>.
    /// A bridge without this endpoint (404) applies it nowhere. <c>tenantBranch</c> lists the endpoints that create the
    /// document in the API key's branch (<c>DefaultBranch</c>) and refuse it in any other; a bridge without the entry
    /// may put a branch key's document in the default branch. <c>documentNumberExtension</c> lists the endpoints that apply
    /// the manual extension of a stated number ("IT" in FS 2025/03/2/IT); every other endpoint refuses the field.
    /// <c>requestBranch</c> lists the endpoints (as paths) that create the document in the branch the request names in
    /// <c>branchSymbol</c>, when the API key may name it; every other endpoint refuses the field. <c>bankSettlement</c>
    /// lists the payment endpoints (as paths) that settle documents (<c>settlements</c>, <c>externalReference</c>,
    /// <c>dryRun</c>); a bridge without the entry refuses settling or ignores those fields. <c>bankSettlementOptions</c>
    /// names their optional fields (<c>allowUnsettledRemainder</c>; a bridge without it refuses amounts that add up to less
    /// than the payment; <c>vatAmount</c>, the VAT part of a split payment: a bridge without it ignores the field, and
    /// Nexo refuses the payment or, on a BW, may make up the amount). <c>bankOperationSettlement</c> lists the endpoint
    /// that settles an existing bank operation, and <c>documentSettlement</c> the one that settles documents against each
    /// other (<c>documentSettlementKinds</c>);
    /// a bridge without them has no such endpoint (404). <c>documentSettlementOptions</c> names its optional fields
    /// (<c>receivables</c>, <c>payables</c>: one compensation of several documents; a bridge without them takes one pair
    /// only and refuses the request without <c>documentId</c>). <c>documentPaymentTerms</c> lists the document symbols
    /// <c>PUT {id}/payment-terms</c> changes to a deferred payment; a bridge without the entry has no such endpoint.
    /// <c>documentImmediatePayment</c> lists the ones it gives an immediate payment (<c>paymentDate</c>).
    /// <c>documentPartyRoles</c> maps each document symbol to the party roles <c>PUT {id}/party</c> moves to another
    /// contractor card (the first is the document's main contractor), and <c>documentPartyFields</c> lists its body fields;
    /// a bridge without them has no such endpoint (404). <c>documentPartyFromOwnCompany</c> maps a symbol to the roles that
    /// also move from the own company's card (a placeholder) to another taxpayer (<c>PZ: [supplier]</c>); a bridge without
    /// it moves a role only between cards with the same NIP. <c>documentRemoval</c> maps <c>cancel</c> and <c>delete</c> to the
    /// document symbols <c>POST {id}/cancel</c> and <c>DELETE {id}</c> take, and <c>documentRemovalFields</c> lists their
    /// body fields; both are listed only while <c>DocumentRemoval:Enabled</c> is true, and a bridge without them answers
    /// 404 on both endpoints.
    /// <c>requestedPayment</c> lists the endpoints that add the payment the request asks for (<c>paymentMethodId</c>/
    /// <c>paymentMethod</c>, <c>isDeferredPayment</c>, <c>dueDate</c>/<c>dueDays</c>) instead of Nexo's default; a bridge
    /// without the entry gives every document Nexo's default payment.
    /// <c>customerTradeCredit</c> lists the customer operations that write <c>allowTradeCredit</c> (<c>create</c>,
    /// <c>update</c>); a bridge without the entry refuses the field (400). <c>customerUpdateFields</c> lists the fields
    /// <c>PUT /api/customers/{id}</c> writes (a bridge without the entry writes shortName, fullName, nip, regon and, with
    /// <c>customerTradeCredit</c>, allowTradeCredit). <c>customerNipNormalized</c> lists the operations that compare NIPs
    /// normalised and never take one of several cards silently (<c>by-nip</c> answers 409); a bridge without the entry
    /// compares the raw NIP and <c>by-nip</c> returns the first card.
    /// <c>purchaseInvoiceFromReceipts</c> lists the endpoint that creates a purchase invoice realizing saved PZ, and
    /// <c>purchaseInvoiceFromReceiptsOptions</c> its optional fields; a bridge without them has no such endpoint (404).
    /// <c>documentDates</c> lists the document symbols <c>PUT {id}/dates</c> corrects (issue, receipt, purchase and due
    /// dates, renumbered by Nexo into the corrected period), and <c>documentDatesFields</c> its body fields; a bridge
    /// without them has no such endpoint (404).
    /// <c>purchaseCorrection</c> lists the typed purchase correction endpoints (KFZ of an FZ, KPZ of a PZ no FZ realizes:
    /// line plan, read-back, <c>validateOnly</c>) and <c>purchaseCorrectionFields</c> their body fields; a bridge without
    /// them has the old dynamic <c>purchase-invoice-correction</c>, which drops line changes, and no KPZ endpoint.
    /// <c>documentUpdateFields</c> and <c>warehouseDocumentUpdateFields</c> list the fields <c>PATCH /api/documents/{id}</c>
    /// and <c>PATCH /api/warehouse-documents/{id}</c> write, all or nothing (any other field is refused); a bridge without
    /// them saves what it can and logs the rest. <c>receiptLineEdit</c> lists the document symbols whose saved lines
    /// <c>PUT /api/warehouse-documents/{id}/receipt-lines</c> changes in one save (PZ: change quantity and/or net price, add,
    /// remove), with <c>receiptLineEditOperations</c> and <c>receiptLineEditFields</c>; a bridge without them has no such
    /// endpoint. <c>numberLookup</c> lists the <c>by-number</c> endpoints that match the
    /// full number exactly and answer 409 for a number several documents carry; a bridge without it may return a document
    /// whose number only contains the one asked for. <c>receiptInvoicing</c> true: <c>GET receipts-to-invoice</c> lists the
    /// receipts with the buyer's NIP that need a sales invoice "do paragonu", and <c>GET {id}</c> of a receipt carries
    /// <c>receiptInvoicing</c> and <c>invoiceForReceipt</c>; a bridge without it has no list (the path reaches
    /// <c>GET {id}</c>, which refuses it).
    /// </remarks>
    [HttpGet("capabilities")]
    public ActionResult<ApiResponse<DocumentCapabilitiesDto>> GetCapabilities()
    {
        var removalEnabled = DocumentRemovalRules.Enabled(_configuration);
        return Ok(ApiResponse<DocumentCapabilitiesDto>.Ok(new DocumentCapabilitiesDto
        {
            ExplicitDocumentNumber = ExplicitDocumentNumber.SupportedEndpoints,
            DocumentPartyRoles = DocumentPartyRules.SupportedRoles,
            DocumentPartyFields = DocumentPartyRules.SupportedFields,
            DocumentPartyFromOwnCompany = DocumentPartyRules.FromOwnCompanyRoles,
            DocumentRemoval = removalEnabled ? DocumentRemovalRules.SupportedSymbols : null,
            DocumentRemovalFields = removalEnabled ? DocumentRemovalRules.SupportedFields : null,
            InvoiceForm = InvoiceForm.SupportedEndpoints,
            GrossCalculation = SalesCalculation.SupportedEndpoints,
            StockIssue = InvoiceStockIssue.SupportedEndpoints,
            TenantBranch = TenantBranch.SupportedEndpoints,
            DocumentNumberExtension = DocumentNumberExtension.SupportedEndpoints,
            RequestBranch = RequestBranch.SupportedEndpoints,
            BankSettlement = BankSettlementRules.SupportedEndpoints,
            BankSettlementOptions = BankSettlementRules.SupportedOptions,
            BankOperationSettlement = BankSettlementRules.OperationSettlementEndpoints,
            DocumentSettlement = BankSettlementRules.DocumentSettlementEndpoints,
            DocumentSettlementKinds = BankSettlementRules.DocumentSettlementKinds,
            DocumentSettlementOptions = BankSettlementRules.DocumentSettlementOptions,
            DocumentPaymentTerms = DocumentPaymentTermsRules.SupportedSymbols,
            DocumentImmediatePayment = DocumentImmediatePaymentRules.SupportedSymbols,
            RequestedPayment = RequestedPaymentRules.SupportedEndpoints,
            CustomerTradeCredit = CustomerTradeCreditRules.SupportedOperations,
            CustomerUpdateFields = CustomerUpdateRules.WritableFields,
            CustomerUpdateValidateOnly = true,
            CustomerNipNormalized = CustomerNipRules.NormalizedOperations,
            PurchaseInvoiceFromReceipts = PurchaseInvoiceFromReceiptsRules.SupportedEndpoints,
            PurchaseInvoiceFromReceiptsOptions = PurchaseInvoiceFromReceiptsRules.SupportedOptions,
            DocumentDates = DocumentDatesRules.SupportedSymbols,
            DocumentDatesFields = DocumentDatesRules.SupportedFields,
            PurchaseCorrection = PurchaseCorrectionRules.SupportedEndpoints,
            PurchaseCorrectionFields = PurchaseCorrectionRules.SupportedFields,
            DocumentUpdateFields = DocumentHeaderRules.DocumentFields,
            WarehouseDocumentUpdateFields = DocumentHeaderRules.WarehouseFields,
            ReceiptLineEdit = ReceiptLinesRules.SupportedSymbols,
            ReceiptLineEditOperations = ReceiptLinesRules.SupportedOperations,
            ReceiptLineEditFields = ReceiptLinesRules.SupportedFields,
            NumberLookup = DocumentByNumber.SupportedEndpoints,
            ReceiptInvoicing = true
        }));
    }

    /// <summary>
    /// Get document by ID
    /// </summary>
    /// <remarks>
    /// Scoped to the API key's branches (<see cref="DocumentReadScope"/>): 404, one message for both, when there is no such
    /// document or it is in a branch the key was not granted. A linked document (<c>relatedDocuments</c>) outside those
    /// branches is left out, a correction's original outside them loses its id and number (<c>correction</c> stays), and
    /// <c>message</c> says how many documents were hidden. A document without a unit belongs to no branch: every key reads
    /// it (<see cref="DocumentReadScope.Readable"/>).
    /// </remarks>
    [HttpGet("{id}")]
    [ProducesResponseType(typeof(ApiResponse<DocumentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<DocumentDto>), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<DocumentDto>>> GetDocument(int id)
    {
        var grantedBranches = RequestBranch.Granted(User);
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync<(bool ManagerMissing, DocumentDto? Dto, string? Message)>(() =>
            {
                var dokumentyManager = _sferaService.GetManager("Dokumenty");
                if (dokumentyManager == null)
                    return (true, null, null);

                // A document outside the key's branches is answered exactly as a missing one, before it is read.
                var sfera = _sferaService.GetSfera();
                if (DocumentReadScope.Hidden(sfera, id, grantedBranches))
                    return (false, null, null);

                dynamic? dokument = DynamicPropertyHelper.FindById(dokumentyManager, id);

                if (dokument == null)
                    return (false, null, null);

                DocumentDto dto = MapDocumentToDto(dokument);
                string? message = null;
                if (dokument is InsERT.Moria.ModelDanych.Dokument typed)
                {
                    // Linked documents and a correction's original outside the key's branches are hidden (DocumentReadScope).
                    var links = DocumentLinks.Read(typed);
                    var referenced = links.Select(l => l.Id).ToList();
                    if (dto.Correction?.OriginalDocumentId is int originalId)
                    {
                        referenced.Add(originalId);
                    }

                    message = DocumentReadScope.ScopeDetail(dto, links,
                        DocumentReadScope.Branches(sfera, referenced, grantedBranches), grantedBranches);
                }
                else if (grantedBranches.Count > 0)
                {
                    // Not a typed document: nothing to check the links against, so none is shown (fail closed).
                    dto.RelatedDocuments = null;
                    dto.Correction = null;
                }

                return (false, (DocumentDto?)dto, message);
            });

            if (result.ManagerMissing)
                return StatusCode(500, ApiResponse<DocumentDto>.Error("Failed to get Dokumenty manager"));

            if (result.Dto == null)
                return NotFound(ApiResponse<DocumentDto>.Error(RequestBranch.NotAccessible("Document", id)));

            var message = result.Message;
            if (ReceiptInvoicingRules.AppliesTo(result.Dto.Symbol)
                && !await FillReceiptInvoicing(result.Dto, grantedBranches, HttpContext.RequestAborted))
            {
                message = string.Join(" ", new[] { message, ReceiptInvoicingUnread }.Where(m => m != null));
            }

            return Ok(ApiResponse<DocumentDto>.Ok(result.Dto, message));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting document {Id}", id);
            return StatusCode(500, ApiResponse<DocumentDto>.Error("Error retrieving document", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>The response message of a receipt whose <c>receiptInvoicing</c> could not be read (both fields null).</summary>
    private const string ReceiptInvoicingUnread =
        "receiptInvoicing could not be read; the bridge log has the details.";

    /// <summary>
    /// <c>receiptInvoicing</c> and <c>invoiceForReceipt</c> of a receipt (<see cref="ReceiptInvoicingRules"/>), one SQL
    /// query off the SDK thread. False when they could not be read: both stay null and the document is still answered.
    /// </summary>
    private async Task<bool> FillReceiptInvoicing(DocumentDto dto, IReadOnlyCollection<string> grantedBranches,
        CancellationToken cancellationToken)
    {
        try
        {
            var connectionString = _sferaService.GetConnectionString();
            if (string.IsNullOrEmpty(connectionString))
            {
                return false;
            }

            ReceiptInvoicingRules.Fill(dto,
                await ReceiptInvoicingReader.ReadOneAsync(connectionString, dto.Id, cancellationToken), grantedBranches);
            return true;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Error reading receiptInvoicing of document {Id}", dto.Id);
            return false;
        }
    }

    /// <summary>
    /// Associate another document with this one ("Dokumenty skojarzone"); dry run unless apply=true.
    /// </summary>
    /// <remarks>
    /// This document is the main one. Only the association is saved; neither document is opened for editing, and the saved
    /// association is read back (<c>applied</c>). Documents associated already (either way round) are reported with
    /// <c>alreadyAssociated</c> and left alone. 404, one message for both, checked first: no such document, or one of the
    /// two in a branch the API key was not granted; the dry run (<c>apply: false</c>) too.
    /// </remarks>
    [HttpPost("{id}/associations")]
    [ProducesResponseType(typeof(ApiResponse<SkojarzenieResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<SkojarzenieResultDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<SkojarzenieResultDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<SkojarzenieResultDto>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<SkojarzenieResultDto>>> AssociateDocument(int id, [FromBody] SkojarzenieRequest request)
    {
        var grantedBranches = RequestBranch.Granted(User);
        var (notFound, result) = await _sferaService.ExecuteWithLockAsync<(string? NotFound, SkojarzenieResultDto? Result)>(() =>
        {
            var sfera = _sferaService.GetSfera();

            // A document outside the key's branches is answered exactly as a missing one, before anything is said of either
            // document (the refusal's data names both).
            if (DocumentSkojarzenie.Inaccessible(sfera, grantedBranches, id, request.DocumentId) is { } inaccessible)
            {
                return (inaccessible, null);
            }

            return (null, DocumentSkojarzenie.Associate(sfera, id, request, _logger));
        });

        if (notFound != null)
        {
            return NotFound(ApiResponse<SkojarzenieResultDto>.Error(notFound));
        }

        if (result!.Refusal != null)
        {
            return BadRequest(new ApiResponse<SkojarzenieResultDto> { Success = false, Data = result, Message = result.Refusal });
        }

        if (result.Errors.Count > 0)
        {
            _logger.LogWarning("Association {Main} -> {Associated} not saved: {Errors}", id, request.DocumentId, string.Join("; ", result.Errors));
            return StatusCode(500, new ApiResponse<SkojarzenieResultDto>
            {
                Success = false,
                Data = result,
                Message = "Association not saved",
                Errors = result.Errors
            });
        }

        return Ok(ApiResponse<SkojarzenieResultDto>.Ok(result));
    }

    /// <summary>
    /// Changes header fields of a saved document: <c>wystawil</c>, <c>odebral</c>, <c>notes</c> (<c>Uwagi</c>),
    /// <c>externalNumber</c> (<c>NumerZewnetrzny</c>), <c>saleDate</c> (trade documents other than FZ, and ZK) and
    /// <c>statusId</c>.
    /// </summary>
    /// <remarks>
    /// Typed (<see cref="DocumentHeaderWriter"/>), all or nothing, in one <c>ExecuteWithLockAsync</c>: every field is
    /// checked before the document is opened, then Nexo's own validation (<c>MoznaZapisac</c>), one <c>Zapisz()</c> and the
    /// read-back. A field that is not sent is not touched; an empty string clears a text field. <c>validateOnly</c> checks
    /// and saves nothing.
    /// Refused (400, nothing saved): <c>dueDate</c> (the payment's term: <c>PUT {id}/payment-terms</c>, or
    /// <c>PUT {id}/dates</c> for an FZ), <c>description</c> (a Nexo document has none), <c>wystawilaOsobaId</c> (never
    /// bound), an unknown field, <c>saleDate</c> on a document without one or on an FZ (<c>PUT {id}/dates</c>), and
    /// <c>statusId</c> of other document types, a cancel status, on a cancelled document, or one that changes what the
    /// document does to stock (<c>issue-stock</c>, <c>reservations</c>). 404, one message for both: no such document, or
    /// one in a branch the API key was not granted. 500: <c>Zapisz()</c> threw, or the document was saved without a
    /// requested value (read it before retrying).
    /// </remarks>
    [HttpPatch("{id}")]
    [ProducesResponseType(typeof(ApiResponse<DocumentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<DocumentDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<DocumentDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<DocumentDto>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<DocumentDto>>> UpdateDocument(int id, [FromBody] UpdateDocumentRequest request)
    {
        var invalid = DocumentHeaderRules.CheckRequest(request);
        if (invalid.Count > 0)
        {
            return BadRequest(ApiResponse<DocumentDto>.Error("Document not changed; nothing was saved", invalid));
        }

        var grantedBranches = RequestBranch.Granted(User);
        DocumentHeaderWriter.Outcome<DocumentDto> outcome;
        try
        {
            outcome = await _sferaService.ExecuteWithLockAsync(() =>
                DocumentHeaderWriter.UpdateDocument(_sferaService.GetSfera(), id, request, grantedBranches,
                    header => (DocumentDto)MapDocumentToDto(header), _logger));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[DocumentHeader] {Id}: failed", id);
            return StatusCode(500, ApiResponse<DocumentDto>.Error(request.ValidateOnly
                ? "Checking the change failed; nothing was saved"
                : $"Updating the document failed; read GET /api/documents/{id} before trying again"));
        }

        return HeaderResponse(outcome);
    }

    /// <summary>The HTTP answer of a <see cref="DocumentHeaderWriter"/> outcome.</summary>
    internal ActionResult<ApiResponse<T>> HeaderResponse<T>(DocumentHeaderWriter.Outcome<T> outcome)
    {
        var response = new ApiResponse<T>
        {
            Success = outcome.Status == DocumentHeaderWriter.Status.Ok,
            Data = outcome.Data,
            Message = outcome.Message,
            Errors = outcome.Errors,
        };
        return outcome.Status switch
        {
            DocumentHeaderWriter.Status.Ok => Ok(response),
            DocumentHeaderWriter.Status.NotFound => NotFound(response),
            DocumentHeaderWriter.Status.SaveFailed => StatusCode(500, response),
            _ => BadRequest(response),
        };
    }

    /// <summary>
    /// The document whose full number (<c>NumerWewnetrzny.PelnaSygnatura</c>) is <paramref name="number"/>.
    /// </summary>
    /// <remarks>
    /// Exact (<see cref="DocumentByNumber"/>): letter case and surrounding blanks are ignored, nothing else, so
    /// <c>FS 2024/07/7</c> never answers <c>FS 2024/07/77</c>. Send '/' as <c>%2F</c> (<c>FS%202024%2F07%2F7</c>). 404: no
    /// document of the API key's branches has that number. 409: several do (their ids are listed; read the one you mean by
    /// id).
    /// </remarks>
    [HttpGet("by-number/{number}")]
    [ProducesResponseType(typeof(ApiResponse<DocumentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<DocumentDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<DocumentDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<DocumentDto>), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<DocumentDto>>> GetDocumentByNumber(string number)
    {
        var normalized = DocumentByNumber.Normalize(number);
        if (normalized == null)
        {
            return BadRequest(ApiResponse<DocumentDto>.Error(DocumentByNumber.Blank));
        }

        var grantedBranches = RequestBranch.Granted(User);
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var found = DocumentByNumber.Find(_sferaService.GetSfera(), DocumentByNumber.Kind.Document, normalized);
                var lookup = DocumentByNumber.Decide(normalized, found.Select(DocumentByNumber.CandidateOf), grantedBranches);
                DocumentDto? dto = lookup.Status == DocumentByNumber.Status.Found
                    ? (DocumentDto)MapDocumentToDto(found.First(d => d.Id == lookup.Id))
                    : null;
                return (lookup, dto);
            });

            return DocumentByNumber.Answer(result.lookup, DocumentByNumber.Kind.Document, normalized, result.dto);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting document by number {Number}", normalized);
            return StatusCode(500, ApiResponse<DocumentDto>.Error("Error retrieving document", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Create a new sales invoice (Faktura sprzedazy)
    /// </summary>
    /// <remarks>
    /// IMPORTANT: This endpoint requires WindowsFormsSynchronizationContext on the SDK thread.
    /// The document creation pattern is:
    /// 1. Set warehouse on Dokument.Magazyn
    /// 2. Call ZarezerwujNumer() to reserve document number
    /// 3. Add items using Pozycje.Dodaj(towarId)
    /// 4. Call Zapisz() to save
    /// A reserved number is given back only when nothing was saved for sure (a refusal before Zapisz(), or Zapisz()
    /// returned false: 400). When Zapisz() throws, the outcome is unknown: 500 without <c>saved</c>, the number kept
    /// and named; check <c>GET /api/documents/by-number/{number}</c> before retrying.
    /// </remarks>
    [HttpPost("sales-invoice")]
    [AppliesDocumentNumber]
    [AppliesDocumentNumberExtension]
    [AppliesInvoiceForm]
    [AppliesRequestBranch]
    public async Task<ActionResult<ApiResponse<DocumentDto>>> CreateSalesInvoice([FromBody] CreateDocumentRequest request)
    {
        try
        {
            // The invoice's branch: branchSymbol when the API key may name it, else the key's DefaultBranch (RequestBranch).
            // Resolved here: HttpContext does not flow to the SDK thread.
            var branch = RequestBranch.Apply(HttpContext, request.BranchSymbol);
            if (branch.Refusal != null)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(branch.Refusal, new List<string> { branch.Refusal }));
            }

            if (InvoiceForm.CheckRequest(request.InvoiceForm) is { } formError)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(formError, new List<string> { formError }));
            }

            if (request.DocumentNumber.HasValue && !request.IssueDate.HasValue)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(ExplicitDocumentNumber.NeedsIssueDate, new List<string> { ExplicitDocumentNumber.NeedsIssueDate }));
            }

            // The manual extension of the stated number ("IT" in FS 2025/03/2/IT): only with documentNumber, only as Nexo keeps it.
            if (DocumentNumberExtension.Validate(request.DocumentNumberExtension, request.DocumentNumber) is { } extensionError)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(extensionError, new List<string> { extensionError }));
            }

            // The requested payment (form, kind, due date or term); without a form Nexo's default payment, as before.
            var requestedPayment = new RequestedPaymentRules.Request(
                request.PaymentMethodId, request.PaymentMethod, request.IsDeferredPayment, request.DueDate, request.DueDays);
            var paymentErrors = RequestedPaymentRules.CheckRequest(requestedPayment);
            if (paymentErrors.Count > 0)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error("Invalid payment; nothing was saved", paymentErrors));
            }

            // Validate stock availability for outgoing sales document
            if (request.Items != null && request.Items.Any() && !string.IsNullOrEmpty(request.WarehouseSymbol))
            {
                var stockValidation = _stockHelper.ValidateStock(
                    request.Items,
                    request.WarehouseSymbol,
                    item => item.ProductId,
                    item => item.ProductSymbol,
                    item => item.ProductEan,
                    item => item.Quantity);

                if (!stockValidation.AllItemsAvailable)
                {
                    _logger.LogWarning("Sales invoice creation failed - insufficient stock: {Errors}", string.Join("; ", stockValidation.Errors));
                    return BadRequest(ApiResponse<DocumentDto>.Error("Insufficient stock for sales invoice", stockValidation.Errors));
                }
            }

            // The invoice is created in that branch and refused in any other (TenantBranch).
            string? invoiceBranch = branch.Branch;

            // Use thread-safe execution - EF6 is NOT thread-safe
            var result = await _sferaService.ExecuteWithLockAsync<(bool Success, DocumentDto? Data, string Message, List<string> Errors)>(() =>
            {
                var dokumentySprzedazy = _sferaService.GetManager("DokumentySprzedazy");
                if (dokumentySprzedazy == null)
                {
                    return (false, null, "Failed to get DokumentySprzedazy manager", new List<string>());
                }

                // A named line VAT rate Nexo lacks is refused up front, not silently replaced by the card's rate.
                var unknownVat = LineVat.Unknown(_sferaService.GetSfera(), request.Items?.Select(i => i.VatRate));
                if (unknownVat.Count > 0)
                {
                    return (false, null, "Unknown VAT rate - document not created", unknownVat);
                }

                // The requested payment form, checked before the invoice is created (nothing reserved on a refusal).
                InsERT.Moria.ModelDanych.FormaPlatnosci? paymentForm = null;
                RequestedPaymentRules.Form? paymentFacts = null;
                if (requestedPayment.Named)
                {
                    var resolved = RequestedPayment.Resolve(_sferaService.GetSfera(), requestedPayment, request.IssueDate ?? DateTime.Today);
                    if (resolved.Refusal != null)
                    {
                        _logger.LogWarning("[FS-v3] {Refusal}", resolved.Refusal);
                        return (false, null, resolved.Refusal, new List<string> { resolved.Refusal });
                    }

                    paymentForm = resolved.Form;
                    paymentFacts = resolved.Facts;
                }

                // NEW: List all creation methods to find alternatives
                try
                {
                    var managerType = ((object)dokumentySprzedazy).GetType();
                    var creationMethods = managerType.GetMethods()
                        .Where(m => m.Name.StartsWith("Utworz") || m.Name.StartsWith("Create") || m.Name.Contains("Faktur"))
                        .Select(m => $"{m.Name}({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name))})")
                        .Distinct()
                        .ToList();
                    _logger.LogInformation("[FS-v2] DokumentySprzedazy creation methods: {Methods}", string.Join("; ", creationMethods));
                }
                catch (Exception cmEx)
                {
                    _logger.LogDebug("[FS-v2] Could not list creation methods: {Msg}", cmEx.Message);
                }

                // NEW: For historical documents, explore Konfiguracje and ParametryTworzeniaDokumentu
                bool isHistoricalImport = request.IssueDate.HasValue && request.IssueDate.Value.Date < DateTime.Today.AddDays(-30);
                if (isHistoricalImport)
                {
                    _logger.LogInformation("[FS-v2] Historical import detected - exploring alternative creation methods...");

                    try
                    {
                        // Try to get Konfiguracje manager
                        var konfiguracje = _sferaService.GetManager("Konfiguracje");
                        if (konfiguracje != null)
                        {
                            var konfigType = ((object)konfiguracje).GetType();
                            _logger.LogInformation("[FS-v2] Konfiguracje manager type: {Type}", (object)konfigType.FullName);

                            // List configuration methods
                            var konfMethods = konfigType.GetMethods()
                                .Where(m => !m.Name.StartsWith("get_") && !m.Name.StartsWith("set_") && !m.Name.StartsWith("add_") && !m.Name.StartsWith("remove_"))
                                .Select(m => $"{m.Name}({string.Join(", ", m.GetParameters().Select(p => $"{p.ParameterType.Name} {p.Name}"))})")
                                .Distinct()
                                .Take(30)
                                .ToList();
                            _logger.LogInformation("[FS-v2] Konfiguracje methods: {Methods}", string.Join("; ", konfMethods));

                            // Try to find FS configurations
                            try
                            {
                                var konfigDane = konfiguracje.Dane;
                                if (konfigDane != null)
                                {
                                    var daneType = ((object)konfigDane).GetType();
                                    var daneProps = daneType.GetProperties().Select(p => p.Name).ToList();
                                    _logger.LogInformation("[FS-v2] Konfiguracje.Dane properties: {Props}", string.Join(", ", daneProps));

                                    // Try to list FS configurations
                                    try
                                    {
                                        foreach (var konfig in konfigDane.Wszystkie())
                                        {
                                            string? symbol = DynamicPropertyHelper.GetString(konfig, "Symbol");
                                            string? nazwa = DynamicPropertyHelper.GetString(konfig, "Nazwa");
                                            int? typDok = DynamicPropertyHelper.GetInt(konfig, "TypDokumentu");
                                            bool? tworzyAuto = DynamicPropertyHelper.GetBool(konfig, "TworzDokumentyAutomatyczne");
                                            int? statusId = DynamicPropertyHelper.GetInt(konfig, "StatusDokumentuId") ?? DynamicPropertyHelper.GetInt(konfig, "DomyslnyStatusDokumentuId");

                                            // Filter to FS-like configurations (TypDokumentu might be for sales invoices)
                                            if (symbol != null && (symbol.Contains("FS") || (nazwa != null && nazwa.Contains("Faktura"))))
                                            {
                                                _logger.LogInformation("[FS-v2] Config: Symbol={Symbol}, Nazwa={Nazwa}, TypDok={Typ}, StatusId={Status}, TworzyAuto={Auto}",
                                                    (object)(symbol ?? "?"), (object)(nazwa ?? "?"), (object)(typDok?.ToString() ?? "?"),
                                                    (object)(statusId?.ToString() ?? "?"), (object)(tworzyAuto?.ToString() ?? "?"));
                                            }
                                        }
                                    }
                                    catch (Exception allEx)
                                    {
                                        _logger.LogDebug("[FS-v2] Could not enumerate configurations: {Msg}", allEx.Message);
                                    }
                                }
                            }
                            catch (Exception daneEx)
                            {
                                _logger.LogDebug("[FS-v2] Could not access Konfiguracje.Dane: {Msg}", daneEx.Message);
                            }
                        }
                    }
                    catch (Exception konfEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not explore Konfiguracje: {Msg}", konfEx.Message);
                    }

                    // Explore ParametryTworzeniaDokumentu class
                    try
                    {
                        var managerType = ((object)dokumentySprzedazy).GetType();
                        var utworzMethod = managerType.GetMethods()
                            .FirstOrDefault(m => m.Name == "Utworz" && m.GetParameters().Length == 2);
                        if (utworzMethod != null)
                        {
                            var paramTypes = utworzMethod.GetParameters();
                            _logger.LogInformation("[FS-v2] Utworz(Konfiguracja, ParametryTworzeniaDokumentu) signature: {P1}, {P2}",
                                (object)paramTypes[0].ParameterType.FullName, (object)paramTypes[1].ParameterType.FullName);

                            // Explore ParametryTworzeniaDokumentu
                            var parametryType = paramTypes[1].ParameterType;
                            var parametryProps = parametryType.GetProperties().Select(p => $"{p.Name}: {p.PropertyType.Name}").ToList();
                            _logger.LogInformation("[FS-v2] ParametryTworzeniaDokumentu properties: {Props}", string.Join("; ", parametryProps));

                            // Check for static factory methods or constructors
                            var parametryCtors = parametryType.GetConstructors().Select(c => $"ctor({string.Join(", ", c.GetParameters().Select(p => p.ParameterType.Name))})").ToList();
                            var parametryStaticMethods = parametryType.GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)
                                .Select(m => $"{m.Name}({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name))})")
                                .ToList();
                            _logger.LogInformation("[FS-v2] ParametryTworzeniaDokumentu constructors: {Ctors}", string.Join("; ", parametryCtors));
                            _logger.LogInformation("[FS-v2] ParametryTworzeniaDokumentu static methods: {Methods}", string.Join("; ", parametryStaticMethods));
                        }
                    }
                    catch (Exception paramEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not explore ParametryTworzeniaDokumentu: {Msg}", paramEx.Message);
                    }

                    // NEW: List available document statuses by exploring the status entity
                    try
                    {
                        // Try to access status collection via a temporary document
                        using (var tempFaktura = dokumentySprzedazy.UtworzFaktureSprzedazy())
                        {
                            var statusEntity = tempFaktura.Dane.StatusDokumentu;
                            if (statusEntity != null)
                            {
                                var statusType = ((object)statusEntity).GetType();

                                // Try to get the EntitySet/ObjectContext to query all statuses
                                try
                                {
                                    var entitySetProp = statusType.GetProperty("EntitySet") ?? statusType.GetProperty("EntitySetName");
                                    if (entitySetProp != null)
                                    {
                                        var entitySetName = entitySetProp.GetValue(statusEntity)?.ToString();
                                        _logger.LogInformation("[FS-v2] Status EntitySet: {EntitySet}", (object)(entitySetName ?? "?"));
                                    }
                                }
                                catch { }

                                // List status properties to find useful ones
                                var statusProps = statusType.GetProperties().Select(p => p.Name).Take(20).ToList();
                                _logger.LogInformation("[FS-v2] StatusDokumentu type properties: {Props}", string.Join(", ", statusProps));
                            }

                            tempFaktura.Cancel();
                        }
                    }
                    catch (Exception statusEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not explore status entities: {Msg}", statusEx.Message);
                    }
                }

                // Set warehouse (use from request or default "MG")
                string warehouseSymbol = !string.IsNullOrEmpty(request.WarehouseSymbol) ? request.WarehouseSymbol : "MG";

                // With a branch (named or the API key's) the invoice is created in it outright (Utworz with
                // ParametryTworzeniaDokumentu): UtworzFaktureSprzedazy() put an IT key's invoice in the default branch.
                // Without one, as before.
                dynamic createdInvoice;
                if (!string.IsNullOrEmpty(invoiceBranch))
                {
                    var inBranch = TenantBranch.CreateSalesInvoice(_sferaService.GetSfera(), invoiceBranch, warehouseSymbol);
                    if (inBranch.Refusal != null)
                    {
                        _logger.LogWarning("[FS-v2] {Refusal}", inBranch.Refusal);
                        return (false, null, inBranch.Refusal, new List<string> { inBranch.Refusal });
                    }

                    _logger.LogInformation("[FS-v2] Created in branch {Branch} ({Source}; warehouse {Warehouse}, cash register {CashRegister})",
                        invoiceBranch, branch.Requested ? "branchSymbol" : "API key", warehouseSymbol, inBranch.CashRegister ?? "(operator's default)");
                    createdInvoice = inBranch.Invoice!;
                }
                else
                {
                    createdInvoice = dokumentySprzedazy.UtworzFaktureSprzedazy();
                }

                using (var faktura = createdInvoice)
                {
                    // Disposed before the invoice: gives a stated number back when the invoice is not saved.
                    using var explicitNumber = new ExplicitDocumentNumber(_logger, "FS-v2");

                    dynamic dane = faktura.Dane;

                    // The branch Nexo put the invoice in (Dokument.MiejsceWprowadzenia; DokumentDS has no Oddzial). With a
                    // branch, any other refuses the invoice (400) before a number is reserved or anything saved.
                    string? RefuseOtherBranch(string stage)
                    {
                        string? documentBranch = TenantBranch.Read((object)dane);
                        _logger.LogInformation("[FS-v2] Invoice branch {Stage} (MiejsceWprowadzenia): {Branch}; requested or API key branch: {KeyBranch}",
                            stage, documentBranch ?? "(none)", invoiceBranch ?? "(none)");
                        string? refusal = TenantBranch.Check(invoiceBranch, documentBranch);
                        if (refusal != null)
                        {
                            _logger.LogWarning("[FS-v2] {Refusal}", refusal);
                        }

                        return refusal;
                    }

                    // The customer, resolved once by the bridge: by id, else by NIP compared normalised
                    // (CustomerReader.ContractorByIdOrNip: the only card, or the only active one of several). Nexo's own
                    // UstawNabywceWedlugNIP takes the NIP as stored (NIP or NIPSformatowany, with or without separators),
                    // but it refuses every NIP held by several cards, even when only one of them is active, and it does
                    // not see a card stored with a "PL" prefix; so the bridge resolves the card and sets it by id.
                    // A missing or ambiguous customer, or a customerId and customerNIP of two different cards, refuses
                    // the invoice (400) before anything is saved; it used to be logged and the invoice went on (and the
                    // id won silently over the NIP).
                    var customerErrors = new List<string>();
                    var customer = CustomerReader.ContractorByIdOrNip(
                        _sferaService.GetSfera(), request.CustomerId, request.CustomerNIP, "customerId", "customerNIP", customerErrors);
                    if (customerErrors.Count > 0)
                    {
                        _logger.LogWarning("[FS-v3] {Refusal}", customerErrors[0]);
                        return (false, null, customerErrors[0], customerErrors);
                    }

                    if (customer != null)
                    {
                        // SDK pattern (RealizacjaBase.cs): PodmiotyDokumentu, here by the resolved id. A refusal (e.g.
                        // NieUdaloSieUstawicPodmiotuException for an inactive or blocked card) refuses the invoice: the
                        // bridge no longer assigns dane.Podmiot past Nexo's refusal.
                        try
                        {
                            faktura.PodmiotyDokumentu.UstawNabywceWedlugId(customer.Id);
                            _logger.LogInformation("[FS-v3] Set customer via PodmiotyDokumentu.UstawNabywceWedlugId({Id})", customer.Id);
                        }
                        catch (Exception idEx)
                        {
                            var refused = CustomerNipRules.RefusedOnDocumentMessage(
                                request.CustomerId.HasValue ? "customerId" : "customerNIP", customer.Id,
                                SdkRejection.Text(idEx, _logger, $"[FS-v3] Setting customer {customer.Id}"));
                            _logger.LogWarning(idEx, "[FS-v3] {Refusal}", refused);
                            return (false, null, refused, new List<string> { refused });
                        }
                    }
                    else
                    {
                        _logger.LogWarning("[FS-v3] No customer ID or NIP provided");
                    }

                    // Set warehouse on dane.Magazyn (SDK pattern per examples)
                    var magazyny = _sferaService.GetManager("Magazyny");

                    if (magazyny != null)
                    {
                        dynamic? magazyn = null;
                        foreach (var m in DynamicPropertyHelper.SafeGetAll((object)magazyny))
                        {
                            if (DynamicPropertyHelper.GetString(m, "Symbol") == warehouseSymbol)
                            {
                                magazyn = m;
                                break;
                            }
                        }
                        if (magazyn != null)
                        {
                            // SDK pattern: use dane.Magazyn (not faktura.Dokument.Magazyn)
                            dane.Magazyn = magazyn;
                            _logger.LogInformation("[FS-v3] Set dane.Magazyn = {Symbol}", warehouseSymbol);
                        }
                        else
                        {
                            _logger.LogWarning("[FS-v2] Warehouse not found: {Symbol}", warehouseSymbol);
                        }
                    }

                    // Calculation from gross (ILUO SposobLiczeniaCen = brutto). After the buyer, who may bring a default.
                    if (request.CalculatePricesFromGross)
                    {
                        SalesCalculation.UseGross((object)dane);
                        _logger.LogInformation("[FS-v2] Calculation from gross (OperacjePrzeliczaniaPozycji.Brutto_ID)");
                    }

                    // The invoice must be in the API key's branch before anything below can reserve a number.
                    string? branchRefusal = RefuseOtherBranch("before the number");
                    if (branchRefusal != null)
                    {
                        return (false, null, branchRefusal, new List<string> { branchRefusal });
                    }

                    // NEW: Try to disable validation for historical documents (imports)
                    bool isHistorical = request.IssueDate.HasValue && request.IssueDate.Value.Date < DateTime.Today.AddDays(-30);
                    if (isHistorical)
                    {
                        _logger.LogInformation("[FS-v2] Document is historical (IssueDate={Date}), attempting to disable validation and stock blocking", request.IssueDate.Value);

                        // Try setting ValidationDisabled property
                        try
                        {
                            faktura.ValidationDisabled = true;
                            _logger.LogInformation("[FS-v2] Set faktura.ValidationDisabled = true");
                        }
                        catch (Exception vdEx)
                        {
                            _logger.LogDebug("[FS-v2] Could not set ValidationDisabled: {Msg}", vdEx.Message);
                        }

                        // CRITICAL: Try to disable stock blocking by quantity reservations
                        try
                        {
                            faktura.WylaczBlokowanieStanowPrzezRezerwacjeIlosciowa = true;
                            _logger.LogInformation("[FS-v2] Set WylaczBlokowanieStanowPrzezRezerwacjeIlosciowa = true");
                        }
                        catch (Exception wbEx)
                        {
                            _logger.LogDebug("[FS-v2] Could not set WylaczBlokowanieStanowPrzezRezerwacjeIlosciowa: {Msg}", wbEx.Message);
                        }

                        // Also try WylaczWalidacje method
                        try
                        {
                            faktura.WylaczWalidacje();
                            _logger.LogInformation("[FS-v2] Called faktura.WylaczWalidacje()");
                        }
                        catch (Exception wwEx)
                        {
                            _logger.LogDebug("[FS-v2] WylaczWalidacje() not available: {Msg}", wwEx.Message);
                        }

                        // CRITICAL: Set status BEFORE adding items to prevent auto-doc creation
                        // Status must be set early, before items are added, to avoid SDK constraints
                        try
                        {
                            _logger.LogInformation("[FS-v2] Historical document - setting status BEFORE adding items...");

                            // Every invoice issues its goods (WZ): the default is 15 "Wydany towar i wykonane usługi", which creates
                            // the automatic WZ on save, dated with the invoice. Nexo then refuses the save when the stock on that day
                            // is short, which is wanted: an invoice without its WZ never left the warehouse. Status 4 "Bez rezerwacji"
                            // (no automatic documents) only when a caller asks for it.
                            int targetStatusId = request.StatusId ?? InvoiceStockIssue.DefaultStatusId;
                            _logger.LogInformation("[FS-v2] Target StatusId for historical doc: {TargetStatus} (request.StatusId={RequestStatus}, default={Default})",
                                (object)targetStatusId, (object)(request.StatusId?.ToString() ?? "(null)"), (object)InvoiceStockIssue.DefaultStatusId);

                            // Try to set the status via StatusyDokumentow manager
                            bool statusCreatesDocuments = false;
                            try
                            {
                                var statusyManager = _sferaService.GetManager("StatusyDokumentow");
                                if (statusyManager != null)
                                {
                                    _logger.LogInformation("[FS-v2] Got StatusyDokumentow manager");
                                    var statusyDane = statusyManager.Dane;
                                    if (statusyDane != null)
                                    {
                                        var wszystkie = statusyDane.Wszystkie();
                                        if (wszystkie != null)
                                        {
                                            foreach (var status in (System.Collections.IEnumerable)wszystkie)
                                            {
                                                int? id = DynamicPropertyHelper.GetInt(status, "Id");
                                                if (id == targetStatusId)
                                                {
                                                    _logger.LogInformation("[FS-v2] Found target status entity with Id={Id}", (object)targetStatusId);
                                                    statusCreatesDocuments = (status as InsERT.Moria.ModelDanych.StatusDokumentu)?.TworzDokumentyAutomatyczne == true;

                                                    // Try setting StatusDokumentu navigation property directly
                                                    try
                                                    {
                                                        var daneType = ((object)dane).GetType();
                                                        var statusProp = daneType.GetProperty("StatusDokumentu");
                                                        if (statusProp != null && statusProp.CanWrite)
                                                        {
                                                            statusProp.SetValue(dane, status);
                                                            _logger.LogInformation("[FS-v2] StatusDokumentu set via reflection BEFORE adding items");
                                                        }
                                                    }
                                                    catch (Exception reflEx)
                                                    {
                                                        _logger.LogDebug("[FS-v2] Reflection assignment failed: {Msg}", (object)reflEx.Message);
                                                    }

                                                    // Also try setting StatusDokumentuId (FK property) directly
                                                    if (DynamicPropertyHelper.TrySetProperty(dane, "StatusDokumentuId", targetStatusId))
                                                    {
                                                        _logger.LogInformation("[FS-v2] StatusDokumentuId set to {Id} BEFORE adding items", (object)targetStatusId);
                                                    }

                                                    break;
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                            catch (Exception managerEx)
                            {
                                _logger.LogWarning("[FS-v2] Could not set status via manager: {Msg}", managerEx.Message);
                            }

                            // Skip automatic documents only for a status without them; a status that issues goods keeps its WZ.
                            if (!statusCreatesDocuments)
                            {
                                var fakturaType = ((object)faktura).GetType();
                                var pominProp = fakturaType.GetProperty("PominAutomatyczny");
                                if (pominProp != null && pominProp.CanWrite)
                                {
                                    _logger.LogInformation("[FS-v2] Setting PominAutomatyczny = true BEFORE adding items");
                                    pominProp.SetValue(faktura, true);
                                }

                                var kontrolaProp = fakturaType.GetProperty("WylaczKontroleRealizacji");
                                if (kontrolaProp != null && kontrolaProp.CanWrite)
                                {
                                    _logger.LogInformation("[FS-v2] Setting WylaczKontroleRealizacji = true BEFORE adding items");
                                    kontrolaProp.SetValue(faktura, true);
                                }
                            }
                            else
                            {
                                _logger.LogInformation("[FS-v2] Status {Id} creates automatic documents: the WZ is created on save", (object)targetStatusId);
                            }

                            _logger.LogInformation("[FS-v2] Historical status configuration complete BEFORE adding items");
                        }
                        catch (Exception histEx)
                        {
                            _logger.LogWarning("[FS-v2] Historical status configuration failed: {Msg}", histEx.Message);
                        }
                    }

                    // ALWAYS: Try to disable stock blocking (important for any sales invoice)
                    try
                    {
                        var currentVal = faktura.WylaczBlokowanieStanowPrzezRezerwacjeIlosciowa;
                        _logger.LogInformation("[FS-v2] Current WylaczBlokowanieStanowPrzezRezerwacjeIlosciowa = {Value}", (object)(currentVal?.ToString() ?? "(null)"));

                        if (currentVal == null || !(bool)currentVal)
                        {
                            faktura.WylaczBlokowanieStanowPrzezRezerwacjeIlosciowa = true;
                            _logger.LogInformation("[FS-v2] Set WylaczBlokowanieStanowPrzezRezerwacjeIlosciowa = true (always)");
                        }
                    }
                    catch (Exception wbsEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not check/set WylaczBlokowanieStanowPrzezRezerwacjeIlosciowa: {Msg}", wbsEx.Message);
                    }

                    // CRITICAL: Set dates BEFORE reserving number (number format includes year/month)
                    if (request.IssueDate.HasValue)
                    {
                        _logger.LogInformation("Setting FS IssueDate to: {Date}", request.IssueDate.Value);
                        // Try multiple property names and objects - different document types use different names
                        bool dateSet = false;

                        // Try on Dokument object first (this often controls numbering)
                        try
                        {
                            if (DynamicPropertyHelper.TrySetProperty(faktura.Dokument, "DataDokumentu", request.IssueDate.Value))
                            {
                                _logger.LogInformation("Set Dokument.DataDokumentu successfully");
                                dateSet = true;
                            }
                        }
                        catch (Exception ex) { _logger.LogDebug("Dokument.DataDokumentu failed: {Msg}", ex.Message); }

                        try
                        {
                            if (DynamicPropertyHelper.TrySetProperty(faktura.Dokument, "DataWystawienia", request.IssueDate.Value))
                            {
                                _logger.LogInformation("Set Dokument.DataWystawienia successfully");
                                dateSet = true;
                            }
                        }
                        catch (Exception ex) { _logger.LogDebug("Dokument.DataWystawienia failed: {Msg}", ex.Message); }

                        // Try on Dane object
                        if (DynamicPropertyHelper.TrySetProperty(dane, "DataDokumentu", request.IssueDate.Value))
                        {
                            _logger.LogInformation("Set Dane.DataDokumentu successfully");
                            dateSet = true;
                        }
                        if (DynamicPropertyHelper.TrySetProperty(dane, "DataWydaniaWystawienia", request.IssueDate.Value))
                        {
                            _logger.LogInformation("[FS-v2] Set Dane.DataWydaniaWystawienia successfully");
                            dateSet = true;
                        }
                        if (DynamicPropertyHelper.TrySetProperty(dane, "DataWystawienia", request.IssueDate.Value))
                        {
                            _logger.LogInformation("[FS-v2] Set Dane.DataWystawienia successfully");
                            dateSet = true;
                        }

                        // Also try DataWprowadzenia - this often controls document numbering
                        if (DynamicPropertyHelper.TrySetProperty(dane, "DataWprowadzenia", request.IssueDate.Value))
                        {
                            _logger.LogInformation("[FS-v2] Set Dane.DataWprowadzenia successfully");
                        }

                        // Try DataSprzedazy too (sale date = issue date if not specified)
                        if (DynamicPropertyHelper.TrySetProperty(dane, "DataSprzedazy", request.IssueDate.Value))
                        {
                            _logger.LogInformation("[FS-v2] Set Dane.DataSprzedazy successfully");
                        }

                        if (!dateSet)
                        {
                            _logger.LogWarning("[FS-v2] Could not set issue date - no matching property found on Dokument or Dane");
                        }
                    }

                    if (request.SaleDate.HasValue)
                    {
                        DynamicPropertyHelper.TrySetProperty(dane, "DataSprzedazy", request.SaleDate.Value);
                    }

                    // Log all date-related properties before reserving number
                    try
                    {
                        var daneType = ((object)dane).GetType();
                        var dateProps = daneType.GetProperties()
                            .Where(p => p.Name.Contains("Data") || p.Name.Contains("Date"))
                            .Select(p => {
                                try
                                {
                                    var val = p.GetValue(dane);
                                    return $"{p.Name}={val}";
                                }
                                catch { return $"{p.Name}=?"; }
                            })
                            .ToList();
                        _logger.LogInformation("[FS-v2] Date properties before ZarezerwujNumer: {Props}", string.Join(", ", dateProps));
                    }
                    catch { }

                    // Reserve number AFTER setting date (number depends on date!)
                    // Only if ReserveNumber flag is true - otherwise number is auto-assigned during Zapisz()
                    if (request.DocumentNumber.HasValue)
                    {
                        string? numberError = explicitNumber.Reserve((object)faktura, request.DocumentNumber.Value, request.IssueDate,
                            request.DocumentNumberExtension);
                        if (numberError != null)
                        {
                            return (false, null, numberError, new List<string> { numberError });
                        }

                        // The stated number belongs to the series of the requested date: the reservation must not have
                        // moved the date (the guard gives the number back on dispose).
                        string? dateError = IssueDateMoved(explicitNumber, (object)dane, request.IssueDate!.Value);
                        if (dateError != null)
                        {
                            return (false, null, dateError, new List<string> { dateError });
                        }
                    }
                    else if (request.ReserveNumber)
                    {
                        faktura.ZarezerwujNumer();
                        _logger.LogInformation("[FS-v2] Reserved sales invoice number: {Number}", (string?)faktura.PodajPodgladNumeru()?.ToString() ?? "");
                    }
                    else
                    {
                        _logger.LogInformation("[FS-v2] Invoice number will be auto-assigned during save (preview: {Number})", (string?)faktura.PodajPodgladNumeru()?.ToString() ?? "Auto");
                    }

                    // The payment (the requested form with its due date, or Nexo's default) is added after the lines: its
                    // amount is the document total. Dokument has no TerminPlatnosci; the due date is the payment's Termin.

                    // Set notes (uwagi) - transfer notes to invoice
                    if (!string.IsNullOrEmpty(request.Notes))
                    {
                        try
                        {
                            dane.Uwagi = request.Notes;
                            _logger.LogDebug("[FS] Notes set: {Notes}", request.Notes);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "[FS] Failed to set notes: {Message}", ex.Message);
                        }
                    }

                    // Add items to sales invoice - use specialized method for better diagnostics
                    _logger.LogInformation("[FS-v2] Adding {Count} items to sales invoice...", request.Items?.Count ?? 0);

                    // Log type info about Pozycje
                    try
                    {
                        var pozycjeType = ((object)faktura.Pozycje).GetType();
                        _logger.LogInformation("[FS-v2] faktura.Pozycje type: {Type}", pozycjeType.FullName);

                        // List methods on Pozycje
                        var methods = pozycjeType.GetMethods()
                            .Where(m => m.Name.Contains("Dodaj") || m.Name.Contains("Add"))
                            .Select(m => $"{m.Name}({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name))})")
                            .ToList();
                        if (methods.Any())
                        {
                            _logger.LogInformation("[FS-v2] Pozycje add methods: {Methods}", string.Join("; ", methods));
                        }
                    }
                    catch (Exception typeEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not get Pozycje type info: {Msg}", typeEx.Message);
                    }

                    AddSalesInvoiceItems(faktura, request.Items);
                    _logger.LogInformation("[FS-v2] Items added to FS, validating and saving...");

                    // Try to recalculate the document before saving
                    try
                    {
                        faktura.Przelicz();
                        _logger.LogInformation("[FS-v2] Przelicz() called successfully");

                        // Log document totals after Przelicz - try multiple property names
                        try
                        {
                            // List all value-related properties on dane
                            var daneType = ((object)dane).GetType();
                            var valueProps = daneType.GetProperties()
                                .Where(p => p.Name.Contains("Wartosc") || p.Name.Contains("Kwota") || p.Name.Contains("Suma") || p.Name.Contains("Value") || p.Name.Contains("Total"))
                                .Select(p => p.Name)
                                .ToList();
                            _logger.LogInformation("[FS-v2] dane value properties: {Props}", string.Join(", ", valueProps));

                            // Try reading values
                            string? wartoscStr = null;
                            foreach (var propName in new[] { "WartoscBrutto", "WartoscNetto", "Wartosc", "KwotaBrutto", "KwotaNetto", "SumaBrutto", "SumaNetto" })
                            {
                                var val = DynamicPropertyHelper.GetProperty(dane, propName);
                                if (val != null)
                                {
                                    _logger.LogInformation("[FS-v2] dane.{Prop} = {Value}", propName, (object)(val?.ToString() ?? "(null)"));
                                    if (wartoscStr == null) wartoscStr = val?.ToString();
                                }
                            }

                            if (string.IsNullOrEmpty(wartoscStr))
                            {
                                _logger.LogWarning("[FS-v2] No document value found after Przelicz - this may indicate items weren't added properly");
                            }
                        }
                        catch (Exception valEx)
                        {
                            _logger.LogDebug("[FS-v2] Could not read document values: {Msg}", valEx.Message);
                        }

                        // Also log number of items via Dane.Pozycje if available
                        try
                        {
                            var danePozycje = dane.Pozycje;
                            if (danePozycje != null)
                            {
                                int count = 0;
                                foreach (var p in danePozycje) count++;
                                _logger.LogInformation("[FS-v2] dane.Pozycje count: {Count}", count);
                            }
                        }
                        catch (Exception posEx)
                        {
                            _logger.LogDebug("[FS-v2] Could not count dane.Pozycje: {Msg}", posEx.Message);
                        }

                        // Read Wartosc object properties (it's a complex type)
                        try
                        {
                            var wartoscObj = dane.Wartosc;
                            if (wartoscObj != null)
                            {
                                var wartoscType = ((object)wartoscObj).GetType();
                                var wartoscProps = wartoscType.GetProperties()
                                    .Select(p => {
                                        try { return $"{p.Name}={p.GetValue(wartoscObj)}"; }
                                        catch { return $"{p.Name}=?"; }
                                    })
                                    .ToList();
                                _logger.LogInformation("[FS-v2] Wartosc object: {Props}", string.Join(", ", wartoscProps.Take(10)));
                            }
                        }
                        catch (Exception wartoscEx)
                        {
                            _logger.LogDebug("[FS-v2] Could not read Wartosc: {Msg}", wartoscEx.Message);
                        }

                        // Check KwotaDoZaplaty
                        try
                        {
                            var kwota = dane.KwotaDoZaplaty;
                            _logger.LogInformation("[FS-v2] KwotaDoZaplaty = {Kwota}", (object)(kwota?.ToString() ?? "(null)"));
                        }
                        catch (Exception kwotaEx)
                        {
                            _logger.LogDebug("[FS-v2] Could not read KwotaDoZaplaty: {Msg}", kwotaEx.Message);
                        }
                    }
                    catch (Exception przeliczEx)
                    {
                        _logger.LogWarning("[FS-v2] Przelicz() failed: {Msg}", przeliczEx.Message);
                    }

                    if (request.CalculatePricesFromGross && !SalesCalculation.KeptGross((object)dane))
                    {
                        _logger.LogWarning("[FS-v2] {Reason}", SalesCalculation.NotKept);
                        return (false, null, SalesCalculation.NotKept, new List<string> { SalesCalculation.NotKept });
                    }

                    // Validate data BEFORE trying to save
                    try
                    {
                        var validationErrors = faktura.WalidujDane();
                        if (validationErrors != null)
                        {
                            int validationCount = 0;
                            foreach (var err in validationErrors)
                            {
                                validationCount++;
                                _logger.LogWarning("[FS-v2] WalidujDane error: {Error}", (object)(err?.ToString() ?? "Unknown"));
                            }
                            _logger.LogInformation("[FS-v2] WalidujDane returned {Count} errors", validationCount);
                        }
                        else
                        {
                            _logger.LogInformation("[FS-v2] WalidujDane returned null (no errors)");
                        }
                    }
                    catch (Exception valEx)
                    {
                        _logger.LogInformation("[FS-v2] WalidujDane() not available: {Msg}", valEx.Message);
                    }

                    // Check warehouse and branch settings
                    try
                    {
                        var magazyn = faktura.Dokument.Magazyn;
                        var magazynSymbol = DynamicPropertyHelper.GetString(magazyn, "Symbol");
                        _logger.LogInformation("[FS-v2] Dokument.Magazyn: {Symbol}", (object)(magazynSymbol ?? "(not set)"));
                    }
                    catch (Exception magEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not check Magazyn: {Msg}", magEx.Message);
                    }

                    // Check if document can be saved
                    try
                    {
                        var canSave = faktura.CzyMoznaZapisac();
                        _logger.LogInformation("[FS-v2] CzyMoznaZapisac() returned: {Result}", (object)(canSave?.ToString() ?? "(null)"));

                        // If it returns something with errors, try to extract them
                        if (canSave != null && !((bool)canSave))
                        {
                            _logger.LogWarning("[FS-v2] CzyMoznaZapisac returned false - document cannot be saved");
                        }
                    }
                    catch (Exception canSaveEx)
                    {
                        _logger.LogInformation("[FS-v2] CzyMoznaZapisac() not available: {Msg}", canSaveEx.Message);
                    }

                    // Try to get state before saving
                    try
                    {
                        var stan = faktura.Stan;
                        _logger.LogInformation("[FS-v2] Document state before save: {State}", (object)(stan?.ToString() ?? "(null)"));
                    }
                    catch (Exception stanEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not get Stan: {Msg}", stanEx.Message);
                    }

                    // Check customer is actually set
                    try
                    {
                        var podmiot = dane.Podmiot;
                        if (podmiot != null)
                        {
                            int podmiotId = DynamicPropertyHelper.GetId(podmiot);
                            _logger.LogInformation("[FS-v2] Document has customer set: Id={Id}", podmiotId);
                        }
                        else
                        {
                            _logger.LogWarning("[FS-v2] Document has NO customer set!");
                        }
                    }
                    catch (Exception custEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not check customer: {Msg}", custEx.Message);
                    }

                    // Check items count - try both dane.Pozycje and faktura.Pozycje
                    try
                    {
                        int itemCount = 0;
                        // Try dane.Pozycje first (more reliable for sales documents)
                        try
                        {
                            foreach (var poz in dane.Pozycje)
                            {
                                itemCount++;
                            }
                            _logger.LogInformation("[FS-v2] dane.Pozycje has {Count} items", itemCount);
                        }
                        catch (Exception daneEx)
                        {
                            _logger.LogDebug("[FS-v2] Could not enumerate dane.Pozycje: {Msg}", daneEx.Message);

                            // Fallback to faktura.Pozycje
                            try
                            {
                                foreach (var poz in faktura.Pozycje)
                                {
                                    itemCount++;
                                }
                                _logger.LogInformation("[FS-v2] faktura.Pozycje has {Count} items", itemCount);
                            }
                            catch (Exception fakturaEx)
                            {
                                _logger.LogDebug("[FS-v2] Could not enumerate faktura.Pozycje: {Msg}", fakturaEx.Message);
                            }
                        }
                    }
                    catch (Exception itemEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not count items: {Msg}", itemEx.Message);
                    }

                    // The payment: the requested form through the typed IPlatnosciNaDokumencie (a refusal saves nothing,
                    // never the default instead), or without one Nexo's default payment for the document amount, as before.
                    var requestedPayments = new List<InsERT.Moria.ModelDanych.PlatnoscDokumentu>();
                    if (paymentForm != null)
                    {
                        var (added, paymentRefusal) = RequestedPayment.Add(
                            (object)faktura, paymentForm, paymentFacts!, requestedPayment, _logger, "FS-v3");
                        if (paymentRefusal != null)
                        {
                            return (false, null, paymentRefusal, new List<string> { paymentRefusal });
                        }

                        requestedPayments = added;
                    }
                    else
                    {
                        // Add default payments (required for sales invoices per SDK examples)
                        // SDK pattern: faktura.Platnosci.DodajDomyslnaPlatnoscNatychmiastowaNaKwoteDokumentu()
                        try
                        {
                            faktura.Platnosci.DodajDomyslnaPlatnoscNatychmiastowaNaKwoteDokumentu();
                            _logger.LogInformation("[FS-v3] Called Platnosci.DodajDomyslnaPlatnoscNatychmiastowaNaKwoteDokumentu() successfully");
                        }
                        catch (Exception payEx)
                        {
                            _logger.LogDebug("[FS-v3] DodajDomyslnaPlatnoscNatychmiastowaNaKwoteDokumentu() failed: {Msg}", payEx.Message);

                            // Try alternative payment method
                            try
                            {
                                faktura.Platnosci.DodajPlatnosciDomyslne();
                                _logger.LogInformation("[FS-v3] Called Platnosci.DodajPlatnosciDomyslne() successfully");
                            }
                            catch (Exception payEx2)
                            {
                                _logger.LogDebug("[FS-v3] Platnosci.DodajPlatnosciDomyslne() also failed: {Msg}", payEx2.Message);
                            }
                        }
                    }

                    // NEW: Try calling Bilansuj() to balance the document before save
                    // This might be required for the document to be valid for saving
                    try
                    {
                        var fakturaType = ((object)faktura).GetType();

                        // First, discover Bilansuj method overloads
                        var bilansujMethods = fakturaType.GetMethods()
                            .Where(m => m.Name == "Bilansuj")
                            .Select(m => $"Bilansuj({string.Join(", ", m.GetParameters().Select(p => $"{p.ParameterType.Name} {p.Name}"))})")
                            .ToList();
                        _logger.LogInformation("[FS-v2] Bilansuj method overloads: {Methods}", string.Join("; ", bilansujMethods));

                        // Try calling Bilansuj with different argument combinations
                        bool bilansujCalled = false;

                        // Try with no arguments first (maybe there's a parameterless overload we missed)
                        try
                        {
                            var bilansujMethod = fakturaType.GetMethod("Bilansuj", Type.EmptyTypes);
                            if (bilansujMethod != null)
                            {
                                _logger.LogInformation("[FS-v2] Calling Bilansuj() with no args...");
                                bilansujMethod.Invoke(faktura, null);
                                _logger.LogInformation("[FS-v2] Bilansuj() with no args succeeded");
                                bilansujCalled = true;
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogDebug("[FS-v2] Bilansuj() no args failed: {Msg}", ex.InnerException?.Message ?? ex.Message);
                        }

                        // Bilansuj takes PlatnoscDokumentu - try to get payments and call it
                        if (!bilansujCalled)
                        {
                            try
                            {
                                // First, find the payments collection on dane
                                var daneType = ((object)dane).GetType();
                                var platnosciProp = daneType.GetProperty("PlatnosciDokumentow") ?? daneType.GetProperty("Platnosci") ?? daneType.GetProperty("PlatnosciDokumentu");

                                if (platnosciProp != null)
                                {
                                    var platnosci = platnosciProp.GetValue(dane);
                                    _logger.LogInformation("[FS-v2] Found Platnosci collection, type: {Type}", (object)(platnosci?.GetType().FullName ?? "(null)"));

                                    if (platnosci != null)
                                    {
                                        int platnoscCount = 0;
                                        foreach (var platnosc in (System.Collections.IEnumerable)platnosci)
                                        {
                                            platnoscCount++;
                                            _logger.LogInformation("[FS-v2] Calling Bilansuj(platnosc) for payment {Num}...", platnoscCount);
                                            try
                                            {
                                                var bilansujMethod = fakturaType.GetMethods()
                                                    .FirstOrDefault(m => m.Name == "Bilansuj" && m.GetParameters().Length == 1);
                                                if (bilansujMethod != null)
                                                {
                                                    bilansujMethod.Invoke(faktura, new object[] { platnosc });
                                                    _logger.LogInformation("[FS-v2] Bilansuj(platnosc) succeeded for payment {Num}", platnoscCount);
                                                    bilansujCalled = true;
                                                }
                                            }
                                            catch (Exception bpEx)
                                            {
                                                _logger.LogDebug("[FS-v2] Bilansuj(platnosc) failed: {Msg}", bpEx.InnerException?.Message ?? bpEx.Message);
                                            }
                                        }
                                        _logger.LogInformation("[FS-v2] Processed {Count} payments with Bilansuj", platnoscCount);
                                    }
                                }
                                else
                                {
                                    // List all properties on dane that might be payments
                                    var paymentProps = daneType.GetProperties()
                                        .Where(p => p.Name.Contains("Platn") || p.Name.Contains("Payment"))
                                        .Select(p => p.Name)
                                        .ToList();
                                    _logger.LogInformation("[FS-v2] No Platnosci property found. Payment-related props: {Props}", string.Join(", ", paymentProps));
                                }
                            }
                            catch (Exception reflEx)
                            {
                                _logger.LogDebug("[FS-v2] Bilansuj/payments reflection failed: {Msg}", reflEx.Message);
                            }
                        }

                        if (!bilansujCalled)
                        {
                            _logger.LogWarning("[FS-v2] Could not call any Bilansuj overload successfully");
                        }

                        // Check for balance-related properties after Bilansuj attempt
                        try
                        {
                            var balanceProps = fakturaType.GetProperties()
                                .Where(p => p.Name.Contains("Bilans") || p.Name.Contains("Balance") || p.Name.Contains("Zbilans") || p.Name.Contains("Saldo"))
                                .ToList();
                            foreach (var prop in balanceProps)
                            {
                                try
                                {
                                    var val = prop.GetValue(faktura);
                                    _logger.LogInformation("[FS-v2] After Bilansuj - {PropName} = {Value}", (object)prop.Name, (object)(val?.ToString() ?? "(null)"));
                                }
                                catch { }
                            }
                        }
                        catch { }
                    }
                    catch (Exception bilansujEx)
                    {
                        _logger.LogWarning("[FS-v2] Bilansuj() section failed: {Msg}", bilansujEx.Message);
                    }

                    // List all available methods on faktura that might help with validation/errors
                    try
                    {
                        var fakturaType = ((object)faktura).GetType();
                        var errorMethods = fakturaType.GetMethods()
                            .Where(m => m.Name.Contains("Error") || m.Name.Contains("Valid") || m.Name.Contains("Blad") || m.Name.Contains("Zapisz") || m.Name.Contains("Mozna"))
                            .Select(m => m.Name)
                            .Distinct()
                            .ToList();
                        _logger.LogInformation("[FS-v2] faktura error/validation methods: {Methods}", string.Join(", ", errorMethods));

                        // NEW: List ALL public methods on faktura (first 50)
                        var allMethods = fakturaType.GetMethods()
                            .Where(m => !m.Name.StartsWith("get_") && !m.Name.StartsWith("set_") && !m.Name.StartsWith("add_") && !m.Name.StartsWith("remove_"))
                            .Select(m => m.Name)
                            .Distinct()
                            .OrderBy(m => m)
                            .Take(50)
                            .ToList();
                        _logger.LogInformation("[FS-v2] ALL faktura methods: {Methods}", string.Join(", ", allMethods));

                        // List properties that might contain errors
                        var errorProps = fakturaType.GetProperties()
                            .Where(p => p.Name.Contains("Error") || p.Name.Contains("Blad") || p.Name.Contains("Invalid") || p.Name.Contains("Status") || p.Name.Contains("Stan"))
                            .Select(p => p.Name)
                            .ToList();
                        _logger.LogInformation("[FS-v2] faktura error/status properties: {Props}", string.Join(", ", errorProps));

                        // NEW: List ALL methods containing "Zapis" to find alternative save methods
                        var allSaveMethods = fakturaType.GetMethods()
                            .Where(m => m.Name.Contains("Zapis") || m.Name.Contains("Save") || m.Name.Contains("Commit") || m.Name.Contains("Persist"))
                            .Select(m => $"{m.Name}({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name))})")
                            .Distinct()
                            .ToList();
                        _logger.LogInformation("[FS-v2] All save-related methods: {Methods}", string.Join("; ", allSaveMethods));

                        // NEW: List methods related to periods/dates (might help with closed period issue)
                        var periodMethods = fakturaType.GetMethods()
                            .Where(m => m.Name.Contains("Okres") || m.Name.Contains("Period") || m.Name.Contains("Zamkn") || m.Name.Contains("Close") || m.Name.Contains("Data"))
                            .Select(m => m.Name)
                            .Distinct()
                            .ToList();
                        if (periodMethods.Any())
                        {
                            _logger.LogInformation("[FS-v2] Period/date related methods: {Methods}", string.Join(", ", periodMethods));
                        }
                    }
                    catch (Exception typeEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not list faktura methods: {Msg}", typeEx.Message);
                    }

                    // Check if number is already taken
                    try
                    {
                        string reservedNumber = faktura.PodajPodgladNumeru()?.ToString() ?? "";
                        _logger.LogInformation("[FS-v2] Will save with number: {Number}", reservedNumber);
                    }
                    catch { }

                    // NEW: Check MoznaZapisac PROPERTY (different from CzyMoznaZapisac method)
                    try
                    {
                        var moznaZapisacProp = faktura.MoznaZapisac;
                        _logger.LogInformation("[FS-v2] faktura.MoznaZapisac (property) = {Value}", (object)(moznaZapisacProp?.ToString() ?? "(null)"));
                    }
                    catch (Exception mzEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not read MoznaZapisac property: {Msg}", mzEx.Message);
                    }

                    // NEW: Check InvalidData DIRECTLY on faktura (not via Dokument)
                    try
                    {
                        var invalidData = faktura.InvalidData;
                        if (invalidData != null)
                        {
                            _logger.LogWarning("[FS-v2] faktura.InvalidData is NOT null! Type: {Type}", (object)((object)invalidData).GetType().FullName);

                            // Try to enumerate if it's a collection
                            try
                            {
                                int invalidCount = 0;
                                foreach (var item in invalidData)
                                {
                                    invalidCount++;
                                    _logger.LogWarning("[FS-v2] InvalidData[{Idx}]: {Item}", invalidCount, (object)(item?.ToString() ?? "(null)"));
                                }
                                _logger.LogWarning("[FS-v2] InvalidData has {Count} items", invalidCount);
                            }
                            catch
                            {
                                // Not enumerable, just log the value
                                _logger.LogWarning("[FS-v2] InvalidData value: {Value}", (object)(invalidData?.ToString() ?? "(null)"));
                            }
                        }
                        else
                        {
                            _logger.LogInformation("[FS-v2] faktura.InvalidData is null (no validation errors)");
                        }
                    }
                    catch (Exception idEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not read faktura.InvalidData: {Msg}", idEx.Message);
                    }

                    // NEW: Check ValidationDisabled - might be useful for historical imports
                    try
                    {
                        var valDisabled = faktura.ValidationDisabled;
                        _logger.LogInformation("[FS-v2] faktura.ValidationDisabled = {Value}", (object)(valDisabled?.ToString() ?? "(null)"));
                    }
                    catch (Exception vdEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not read ValidationDisabled: {Msg}", vdEx.Message);
                    }

                    // NEW: Try to read Dane.InvalidData as well
                    try
                    {
                        var daneInvalidData = dane.InvalidData;
                        if (daneInvalidData != null)
                        {
                            _logger.LogWarning("[FS-v2] dane.InvalidData is NOT null! Type: {Type}", (object)((object)daneInvalidData).GetType().FullName);
                            try
                            {
                                int count = 0;
                                foreach (var item in daneInvalidData)
                                {
                                    count++;
                                    _logger.LogWarning("[FS-v2] dane.InvalidData[{Idx}]: {Item}", count, (object)(item?.ToString() ?? "(null)"));
                                }
                            }
                            catch
                            {
                                _logger.LogWarning("[FS-v2] dane.InvalidData: {Value}", (object)(daneInvalidData?.ToString() ?? "(null)"));
                            }
                        }
                    }
                    catch (Exception daneIdEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not read dane.InvalidData: {Msg}", daneIdEx.Message);
                    }

                    // NEW: Try to access underlying ObjectContext to check for EF6 errors
                    try
                    {
                        // Try to get DataDomain (might give access to context)
                        var dataDomain = faktura.DataDomain;
                        _logger.LogInformation("[FS-v2] faktura.DataDomain type: {Type}", (object)((object)dataDomain)?.GetType().FullName ?? "(null)");

                        // List properties on DataDomain
                        if (dataDomain != null)
                        {
                            var ddType = ((object)dataDomain).GetType();
                            var ddProps = ddType.GetProperties().Select(p => p.Name).Take(20).ToList();
                            _logger.LogInformation("[FS-v2] DataDomain properties: {Props}", string.Join(", ", ddProps));

                            // Try to find ObjectContext
                            var ctxProp = ddType.GetProperty("Context") ?? ddType.GetProperty("ObjectContext");
                            if (ctxProp != null)
                            {
                                var ctx = ctxProp.GetValue(dataDomain);
                                _logger.LogInformation("[FS-v2] Found context: {Type}", (object)((object?)ctx)?.GetType().FullName ?? "(null)");
                            }
                        }
                    }
                    catch (Exception ddEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not access DataDomain: {Msg}", ddEx.Message);
                    }

                    // NEW: Check what document status 15 means and list available statuses
                    try
                    {
                        var statusyManager = _sferaService.GetManager("StatusyDokumentow");
                        if (statusyManager != null)
                        {
                            var statusList = new List<string>();
                            foreach (var s in DynamicPropertyHelper.SafeGetAll((object)statusyManager))
                            {
                                int sId = DynamicPropertyHelper.GetId(s);
                                string? sName = DynamicPropertyHelper.GetString(s, "Nazwa") ?? DynamicPropertyHelper.GetString(s, "Symbol");
                                statusList.Add($"[{sId}] {sName}");
                            }
                            _logger.LogInformation("[FS-v2] Available document statuses: {Statuses}", string.Join(", ", statusList.Take(20)));
                        }
                    }
                    catch (Exception statusEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not list document statuses: {Msg}", statusEx.Message);
                    }

                    // NEW: Check if current status allows saving
                    try
                    {
                        var currentStatus = faktura.Dokument.StatusDokumentu;
                        if (currentStatus != null)
                        {
                            var statusType = ((object)currentStatus).GetType();
                            var statusProps = statusType.GetProperties()
                                .Select(p => {
                                    try { return $"{p.Name}={p.GetValue(currentStatus)}"; }
                                    catch { return $"{p.Name}=?"; }
                                })
                                .ToList();
                            _logger.LogInformation("[FS-v2] Current StatusDokumentu properties: {Props}", string.Join(", ", statusProps.Take(15)));

                            // Check if TworzDokumentyAutomatyczne is causing the problem
                            var tworzAutoProperty = statusType.GetProperty("TworzDokumentyAutomatyczne");
                            if (tworzAutoProperty != null)
                            {
                                var tworzAuto = tworzAutoProperty.GetValue(currentStatus);
                                if (tworzAuto != null && (bool)tworzAuto == true)
                                {
                                    _logger.LogWarning("[FS-v2] STATUS HAS TworzDokumentyAutomatyczne=True - this may be causing save failure for historical documents!");
                                    _logger.LogWarning("[FS-v2] The SDK is trying to create automatic WZ documents which may fail for past dates.");
                                }
                            }

                            // Check SkutekMagazynowyWydania
                            var skutekProp = statusType.GetProperty("SkutekMagazynowyWydania");
                            if (skutekProp != null)
                            {
                                var skutek = skutekProp.GetValue(currentStatus);
                                _logger.LogInformation("[FS-v2] Status SkutekMagazynowyWydania={Skutek}", (object)(skutek?.ToString() ?? "(null)"));
                            }
                        }
                    }
                    catch (Exception csEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not read current status details: {Msg}", csEx.Message);
                    }

                    // NEW: Try to find and use ObjectContext from the entity
                    try
                    {
                        var dokument = faktura.Dokument;
                        var dokType = ((object)dokument).GetType();

                        // Look for ObjectContext property
                        var contextProp = dokType.GetProperty("ObjectContext") ??
                                         dokType.GetProperty("Context") ??
                                         dokType.GetProperty("DataContext");
                        if (contextProp != null)
                        {
                            var objContext = contextProp.GetValue(dokument);
                            if (objContext != null)
                            {
                                _logger.LogInformation("[FS-v2] Found ObjectContext on Dokument: {Type}", (object)((object)objContext).GetType().FullName);

                                // Try to get ObjectStateManager
                                var osmProp = ((object)objContext).GetType().GetProperty("ObjectStateManager");
                                if (osmProp != null)
                                {
                                    var osm = osmProp.GetValue(objContext);
                                    _logger.LogInformation("[FS-v2] Got ObjectStateManager");

                                    // Try to get state entries with errors
                                    var getEntriesMethod = ((object)osm!).GetType().GetMethod("GetObjectStateEntries", new[] { typeof(System.Data.Entity.EntityState) });
                                    if (getEntriesMethod != null)
                                    {
                                        var addedEntries = getEntriesMethod.Invoke(osm, new object[] { System.Data.Entity.EntityState.Added });
                                        int entryCount = 0;
                                        foreach (var entry in (System.Collections.IEnumerable)addedEntries!)
                                        {
                                            entryCount++;
                                        }
                                        _logger.LogInformation("[FS-v2] ObjectStateManager has {Count} Added entries", entryCount);
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception ctxEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not access ObjectContext: {Msg}", ctxEx.Message);
                    }

                    // NEW: Check Dokument entity state
                    try
                    {
                        var dokument = faktura.Dokument;
                        var dokType = ((object)dokument).GetType();

                        // List all properties on Dokument that might indicate state/errors
                        var stateProps = dokType.GetProperties()
                            .Where(p => p.Name.Contains("State") || p.Name.Contains("Stan") || p.Name.Contains("Error") || p.Name.Contains("Valid") || p.Name.Contains("Status"))
                            .Select(p => {
                                try { return $"{p.Name}={p.GetValue(dokument)}"; }
                                catch { return $"{p.Name}=?"; }
                            })
                            .ToList();
                        if (stateProps.Any())
                        {
                            _logger.LogInformation("[FS-v2] Dokument state/error props: {Props}", string.Join(", ", stateProps));
                        }

                        // Check EntityKey (indicates if entity is new or existing)
                        try
                        {
                            var entityKey = dokType.GetProperty("EntityKey")?.GetValue(dokument);
                            _logger.LogInformation("[FS-v2] Dokument.EntityKey: {Key}", (object)(entityKey?.ToString() ?? "(null)"));
                        }
                        catch { }
                    }
                    catch (Exception dokEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not check Dokument entity: {Msg}", dokEx.Message);
                    }

                    // NEW: Subscribe to ChangesSavedCompleted event to capture save result
                    bool changesSavedEventFired = false;
                    EventHandler? changesSavedHandler = null;
                    try
                    {
                        changesSavedHandler = (sender, args) => {
                            changesSavedEventFired = true;
                            _logger.LogInformation("[FS-v2] ChangesSavedCompleted event fired! Args type: {Type}", (object)(args?.GetType().FullName ?? "(null)"));
                        };
                        var fakturaType = ((object)faktura).GetType();
                        var eventInfo = fakturaType.GetEvent("ChangesSavedCompleted");
                        if (eventInfo != null)
                        {
                            eventInfo.AddEventHandler(faktura, changesSavedHandler);
                            _logger.LogDebug("[FS-v2] Subscribed to ChangesSavedCompleted event");
                        }
                    }
                    catch (Exception evtEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not subscribe to ChangesSavedCompleted: {Msg}", evtEx.Message);
                    }

                    // NEW: Allow user to specify StatusId for NON-historical documents only
                    // (Historical documents get their status set earlier at line ~885)
                    bool isNonHistorical = !request.IssueDate.HasValue || (request.IssueDate.HasValue && request.IssueDate.Value.Date >= DateTime.Today.AddDays(-30));
                    if (isNonHistorical && request.StatusId.HasValue)
                    {
                        try
                        {
                            _logger.LogInformation("[FS-v2] Setting StatusDokumentuId to user-specified value (non-historical): {StatusId}", (object)request.StatusId.Value);
                            dane.StatusDokumentuId = request.StatusId.Value;
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning("[FS-v2] Could not set StatusDokumentuId: {Msg}", ex.Message);
                        }
                    }

                    // NOTE: Historical document status configuration now happens BEFORE adding items (see line ~885)
                    // This duplicate logic after items are added has been disabled because setting status
                    // after adding items doesn't work - the SDK has already set up constraints/triggers
                    // based on the initial status when items were added.
                    /*
                    // OLD: For historical documents, try to change status or find a workaround (MOVED EARLIER)
                    bool isHistoricalDoc = request.IssueDate.HasValue && request.IssueDate.Value.Date < DateTime.Today.AddDays(-30);
                    if (isHistoricalDoc)
                    {
                        try
                        {
                            _logger.LogInformation("[FS-v2] Historical document - checking if we can avoid auto-doc creation...");

                            var currentStatusId = dane.StatusDokumentuId;
                            _logger.LogInformation("[FS-v2] Current StatusDokumentuId: {Id}", (object)(currentStatusId?.ToString() ?? "(null)"));

                            // CRITICAL FIX: Use StatusId from request or default to 4 ("Bez rezerwacji") for historical documents
                            // Status 4 has TworzDokumentyAutomatyczne=False, so it won't try to create automatic WZ documents
                            int targetStatusId = request.StatusId ?? 4; // Default to "Bez rezerwacji"
                            _logger.LogInformation("[FS-v2] Setting StatusDokumentuId to {TargetStatus} (request.StatusId={RequestStatus}, default=4 'Bez rezerwacji')",
                                (object)targetStatusId, (object)(request.StatusId?.ToString() ?? "(null)"));

                            // [Old historical status code removed - approximately 400 lines]
                            // This code attempted to change status AFTER adding items, which does not work.
                            // Historical status is now set BEFORE adding items (see line ~885).
                            */

                    // The form of the invoice (paper / KSeF), last before the save: setting the buyer may set a default.
                    // A refusal returns before Zapisz(); disposing explicitNumber gives a stated number back.
                    if (request.InvoiceForm != null)
                    {
                        string? formRefusal = InvoiceForm.Apply((InsERT.Moria.ModelDanych.Dokument)dane, request.InvoiceForm);
                        if (formRefusal != null)
                        {
                            return (false, null, formRefusal, new List<string> { formRefusal });
                        }
                    }

                    // The requested payment as Nexo holds it after every other change (status, form, balancing): one
                    // payment of that form and kind for the amount to pay, due as asked. A mismatch saves nothing.
                    if (paymentFacts != null)
                    {
                        var paymentMismatches = RequestedPayment.CheckBeforeSave(
                            (InsERT.Moria.ModelDanych.Dokument)dane, requestedPayments, paymentFacts, requestedPayment);
                        if (paymentMismatches.Count > 0)
                        {
                            _logger.LogWarning("[FS-v3] Payment before Zapisz(): {Mismatches}", string.Join(" ", paymentMismatches));
                            return (false, null, "The payment Nexo holds is not the requested one; nothing was saved", paymentMismatches);
                        }
                    }

                    // Still in the API key's branch after the buyer, lines and payments: checked again last before the save.
                    string? saveBranchRefusal = RefuseOtherBranch("before Zapisz()");
                    if (saveBranchRefusal != null)
                    {
                        return (false, null, saveBranchRefusal, new List<string> { saveBranchRefusal });
                    }

                    // A stated number (and its extension) read back last before the save; a refusal here gives it back.
                    string? numberBeforeSave = explicitNumber.CheckBeforeSave();
                    if (numberBeforeSave != null)
                    {
                        return (false, null, numberBeforeSave, new List<string> { numberBeforeSave });
                    }

                    _logger.LogInformation("[FS-v2] Calling Zapisz()...");

                    // Wrap Zapisz in try-catch to capture any exception. From here a stated number is kept unless
                    // Zapisz() returns false: a throw leaves the outcome unknown.
                    object? saveResult = null;
                    Exception? saveException = null;
                    explicitNumber.MarkSaveAttempted();
                    try
                    {
                        saveResult = faktura.Zapisz();
                    }
                    catch (Exception ex)
                    {
                        saveException = ex;
                        _logger.LogError(ex, "[FS-v2] Zapisz() threw exception: {Msg}", ex.Message);
                    }

                    // Log whether ChangesSavedCompleted event fired
                    _logger.LogInformation("[FS-v2] ChangesSavedCompleted event fired: {Fired}", changesSavedEventFired);

                    // Unsubscribe from event
                    try
                    {
                        if (changesSavedHandler != null)
                        {
                            var fakturaType = ((object)faktura).GetType();
                            var eventInfo = fakturaType.GetEvent("ChangesSavedCompleted");
                            eventInfo?.RemoveEventHandler(faktura, changesSavedHandler);
                        }
                    }
                    catch { }

                    bool isSaved = false;
                    if (saveException == null)
                    {
                        // Log detailed info about saveResult
                        if (saveResult != null)
                        {
                            var resultType = saveResult.GetType();
                            _logger.LogInformation("[FS-v2] Zapisz() result type: {Type}, value: {Value}", (object)resultType.FullName, (object)saveResult.ToString()!);

                            // If it's not a simple bool, check for properties
                            if (resultType != typeof(bool))
                            {
                                var resultProps = resultType.GetProperties()
                                    .Select(p => {
                                        try { return $"{p.Name}={p.GetValue(saveResult)}"; }
                                        catch { return $"{p.Name}=?"; }
                                    })
                                    .ToList();
                                _logger.LogInformation("[FS-v2] Zapisz() result properties: {Props}", string.Join(", ", resultProps));
                            }
                        }

                        try
                        {
                            isSaved = (bool)saveResult!;
                        }
                        catch
                        {
                            isSaved = saveResult != null && saveResult.ToString()!.ToLower() == "true";
                        }
                        _logger.LogInformation("[FS-v2] Zapisz() returned: {Result}, isSaved={IsSaved}", (object)(saveResult?.ToString() ?? "(null)"), isSaved);
                    }

                    // NEW: Check InvalidData AFTER save attempt (errors might be populated by Zapisz)
                    try
                    {
                        var invalidDataAfter = faktura.InvalidData;
                        if (invalidDataAfter != null)
                        {
                            int afterCount = 0;
                            foreach (var item in invalidDataAfter)
                            {
                                afterCount++;
                                // Try to get more details from ITypedDataErrorInfo
                                try
                                {
                                    var itemType = ((object)item).GetType();
                                    var errorProp = itemType.GetProperty("ErrorMessage") ?? itemType.GetProperty("Message") ?? itemType.GetProperty("Error");
                                    var propProp = itemType.GetProperty("PropertyName") ?? itemType.GetProperty("Property");
                                    string errorMsg = errorProp?.GetValue(item)?.ToString() ?? item?.ToString() ?? "(null)";
                                    string propName = propProp?.GetValue(item)?.ToString() ?? "(unknown)";
                                    _logger.LogWarning("[FS-v2] InvalidData AFTER save [{Idx}]: Property={Prop}, Error={Error}", afterCount, (object)propName, (object)errorMsg);
                                }
                                catch
                                {
                                    _logger.LogWarning("[FS-v2] InvalidData AFTER save [{Idx}]: {Item}", afterCount, (object)(item?.ToString() ?? "(null)"));
                                }
                            }
                            if (afterCount > 0)
                            {
                                _logger.LogWarning("[FS-v2] InvalidData has {Count} items AFTER Zapisz() - these may explain the failure", afterCount);
                            }
                        }
                    }
                    catch (Exception idAfterEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not read InvalidData after save: {Msg}", idAfterEx.Message);
                    }

                    // NEW: Check MoznaZapisac AFTER save attempt
                    try
                    {
                        var moznaZapisacAfter = faktura.MoznaZapisac;
                        _logger.LogInformation("[FS-v2] MoznaZapisac AFTER Zapisz(): {Value}", (object)(moznaZapisacAfter?.ToString() ?? "(null)"));
                    }
                    catch { }

                    // A refused Zapisz() is final: no save without validation and no retry. A fiscal document
                    // saved past its validation (wrong number, buyer, totals) is worse than none.
                    if (!isSaved && saveException == null)
                    {
                        explicitNumber.MarkNotSaved();
                        _logger.LogWarning("[FS-v2] Zapisz() returned false; reporting the validation errors, no alternative saves");
                    }

                    if (isSaved)
                    {
                        explicitNumber.MarkSaved();
                        string docNumber = faktura.PodajPodgladNumeru()?.ToString() ?? "";
                        int docId = (int)faktura.Dokument.Id;
                        _logger.LogInformation("[FS-v2] Created sales invoice {Number}, Id={Id}", docNumber, docId);

                        return (true, WithSavedPayments(MapSalesDocumentToDto(dane), docId, "FS-v2"), "Sales invoice created successfully", new List<string>());
                    }
                    else
                    {
                        _logger.LogWarning("[FS-v2] Zapisz() failed, extracting errors...");

                        // Try to call PobierzBledy or similar methods
                        try
                        {
                            var bledy = faktura.PobierzBledy();
                            if (bledy != null)
                            {
                                foreach (var b in bledy)
                                {
                                    _logger.LogWarning("[FS-v2] PobierzBledy: {Error}", (object)(b?.ToString() ?? "Unknown"));
                                }
                            }
                        }
                        catch (Exception pbEx)
                        {
                            _logger.LogDebug("[FS-v2] PobierzBledy() not available: {Msg}", pbEx.Message);
                        }

                        // Try BledyWalidacji
                        try
                        {
                            var bledyWal = faktura.BledyWalidacji;
                            if (bledyWal != null)
                            {
                                foreach (var b in bledyWal)
                                {
                                    _logger.LogWarning("[FS-v2] BledyWalidacji: {Error}", (object)(b?.ToString() ?? "Unknown"));
                                }
                            }
                        }
                        catch (Exception bwEx)
                        {
                            _logger.LogDebug("[FS-v2] BledyWalidacji not available: {Msg}", bwEx.Message);
                        }

                        // Try Informacje
                        try
                        {
                            var info = faktura.Informacje;
                            if (info != null)
                            {
                                _logger.LogInformation("[FS-v2] faktura.Informacje: {Info}", (object)(info?.ToString() ?? "(null)"));
                            }
                        }
                        catch { }

                        // Try Status
                        try
                        {
                            var status = faktura.Status;
                            _logger.LogInformation("[FS-v2] faktura.Status: {Status}", (object)(status?.ToString() ?? "(null)"));
                        }
                        catch { }

                        List<string> errors = GetBusinessObjectErrors(faktura);
                        _logger.LogWarning("[FS-v2] GetBusinessObjectErrors returned {Count} errors", errors?.Count ?? 0);
                        if (errors != null && errors.Count > 0)
                        {
                            foreach (string err in errors)
                            {
                                _logger.LogWarning("[FS-v2] BusinessObject error: {Error}", err);
                            }
                        }
                        else
                        {
                            errors ??= new List<string>();

                            // Try various error extraction methods
                            // Method 1: Dokument.InvalidData
                            try
                            {
                                var docInvalidData = DynamicPropertyHelper.GetProperty(faktura.Dokument, "InvalidData");
                                if (docInvalidData != null)
                                {
                                    foreach (var ei in docInvalidData)
                                    {
                                        string errMsg = ei?.ToString() ?? "Dokument validation error";
                                        _logger.LogWarning("[FS-v2] Dokument.InvalidData: {Error}", errMsg);
                                        if (!errors.Contains(errMsg)) errors.Add(errMsg);
                                    }
                                }
                            }
                            catch (Exception ex) { _logger.LogDebug("[FS-v2] Dokument.InvalidData failed: {Msg}", ex.Message); }

                            // Method 2: Dane.InvalidData
                            try
                            {
                                var daneInvalidData = DynamicPropertyHelper.GetProperty(dane, "InvalidData");
                                if (daneInvalidData != null)
                                {
                                    foreach (var ei in daneInvalidData)
                                    {
                                        string errMsg = ei?.ToString() ?? "Dane validation error";
                                        _logger.LogWarning("[FS-v2] Dane.InvalidData: {Error}", errMsg);
                                        if (!errors.Contains(errMsg)) errors.Add(errMsg);
                                    }
                                }
                            }
                            catch (Exception ex) { _logger.LogDebug("[FS-v2] Dane.InvalidData failed: {Msg}", ex.Message); }

                            // Method 3: Bledy property
                            try
                            {
                                var bledy = DynamicPropertyHelper.GetProperty(faktura, "Bledy");
                                if (bledy != null)
                                {
                                    foreach (var b in bledy)
                                    {
                                        string errMsg = b?.ToString() ?? "Bledy error";
                                        _logger.LogWarning("[FS-v2] Bledy: {Error}", errMsg);
                                        if (!errors.Contains(errMsg)) errors.Add(errMsg);
                                    }
                                }
                            }
                            catch (Exception ex) { _logger.LogDebug("[FS-v2] Bledy failed: {Msg}", ex.Message); }

                            // Method 4: Try Pozycje errors (use dane.Pozycje for sales documents)
                            try
                            {
                                var pozycje = dane.Pozycje;
                                if (pozycje != null)
                                {
                                    foreach (var poz in pozycje)
                                    {
                                        var pozInvalid = DynamicPropertyHelper.GetProperty(poz, "InvalidData");
                                        if (pozInvalid != null)
                                        {
                                            foreach (var pi in pozInvalid)
                                            {
                                                string errMsg = pi?.ToString() ?? "Position validation error";
                                                _logger.LogWarning("[FS-v2] Pozycja.InvalidData: {Error}", errMsg);
                                                if (!errors.Contains(errMsg)) errors.Add(errMsg);
                                            }
                                        }
                                    }
                                }
                            }
                            catch (Exception ex) { _logger.LogDebug("[FS-v2] dane.Pozycje.InvalidData failed: {Msg}", ex.Message); }

                            // Method 5: WalidujDane (similar to WarehouseDocumentsController)
                            try
                            {
                                var validationErrors = faktura.WalidujDane();
                                if (validationErrors != null)
                                {
                                    foreach (var err in validationErrors)
                                    {
                                        string errStr = (string)(err?.ToString() ?? "Unknown validation error");
                                        _logger.LogWarning("[FS-v2] WalidujDane error (post-save): {Error}", (object)errStr);
                                        if (!errors.Contains(errStr))
                                            errors.Add(errStr);
                                    }
                                }
                            }
                            catch (Exception vex)
                            {
                                _logger.LogDebug("[FS-v2] WalidujDane (post-save) failed: {Msg}", vex.Message);
                            }

                            if (errors.Count == 0 && saveException == null)
                            {
                                _logger.LogWarning("[FS-v2] No errors found but Zapisz() returned false. Document may have validation issues not exposed via standard properties.");
                                errors.Add("Document save failed - no specific error message available from SDK");
                            }
                        }

                        if (saveException != null)
                        {
                            // Zapisz() threw (SQL timeout, deadlock, ...), validation messages or not: the commit may have
                            // happened. The stated number is kept; 500 "outcome unknown", never a 400 refusal.
                            throw new SaveOutcomeUnknownException("the sales invoice", explicitNumber.NumberBeforeSave,
                                errors ?? new List<string>(), saveException);
                        }

                        return (false, null, "Failed to create sales invoice", errors ?? new List<string>());
                    }
                }
            });

            if (result.Success)
            {
                return CreatedAtAction(nameof(GetDocument), new { id = result.Data?.Id }, ApiResponse<DocumentDto>.Ok(result.Data!, result.Message));
            }
            else if (result.Errors.Any())
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(result.Message, result.Errors));
            }
            else
            {
                return StatusCode(500, ApiResponse<DocumentDto>.Error(result.Message));
            }
        }
        catch (SaveOutcomeUnknownException unknown)
        {
            // No "saved" in the answer: it is unknown. Logged again here, where the entry carries the id the client gets.
            _logger.LogError(unknown, "{Message}", unknown.Message);
            return StatusCode(500, ApiResponse<DocumentDto>.Error(
                unknown.Message, unknown.Errors.Concat(ServerError.Details(HttpContext)).ToList()));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating sales invoice");
            return StatusCode(500, ApiResponse<DocumentDto>.Error("Error creating sales invoice", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Create a new customer order (Zamowienie od klienta)
    /// </summary>
    /// <remarks>
    /// IMPORTANT: This endpoint requires WindowsFormsSynchronizationContext on the SDK thread.
    /// The document creation pattern is:
    /// 1. Set warehouse on Dokument.Magazyn
    /// 2. Call ZarezerwujNumer() to reserve document number
    /// 3. Add items using Pozycje.Dodaj(towarId)
    /// 4. Call Zapisz() to save
    /// A reserved number is given back only when nothing was saved for sure (a refusal before Zapisz(), or Zapisz()
    /// returned false: 400). When Zapisz() throws, the outcome is unknown: 500 without <c>saved</c>, the number kept
    /// and named; check <c>GET /api/documents/by-number/{number}</c> before retrying.
    /// </remarks>
    [HttpPost("customer-order")]
    [AppliesRequestBranch]
    public async Task<ActionResult<ApiResponse<DocumentDto>>> CreateCustomerOrder([FromBody] CreateDocumentRequest request)
    {
        try
        {
            // dueDays is applied only where the requested payment is (sales-invoice, receipt); here it would be ignored.
            if (request.DueDays.HasValue)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(RequestedPaymentRules.DueDaysUnsupported,
                    new List<string> { RequestedPaymentRules.DueDaysUnsupported }));
            }

            // The branch to create the document in: branchSymbol when the API key may name it (RequestBranch).
            var branch = RequestBranch.Apply(HttpContext, request.BranchSymbol);
            if (branch.Refusal != null)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(branch.Refusal, new List<string> { branch.Refusal }));
            }

            if (request.DocumentNumber.HasValue)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(ExplicitDocumentNumber.Unsupported, new List<string> { ExplicitDocumentNumber.Unsupported }));
            }

            // Every line is checked and matched to its card before anything is created (DocumentLineProducts).
            var invalidLines = DocumentLineProducts.CheckRequest(request.Items, "POST /api/documents/customer-order");
            if (invalidLines.Count > 0)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error("Customer order not created; nothing was saved", invalidLines));
            }

            // Use thread-safe execution - EF6 is NOT thread-safe
            var result = await _sferaService.ExecuteWithLockAsync<(bool Success, DocumentDto? Data, string Message, List<string> Errors)>(() =>
            {
                var lineErrors = new List<string>();
                var lines = DocumentLineProducts.Resolve(_sferaService.GetSfera(), request.Items, lineErrors);
                if (lines == null)
                {
                    return (false, null, "Customer order not created: not every line has a product; nothing was saved", lineErrors);
                }

                var zamowieniaManager = _sferaService.GetManager("ZamowieniaOdKlientow");
                if (zamowieniaManager == null)
                {
                    return (false, null, "Failed to get ZamowieniaOdKlientow manager", new List<string>());
                }

                var konfiguracje = _sferaService.GetManager("Konfiguracje");
                var konfiguracja = konfiguracje?.DaneDomyslne?.ZamowienieOdKlienta;

                // A named branch: the document is created in it outright (RequestBranch); otherwise as before.
                var inBranch = RequestBranch.Create(_sferaService.GetSfera(), branch, request.WarehouseSymbol, RequestBranch.Kind.CustomerOrder);
                if (inBranch.Refusal != null)
                {
                    return (false, null, inBranch.Refusal, new List<string> { inBranch.Refusal });
                }

                using (var zamowienie = inBranch.Document ?? (konfiguracja != null ? zamowieniaManager.Utworz(konfiguracja) : zamowieniaManager.Utworz()))
                {
                    dynamic dane = zamowienie.Dane;

                    // Set customer
                    if (SetCustomerOnDocument((object)dane, request.CustomerId, request.CustomerNIP) is { } customerRefusal)
                    {
                        return (false, null, customerRefusal, new List<string> { customerRefusal });
                    }

                    // CRITICAL: Set warehouse on Dokument (not Dane!) - required for document numbering
                    if (!string.IsNullOrEmpty(request.WarehouseSymbol))
                    {
                        var magazyny = _sferaService.GetManager("Magazyny");
                        if (magazyny != null)
                        {
                            dynamic? magazyn = null;
                            foreach (var m in DynamicPropertyHelper.SafeGetAll((object)magazyny))
                            {
                                if (DynamicPropertyHelper.GetString(m, "Symbol") == request.WarehouseSymbol)
                                {
                                    magazyn = m;
                                    break;
                                }
                            }
                            if (magazyn != null)
                            {
                                zamowienie.Dokument.Magazyn = magazyn;
                            }
                        }
                    }

                    // CRITICAL: Set dates BEFORE ZarezerwujNumer so document number includes correct year/month
                    if (request.IssueDate.HasValue)
                    {
                        if (!DynamicPropertyHelper.TrySetProperty(dane, "DataWydaniaWystawienia", request.IssueDate.Value))
                        {
                            DynamicPropertyHelper.TrySetProperty(dane, "DataWystawienia", request.IssueDate.Value);
                        }
                    }

                    if (RequestBranch.Check(branch, (object)dane, RequestBranch.Kind.CustomerOrder, "before the number", _logger) is { } branchRefusal)
                    {
                        return (false, null, branchRefusal, new List<string> { branchRefusal });
                    }

                    // CRITICAL: Reserve number AFTER setting dates - number depends on date
                    // Only if ReserveNumber flag is true - otherwise number is auto-assigned during Zapisz()
                    // Given back on every way out that surely saved nothing; kept when Zapisz() threw (NumberReservation).
                    using var reservation = new NumberReservation(() => ReleaseReservedNumber((object)zamowienie, "ZK"));
                    string? reservedNumber = null;
                    if (request.ReserveNumber)
                    {
                        zamowienie.ZarezerwujNumer();
                        reservation.Reserved();
                        reservedNumber = SdkMember.Text(() => zamowienie.PodajPodgladNumeru()?.ToString());
                        _logger.LogInformation("Reserved customer order number: {Number}", reservedNumber ?? "");
                    }
                    else
                    {
                        _logger.LogInformation("Customer order number will be auto-assigned during save (preview: {Number})", (string?)zamowienie.PodajPodgladNumeru()?.ToString() ?? "Auto");
                    }

                    // Set notes (skip for invoices and receipts to avoid "Import ILUO" remarks)
                    if (!string.IsNullOrEmpty(request.Notes) && !ShouldSkipImportRemarks(request.Type))
                    {
                        dane.Uwagi = request.Notes;
                    }
                    else if (!string.IsNullOrEmpty(request.Notes))
                    {
                        _logger.LogInformation("Skipping notes for {DocumentType}", request.Type);
                    }

                    // Add the matched lines; one Nexo does not take aborts the order unsaved
                    var addErrors = AddItemsToDocumentById(zamowienie, lines);
                    if (addErrors.Count > 0)
                    {
                        return (false, null, "Customer order not created: not every line could be added; nothing was saved", addErrors);
                    }

                    if (RequestBranch.Check(branch, (object)dane, RequestBranch.Kind.CustomerOrder, "before Zapisz()", _logger) is { } saveBranchRefusal)
                    {
                        return (false, null, saveBranchRefusal, new List<string> { saveBranchRefusal });
                    }

                    bool isSaved;
                    reservation.SaveAttempted();
                    try
                    {
                        isSaved = (bool)zamowienie.Zapisz();
                    }
                    catch (Exception saveEx) when (saveEx is not OutOfMemoryException)
                    {
                        // The commit may have happened: keep the number, answer "outcome unknown" (500).
                        _logger.LogError(saveEx, "Saving the customer order threw; the outcome is unknown (number {Number} kept)", reservedNumber ?? "none reserved");
                        throw new SaveOutcomeUnknownException("the customer order", reservedNumber, Array.Empty<string>(), saveEx);
                    }

                    if (isSaved)
                    {
                        reservation.Saved();
                        string docNumber = zamowienie.PodajPodgladNumeru()?.ToString() ?? "";
                        int docId = (int)zamowienie.Dokument.Id;
                        _logger.LogInformation("Created customer order {Number}, Id={Id}", docNumber, docId);

                        return (true, MapOrderToDto(dane), "Customer order created successfully", new List<string>());
                    }
                    else
                    {
                        reservation.NotSaved();
                        var errors = GetBusinessObjectErrors(zamowienie);
                        return (false, null, "Failed to create customer order", errors);
                    }
                }
            });

            if (result.Success)
            {
                return CreatedAtAction(nameof(GetDocument), new { id = result.Data?.Id }, ApiResponse<DocumentDto>.Ok(result.Data!, result.Message));
            }
            else if (result.Errors.Any())
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(result.Message, result.Errors));
            }
            else
            {
                return StatusCode(500, ApiResponse<DocumentDto>.Error(result.Message));
            }
        }
        catch (SaveOutcomeUnknownException unknown)
        {
            // No "saved" in the answer: it is unknown. Logged again here, where the entry carries the id the client gets.
            _logger.LogError(unknown, "{Message}", unknown.Message);
            return StatusCode(500, ApiResponse<DocumentDto>.Error(
                unknown.Message, unknown.Errors.Concat(ServerError.Details(HttpContext)).ToList()));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating customer order");
            return StatusCode(500, ApiResponse<DocumentDto>.Error("Error creating customer order", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Create a purchase invoice (Faktura zakupu)
    /// </summary>
    /// <remarks>
    /// IMPORTANT: This endpoint requires WindowsFormsSynchronizationContext on the SDK thread.
    /// The document creation pattern is:
    /// 1. Set warehouse on Dokument.Magazyn
    /// 2. Call ZarezerwujNumer() to reserve document number
    /// 3. Add items using Pozycje.Dodaj(towarId)
    /// 4. Call Zapisz() to save
    /// A reserved number is given back only when nothing was saved for sure (a refusal before Zapisz(), or Zapisz()
    /// returned false: 400). When Zapisz() throws, the outcome is unknown: 500 without <c>saved</c>, the number kept
    /// and named; check <c>GET /api/documents/by-number/{number}</c> before retrying.
    /// </remarks>
    [HttpPost("purchase-invoice")]
    [AppliesRequestBranch]
    public async Task<ActionResult<ApiResponse<DocumentDto>>> CreatePurchaseInvoice([FromBody] CreateDocumentRequest request)
    {
        try
        {
            // dueDays is applied only where the requested payment is (sales-invoice, receipt); here it would be ignored.
            if (request.DueDays.HasValue)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(RequestedPaymentRules.DueDaysUnsupported,
                    new List<string> { RequestedPaymentRules.DueDaysUnsupported }));
            }

            // The branch to create the document in: branchSymbol when the API key may name it (RequestBranch).
            var branch = RequestBranch.Apply(HttpContext, request.BranchSymbol);
            if (branch.Refusal != null)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(branch.Refusal, new List<string> { branch.Refusal }));
            }

            if (request.DocumentNumber.HasValue)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(ExplicitDocumentNumber.Unsupported, new List<string> { ExplicitDocumentNumber.Unsupported }));
            }

            // Every line is checked and matched to its card before anything is created (DocumentLineProducts).
            var invalidLines = DocumentLineProducts.CheckRequest(request.Items, "POST /api/documents/purchase-invoice");
            if (invalidLines.Count > 0)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error("Purchase invoice not created; nothing was saved", invalidLines));
            }

            // Use thread-safe execution - EF6 is NOT thread-safe
            var result = await _sferaService.ExecuteWithLockAsync<(bool Success, DocumentDto? Data, string Message, List<string> Errors)>(() =>
            {
                var lineErrors = new List<string>();
                var lines = DocumentLineProducts.Resolve(_sferaService.GetSfera(), request.Items, lineErrors);
                if (lines == null)
                {
                    return (false, null, "Purchase invoice not created: not every line has a product; nothing was saved", lineErrors);
                }

                var dokumentyZakupu = _sferaService.GetManager("DokumentyZakupu");
                if (dokumentyZakupu == null)
                {
                    return (false, null, "Failed to get DokumentyZakupu manager", new List<string>());
                }

                // A named branch: the document is created in it outright (RequestBranch); otherwise as before.
                var inBranch = RequestBranch.Create(_sferaService.GetSfera(), branch, request.WarehouseSymbol, RequestBranch.Kind.PurchaseInvoice);
                if (inBranch.Refusal != null)
                {
                    return (false, null, inBranch.Refusal, new List<string> { inBranch.Refusal });
                }

                using (var faktura = inBranch.Document ?? dokumentyZakupu.UtworzFaktureZakupu())
                {
                    dynamic dane = faktura.Dane;

                    // Set supplier
                    if (SetCustomerOnDocument((object)dane, request.CustomerId, request.CustomerNIP) is { } supplierRefusal)
                    {
                        return (false, null, supplierRefusal, new List<string> { supplierRefusal });
                    }

                    // CRITICAL: Set warehouse on Dokument (not Dane!) - required for document numbering
                    if (!string.IsNullOrEmpty(request.WarehouseSymbol))
                    {
                        var magazyny = _sferaService.GetManager("Magazyny");
                        if (magazyny != null)
                        {
                            dynamic? magazyn = null;
                            foreach (var m in DynamicPropertyHelper.SafeGetAll((object)magazyny))
                            {
                                if (DynamicPropertyHelper.GetString(m, "Symbol") == request.WarehouseSymbol)
                                {
                                    magazyn = m;
                                    break;
                                }
                            }
                            if (magazyn != null)
                            {
                                faktura.Dokument.Magazyn = magazyn;
                            }
                        }
                    }

                    // CRITICAL: Set dates BEFORE reserving number (number format includes year/month)
                    if (request.IssueDate.HasValue)
                    {
                        _logger.LogInformation("Setting FZ IssueDate to: {Date}", request.IssueDate.Value);
                        if (!DynamicPropertyHelper.TrySetProperty(dane, "DataWydaniaWystawienia", request.IssueDate.Value))
                        {
                            DynamicPropertyHelper.TrySetProperty(dane, "DataWystawienia", request.IssueDate.Value);
                        }
                    }

                    if (RequestBranch.Check(branch, (object)dane, RequestBranch.Kind.PurchaseInvoice, "before the number", _logger) is { } branchRefusal)
                    {
                        return (false, null, branchRefusal, new List<string> { branchRefusal });
                    }

                    // Reserve number AFTER setting date (number depends on date!)
                    // Only if ReserveNumber flag is true - otherwise number is auto-assigned during Zapisz()
                    // Given back on every way out that surely saved nothing; kept when Zapisz() threw (NumberReservation).
                    using var reservation = new NumberReservation(() => ReleaseReservedNumber((object)faktura, "FZ"));
                    string? reservedNumber = null;
                    if (request.ReserveNumber)
                    {
                        faktura.ZarezerwujNumer();
                        reservation.Reserved();
                        reservedNumber = SdkMember.Text(() => faktura.PodajPodgladNumeru()?.ToString());
                        _logger.LogInformation("Reserved purchase invoice number: {Number}", reservedNumber ?? "");
                    }
                    else
                    {
                        _logger.LogInformation("Purchase invoice number will be auto-assigned during save (preview: {Number})", (string?)faktura.PodajPodgladNumeru()?.ToString() ?? "Auto");
                    }

                    // Set notes (skip for invoices and receipts to avoid "Import ILUO" remarks)
                    if (!string.IsNullOrEmpty(request.Notes) && !ShouldSkipImportRemarks(request.Type))
                    {
                        dane.Uwagi = request.Notes;
                    }
                    else if (!string.IsNullOrEmpty(request.Notes))
                    {
                        _logger.LogInformation("Skipping notes for {DocumentType}", request.Type);
                    }

                    // Add the matched lines; one Nexo does not take aborts the invoice unsaved
                    var addErrors = AddItemsToDocumentById(faktura, lines);
                    if (addErrors.Count > 0)
                    {
                        return (false, null, "Purchase invoice not created: not every line could be added; nothing was saved", addErrors);
                    }

                    if (RequestBranch.Check(branch, (object)dane, RequestBranch.Kind.PurchaseInvoice, "before Zapisz()", _logger) is { } saveBranchRefusal)
                    {
                        return (false, null, saveBranchRefusal, new List<string> { saveBranchRefusal });
                    }

                    bool isSaved;
                    reservation.SaveAttempted();
                    try
                    {
                        isSaved = (bool)faktura.Zapisz();
                    }
                    catch (Exception saveEx) when (saveEx is not OutOfMemoryException)
                    {
                        // The commit may have happened: keep the number, answer "outcome unknown" (500).
                        _logger.LogError(saveEx, "Saving the purchase invoice threw; the outcome is unknown (number {Number} kept)", reservedNumber ?? "none reserved");
                        throw new SaveOutcomeUnknownException("the purchase invoice", reservedNumber, Array.Empty<string>(), saveEx);
                    }

                    if (isSaved)
                    {
                        reservation.Saved();
                        string docNumber = faktura.PodajPodgladNumeru()?.ToString() ?? "";
                        int docId = (int)faktura.Dokument.Id;
                        _logger.LogInformation("Created purchase invoice {Number}, Id={Id}", docNumber, docId);

                        return (true, MapPurchaseDocumentToDto(dane), "Purchase invoice created successfully", new List<string>());
                    }
                    else
                    {
                        reservation.NotSaved();
                        var errors = GetBusinessObjectErrors(faktura);
                        return (false, null, "Failed to create purchase invoice", errors);
                    }
                }
            });

            if (result.Success)
            {
                return CreatedAtAction(nameof(GetDocument), new { id = result.Data?.Id }, ApiResponse<DocumentDto>.Ok(result.Data!, result.Message));
            }
            else if (result.Errors.Any())
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(result.Message, result.Errors));
            }
            else
            {
                return StatusCode(500, ApiResponse<DocumentDto>.Error(result.Message));
            }
        }
        catch (SaveOutcomeUnknownException unknown)
        {
            // No "saved" in the answer: it is unknown. Logged again here, where the entry carries the id the client gets.
            _logger.LogError(unknown, "{Message}", unknown.Message);
            return StatusCode(500, ApiResponse<DocumentDto>.Error(
                unknown.Message, unknown.Errors.Concat(ServerError.Details(HttpContext)).ToList()));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating purchase invoice");
            return StatusCode(500, ApiResponse<DocumentDto>.Error("Error creating purchase invoice", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Create a purchase invoice (FZ) that realizes saved external receipts (PZ) of one supplier, as Subiekt's "Faktura
    /// zakupu do PZ": the invoice takes the PZ lines and prices and moves no stock.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Body: <c>receiptIds</c> (1-50 PZ: one supplier, warehouse and branch, PLN, with <c>TerminFakturowania</c>, not
    /// corrected, none realized, linked or associated to an FZ yet), <c>issueDate</c> (not after today), a deferred purchase
    /// payment form (<c>paymentMethodId</c> or <c>paymentMethod</c>) with <c>dueDate</c> or <c>dueDays</c>, and to save also
    /// <c>externalNumber</c> (an FZ of the supplier with that number already in Nexo refuses) and <c>expectedTotalGross</c>
    /// and/or <c>expectedAmountToPay</c> (for WNT the amount to pay; <c>tolerance</c> default 0.00). Optionally
    /// <c>mainReceiptId</c>, <c>entryDate</c> (not before the issue date), <c>saleDate</c>, <c>tradeTransactionSymbol</c>
    /// (e.g. WNT), <c>additionalItems</c> (non-stock lines: transport, services), <c>notes</c> and <c>validateOnly</c>. No
    /// <c>documentNumber</c>, no <c>branchSymbol</c>: the invoice is entered in the branch of its receipts.
    /// </para>
    /// <para>
    /// Lines from the PZ keep the PZ prices and cannot be changed here; corrected PZ (KPZ) are not supported yet. Every check
    /// runs before <c>Zapisz()</c>: 400 with nothing saved, 404 for a PZ that is missing or outside the API key's branches.
    /// With <c>validateOnly</c> the filled invoice (lines, totals, payment, the number Nexo predicts for it now) comes back
    /// with 200 and nothing is saved or reserved; a save returns 201 with the invoice as <c>GET /api/documents/{id}</c> shows
    /// it. After the save the realization is read back in SQL (<c>realizedReceiptIds</c>, <c>savedRealization</c>): a
    /// document link (<c>DokumentyRealizowane</c>) missing a requested PZ or naming one not requested, a requested PZ line
    /// the saved invoice does not realize in full, or a realization that cannot be read back, is 500 with <c>notKept</c>
    /// and the saved invoice's id (check it in Subiekt before going on); other read-backs that fail become warnings.
    /// </para>
    /// </remarks>
    [HttpPost("purchase-invoice/from-receipts")]
    [ProducesResponseType(typeof(ApiResponse<PurchaseInvoiceFromReceiptsDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<PurchaseInvoiceFromReceiptsDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<PurchaseInvoiceFromReceiptsDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<PurchaseInvoiceFromReceiptsDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<PurchaseInvoiceFromReceiptsDto>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<PurchaseInvoiceFromReceiptsDto>>> CreatePurchaseInvoiceFromReceipts(
        [FromBody] PurchaseInvoiceFromReceiptsRequest request)
    {
        // The day an invoice cannot be issued after: the bridge host's, as Nexo's own dates are.
        var today = DateTime.Today;
        var invalid = PurchaseInvoiceFromReceiptsRules.CheckRequest(request, today);
        if (invalid.Count > 0)
        {
            return BadRequest(ApiResponse<PurchaseInvoiceFromReceiptsDto>.Error("Invalid purchase invoice request; nothing was saved", invalid));
        }

        var grantedBranches = RequestBranch.Granted(User);
        PurchaseInvoiceFromReceipts.Outcome outcome;
        try
        {
            // The invoice goes into the branch of its receipts. A key limited to branches switches the Sfera context to it
            // for the rest of this request, as for a branchSymbol it may name; the receipts are read and checked again below.
            if (grantedBranches.Count > 0)
            {
                var branch = await _sferaService.ExecuteWithLockAsync(() =>
                    PurchaseInvoiceFromReceipts.ReceiptsBranch(_sferaService.GetSfera(), request.ReceiptIds!, grantedBranches));
                if (!string.IsNullOrEmpty(branch))
                {
                    var resolution = RequestBranch.Apply(HttpContext, branch);
                    if (resolution.Refusal != null)
                    {
                        return BadRequest(ApiResponse<PurchaseInvoiceFromReceiptsDto>.Error(resolution.Refusal, new List<string> { resolution.Refusal }));
                    }
                }
            }

            outcome = await _sferaService.ExecuteWithLockAsync(() =>
                PurchaseInvoiceFromReceipts.Create(_sferaService.GetSfera(), request, grantedBranches, today, _logger));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[FZ from PZ] {Ids}: failed", string.Join(",", request.ReceiptIds ?? new List<int>()));
            return StatusCode(500, ApiResponse<PurchaseInvoiceFromReceiptsDto>.Error(request.ValidateOnly
                ? "Checking the purchase invoice failed; nothing was saved"
                : "Creating the purchase invoice failed; read the receipts (GET /api/documents/{id}, relatedDocuments) before trying again"));
        }

        if ((outcome.Status is PurchaseInvoiceFromReceipts.Status.Ok or PurchaseInvoiceFromReceipts.Status.NotKept)
            && outcome.Result is { Saved: true, DocumentId: int savedId })
        {
            try
            {
                outcome.Result.Document = await _sferaService.ExecuteWithLockAsync(() =>
                {
                    var dokumentyManager = _sferaService.GetManager("Dokumenty");
                    dynamic? dokument = dokumentyManager == null ? null : DynamicPropertyHelper.FindById(dokumentyManager, savedId);
                    if (dokument == null)
                    {
                        return (DocumentDto?)null;
                    }

                    DocumentDto dto = MapDocumentToDto(dokument);
                    if (dokument is InsERT.Moria.ModelDanych.Dokument typed)
                    {
                        dto.RelatedDocuments = DocumentLinks.Read(typed);
                    }

                    return (DocumentDto?)dto;
                });
            }
            catch (Exception ex)
            {
                // Saved already: the read-back is only for the response.
                _logger.LogWarning(ex, "[FZ from PZ] Reading back document {Id} failed", savedId);
                outcome.Result.Warnings.Add($"Saved; reading it back failed, see GET /api/documents/{savedId}.");
            }
        }

        var response = new ApiResponse<PurchaseInvoiceFromReceiptsDto>
        {
            Success = outcome.Status == PurchaseInvoiceFromReceipts.Status.Ok,
            Data = outcome.Result,
            Message = outcome.Message,
            Errors = outcome.Errors,
        };
        return outcome.Status switch
        {
            PurchaseInvoiceFromReceipts.Status.Ok when outcome.Result is { Saved: true, DocumentId: int id } =>
                CreatedAtAction(nameof(GetDocument), new { id }, response),
            PurchaseInvoiceFromReceipts.Status.Ok => Ok(response),
            PurchaseInvoiceFromReceipts.Status.NotFound => NotFound(response),
            PurchaseInvoiceFromReceipts.Status.SaveFailed or PurchaseInvoiceFromReceipts.Status.NotKept => StatusCode(500, response),
            _ => BadRequest(response),
        };
    }

    /// <summary>
    /// Create a sales invoice correction (Korekta faktury sprzedazy)
    /// </summary>
    [HttpPost("sales-invoice-correction")]
    public async Task<ActionResult<ApiResponse<CorrectionDto>>> CreateSalesInvoiceCorrection([FromBody] CreateCorrectionRequest request)
    {
        if (request.OriginalDocumentId.HasValue)
        {
            return await CreateTypedSalesCorrection(request, SalesCorrectionWriter.Kind.InvoiceCorrection);
        }

        if (request.DryRun)
        {
            return BadRequest(ApiResponse<CorrectionDto>.Error(SalesCorrectionWriter.DryRunNeedsOriginal,
                new List<string> { SalesCorrectionWriter.DryRunNeedsOriginal }));
        }

        if (SalesCorrectionWriter.MissingReason(request) is { } missingReason)
        {
            return BadRequest(ApiResponse<CorrectionDto>.Error(missingReason, new List<string> { missingReason }));
        }

        try
        {
            var result = await _sferaService.ExecuteWithLockAsync<(bool Success, bool NotFound, CorrectionDto? Data, string Message, List<string> Errors)>(() =>
            {
                var korektyManager = _sferaService.GetManager("KorektyDokumentowSprzedazy");
                if (korektyManager == null)
                {
                    return (false, false, null, "Failed to get KorektyDokumentowSprzedazy manager", new List<string>());
                }

                dynamic korekta;

                // If we have original document, create correction for it
                if (request.OriginalDocumentId.HasValue)
                {
                    var dokumentySprzedazy = _sferaService.GetManager("DokumentySprzedazy");
                    if (dokumentySprzedazy == null)
                    {
                        return (false, false, null, "Failed to get DokumentySprzedazy manager", new List<string>());
                    }

                    dynamic? oryginal = DynamicPropertyHelper.FindById(dokumentySprzedazy, request.OriginalDocumentId.Value);

                    if (oryginal == null)
                    {
                        return (false, true, null, $"Original document with ID {request.OriginalDocumentId} not found", new List<string>());
                    }

                    korekta = korektyManager.UtworzKorekteFakturySprzedazy(oryginal);
                }
                else
                {
                    // Correction without original document
                    korekta = korektyManager.UtworzKorekteFakturySprzedazy();
                    if (SetCustomerOnDocument((object)korekta.Dane, request.CustomerId, request.CustomerNIP) is { } customerRefusal)
                    {
                        return (false, false, null, customerRefusal, new List<string> { customerRefusal });
                    }
                }

                dynamic dane = korekta.Dane;

                // Set correction reason
                if (!string.IsNullOrEmpty(request.CorrectionReason))
                {
                    dane.PrzyczynaKorekty = request.CorrectionReason;
                }

                // Set notes (skip for invoices and receipts to avoid "Import ILUO" remarks)
                if (!string.IsNullOrEmpty(request.Notes) && !ShouldSkipImportRemarks(DocumentType.SalesInvoiceCorrection))
                {
                    dane.Uwagi = request.Notes;
                }
                else if (!string.IsNullOrEmpty(request.Notes))
                {
                    _logger.LogInformation("Skipping notes for SalesInvoiceCorrection");
                }

                if (request.IssueDate.HasValue)
                {
                    if (!DynamicPropertyHelper.TrySetProperty(dane, "DataWydaniaWystawienia", request.IssueDate.Value))
                    {
                        DynamicPropertyHelper.TrySetProperty(dane, "DataWystawienia", request.IssueDate.Value);
                    }
                }

                // Add correction items
                AddCorrectionItems(korekta, request.Items);

                if ((bool)korekta.Zapisz())
                {
                    string? fullNumber = DynamicPropertyHelper.GetString(dane, "NumerWewnetrzny", "PelnaSygnatura");
                    _logger.LogInformation("Created sales invoice correction {Number}", fullNumber);

                    return (true, false, MapCorrectionToDto(dane), "Sales invoice correction created successfully", new List<string>());
                }
                else
                {
                    var errors = GetBusinessObjectErrors(korekta);
                    return (false, false, null, "Failed to create sales invoice correction", errors);
                }
            });

            if (result.NotFound)
            {
                return NotFound(ApiResponse<CorrectionDto>.Error(result.Message));
            }
            else if (result.Success)
            {
                return CreatedAtAction(
                    nameof(GetDocument),
                    new { id = result.Data!.Id },
                    ApiResponse<CorrectionDto>.Ok(result.Data, result.Message));
            }
            else if (result.Errors.Any())
            {
                return BadRequest(ApiResponse<CorrectionDto>.Error(result.Message, result.Errors));
            }
            else
            {
                return StatusCode(500, ApiResponse<CorrectionDto>.Error(result.Message));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating sales invoice correction");
            return StatusCode(500, ApiResponse<CorrectionDto>.Error("Error creating sales invoice correction", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Corrects a saved purchase invoice (KFZ of an FZ): quantities and net prices of named positions, and a product swap
    /// (a position taken to 0 and a new line of another product). Typed, all or nothing, read back before and after the
    /// save; <c>validateOnly</c> checks everything and lets Nexo calculate the correction without saving it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The request needs the supplier's correcting invoice number and dates (<c>externalNumber</c>, <c>issueDate</c>,
    /// <c>receiptDate</c>) and whether it is in KSeF: a correction with a <c>ksefNumber</c> is refused and imported from
    /// KSeF instead (a KFZ entered by hand has no KSeF number for JPK, and a later import would duplicate it); one outside
    /// KSeF states <c>outsideKsefReason</c>. Saving also needs the FZ's current number (<c>expectedNumber</c>, 409 when it
    /// differs) and the gross change on the supplier's correction (<c>expectedGrossChange</c>, against Nexo's VAT table,
    /// within <c>tolerance</c> of at most 0.05). Refused before Nexo: an FZ outside the key's branches (404), cancelled, not
    /// in PLN, booked (<c>StatusKsiegowy</c> 3–5), in a locked period, already corrected, or whose receipt has a KPZ; a
    /// correction or warehouse date in a locked period; a supplier correction number already in Nexo or in its KSeF
    /// buffer; goods taken out that are not free on the warehouse day or no longer left of their delivery; a price change
    /// on a discounted line or a document calculated from gross.
    /// </para>
    /// <para>
    /// The fields of the old dynamic shape it cannot apply are refused by name (<c>customerId</c>, <c>customerNIP</c>,
    /// <c>correctionReason</c>, <c>dryRun</c>, <c>unit</c>, ...): a correction without a corrected FZ is no longer made here.
    /// The product swap is [unverified] on a real FZ (docs/BRIDGE-EDIT-CAPABILITIES.md §3.5): run <c>validateOnly</c> first.
    /// </para>
    /// </remarks>
    [HttpPost("purchase-invoice-correction")]
    [ProducesResponseType(typeof(ApiResponse<PurchaseCorrectionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<PurchaseCorrectionDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<PurchaseCorrectionDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<PurchaseCorrectionDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<PurchaseCorrectionDto>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<PurchaseCorrectionDto>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<PurchaseCorrectionDto>>> CreatePurchaseInvoiceCorrection([FromBody] PurchaseCorrectionRequest request) =>
        await CreatePurchaseCorrection(PurchaseCorrectionRules.Kind.InvoiceCorrection, request, _sferaService, _logger, this);

    /// <summary>
    /// Shared by <c>POST /api/documents/purchase-invoice-correction</c> (KFZ) and
    /// <c>POST /api/warehouse-documents/pz-correction</c> (KPZ): request checks, the writer on the SDK thread, and the status.
    /// </summary>
    internal static async Task<ActionResult<ApiResponse<PurchaseCorrectionDto>>> CreatePurchaseCorrection(
        PurchaseCorrectionRules.Kind kind,
        PurchaseCorrectionRequest request,
        ISferaService sferaService,
        ILogger logger,
        ControllerBase controller)
    {
        var tag = PurchaseCorrectionRules.Tag(kind);
        var invalid = PurchaseCorrectionRules.CheckRequest(request, kind, DateTime.Today);
        if (invalid.Count > 0)
        {
            return controller.BadRequest(ApiResponse<PurchaseCorrectionDto>.Error($"Invalid {tag} request; nothing was saved", invalid));
        }

        var grantedBranches = RequestBranch.Granted(controller.User);
        PurchaseCorrectionWriter.Outcome outcome;
        try
        {
            outcome = await sferaService.ExecuteWithLockAsync(() =>
                PurchaseCorrectionWriter.Create(sferaService.GetSfera(), kind, request, grantedBranches, logger));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[{Tag}] Correction of {Id} failed", tag, request.OriginalDocumentId);
            return controller.StatusCode(500, ApiResponse<PurchaseCorrectionDto>.Error(request.ValidateOnly
                ? $"Checking the {tag} failed; nothing was saved"
                : $"Creating the {tag} failed; read GET /api/documents/{request.OriginalDocumentId} (relatedDocuments) before trying again"));
        }

        var response = new ApiResponse<PurchaseCorrectionDto>
        {
            Success = outcome.Status == PurchaseCorrectionWriter.Status.Ok,
            Data = outcome.Result,
            Message = outcome.Message,
            Errors = outcome.Errors,
        };
        return outcome.Status switch
        {
            PurchaseCorrectionWriter.Status.Ok when outcome.Result is { Saved: true, DocumentId: int savedId } =>
                controller.CreatedAtAction(nameof(GetDocument), "Documents", new { id = savedId }, response),
            PurchaseCorrectionWriter.Status.Ok => controller.Ok(response),
            PurchaseCorrectionWriter.Status.NotFound => controller.NotFound(response),
            PurchaseCorrectionWriter.Status.NotAsExpected => controller.Conflict(response),
            PurchaseCorrectionWriter.Status.SaveFailed or PurchaseCorrectionWriter.Status.NotKept => controller.StatusCode(500, response),
            _ => controller.BadRequest(response),
        };
    }

    /// <summary>
    /// Create a receipt (Paragon)
    /// </summary>
    /// <remarks>
    /// IMPORTANT: This endpoint requires WindowsFormsSynchronizationContext on the SDK thread.
    /// The document creation pattern is:
    /// 1. Set warehouse on Dokument.Magazyn
    /// 2. Call ZarezerwujNumer() to reserve document number
    /// 3. Add items using Pozycje.Dodaj(towarId)
    /// 4. Call Zapisz() to save
    /// A reserved number is given back only when nothing was saved for sure (a refusal before Zapisz(), or Zapisz()
    /// returned false: 400). When Zapisz() throws, the outcome is unknown: 500 without <c>saved</c>, the number kept
    /// and named; check <c>GET /api/documents/by-number/{number}</c> before retrying.
    /// </remarks>
    [HttpPost("receipt")]
    [AppliesDocumentNumber]
    [AppliesRequestBranch]
    public async Task<ActionResult<ApiResponse<DocumentDto>>> CreateReceipt([FromBody] CreateReceiptRequest request)
    {
        try
        {
            // The branch to create the document in: branchSymbol when the API key may name it (RequestBranch).
            var branch = RequestBranch.Apply(HttpContext, request.BranchSymbol);
            if (branch.Refusal != null)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(branch.Refusal, new List<string> { branch.Refusal }));
            }

            if (request.DocumentNumber.HasValue && !request.IssueDate.HasValue)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(ExplicitDocumentNumber.NeedsIssueDate, new List<string> { ExplicitDocumentNumber.NeedsIssueDate }));
            }

            // The requested payment (form, kind, due date or term); without a form Nexo's default payment, as before.
            var requestedPayment = new RequestedPaymentRules.Request(
                request.PaymentMethodId, request.PaymentMethod, request.IsDeferredPayment, request.DueDate, request.DueDays);
            var paymentErrors = RequestedPaymentRules.CheckRequest(requestedPayment);
            if (paymentErrors.Count > 0)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error("Invalid payment; nothing was saved", paymentErrors));
            }

            // Validate stock availability for outgoing receipt
            if (request.Items != null && request.Items.Any() && !string.IsNullOrEmpty(request.WarehouseSymbol))
            {
                var stockValidation = _stockHelper.ValidateStock(
                    request.Items,
                    request.WarehouseSymbol,
                    item => item.ProductId,
                    item => item.ProductSymbol,
                    item => item.ProductEan,
                    item => item.Quantity);

                if (!stockValidation.AllItemsAvailable)
                {
                    _logger.LogWarning("Receipt creation failed - insufficient stock: {Errors}", string.Join("; ", stockValidation.Errors));
                    return BadRequest(ApiResponse<DocumentDto>.Error("Insufficient stock for receipt", stockValidation.Errors));
                }
            }

            // Use thread-safe execution - EF6 is NOT thread-safe
            var result = await _sferaService.ExecuteWithLockAsync<(bool Success, DocumentDto? Data, string Message, List<string> Errors)>(() =>
            {
                var dokumentySprzedazy = _sferaService.GetManager("DokumentySprzedazy");
                if (dokumentySprzedazy == null)
                {
                    return (false, null, "Failed to get DokumentySprzedazy manager", new List<string>());
                }

                // A named line VAT rate Nexo lacks is refused up front, not silently replaced by the card's rate.
                var unknownVat = LineVat.Unknown(_sferaService.GetSfera(), request.Items?.Select(i => i.VatRate));
                if (unknownVat.Count > 0)
                {
                    return (false, null, "Unknown VAT rate - document not created", unknownVat);
                }

                // The requested payment form, checked before the receipt is created (nothing reserved on a refusal).
                InsERT.Moria.ModelDanych.FormaPlatnosci? paymentForm = null;
                RequestedPaymentRules.Form? paymentFacts = null;
                if (requestedPayment.Named)
                {
                    var resolved = RequestedPayment.Resolve(_sferaService.GetSfera(), requestedPayment, request.IssueDate ?? DateTime.Today);
                    if (resolved.Refusal != null)
                    {
                        _logger.LogWarning("[PA] {Refusal}", resolved.Refusal);
                        return (false, null, resolved.Refusal, new List<string> { resolved.Refusal });
                    }

                    paymentForm = resolved.Form;
                    paymentFacts = resolved.Facts;
                }

                // A named branch: the document is created in it outright (RequestBranch); otherwise as before.
                var receiptKind = request.Type switch
                {
                    ReceiptType.Named => RequestBranch.Kind.NamedReceipt,
                    ReceiptType.Fiscal => RequestBranch.Kind.FiscalReceipt,
                    _ => RequestBranch.Kind.Receipt
                };
                var inBranch = RequestBranch.Create(_sferaService.GetSfera(), branch, request.WarehouseSymbol, receiptKind);
                if (inBranch.Refusal != null)
                {
                    return (false, null, inBranch.Refusal, new List<string> { inBranch.Refusal });
                }

                dynamic paragon = inBranch.Document ?? request.Type switch
                {
                    ReceiptType.Named => dokumentySprzedazy.UtworzParagonImienny(),
                    ReceiptType.Fiscal => dokumentySprzedazy.UtworzParagonFiskalny(),
                    _ => dokumentySprzedazy.UtworzParagon()
                };

                dynamic dane = paragon.Dane;

                // Gives a stated number back when the receipt is not saved.
                using var explicitNumber = new ExplicitDocumentNumber(_logger, "PA");

                // Set customer for named receipts
                if (request.Type == ReceiptType.Named
                    && SetCustomerOnDocument((object)dane, request.CustomerId, request.CustomerNIP) is { } customerRefusal)
                {
                    return (false, null, customerRefusal, new List<string> { customerRefusal });
                }

                // CRITICAL: Set warehouse on Dokument (not Dane!) - required for document numbering
                if (!string.IsNullOrEmpty(request.WarehouseSymbol))
                {
                    var magazyny = _sferaService.GetManager("Magazyny");
                    if (magazyny != null)
                    {
                        dynamic? magazyn = null;
                        foreach (var m in DynamicPropertyHelper.SafeGetAll((object)magazyny))
                        {
                            if (DynamicPropertyHelper.GetString(m, "Symbol") == request.WarehouseSymbol)
                            {
                                magazyn = m;
                                break;
                            }
                        }
                        if (magazyn != null)
                        {
                            paragon.Dokument.Magazyn = magazyn;
                        }
                    }
                }

                // CRITICAL: Set dates BEFORE ZarezerwujNumer so document number includes correct year/month
                if (request.IssueDate.HasValue)
                {
                    _logger.LogInformation("[PA] Setting IssueDate to: {Date}", request.IssueDate.Value);
                    bool dateSet = false;

                    // Try on Dokument object first (like for invoices)
                    try
                    {
                        if (DynamicPropertyHelper.TrySetProperty(paragon.Dokument, "DataWystawienia", request.IssueDate.Value))
                        {
                            _logger.LogInformation("[PA] Set paragon.Dokument.DataWystawienia successfully");
                            dateSet = true;
                        }
                    }
                    catch (Exception ex) { _logger.LogDebug("[PA] Dokument.DataWystawienia failed: {Msg}", ex.Message); }

                    // Try on Dane object
                    if (DynamicPropertyHelper.TrySetProperty(dane, "DataDokumentu", request.IssueDate.Value))
                    {
                        _logger.LogInformation("[PA] Set dane.DataDokumentu successfully");
                        dateSet = true;
                    }
                    if (DynamicPropertyHelper.TrySetProperty(dane, "DataWydaniaWystawienia", request.IssueDate.Value))
                    {
                        _logger.LogInformation("[PA] Set dane.DataWydaniaWystawienia successfully");
                        dateSet = true;
                    }
                    if (DynamicPropertyHelper.TrySetProperty(dane, "DataWystawienia", request.IssueDate.Value))
                    {
                        _logger.LogInformation("[PA] Set dane.DataWystawienia successfully");
                        dateSet = true;
                    }

                    // Try DataSprzedazy too
                    if (DynamicPropertyHelper.TrySetProperty(dane, "DataSprzedazy", request.IssueDate.Value))
                    {
                        _logger.LogInformation("[PA] Set dane.DataSprzedazy successfully");
                        dateSet = true;
                    }

                    // CRITICAL: Try DataWprowadzenia - this controls document entry date and numbering
                    if (DynamicPropertyHelper.TrySetProperty(dane, "DataWprowadzenia", request.IssueDate.Value))
                    {
                        _logger.LogInformation("[PA] Set dane.DataWprowadzenia successfully");
                        dateSet = true;
                    }

                    // Try simple "Data" property on paragon object (may be used for receipts)
                    try
                    {
                        if (DynamicPropertyHelper.TrySetProperty(paragon, "Data", request.IssueDate.Value))
                        {
                            _logger.LogInformation("[PA] Set paragon.Data successfully");
                            dateSet = true;
                        }
                    }
                    catch (Exception ex) { _logger.LogDebug("[PA] paragon.Data failed: {Msg}", ex.Message); }

                    if (!dateSet)
                    {
                        _logger.LogWarning("[PA] Could not set any date property!");
                    }
                }

                // Verify dates before reserving number
                try
                {
                    var currentDate = DynamicPropertyHelper.GetDateTime(dane, "DataWydaniaWystawienia")
                        ?? DynamicPropertyHelper.GetDateTime(dane, "DataWystawienia")
                        ?? DynamicPropertyHelper.GetDateTime(dane, "DataDokumentu");
                    _logger.LogInformation("[PA] Current date on dane before ZarezerwujNumer: {Date}", (object)(currentDate?.ToString("yyyy-MM-dd") ?? "(null)"));
                }
                catch (Exception verifyEx)
                {
                    _logger.LogDebug("[PA] Date verification before ZarezerwujNumer failed: {Msg}", verifyEx.Message);
                }

                if (RequestBranch.Check(branch, (object)dane, receiptKind, "before the number", _logger) is { } branchRefusal)
                {
                    return (false, null, branchRefusal, new List<string> { branchRefusal });
                }

                // CRITICAL: Reserve number AFTER setting dates - number depends on date
                // Only if ReserveNumber flag is true - otherwise number is auto-assigned during Zapisz()
                if (request.DocumentNumber.HasValue)
                {
                    string? numberError = explicitNumber.Reserve((object)paragon, request.DocumentNumber.Value, request.IssueDate);
                    if (numberError != null)
                    {
                        return (false, null, numberError, new List<string> { numberError });
                    }

                    // The date check further down binds dynamically and swallows its own errors; this one is typed.
                    string? dateError = IssueDateMoved(explicitNumber, (object)dane, request.IssueDate!.Value);
                    if (dateError != null)
                    {
                        return (false, null, dateError, new List<string> { dateError });
                    }
                }
                else if (request.ReserveNumber)
                {
                    paragon.ZarezerwujNumer();
                    _logger.LogInformation("[PA] Reserved receipt number: {Number}", (string?)paragon.PodajPodgladNumeru()?.ToString() ?? "");
                }
                else
                {
                    _logger.LogInformation("[PA] Receipt number will be auto-assigned during save (preview: {Number})", (string?)paragon.PodajPodgladNumeru()?.ToString() ?? "Auto");
                }

                // IMPORTANT: Verify and re-set date AFTER ZarezerwujNumer if needed (only if number was reserved)
                // WARNING: Some SDK operations may reset the date to current date during number reservation.
                // If this happens, restoring the historical date may create a mismatch between the document
                // number (which may include year/month from current date) and the actual document date.
                // This is a known limitation when creating historical receipts. If the number format includes
                // the date, the user may need to manually adjust the document after creation.
                if (request.IssueDate.HasValue)
                {
                    try
                    {
                        var dateAfterReserve = DynamicPropertyHelper.GetDateTime(dane, "DataWydaniaWystawienia")
                            ?? DynamicPropertyHelper.GetDateTime(dane, "DataWystawienia")
                            ?? DynamicPropertyHelper.GetDateTime(dane, "DataDokumentu");
                        _logger.LogInformation("[PA] Date on dane AFTER ZarezerwujNumer: {Date}", (object)(dateAfterReserve?.ToString("yyyy-MM-dd") ?? "(null)"));

                        // If date was reset to current date, try to set it again
                        if (dateAfterReserve.HasValue && dateAfterReserve.Value.Date != request.IssueDate.Value.Date)
                        {
                            _logger.LogWarning("[PA] Date changed from {Requested} to {Actual} after ZarezerwujNumer! Attempting to restore...",
                                (object)request.IssueDate.Value.ToString("yyyy-MM-dd"), (object)dateAfterReserve.Value.ToString("yyyy-MM-dd"));

                            // Re-set all date properties
                            DynamicPropertyHelper.TrySetProperty(dane, "DataWydaniaWystawienia", request.IssueDate.Value);
                            DynamicPropertyHelper.TrySetProperty(dane, "DataWystawienia", request.IssueDate.Value);
                            DynamicPropertyHelper.TrySetProperty(dane, "DataDokumentu", request.IssueDate.Value);
                            DynamicPropertyHelper.TrySetProperty(dane, "DataWprowadzenia", request.IssueDate.Value);
                            DynamicPropertyHelper.TrySetProperty(dane, "DataSprzedazy", request.IssueDate.Value);

                            // Verify after re-setting
                            var dateAfterRestore = DynamicPropertyHelper.GetDateTime(dane, "DataWydaniaWystawienia")
                                ?? DynamicPropertyHelper.GetDateTime(dane, "DataWystawienia")
                                ?? DynamicPropertyHelper.GetDateTime(dane, "DataDokumentu");
                            _logger.LogInformation("[PA] Date after restore attempt: {Date}", (object)(dateAfterRestore?.ToString("yyyy-MM-dd") ?? "(null)"));
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug("[PA] Date verification/restoration after ZarezerwujNumer failed: {Msg}", ex.Message);
                    }
                }

                // Set notes (uwagi) - transfer notes to receipt
                if (!string.IsNullOrEmpty(request.Notes))
                {
                    try
                    {
                        dane.Uwagi = request.Notes;
                        _logger.LogInformation("[PA] Notes set: {Notes}", request.Notes);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "[PA] Failed to set notes: {Message}", ex.Message);
                    }
                }

                // The payment (the requested form, or Nexo's default) is added after the lines: its amount is the total.

                // Calculation from gross (ILUO SposobLiczeniaCen = brutto): after the buyer, before the lines.
                if (request.CalculatePricesFromGross)
                {
                    SalesCalculation.UseGross((object)dane);
                    _logger.LogInformation("[PA] Calculation from gross (OperacjePrzeliczaniaPozycji.Brutto_ID)");
                }

                // Add items using product ID
                AddReceiptItemsById(paragon, request.Items, request.CalculatePricesFromGross);

                // CRITICAL: Recalculate document totals after adding items (required by SDK)
                _logger.LogInformation("[PA] Calling Przelicz() to recalculate document totals...");
                try
                {
                    paragon.Przelicz();
                    _logger.LogInformation("[PA] Przelicz() completed successfully");
                }
                catch (Exception przeliczEx)
                {
                    _logger.LogWarning("[PA] Przelicz() failed: {Msg}", przeliczEx.Message);
                }

                if (request.CalculatePricesFromGross && !SalesCalculation.KeptGross((object)dane))
                {
                    _logger.LogWarning("[PA] {Reason}", SalesCalculation.NotKept);
                    return (false, null, SalesCalculation.NotKept, new List<string> { SalesCalculation.NotKept });
                }

                // CRITICAL: a payment is required on a receipt. The requested form through the typed IPlatnosciNaDokumencie
                // (a refusal saves nothing, never the default instead), or without one Nexo's default, as before.
                var requestedPayments = new List<InsERT.Moria.ModelDanych.PlatnoscDokumentu>();
                if (paymentForm != null)
                {
                    var (added, paymentRefusal) = RequestedPayment.Add(
                        (object)paragon, paymentForm, paymentFacts!, requestedPayment, _logger, "PA");
                    if (paymentRefusal != null)
                    {
                        return (false, null, paymentRefusal, new List<string> { paymentRefusal });
                    }

                    requestedPayments = added;
                }
                else
                {
                    // SDK pattern: paragon.Platnosci.DodajDomyslnaPlatnoscNatychmiastowaNaKwoteDokumentu()
                    _logger.LogInformation("[PA] Adding default immediate payment...");
                    try
                    {
                        paragon.Platnosci.DodajDomyslnaPlatnoscNatychmiastowaNaKwoteDokumentu();
                        _logger.LogInformation("[PA] Called Platnosci.DodajDomyslnaPlatnoscNatychmiastowaNaKwoteDokumentu() successfully");
                    }
                    catch (Exception platEx)
                    {
                        _logger.LogDebug("[PA] DodajDomyslnaPlatnoscNatychmiastowaNaKwoteDokumentu() failed: {Msg}", platEx.Message);

                        // Try alternative payment method
                        try
                        {
                            paragon.Platnosci.DodajPlatnosciDomyslne();
                            _logger.LogInformation("[PA] Called Platnosci.DodajPlatnosciDomyslne() successfully");
                        }
                        catch (Exception platEx2)
                        {
                            _logger.LogDebug("[PA] Platnosci.DodajPlatnosciDomyslne() also failed: {Msg}", platEx2.Message);
                        }
                    }
                }

                // Handle historical documents - NOTE: For receipts, status manipulation might not be supported
                // Receipts (paragons) typically don't support the same status management as invoices
                // The SDK example doesn't set any status - it just creates and saves the receipt
                // Setting status directly via StatusDokumentuId can put the document in an invalid state
                bool isHistoricalDoc = request.IssueDate.HasValue && request.IssueDate.Value.Date < DateTime.Today.AddDays(-30);
                if (isHistoricalDoc)
                {
                    _logger.LogWarning("[PA] Historical document detected (date: {Date}). Note: Receipts may not fully support historical dates like invoices do.", 
                        request.IssueDate.Value.ToString("yyyy-MM-dd"));
                    
                    // For receipts, we'll try a minimal approach - just set PominAutomatyczny if available
                    // This tells the SDK not to create automatic documents (though receipts typically don't have those anyway)
                    try
                    {
                        if (DynamicPropertyHelper.TrySetProperty(paragon, "PominAutomatyczny", true))
                        {
                            _logger.LogInformation("[PA] PominAutomatyczny set to true");
                        }
                        // These flags might help with historical documents
                        DynamicPropertyHelper.TrySetProperty(paragon, "WylaczKontroleRealizacji", true);
                        DynamicPropertyHelper.TrySetProperty(paragon, "WylaczBlokowanieStanowPrzezRezerwacjeIlosciowa", true);
                    }
                    catch (Exception flagEx)
                    {
                        _logger.LogDebug("[PA] Could not set historical document flags: {Msg}", flagEx.Message);
                    }
                    
                    // DO NOT try to set StatusDokumentuId directly - this can invalidate the document
                    // If you need different statuses for receipts, use the UstawStatus method (if available)
                }

                // Check if document is ready to save (like sales invoice does)
                try
                {
                    var moznaZapisac = paragon.MoznaZapisac;
                    _logger.LogInformation("[PA] MoznaZapisac BEFORE Zapisz(): {Value}", (object)(moznaZapisac?.ToString() ?? "(null)"));
                    if (moznaZapisac != null && !(bool)moznaZapisac)
                    {
                        _logger.LogWarning("[PA] MoznaZapisac is false - document not ready to save");
                        // Still try to save but log the warning
                    }
                }
                catch (Exception mzEx)
                {
                    _logger.LogDebug("[PA] MoznaZapisac check failed: {Msg}", mzEx.Message);
                }

                // Check for validation issues BEFORE save
                try
                {
                    var invalidDataBefore = paragon.InvalidData;
                    if (invalidDataBefore != null)
                    {
                        int beforeCount = 0;
                        foreach (var item in invalidDataBefore)
                        {
                            beforeCount++;
                            _logger.LogWarning("[PA] InvalidData BEFORE save [{Idx}]: {Item}", beforeCount, (object)(item?.ToString() ?? "(null)"));
                        }
                        if (beforeCount > 0)
                        {
                            _logger.LogWarning("[PA] Found {Count} InvalidData items BEFORE Zapisz()", beforeCount);
                        }
                    }
                }
                catch (Exception idEx)
                {
                    _logger.LogDebug("[PA] Could not read InvalidData before save: {Msg}", idEx.Message);
                }

                // The requested payment as Nexo holds it last before the save; a mismatch saves nothing.
                if (paymentFacts != null)
                {
                    var paymentMismatches = RequestedPayment.CheckBeforeSave(
                        (InsERT.Moria.ModelDanych.Dokument)dane, requestedPayments, paymentFacts, requestedPayment);
                    if (paymentMismatches.Count > 0)
                    {
                        _logger.LogWarning("[PA] Payment before Zapisz(): {Mismatches}", string.Join(" ", paymentMismatches));
                        return (false, null, "The payment Nexo holds is not the requested one; nothing was saved", paymentMismatches);
                    }
                }

                if (RequestBranch.Check(branch, (object)dane, receiptKind, "before Zapisz()", _logger) is { } saveBranchRefusal)
                {
                    return (false, null, saveBranchRefusal, new List<string> { saveBranchRefusal });
                }

                _logger.LogInformation("[PA] Calling Zapisz()...");
                bool saveResult = false;
                Exception? saveException = null;
                // From here a stated number is kept unless Zapisz() returns false: a throw leaves the outcome unknown.
                explicitNumber.MarkSaveAttempted();
                try
                {
                    saveResult = (bool)paragon.Zapisz();
                }
                catch (Exception saveEx)
                {
                    saveException = saveEx;
                    _logger.LogError(saveEx, "[PA] Zapisz() threw exception: {Msg}", saveEx.Message);
                }

                _logger.LogInformation("[PA] Zapisz() returned: {Result}", saveResult);

                // Check InvalidData AFTER save attempt (errors might be populated by Zapisz)
                try
                {
                    var invalidDataAfter = paragon.InvalidData;
                    if (invalidDataAfter != null)
                    {
                        int afterCount = 0;
                        foreach (var item in invalidDataAfter)
                        {
                            afterCount++;
                            // Try to get more details from ITypedDataErrorInfo
                            try
                            {
                                var itemType = ((object)item).GetType();
                                var errorProp = itemType.GetProperty("ErrorMessage") ?? itemType.GetProperty("Message") ?? itemType.GetProperty("Error");
                                var propProp = itemType.GetProperty("PropertyName") ?? itemType.GetProperty("Property");
                                string errorMsg = errorProp?.GetValue(item)?.ToString() ?? item?.ToString() ?? "(null)";
                                string propName = propProp?.GetValue(item)?.ToString() ?? "(unknown)";
                                _logger.LogWarning("[PA] InvalidData AFTER save [{Idx}]: Property={Prop}, Error={Error}", afterCount, (object)propName, (object)errorMsg);
                            }
                            catch
                            {
                                _logger.LogWarning("[PA] InvalidData AFTER save [{Idx}]: {Item}", afterCount, (object)(item?.ToString() ?? "(null)"));
                            }
                        }
                        if (afterCount > 0)
                        {
                            _logger.LogWarning("[PA] InvalidData has {Count} items AFTER Zapisz() - these may explain the failure", afterCount);
                        }
                    }
                }
                catch (Exception idAfterEx)
                {
                    _logger.LogDebug("[PA] Could not read InvalidData after save: {Msg}", idAfterEx.Message);
                }

                // Check MoznaZapisac AFTER save attempt
                try
                {
                    var moznaZapisacAfter = paragon.MoznaZapisac;
                    _logger.LogInformation("[PA] MoznaZapisac AFTER Zapisz(): {Value}", (object)(moznaZapisacAfter?.ToString() ?? "(null)"));
                }
                catch { }

                // A refused Zapisz() is final: no save without validation and no retry. A fiscal document
                // saved past its validation (wrong number, buyer, totals) is worse than none.
                bool isSaved = saveResult;
                if (!isSaved && saveException == null)
                {
                    explicitNumber.MarkNotSaved();
                    _logger.LogWarning("[PA] Zapisz() returned false; reporting the validation errors, no alternative saves");
                }

                if (saveException != null)
                {
                    // The exception is in the log above; the client gets the validation messages Nexo has, not SDK details.
                    var saveErrors = ((object)paragon) is InsERT.Mox.ObiektyBiznesowe.IObiektBiznesowy receiptObject
                        ? SdkMember.Read(() => SdkErrors.Of(receiptObject), new List<string>())
                        : new List<string>();
                    // Zapisz() threw (SQL timeout, deadlock, ...), validation messages or not: the commit may have
                    // happened. The stated number is kept; 500 "outcome unknown", never a 400 refusal.
                    throw new SaveOutcomeUnknownException("the receipt", explicitNumber.NumberBeforeSave, saveErrors, saveException);
                }

                if (isSaved)
                {
                    explicitNumber.MarkSaved();
                    string docNumber = paragon.PodajPodgladNumeru()?.ToString() ?? "";
                    int docId = (int)paragon.Dokument.Id;
                    _logger.LogInformation("[PA] Created receipt {Number}, Id={Id}", docNumber, docId);

                    return (true, WithSavedPayments(MapSalesDocumentToDto(dane), docId, "PA"), "Receipt created successfully", new List<string>());
                }
                else
                {
                    _logger.LogWarning("[PA] Zapisz() failed, extracting errors...");

                    // Try to call PobierzBledy or similar methods
                    try
                    {
                        var bledy = paragon.PobierzBledy();
                        if (bledy != null)
                        {
                            foreach (var b in bledy)
                            {
                                _logger.LogWarning("[PA] PobierzBledy: {Error}", (object)(b?.ToString() ?? "Unknown"));
                            }
                        }
                    }
                    catch (Exception pbEx)
                    {
                        _logger.LogDebug("[PA] PobierzBledy() not available: {Msg}", pbEx.Message);
                    }

                    // Try BledyWalidacji
                    try
                    {
                        var bledyWal = paragon.BledyWalidacji;
                        if (bledyWal != null)
                        {
                            foreach (var b in bledyWal)
                            {
                                _logger.LogWarning("[PA] BledyWalidacji: {Error}", (object)(b?.ToString() ?? "Unknown"));
                            }
                        }
                    }
                    catch (Exception bwEx)
                    {
                        _logger.LogDebug("[PA] BledyWalidacji not available: {Msg}", bwEx.Message);
                    }

                    // Try Informacje
                    try
                    {
                        var info = paragon.Informacje;
                        if (info != null)
                        {
                            _logger.LogInformation("[PA] paragon.Informacje: {Info}", (object)(info?.ToString() ?? "(null)"));
                        }
                    }
                    catch { }

                    // Try Status
                    try
                    {
                        var status = paragon.Status;
                        _logger.LogInformation("[PA] paragon.Status: {Status}", (object)(status?.ToString() ?? "(null)"));
                    }
                    catch { }

                    List<string> errors = GetBusinessObjectErrors(paragon);
                    _logger.LogWarning("[PA] GetBusinessObjectErrors returned {Count} errors", errors?.Count ?? 0);
                    if (errors != null && errors.Count > 0)
                    {
                        foreach (string err in errors)
                        {
                            _logger.LogWarning("[PA] BusinessObject error: {Error}", err);
                        }
                    }

                    // Try to get validation errors
                    try
                    {
                        var walidacja = paragon.WalidujDane();
                        if (walidacja != null)
                        {
                            foreach (var err in (System.Collections.IEnumerable)walidacja)
                            {
                                string errStr = err?.ToString() ?? "";
                                if (!string.IsNullOrEmpty(errStr) && !errors.Contains(errStr))
                                {
                                    errors.Add(errStr);
                                    _logger.LogWarning("[PA] WalidujDane error: {Err}", (object)errStr);
                                }
                            }
                        }
                    }
                    catch (Exception wdEx)
                    {
                        _logger.LogDebug("[PA] WalidujDane() not available: {Msg}", wdEx.Message);
                    }

                    // Log current status
                    try
                    {
                        var statusId = dane.StatusDokumentuId;
                        _logger.LogInformation("[PA] Current StatusDokumentuId: {Id}", (object)(statusId?.ToString() ?? "(null)"));
                    }
                    catch { }

                    // Log item count to verify items were added
                    try
                    {
                        var pozycje = paragon.Pozycje;
                        if (pozycje != null)
                        {
                            int count = 0;
                            foreach (var _ in pozycje)
                            {
                                count++;
                            }
                            _logger.LogInformation("[PA] Receipt has {Count} items (positions)", count);
                            if (count == 0)
                            {
                                errors.Add("No items (positions) were added to the receipt");
                                _logger.LogError("[PA] Receipt has no items! This is likely the cause of save failure.");
                            }
                        }
                    }
                    catch { }

                    if (errors.Count == 0)
                    {
                        _logger.LogWarning("[PA] No errors found but Zapisz() returned false. Document may have validation issues not exposed via standard properties.");
                        errors.Add("Unknown validation error - document cannot be saved");
                    }

                    return (false, null, "Failed to create receipt", errors);
                }
            });

            if (result.Success)
            {
                return CreatedAtAction(nameof(GetDocument), new { id = result.Data?.Id }, ApiResponse<DocumentDto>.Ok(result.Data!, result.Message));
            }
            else if (result.Errors.Any())
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(result.Message, result.Errors));
            }
            else
            {
                return StatusCode(500, ApiResponse<DocumentDto>.Error(result.Message));
            }
        }
        catch (SaveOutcomeUnknownException unknown)
        {
            // No "saved" in the answer: it is unknown. Logged again here, where the entry carries the id the client gets.
            _logger.LogError(unknown, "{Message}", unknown.Message);
            return StatusCode(500, ApiResponse<DocumentDto>.Error(
                unknown.Message, unknown.Errors.Concat(ServerError.Details(HttpContext)).ToList()));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating receipt");
            return StatusCode(500, ApiResponse<DocumentDto>.Error("Error creating receipt", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Create receipt return (Zwrot do paragonu)
    /// </summary>
    [HttpPost("receipt-return")]
    public async Task<ActionResult<ApiResponse<CorrectionDto>>> CreateReceiptReturn([FromBody] CreateCorrectionRequest request)
    {
        if (request.OriginalDocumentId.HasValue)
        {
            return await CreateTypedSalesCorrection(request, SalesCorrectionWriter.Kind.ReceiptReturn);
        }

        if (request.DryRun)
        {
            return BadRequest(ApiResponse<CorrectionDto>.Error(SalesCorrectionWriter.DryRunNeedsOriginal,
                new List<string> { SalesCorrectionWriter.DryRunNeedsOriginal }));
        }

        if (SalesCorrectionWriter.MissingReason(request) is { } missingReason)
        {
            return BadRequest(ApiResponse<CorrectionDto>.Error(missingReason, new List<string> { missingReason }));
        }

        try
        {
            var result = await _sferaService.ExecuteWithLockAsync<(bool Success, bool NotFound, CorrectionDto? Data, string Message, List<string> Errors)>(() =>
            {
                var korektyManager = _sferaService.GetManager("KorektyDokumentowSprzedazy");
                if (korektyManager == null)
                {
                    return (false, false, null, "Failed to get KorektyDokumentowSprzedazy manager", new List<string>());
                }

                dynamic zwrot;

                if (request.OriginalDocumentId.HasValue)
                {
                    var dokumentySprzedazy = _sferaService.GetManager("DokumentySprzedazy");
                    if (dokumentySprzedazy == null)
                    {
                        return (false, false, null, "Failed to get DokumentySprzedazy manager", new List<string>());
                    }

                    dynamic? paragon = DynamicPropertyHelper.FindById(dokumentySprzedazy, request.OriginalDocumentId.Value);

                    if (paragon == null)
                    {
                        return (false, true, null, $"Original receipt with ID {request.OriginalDocumentId} not found", new List<string>());
                    }

                    zwrot = korektyManager.UtworzZwrotDoParagonu(paragon);
                }
                else
                {
                    zwrot = korektyManager.UtworzZwrotDoParagonu();
                }

                dynamic dane = zwrot.Dane;

                if (!string.IsNullOrEmpty(request.CorrectionReason))
                {
                    dane.PrzyczynaKorekty = request.CorrectionReason;
                }

                // Set notes (skip for invoices and receipts to avoid "Import ILUO" remarks)
                if (!string.IsNullOrEmpty(request.Notes) && !ShouldSkipImportRemarksForContext("ReceiptReturn"))
                {
                    dane.Uwagi = request.Notes;
                }
                else if (!string.IsNullOrEmpty(request.Notes))
                {
                    _logger.LogInformation("Skipping notes for ReceiptReturn");
                }

                // Add return items
                AddReturnItems(zwrot, request.Items);

                if ((bool)zwrot.Zapisz())
                {
                    string? fullNumber = DynamicPropertyHelper.GetString(dane, "NumerWewnetrzny", "PelnaSygnatura");
                    _logger.LogInformation("Created receipt return {Number}", fullNumber);

                    return (true, false, MapCorrectionToDto(dane), "Receipt return created successfully", new List<string>());
                }
                else
                {
                    var errors = GetBusinessObjectErrors(zwrot);
                    return (false, false, null, "Failed to create receipt return", errors);
                }
            });

            if (result.NotFound)
            {
                return NotFound(ApiResponse<CorrectionDto>.Error(result.Message));
            }
            else if (result.Success)
            {
                return CreatedAtAction(
                    nameof(GetDocument),
                    new { id = result.Data!.Id },
                    ApiResponse<CorrectionDto>.Ok(result.Data, result.Message));
            }
            else if (result.Errors.Any())
            {
                return BadRequest(ApiResponse<CorrectionDto>.Error(result.Message, result.Errors));
            }
            else
            {
                return StatusCode(500, ApiResponse<CorrectionDto>.Error(result.Message));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating receipt return");
            return StatusCode(500, ApiResponse<CorrectionDto>.Error("Error creating receipt return", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Create an advance invoice (Faktura zaliczkowa)
    /// </summary>
    [HttpPost("advance-invoice")]
    [AppliesRequestBranch]
    public async Task<ActionResult<ApiResponse<DocumentDto>>> CreateAdvanceInvoice([FromBody] CreateAdvanceInvoiceRequest request)
    {
        try
        {
            // The branch to create the document in: branchSymbol when the API key may name it (RequestBranch).
            var branch = RequestBranch.Apply(HttpContext, request.BranchSymbol);
            if (branch.Refusal != null)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(branch.Refusal, new List<string> { branch.Refusal }));
            }

            var result = await _sferaService.ExecuteWithLockAsync<(bool Success, DocumentDto? Data, string Message, List<string> Errors)>(() =>
            {
                var dokumentySprzedazy = _sferaService.GetManager("DokumentySprzedazy");
                if (dokumentySprzedazy == null)
                {
                    return (false, null, "Failed to get DokumentySprzedazy manager", new List<string>());
                }

                // A named branch: the document is created in it outright (RequestBranch); otherwise as before.
                var inBranch = RequestBranch.Create(_sferaService.GetSfera(), branch, request.WarehouseSymbol, RequestBranch.Kind.AdvanceInvoice);
                if (inBranch.Refusal != null)
                {
                    return (false, null, inBranch.Refusal, new List<string> { inBranch.Refusal });
                }

                using (var faktura = inBranch.Document ?? dokumentySprzedazy.UtworzFaktureZaliczkowa())
                {
                    dynamic dane = faktura.Dane;

                    if (SetCustomerOnDocument((object)dane, request.CustomerId, request.CustomerNIP) is { } customerRefusal)
                    {
                        return (false, null, customerRefusal, new List<string> { customerRefusal });
                    }

                    if (!string.IsNullOrEmpty(request.WarehouseSymbol))
                    {
                        var magazyny = _sferaService.GetManager("Magazyny");
                        if (magazyny != null)
                        {
                            dynamic? magazyn = null;
                            foreach (var m in DynamicPropertyHelper.SafeGetAll((object)magazyny))
                            {
                                if (DynamicPropertyHelper.GetString(m, "Symbol") == request.WarehouseSymbol)
                                {
                                    magazyn = m;
                                    break;
                                }
                            }
                            if (magazyn != null)
                            {
                                dane.Magazyn = magazyn;
                            }
                        }
                    }

                    if (request.IssueDate.HasValue)
                    {
                        if (!DynamicPropertyHelper.TrySetProperty(dane, "DataWydaniaWystawienia", request.IssueDate.Value))
                        {
                            DynamicPropertyHelper.TrySetProperty(dane, "DataWystawienia", request.IssueDate.Value);
                        }
                    }

                    if (request.SaleDate.HasValue)
                    {
                        dane.DataSprzedazy = request.SaleDate.Value;
                    }

                    // Set notes (skip for invoices and receipts to avoid "Import ILUO" remarks)
                    if (!string.IsNullOrEmpty(request.Notes) && !ShouldSkipImportRemarksForContext("AdvanceInvoice"))
                    {
                        dane.Uwagi = request.Notes;
                    }
                    else if (!string.IsNullOrEmpty(request.Notes))
                    {
                        _logger.LogInformation("Skipping notes for AdvanceInvoice");
                    }

                    // Add items
                    if (request.Items != null)
                    {
                        AddItemsToDocument(faktura, request.Items);
                    }

                    if (RequestBranch.Check(branch, (object)dane, RequestBranch.Kind.AdvanceInvoice, "before the number and Zapisz()", _logger) is { } saveBranchRefusal)
                    {
                        return (false, null, saveBranchRefusal, new List<string> { saveBranchRefusal });
                    }

                    if ((bool)faktura.Zapisz())
                    {
                        string? fullNumber = DynamicPropertyHelper.GetString(dane, "NumerWewnetrzny", "PelnaSygnatura");
                        _logger.LogInformation("Created advance invoice {Number}", fullNumber);

                        return (true, MapSalesDocumentToDto(dane), "Advance invoice created successfully", new List<string>());
                    }
                    else
                    {
                        var errors = GetBusinessObjectErrors(faktura);
                        return (false, null, "Failed to create advance invoice", errors);
                    }
                }
            });

            if (result.Success)
            {
                return CreatedAtAction(
                    nameof(GetDocument),
                    new { id = result.Data!.Id },
                    ApiResponse<DocumentDto>.Ok(result.Data, result.Message));
            }
            else if (result.Errors.Any())
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(result.Message, result.Errors));
            }
            else
            {
                return StatusCode(500, ApiResponse<DocumentDto>.Error(result.Message));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating advance invoice");
            return StatusCode(500, ApiResponse<DocumentDto>.Error("Error creating advance invoice", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Create a VAT margin invoice (Faktura VAT marza)
    /// </summary>
    [HttpPost("vat-margin-invoice")]
    [AppliesRequestBranch]
    public async Task<ActionResult<ApiResponse<DocumentDto>>> CreateVatMarginInvoice([FromBody] CreateDocumentRequest request)
    {
        try
        {
            // dueDays is applied only where the requested payment is (sales-invoice, receipt); here it would be ignored.
            if (request.DueDays.HasValue)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(RequestedPaymentRules.DueDaysUnsupported,
                    new List<string> { RequestedPaymentRules.DueDaysUnsupported }));
            }

            // The branch to create the document in: branchSymbol when the API key may name it (RequestBranch).
            var branch = RequestBranch.Apply(HttpContext, request.BranchSymbol);
            if (branch.Refusal != null)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(branch.Refusal, new List<string> { branch.Refusal }));
            }

            if (request.DocumentNumber.HasValue)
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(ExplicitDocumentNumber.Unsupported, new List<string> { ExplicitDocumentNumber.Unsupported }));
            }

            var result = await _sferaService.ExecuteWithLockAsync<(bool Success, DocumentDto? Data, string Message, List<string> Errors)>(() =>
            {
                var dokumentySprzedazy = _sferaService.GetManager("DokumentySprzedazy");
                if (dokumentySprzedazy == null)
                {
                    return (false, null, "Failed to get DokumentySprzedazy manager", new List<string>());
                }

                // A named branch: the document is created in it outright (RequestBranch); otherwise as before.
                var inBranch = RequestBranch.Create(_sferaService.GetSfera(), branch, request.WarehouseSymbol, RequestBranch.Kind.VatMarginInvoice);
                if (inBranch.Refusal != null)
                {
                    return (false, null, inBranch.Refusal, new List<string> { inBranch.Refusal });
                }

                using (var faktura = inBranch.Document ?? dokumentySprzedazy.UtworzFaktureVATMarza())
                {
                    dynamic dane = faktura.Dane;

                    if (SetCustomerOnDocument((object)dane, request.CustomerId, request.CustomerNIP) is { } customerRefusal)
                    {
                        return (false, null, customerRefusal, new List<string> { customerRefusal });
                    }

                    if (!string.IsNullOrEmpty(request.WarehouseSymbol))
                    {
                        var magazyny = _sferaService.GetManager("Magazyny");
                        if (magazyny != null)
                        {
                            dynamic? magazyn = null;
                            foreach (var m in DynamicPropertyHelper.SafeGetAll((object)magazyny))
                            {
                                if (DynamicPropertyHelper.GetString(m, "Symbol") == request.WarehouseSymbol)
                                {
                                    magazyn = m;
                                    break;
                                }
                            }
                            if (magazyn != null)
                            {
                                dane.Magazyn = magazyn;
                            }
                        }
                    }

                    if (request.IssueDate.HasValue)
                    {
                        if (!DynamicPropertyHelper.TrySetProperty(dane, "DataWydaniaWystawienia", request.IssueDate.Value))
                        {
                            DynamicPropertyHelper.TrySetProperty(dane, "DataWystawienia", request.IssueDate.Value);
                        }
                    }

                    if (request.SaleDate.HasValue)
                    {
                        dane.DataSprzedazy = request.SaleDate.Value;
                    }

                    // Set notes (skip for invoices and receipts to avoid "Import ILUO" remarks)
                    if (!string.IsNullOrEmpty(request.Notes) && !ShouldSkipImportRemarksForContext("VatMarginInvoice"))
                    {
                        dane.Uwagi = request.Notes;
                    }
                    else if (!string.IsNullOrEmpty(request.Notes))
                    {
                        _logger.LogInformation("Skipping notes for VatMarginInvoice");
                    }

                    // Add items
                    AddItemsToDocument(faktura, request.Items);

                    if (RequestBranch.Check(branch, (object)dane, RequestBranch.Kind.VatMarginInvoice, "before the number and Zapisz()", _logger) is { } saveBranchRefusal)
                    {
                        return (false, null, saveBranchRefusal, new List<string> { saveBranchRefusal });
                    }

                    if ((bool)faktura.Zapisz())
                    {
                        string? fullNumber = DynamicPropertyHelper.GetString(dane, "NumerWewnetrzny", "PelnaSygnatura");
                        _logger.LogInformation("Created VAT margin invoice {Number}", fullNumber);

                        return (true, MapSalesDocumentToDto(dane), "VAT margin invoice created successfully", new List<string>());
                    }
                    else
                    {
                        var errors = GetBusinessObjectErrors(faktura);
                        return (false, null, "Failed to create VAT margin invoice", errors);
                    }
                }
            });

            if (result.Success)
            {
                return CreatedAtAction(
                    nameof(GetDocument),
                    new { id = result.Data!.Id },
                    ApiResponse<DocumentDto>.Ok(result.Data, result.Message));
            }
            else if (result.Errors.Any())
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(result.Message, result.Errors));
            }
            else
            {
                return StatusCode(500, ApiResponse<DocumentDto>.Error(result.Message));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating VAT margin invoice");
            return StatusCode(500, ApiResponse<DocumentDto>.Error("Error creating VAT margin invoice", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Realize customer orders (ZK) to sales document (FS, PA, PAi, or advance invoice)
    /// </summary>
    /// <remarks>
    /// This endpoint converts one or more customer orders (ZK - Zamówienie od Klienta) into a sales document.
    ///
    /// Supported target document types:
    /// - FS (0): Sales Invoice (Faktura sprzedaży)
    /// - PA (1): Receipt (Paragon)
    /// - PAi (2): Named Receipt (Paragon imienny)
    /// - FZ_Zaliczka (3): Advance Invoice (Faktura zaliczkowa)
    ///
    /// Consolidation methods:
    /// - NoConsolidation (0): Each order position becomes a separate line
    /// - ConsolidateByUnit (1): Consolidate positions with same product and unit
    /// - ConsolidateIgnoreUnit (2): Consolidate all positions for same product regardless of unit
    /// - ConsolidateByUnitAndPrice (3): Consolidate only if unit and price match
    ///
    /// Payment transfer options:
    /// - TransferImmediatePayments: Transfer immediate payments from orders (default: true)
    /// - TransferPrepayments: Transfer prepayments from orders (default: true)
    /// </remarks>
    [HttpPost("realize-orders")]
    public async Task<ActionResult<ApiResponse<DocumentDto>>> RealizeOrders([FromBody] RealizeOrderRequest request)
    {
        try
        {
            if (request.OrderIds == null || !request.OrderIds.Any())
            {
                return BadRequest(ApiResponse<DocumentDto>.Error("At least one order ID is required"));
            }

            var result = await _sferaService.ExecuteWithLockAsync<(bool Success, DocumentDto? Data, string Message, List<string> Errors)>(() =>
            {
                // Get managers
                var zamowieniaManager = _sferaService.GetManager("ZamowieniaOdKlientow");
                if (zamowieniaManager == null)
                {
                    return (false, null, "Failed to get ZamowieniaOdKlientow manager", new List<string>());
                }

                var dokumentySprzedazy = _sferaService.GetManager("DokumentySprzedazy");
                if (dokumentySprzedazy == null)
                {
                    return (false, null, "Failed to get DokumentySprzedazy manager", new List<string>());
                }

                // Fetch orders
                var orders = new List<object>();
                dynamic? mainOrder = null;

                foreach (int orderId in request.OrderIds)
                {
                    dynamic? order = DynamicPropertyHelper.FindById(zamowieniaManager, orderId);

                    if (order == null)
                    {
                        return (false, null, $"Order with ID {orderId} not found", new List<string>());
                    }

                    orders.Add(order);
                    if (mainOrder == null)
                    {
                        mainOrder = order;
                    }
                }

                _logger.LogInformation("Realizing {Count} orders to {DocumentType}", orders.Count, request.TargetDocumentType);

                // Create target document based on type
                dynamic dokument;
                string documentTypeName;

                try
                {
                    switch (request.TargetDocumentType)
                    {
                        case RealizeTargetDocumentType.FS:
                            dokument = dokumentySprzedazy.UtworzFaktureSprzedazy();
                            documentTypeName = "Sales Invoice (FS)";
                            break;
                        case RealizeTargetDocumentType.PA:
                            dokument = dokumentySprzedazy.UtworzParagon();
                            documentTypeName = "Receipt (PA)";
                            break;
                        case RealizeTargetDocumentType.PAi:
                            dokument = dokumentySprzedazy.UtworzParagonImienny();
                            documentTypeName = "Named Receipt (PAi)";
                            break;
                        case RealizeTargetDocumentType.FZ_Zaliczka:
                            dokument = dokumentySprzedazy.UtworzFaktureZaliczkowa();
                            documentTypeName = "Advance Invoice (FZ)";
                            break;
                        default:
                            return (false, null, $"Unsupported target document type: {request.TargetDocumentType}", new List<string>());
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to create target document of type {Type}", request.TargetDocumentType);
                    return (false, null, $"Failed to create {request.TargetDocumentType} document",
                        new List<string> { SdkRejection.Text(ex, _logger, $"Creating the target document {request.TargetDocumentType}") });
                }

                using (dokument)
                {
                    dynamic dane = dokument.Dane;

                    // Set warehouse if specified
                    if (!string.IsNullOrEmpty(request.WarehouseSymbol))
                    {
                        var magazyny = _sferaService.GetManager("Magazyny");
                        if (magazyny != null)
                        {
                            foreach (var m in DynamicPropertyHelper.SafeGetAll((object)magazyny))
                            {
                                if (DynamicPropertyHelper.GetString(m, "Symbol") == request.WarehouseSymbol)
                                {
                                    dokument.Dokument.Magazyn = m;
                                    break;
                                }
                            }
                        }
                    }

                    // Set dates if specified
                    if (request.IssueDate.HasValue)
                    {
                        if (!DynamicPropertyHelper.TrySetProperty(dane, "DataWydaniaWystawienia", request.IssueDate.Value))
                        {
                            DynamicPropertyHelper.TrySetProperty(dane, "DataWystawienia", request.IssueDate.Value);
                        }
                    }

                    if (request.SaleDate.HasValue)
                    {
                        DynamicPropertyHelper.TrySetProperty(dane, "DataSprzedazy", request.SaleDate.Value);
                    }

                    // Reserve number if requested
                    if (request.ReserveNumber)
                    {
                        try
                        {
                            dokument.ZarezerwujNumer();
                            _logger.LogInformation("Reserved document number: {Number}", (string?)dokument.PodajPodgladNumeru()?.ToString() ?? "");
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Failed to reserve number, continuing with auto-assignment");
                        }
                    }

                    // Build ParametryGrupowaniaDS using reflection
                    try
                    {
                        // Get the ParametryGrupowaniaDS type from the SDK
                        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
                        Type? parametryType = null;
                        Type? metodaGrupowaniaType = null;
                        Type? przenoszeniePlatnosciType = null;
                        Type? przenoszeniePrzedplatType = null;

                        foreach (var asm in assemblies)
                        {
                            if (asm.FullName?.Contains("InsERT.Moria") == true)
                            {
                                parametryType ??= asm.GetType("InsERT.Moria.Dokumenty.Logistyka.ParametryGrupowaniaDS");
                                metodaGrupowaniaType ??= asm.GetType("InsERT.Moria.Dokumenty.Logistyka.MetodaGrupowaniaPozycji");
                                przenoszeniePlatnosciType ??= asm.GetType("InsERT.Moria.Dokumenty.Logistyka.PrzenoszeniePlatnosciNatychmiastowych");
                                przenoszeniePrzedplatType ??= asm.GetType("InsERT.Moria.Dokumenty.Logistyka.PrzenoszeniePrzedplat");
                            }
                        }

                        if (parametryType == null)
                        {
                            _logger.LogWarning("Could not find ParametryGrupowaniaDS type, using default realization");
                            // Fallback: realize without parameters
                            foreach (dynamic order in orders)
                            {
                                foreach (var pozycja in order.Pozycje)
                                {
                                    dokument.WypelnijNaPodstawieZK(pozycja);
                                }
                            }
                        }
                        else
                        {
                            // Create ParametryGrupowaniaDS instance
                            dynamic parametry = Activator.CreateInstance(parametryType)!;

                            // Set MetodaGrupowaniaPozycji
                            if (metodaGrupowaniaType != null)
                            {
                                string metodaName = request.ConsolidationMethod switch
                                {
                                    PositionConsolidationMethod.NoConsolidation => "BezKonsolidacji",
                                    PositionConsolidationMethod.ConsolidateByUnit => "KonsolidacjaWJednostceMiary",
                                    PositionConsolidationMethod.ConsolidateIgnoreUnit => "KonsolidacjaBezWzgleduNaJednostkeMiary",
                                    PositionConsolidationMethod.ConsolidateByUnitAndPrice => "KonsolidacjaWJednostceMiaryICenie",
                                    _ => "BezKonsolidacji"
                                };

                                var metodaValue = Enum.Parse(metodaGrupowaniaType, metodaName);
                                var metodaProp = parametryType.GetProperty("MetodaGrupowaniaPozycji");
                                metodaProp?.SetValue(parametry, metodaValue);
                            }

                            // Set PrzeniesNatychmiastowe (immediate payments transfer)
                            if (przenoszeniePlatnosciType != null)
                            {
                                string przeniesName = request.TransferImmediatePayments ? "Przepisz" : "Brak";
                                var przeniesValue = Enum.Parse(przenoszeniePlatnosciType, przeniesName);
                                var przeniesNatProp = parametryType.GetProperty("PrzeniesNatychmiastowe");
                                przeniesNatProp?.SetValue(parametry, przeniesValue);
                            }

                            // Set PrzeniesPrzedplaty (prepayments transfer)
                            if (przenoszeniePrzedplatType != null)
                            {
                                string przeniesPrzedName = request.TransferPrepayments ? "Przepisz" : "Brak";
                                var przeniesPrzedValue = Enum.Parse(przenoszeniePrzedplatType, przeniesPrzedName);
                                var przeniesPrzedProp = parametryType.GetProperty("PrzeniesPrzedplaty");
                                przeniesPrzedProp?.SetValue(parametry, przeniesPrzedValue);
                            }

                            _logger.LogInformation("Calling WypelnijNaPodstawieZK with {Count} orders, consolidation: {Method}",
                                orders.Count, request.ConsolidationMethod);

                            // Handle partial realization (specific positions) or full realization
                            if (request.PositionIds != null && request.PositionIds.Any())
                            {
                                // Partial realization - specific positions
                                var pozycje = new List<object>();
                                foreach (dynamic order in orders)
                                {
                                    foreach (var pozycja in order.Pozycje)
                                    {
                                        int pozId = DynamicPropertyHelper.GetId(pozycja);
                                        if (request.PositionIds.Contains(pozId))
                                        {
                                            pozycje.Add(pozycja);
                                        }
                                    }
                                }

                                if (!pozycje.Any())
                                {
                                    return (false, null, "No matching positions found for the specified position IDs", new List<string>());
                                }

                                _logger.LogInformation("Partial realization: {Count} positions", pozycje.Count);

                                // Convert to array for the SDK call
                                var pozycjeArray = pozycje.ToArray();
                                dokument.WypelnijNaPodstawieZK(pozycjeArray, mainOrder, parametry);
                            }
                            else
                            {
                                // Full realization - all orders
                                var ordersArray = orders.ToArray();
                                dokument.WypelnijNaPodstawieZK(ordersArray, mainOrder, parametry);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error during WypelnijNaPodstawieZK call");
                        return (false, null, "Error filling document from orders",
                            new List<string> { SdkRejection.Text(ex, _logger, "WypelnijNaPodstawieZK") });
                    }

                    // Set notes if provided
                    if (!string.IsNullOrEmpty(request.Notes))
                    {
                        DynamicPropertyHelper.TrySetProperty(dane, "Uwagi", request.Notes);
                    }

                    // Recalculate before saving
                    try
                    {
                        dokument.Przelicz();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Przelicz failed, continuing with save");
                    }

                    // Save the document
                    bool saved = (bool)dokument.Zapisz();
                    if (saved)
                    {
                        string? fullNumber = DynamicPropertyHelper.GetString(dane, "NumerWewnetrzny", "PelnaSygnatura");
                        _logger.LogInformation("Created {DocumentType} {Number} from {OrderCount} orders",
                            documentTypeName, fullNumber, orders.Count);

                        return (true, MapSalesDocumentToDto(dane), $"{documentTypeName} created successfully from {orders.Count} order(s)", new List<string>());
                    }
                    else
                    {
                        var errors = GetBusinessObjectErrors(dokument);
                        _logger.LogWarning("Failed to save realized document. Errors: {Errors}", (object)string.Join("; ", errors));
                        return (false, null, $"Failed to create {documentTypeName}", errors);
                    }
                }
            });

            if (result.Success)
            {
                return Ok(ApiResponse<DocumentDto>.Ok(result.Data!, result.Message));
            }
            else
            {
                return BadRequest(ApiResponse<DocumentDto>.Error(result.Message, result.Errors));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error realizing orders");
            return StatusCode(500, ApiResponse<DocumentDto>.Error("Error realizing orders", ServerError.Details(HttpContext)));
        }
    }

    #region Helper Methods

    /// <summary>
    /// Puts the contractor the request names on the document (<c>Dokument.Podmiot</c>): by id, else by NIP compared
    /// normalised (<see cref="CustomerReader.ContractorByIdOrNip"/>: the only card with the NIP, or the only active one of
    /// several). Returns the refusal when the id does not exist, the NIP has no card or several, or the id and the NIP name
    /// two different cards; null when the contractor is set or the request names none. It used to log a missing
    /// contractor and go on without one, took the first card with the raw NIP, and let the id win over another card's NIP.
    /// </summary>
    private string? SetCustomerOnDocument(dynamic dokumentDane, int? customerId, string? customerNIP)
    {
        var errors = new List<string>();
        var podmiot = CustomerReader.ContractorByIdOrNip(_sferaService.GetSfera(), customerId, customerNIP, "customerId", "customerNIP", errors);
        if (errors.Count > 0)
        {
            _logger.LogWarning("SetCustomerOnDocument: {Refusal}", errors[0]);
            return errors[0];
        }

        if (podmiot == null)
        {
            _logger.LogWarning("SetCustomerOnDocument: No customer ID or NIP provided!");
            return null;
        }

        _logger.LogInformation("SetCustomerOnDocument: Found customer [{Id}] {Name}", podmiot.Id, podmiot.NazwaSkrocona ?? "(no name)");
        dokumentDane.Podmiot = podmiot;
        return null;
    }

    private void AddItemsToDocument(dynamic dokument, List<CreateDocumentItemRequest> items, bool usePurchaseUnit = false)
    {
        if (items == null || !items.Any()) return;

        var asortymentyManager = _sferaService.GetManager("Asortymenty");
        if (asortymentyManager == null) return;

        foreach (var item in items)
        {
            dynamic? asortyment = null;

            if (item.ProductId.HasValue)
            {
                foreach (var a in DynamicPropertyHelper.SafeGetAll((object)asortymentyManager))
                {
                    if (DynamicPropertyHelper.GetId(a) == item.ProductId.Value)
                    {
                        asortyment = a;
                        break;
                    }
                }
            }
            else if (!string.IsNullOrEmpty(item.ProductSymbol))
            {
                foreach (var a in DynamicPropertyHelper.SafeGetAll((object)asortymentyManager))
                {
                    if (DynamicPropertyHelper.GetString(a, "Symbol") == item.ProductSymbol)
                    {
                        asortyment = a;
                        break;
                    }
                }
            }

            if (asortyment != null)
            {
                // Requested unit (item.Unit) wins; otherwise the product's default purchase/sale unit
                var jednostka = DynamicPropertyHelper.FindProductUnit(asortyment, item.Unit)
                    ?? (usePurchaseUnit
                        ? (DynamicPropertyHelper.GetProperty(asortyment, "JednostkaZakupu") ??
                           DynamicPropertyHelper.GetProperty(asortyment, "JednostkaSprzedazy"))
                        : DynamicPropertyHelper.GetProperty(asortyment, "JednostkaSprzedazy"));

                var pozycja = dokument.Pozycje.Dodaj(asortyment, item.Quantity, jednostka);

                if (item.PriceNet.HasValue && pozycja != null)
                {
                    pozycja.Dane.CenaNetto = item.PriceNet.Value;
                }

                if (item.DiscountPercent.HasValue && pozycja != null)
                {
                    pozycja.Dane.RabatProcent = item.DiscountPercent.Value;
                }
            }
            else if (!string.IsNullOrEmpty(item.Name))
            {
                _logger.LogWarning("Product not found for item: {Name}", item.Name);
            }
        }
    }

    private void AddReceiptItems(dynamic paragon, List<CreateDocumentItemRequest> items)
    {
        if (items == null || !items.Any()) return;

        var asortymentyManager = _sferaService.GetManager("Asortymenty");
        if (asortymentyManager == null) return;

        foreach (var item in items)
        {
            dynamic? asortyment = null;

            if (item.ProductId.HasValue)
            {
                foreach (var a in DynamicPropertyHelper.SafeGetAll((object)asortymentyManager))
                {
                    if (DynamicPropertyHelper.GetId(a) == item.ProductId.Value)
                    {
                        asortyment = a;
                        break;
                    }
                }
            }
            else if (!string.IsNullOrEmpty(item.ProductSymbol))
            {
                foreach (var a in DynamicPropertyHelper.SafeGetAll((object)asortymentyManager))
                {
                    if (DynamicPropertyHelper.GetString(a, "Symbol") == item.ProductSymbol)
                    {
                        asortyment = a;
                        break;
                    }
                }
            }

            if (asortyment != null)
            {
                var jednostka = DynamicPropertyHelper.FindProductUnit(asortyment, item.Unit)
                             ?? DynamicPropertyHelper.GetProperty(asortyment, "JednostkaSprzedazy");
                var pozycja = paragon.Pozycje.Dodaj(asortyment, item.Quantity, jednostka);

                if (item.PriceNet.HasValue && pozycja != null)
                {
                    pozycja.Dane.CenaNetto = item.PriceNet.Value;
                }
                else if (item.PriceGross.HasValue && pozycja != null)
                {
                    pozycja.Dane.CenaBrutto = item.PriceGross.Value;
                }

                if (item.DiscountPercent.HasValue && pozycja != null)
                {
                    pozycja.Dane.RabatProcent = item.DiscountPercent.Value;
                }
            }
        }
    }

    /// <summary>
    /// Adds the lines of an FZ or ZK, matched to their cards beforehand (<see cref="DocumentLineProducts.Resolve"/>), with
    /// <c>Pozycje.Dodaj</c> (EF6-safe on the SDK thread). Returns one error per line Nexo did not add or whose requested
    /// price could not be set; the caller then saves nothing. No line is skipped.
    /// </summary>
    private List<string> AddItemsToDocumentById(dynamic dokument, List<DocumentLineProducts.Line> lines)
    {
        var errors = new List<string>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var item = line.Item;
            var product = line.Product;

            // CRITICAL: Use Pozycje.Dodaj pattern for EF6 compatibility
            var pozycja = line.Unit != null
                ? dokument.Pozycje.Dodaj(product, item.Quantity, (dynamic)line.Unit)
                : dokument.Pozycje.Dodaj(product.Id);
            if (pozycja == null)
            {
                errors.Add($"items[{i}]: Nexo did not add a line for product {product.Symbol} (Pozycje.Dodaj returned null).");
                continue;
            }

            pozycja.Ilosc = item.Quantity;

            // The price member varies by document type: the line's Cena first, then the line itself.
            if (item.PriceNet is decimal net
                && !TrySetLinePrice(pozycja, net, new[] { "NettoPrzedRabatem", "Netto" }, new[] { "CenaJednostkowa", "CenaNetto", "CenaNettoPoRabacie" }))
            {
                errors.Add($"items[{i}].priceNet: the net price of product {product.Symbol} could not be set on the line.");
            }
            else if (item.PriceGross is decimal gross
                && !TrySetLinePrice(pozycja, gross, new[] { "BruttoPrzedRabatem", "Brutto" }, new[] { "CenaBrutto", "CenaBruttoPoRabacie" }))
            {
                errors.Add($"items[{i}].priceGross: the gross price of product {product.Symbol} could not be set on the line.");
            }
        }

        _logger.LogInformation("AddItemsToDocumentById: {Added} of {Total} lines added", lines.Count - errors.Count, lines.Count);
        return errors;
    }

    /// <summary>Gives back a number reserved for a document that is not saved (<c>IObiektNumerowany.ZwolnijNumer</c>).</summary>
    private void ReleaseReservedNumber(object document, string kind)
    {
        try
        {
            if (document is InsERT.Moria.Numeracja.IObiektNumerowany numbered)
            {
                numbered.ZwolnijNumer();
            }
        }
        catch (Exception ex)
        {
            // A reservation that stays can block the number; the log is the only trace of it.
            _logger.LogError(ex, "Releasing the reserved {Kind} number failed", kind);
        }
    }

    /// <summary>Sets a line price on the first member that takes it: <paramref name="onPrice"/> on <c>Cena</c>, then <paramref name="onLine"/>.</summary>
    private static bool TrySetLinePrice(dynamic pozycja, decimal value, string[] onPrice, string[] onLine)
    {
        try
        {
            object? cena = pozycja.Cena;
            if (cena != null && onPrice.Any(name => DynamicPropertyHelper.TrySetProperty(cena, name, value)))
            {
                return true;
            }
        }
        catch
        {
            // no Cena on this line type: the line's own members below
        }

        foreach (var name in onLine)
        {
            if (DynamicPropertyHelper.TrySetProperty(pozycja, name, value))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Add items to sales invoice (FS) using full asortyment object pattern
    /// This method provides better compatibility with DokumentSprzedazyBO
    /// </summary>
    private void AddSalesInvoiceItems(dynamic faktura, List<CreateDocumentItemRequest>? items)
    {
        if (items == null || !items.Any())
        {
            _logger.LogWarning("[FS-v2] AddSalesInvoiceItems: No items to add");
            return;
        }

        var asortymentyManager = _sferaService.GetManager("Asortymenty");
        if (asortymentyManager == null)
        {
            _logger.LogError("[FS-v2] AddSalesInvoiceItems: Asortymenty manager is null!");
            return;
        }

        // Get default warehouse from document for positions without explicit warehouse
        dynamic? defaultMagazyn = null;
        string? defaultMagazynSymbol = null;
        try
        {
            defaultMagazyn = faktura.Dokument.Magazyn;
            if (defaultMagazyn != null)
            {
                defaultMagazynSymbol = DynamicPropertyHelper.GetString(defaultMagazyn, "Symbol");
                _logger.LogInformation("[FS-v2] Default warehouse for positions: {Symbol}", (object)(defaultMagazynSymbol ?? "(unknown)"));
            }
        }
        catch (Exception magEx)
        {
            _logger.LogDebug("[FS-v2] Could not get document warehouse: {Msg}", magEx.Message);
        }

        // Get Magazyny manager for looking up warehouses by symbol
        var magazynyManager = _sferaService.GetManager("Magazyny");
        Dictionary<string, dynamic> warehouseCache = new Dictionary<string, dynamic>(StringComparer.OrdinalIgnoreCase);

        // Cache the default warehouse
        if (defaultMagazyn != null && !string.IsNullOrEmpty(defaultMagazynSymbol))
        {
            warehouseCache[defaultMagazynSymbol] = defaultMagazyn;
        }

        int addedCount = 0;
        int skippedCount = 0;

        foreach (var item in items)
        {
            string searchKey = item.ProductSymbol ?? item.ProductId?.ToString() ?? "unknown";

            _logger.LogInformation("[FS-v2] Adding item: Symbol={Symbol}, ProductId={Id}, Qty={Qty}",
                (object)(item.ProductSymbol ?? "(null)"), (object)(item.ProductId?.ToString() ?? "(null)"), item.Quantity);

            try
            {
                // Try different Dodaj patterns
                dynamic? pozycja = null;

                // Pattern 0 (SDK Pattern): Dodaj(symbol) - simplest SDK pattern from examples
                // This is the recommended approach according to SDK documentation
                if (!string.IsNullOrEmpty(item.ProductSymbol))
                {
                    try
                    {
                        pozycja = faktura.Pozycje.Dodaj(item.ProductSymbol);
                        if (pozycja != null)
                        {
                            pozycja.Ilosc = item.Quantity;
                            _logger.LogDebug("[FS-v2] Dodaj(symbol) + Ilosc succeeded for {Symbol}", (object)item.ProductSymbol);
                        }
                    }
                    catch (Exception ex0)
                    {
                        _logger.LogDebug("[FS-v2] Dodaj(symbol) failed: {Msg}", ex0.Message);
                    }
                }

                // If Pattern 0 failed, look up asortyment and try other patterns
                dynamic? asortyment = null;
                int towarId = 0;
                string towarSymbol = searchKey;
                dynamic? jednostka = null;

                if (pozycja == null)
                {
                    // Find product by ID or Symbol
                    if (item.ProductId.HasValue)
                    {
                        foreach (var a in DynamicPropertyHelper.SafeGetAll((object)asortymentyManager))
                        {
                            if (DynamicPropertyHelper.GetId(a) == item.ProductId.Value)
                            {
                                asortyment = a;
                                break;
                            }
                        }
                    }
                    else if (!string.IsNullOrEmpty(item.ProductSymbol))
                    {
                        foreach (var a in DynamicPropertyHelper.SafeGetAll((object)asortymentyManager))
                        {
                            if (DynamicPropertyHelper.GetString(a, "Symbol") == item.ProductSymbol)
                            {
                                asortyment = a;
                                break;
                            }
                        }
                    }

                    if (asortyment == null)
                    {
                        _logger.LogWarning("[FS-v2] AddSalesInvoiceItems: Product not found: {SearchKey}", searchKey);
                        skippedCount++;
                        continue;
                    }

                    // Get product info for logging and other patterns
                    towarId = DynamicPropertyHelper.GetId(asortyment);
                    towarSymbol = DynamicPropertyHelper.GetString(asortyment, "Symbol") ?? towarId.ToString();
                    jednostka = DynamicPropertyHelper.FindProductUnit(asortyment, item.Unit)
                             ?? DynamicPropertyHelper.GetProperty(asortyment, "JednostkaSprzedazy");

                    _logger.LogDebug("[FS-v2] Found product: Id={Id}, Symbol={Symbol}, Unit={Unit}",
                        towarId, (object)towarSymbol, (object)(jednostka?.ToString() ?? "(null)"));

                    // Pattern 1: Dodaj(asortyment, ilosc, jednostka) - full pattern like warehouse documents
                    try
                    {
                        if (jednostka != null)
                        {
                            pozycja = faktura.Pozycje.Dodaj(asortyment, item.Quantity, jednostka);
                            if (pozycja != null)
                            {
                                _logger.LogDebug("[FS-v2] Dodaj(asortyment, qty, jednostka) succeeded");
                            }
                        }
                    }
                    catch (Exception ex1)
                    {
                        _logger.LogDebug("[FS-v2] Dodaj(asortyment, qty, jednostka) failed: {Msg}", ex1.Message);
                    }

                    // Pattern 2: Dodaj(towarId) then set Ilosc
                    if (pozycja == null)
                    {
                        try
                        {
                            pozycja = faktura.Pozycje.Dodaj(towarId);
                            if (pozycja != null)
                            {
                                pozycja.Ilosc = item.Quantity;
                                _logger.LogDebug("[FS-v2] Dodaj(towarId) + Ilosc assignment succeeded");
                            }
                        }
                        catch (Exception ex2)
                        {
                            _logger.LogDebug("[FS-v2] Dodaj(towarId) failed: {Msg}", ex2.Message);
                        }
                    }

                    // Pattern 3: Dodaj(asortyment) then set Ilosc
                    if (pozycja == null)
                    {
                        try
                        {
                            pozycja = faktura.Pozycje.Dodaj(asortyment);
                            if (pozycja != null)
                            {
                                pozycja.Ilosc = item.Quantity;
                                _logger.LogDebug("[FS-v2] Dodaj(asortyment) + Ilosc assignment succeeded");
                            }
                        }
                        catch (Exception ex3)
                        {
                            _logger.LogDebug("[FS-v2] Dodaj(asortyment) failed: {Msg}", ex3.Message);
                        }
                    }
                }

                if (pozycja != null)
                {
                    ApplyLineVat(pozycja, item.VatRate, "FS-v2");

                    // Log pozycja properties
                    try
                    {
                        var pozType = ((object)pozycja).GetType();
                        _logger.LogDebug("[FS-v2] pozycja type: {Type}", pozType.FullName);

                        // Check if Ilosc was set
                        var ilosc = pozycja.Ilosc;
                        _logger.LogDebug("[FS-v2] pozycja.Ilosc = {Ilosc}", (object)(ilosc?.ToString() ?? "(null)"));
                    }
                    catch (Exception propEx)
                    {
                        _logger.LogDebug("[FS-v2] Could not read pozycja properties: {Msg}", propEx.Message);
                    }

                    // Set warehouse on position (critical for stock management!)
                    // Use item's warehouse if specified, otherwise use document default
                    dynamic? pozycjaMagazyn = defaultMagazyn;
                    string? pozycjaMagazynSymbol = defaultMagazynSymbol;

                    if (!string.IsNullOrEmpty(item.WarehouseSymbol))
                    {
                        // Try to get from cache first
                        if (warehouseCache.TryGetValue(item.WarehouseSymbol, out var cachedMag))
                        {
                            pozycjaMagazyn = cachedMag;
                            pozycjaMagazynSymbol = item.WarehouseSymbol;
                        }
                        else if (magazynyManager != null)
                        {
                            // Look up warehouse by symbol
                            foreach (var m in DynamicPropertyHelper.SafeGetAll((object)magazynyManager))
                            {
                                if (DynamicPropertyHelper.GetString(m, "Symbol") == item.WarehouseSymbol)
                                {
                                    pozycjaMagazyn = m;
                                    pozycjaMagazynSymbol = item.WarehouseSymbol;
                                    warehouseCache[item.WarehouseSymbol] = m;
                                    break;
                                }
                            }
                        }

                        if (pozycjaMagazynSymbol != item.WarehouseSymbol)
                        {
                            _logger.LogWarning("[FS-v2] Warehouse '{Symbol}' not found for item, using default", item.WarehouseSymbol);
                        }
                    }

                    if (pozycjaMagazyn != null)
                    {
                        try
                        {
                            // Try direct property
                            if (DynamicPropertyHelper.TrySetProperty(pozycja, "Magazyn", pozycjaMagazyn))
                            {
                                _logger.LogDebug("[FS-v2] Set pozycja.Magazyn = {Symbol}", (object)(pozycjaMagazynSymbol ?? "?"));
                            }
                            else
                            {
                                // Try Dane.Magazyn
                                try
                                {
                                    pozycja.Dane.Magazyn = pozycjaMagazyn;
                                    _logger.LogDebug("[FS-v2] Set pozycja.Dane.Magazyn = {Symbol}", (object)(pozycjaMagazynSymbol ?? "?"));
                                }
                                catch (Exception daneEx)
                                {
                                    _logger.LogDebug("[FS-v2] Could not set Dane.Magazyn: {Msg}", daneEx.Message);
                                }
                            }
                        }
                        catch (Exception magPozEx)
                        {
                            _logger.LogDebug("[FS-v2] Could not set warehouse on position: {Msg}", magPozEx.Message);
                        }
                    }
                    else
                    {
                        _logger.LogWarning("[FS-v2] No warehouse available for position - this may cause save failure");
                    }

                    // Set price if provided - prefer gross price if document is calculated from brutto
                    if (item.PriceGross.HasValue)
                    {
                        bool priceSet = false;

                        // Try nested Cena object for gross price
                        try
                        {
                            var cenaObj = pozycja.Cena;
                            if (cenaObj != null)
                            {
                                if (DynamicPropertyHelper.TrySetProperty(cenaObj, "BruttoPrzedRabatem", item.PriceGross.Value))
                                {
                                    priceSet = true;
                                    _logger.LogDebug("[FS-v2] Set Cena.BruttoPrzedRabatem = {Price}", item.PriceGross.Value);
                                }
                                else if (DynamicPropertyHelper.TrySetProperty(cenaObj, "Brutto", item.PriceGross.Value))
                                {
                                    priceSet = true;
                                    _logger.LogDebug("[FS-v2] Set Cena.Brutto = {Price}", item.PriceGross.Value);
                                }
                            }
                        }
                        catch { }

                        if (!priceSet)
                        {
                            if (DynamicPropertyHelper.TrySetProperty(pozycja, "CenaBrutto", item.PriceGross.Value))
                            {
                                _logger.LogDebug("[FS-v2] Set CenaBrutto = {Price}", item.PriceGross.Value);
                            }
                            else if (DynamicPropertyHelper.TrySetProperty(pozycja, "CenaJednostkowaBrutto", item.PriceGross.Value))
                            {
                                _logger.LogDebug("[FS-v2] Set CenaJednostkowaBrutto = {Price}", item.PriceGross.Value);
                            }
                        }
                    }
                    else if (item.PriceNet.HasValue)
                    {
                        bool priceSet = false;

                        // Try nested Cena object for net price
                        try
                        {
                            var cenaObj = pozycja.Cena;
                            if (cenaObj != null)
                            {
                                if (DynamicPropertyHelper.TrySetProperty(cenaObj, "NettoPrzedRabatem", item.PriceNet.Value))
                                {
                                    priceSet = true;
                                    _logger.LogDebug("[FS-v2] Set Cena.NettoPrzedRabatem = {Price}", item.PriceNet.Value);
                                }
                                else if (DynamicPropertyHelper.TrySetProperty(cenaObj, "Netto", item.PriceNet.Value))
                                {
                                    priceSet = true;
                                    _logger.LogDebug("[FS-v2] Set Cena.Netto = {Price}", item.PriceNet.Value);
                                }
                            }
                        }
                        catch { }

                        if (!priceSet)
                        {
                            if (DynamicPropertyHelper.TrySetProperty(pozycja, "CenaJednostkowa", item.PriceNet.Value))
                            {
                                _logger.LogDebug("[FS-v2] Set CenaJednostkowa = {Price}", item.PriceNet.Value);
                            }
                            else if (DynamicPropertyHelper.TrySetProperty(pozycja, "CenaNetto", item.PriceNet.Value))
                            {
                                _logger.LogDebug("[FS-v2] Set CenaNetto = {Price}", item.PriceNet.Value);
                            }
                        }
                    }

                    addedCount++;
                    _logger.LogInformation("[FS-v2] Added item successfully: {Symbol}, Qty={Qty}", (object)towarSymbol, item.Quantity);
                }
                else
                {
                    _logger.LogWarning("[FS-v2] All Dodaj patterns failed for: {SearchKey}", searchKey);
                    skippedCount++;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[FS-v2] Exception adding item {SearchKey}", searchKey);
                skippedCount++;
            }
        }

        _logger.LogInformation("[FS-v2] AddSalesInvoiceItems completed: {Added} added, {Skipped} skipped out of {Total} items",
            addedCount, skippedCount, items.Count);

        if (addedCount == 0)
        {
            _logger.LogError("[FS-v2] NO ITEMS WERE ADDED! Document will likely fail to save.");
        }
    }

    /// <summary>
    /// The line's VAT rate from the request (<see cref="LineVat"/>), set before its price. The rate was checked before the
    /// document was started, so a miss here means the line had nowhere to take it; logged, the totals check shows it.
    /// </summary>
    private void ApplyLineVat(dynamic pozycja, string? vatRate, string tag)
    {
        if (string.IsNullOrWhiteSpace(vatRate))
        {
            return;
        }

        var rate = LineVat.Find(_sferaService.GetSfera(), vatRate);
        if (rate == null || !LineVat.Apply(pozycja, rate))
        {
            _logger.LogWarning("[{Tag}] VAT rate {Rate} not set on the line", tag, vatRate);
        }
    }

    /// <summary>
    /// Add items to receipt using product ID (required for EF6 compatibility)
    /// CRITICAL: This pattern works correctly with WindowsFormsSynchronizationContext
    /// </summary>
    /// <param name="preferGross">The document calculates from gross: a line with both prices takes its gross price.</param>
    private void AddReceiptItemsById(dynamic paragon, List<CreateDocumentItemRequest> items, bool preferGross = false)
    {
        if (items == null || !items.Any())
        {
            _logger.LogWarning("[PA] AddReceiptItemsById: No items provided");
            return;
        }

        var asortymentyManager = _sferaService.GetManager("Asortymenty");
        if (asortymentyManager == null)
        {
            _logger.LogError("[PA] AddReceiptItemsById: Failed to get Asortymenty manager");
            return;
        }

        _logger.LogInformation("[PA] AddReceiptItemsById: Adding {Count} items to receipt", items.Count);
        int addedCount = 0;

        foreach (var item in items)
        {
            dynamic? asortyment = null;

            if (item.ProductId.HasValue)
            {
                foreach (var a in DynamicPropertyHelper.SafeGetAll((object)asortymentyManager))
                {
                    if (DynamicPropertyHelper.GetId(a) == item.ProductId.Value)
                    {
                        asortyment = a;
                        break;
                    }
                }
                if (asortyment == null)
                {
                    _logger.LogWarning("[PA] Product with ID {Id} not found", item.ProductId.Value);
                }
            }
            else if (!string.IsNullOrEmpty(item.ProductSymbol))
            {
                foreach (var a in DynamicPropertyHelper.SafeGetAll((object)asortymentyManager))
                {
                    if (DynamicPropertyHelper.GetString(a, "Symbol") == item.ProductSymbol)
                    {
                        asortyment = a;
                        break;
                    }
                }
                if (asortyment == null)
                {
                    _logger.LogWarning("[PA] Product with Symbol '{Symbol}' not found", item.ProductSymbol);
                }
            }

            if (asortyment != null)
            {
                int towarId = DynamicPropertyHelper.GetId(asortyment);
                string? symbol = DynamicPropertyHelper.GetString(asortyment, "Symbol");
                _logger.LogDebug("[PA] Adding product {Symbol} (ID: {Id}) to receipt", symbol ?? "(unknown)", towarId);
                
                // CRITICAL: Use Pozycje.Dodaj(towarId) pattern for EF6 compatibility
                var requestedUnit = DynamicPropertyHelper.FindProductUnit(asortyment, item.Unit);
                var pozycja = requestedUnit != null
                    ? paragon.Pozycje.Dodaj(asortyment, item.Quantity, requestedUnit)
                    : paragon.Pozycje.Dodaj(towarId);

                if (pozycja != null)
                {
                    pozycja.Ilosc = item.Quantity;
                    ApplyLineVat(pozycja, item.VatRate, "PA");
                    addedCount++;
                    _logger.LogInformation("[PA] Added position: Product={Symbol}, Qty={Qty}", symbol ?? "(unknown)", item.Quantity);

                    // Set price - try multiple property names as they vary by document type.
                    // From gross, a line with both prices takes the gross one (ILUO's line price), as the FS path does.
                    if (item.PriceNet.HasValue && !(preferGross && item.PriceGross.HasValue))
                    {
                        bool priceSet = false;
                        try
                        {
                            var cenaObj = pozycja.Cena;
                            if (cenaObj != null)
                            {
                                if (DynamicPropertyHelper.TrySetProperty(cenaObj, "NettoPrzedRabatem", item.PriceNet.Value))
                                    priceSet = true;
                                else if (DynamicPropertyHelper.TrySetProperty(cenaObj, "Netto", item.PriceNet.Value))
                                    priceSet = true;
                            }
                        }
                        catch { }

                        if (!priceSet)
                        {
                            if (!DynamicPropertyHelper.TrySetProperty(pozycja, "CenaJednostkowa", item.PriceNet.Value))
                                if (!DynamicPropertyHelper.TrySetProperty(pozycja, "CenaNetto", item.PriceNet.Value))
                                    DynamicPropertyHelper.TrySetProperty(pozycja, "CenaNettoPoRabacie", item.PriceNet.Value);
                        }
                    }
                    else if (item.PriceGross.HasValue)
                    {
                        bool priceSet = false;
                        try
                        {
                            var cenaObj = pozycja.Cena;
                            if (cenaObj != null)
                            {
                                if (DynamicPropertyHelper.TrySetProperty(cenaObj, "BruttoPrzedRabatem", item.PriceGross.Value))
                                    priceSet = true;
                                else if (DynamicPropertyHelper.TrySetProperty(cenaObj, "Brutto", item.PriceGross.Value))
                                    priceSet = true;
                            }
                        }
                        catch { }

                        if (!priceSet)
                        {
                            if (!DynamicPropertyHelper.TrySetProperty(pozycja, "CenaBrutto", item.PriceGross.Value))
                                DynamicPropertyHelper.TrySetProperty(pozycja, "CenaBruttoPoRabacie", item.PriceGross.Value);
                        }
                    }

                    if (item.DiscountPercent.HasValue)
                    {
                        DynamicPropertyHelper.TrySetProperty(pozycja, "RabatProcent", item.DiscountPercent.Value);
                    }
                }
                else
                {
                    _logger.LogError("[PA] Pozycje.Dodaj() returned null for product {Symbol} (ID: {Id})", symbol ?? "(unknown)", towarId);
                }
            }
        }
        
        _logger.LogInformation("[PA] AddReceiptItemsById: Successfully added {Added} out of {Total} items", addedCount, items.Count);
    }

    private void AddCorrectionItems(dynamic korekta, List<CreateCorrectionItemRequest> items, bool usePurchaseUnit = false)
    {
        if (items == null || !items.Any()) return;

        var asortymentyManager = _sferaService.GetManager("Asortymenty");

        foreach (var item in items)
        {
            if (item.OriginalPositionId.HasValue)
            {
                // Find and correct existing position
                try
                {
                    var pozycjeKorygowane = DynamicPropertyHelper.GetProperty(korekta.Dane, "PozycjeKorygowane");
                    if (pozycjeKorygowane != null)
                    {
                        foreach (dynamic poz in pozycjeKorygowane)
                        {
                            if (DynamicPropertyHelper.GetId(poz) == item.OriginalPositionId.Value)
                            {
                                var pozycjaKorekty = korekta.Pozycje.Koryguj(poz);
                                if (pozycjaKorekty != null)
                                {
                                    var originalQty = DynamicPropertyHelper.GetDecimal(poz, "Ilosc");
                                    pozycjaKorekty.Dane.IloscPoKorekcie = originalQty + item.QuantityCorrection;
                                    if (item.PriceNetCorrection.HasValue)
                                    {
                                        pozycjaKorekty.Dane.CenaNettoPoKorekcie = item.PriceNetCorrection.Value;
                                    }
                                }
                                break;
                            }
                        }
                    }
                }
                catch
                {
                    // Position correction failed, continue
                }
            }
            else if ((item.ProductId.HasValue || !string.IsNullOrEmpty(item.ProductSymbol)) && asortymentyManager != null)
            {
                // Add new correction position
                dynamic? asortyment = null;

                if (item.ProductId.HasValue)
                {
                    foreach (var a in DynamicPropertyHelper.SafeGetAll((object)asortymentyManager))
                    {
                        if (DynamicPropertyHelper.GetId(a) == item.ProductId.Value)
                        {
                            asortyment = a;
                            break;
                        }
                    }
                }
                else if (!string.IsNullOrEmpty(item.ProductSymbol))
                {
                    foreach (var a in DynamicPropertyHelper.SafeGetAll((object)asortymentyManager))
                    {
                        if (DynamicPropertyHelper.GetString(a, "Symbol") == item.ProductSymbol)
                        {
                            asortyment = a;
                            break;
                        }
                    }
                }

                if (asortyment != null)
                {
                    // Requested unit (item.Unit) wins; otherwise the product's default purchase/sale unit
                    var jednostka = DynamicPropertyHelper.FindProductUnit(asortyment, item.Unit)
                        ?? (usePurchaseUnit
                            ? (DynamicPropertyHelper.GetProperty(asortyment, "JednostkaZakupu") ??
                               DynamicPropertyHelper.GetProperty(asortyment, "JednostkaSprzedazy"))
                            : DynamicPropertyHelper.GetProperty(asortyment, "JednostkaSprzedazy"));

                    var pozycja = korekta.Pozycje.Dodaj(asortyment, item.QuantityCorrection, jednostka);
                    if (pozycja != null && item.PriceNetCorrection.HasValue)
                    {
                        pozycja.Dane.CenaNetto = item.PriceNetCorrection.Value;
                    }
                }
            }
        }
    }

    private void AddReturnItems(dynamic zwrot, List<CreateCorrectionItemRequest> items)
    {
        if (items == null || !items.Any()) return;

        var asortymentyManager = _sferaService.GetManager("Asortymenty");
        if (asortymentyManager == null) return;

        foreach (var item in items)
        {
            dynamic? asortyment = null;

            if (item.ProductId.HasValue)
            {
                foreach (var a in DynamicPropertyHelper.SafeGetAll((object)asortymentyManager))
                {
                    if (DynamicPropertyHelper.GetId(a) == item.ProductId.Value)
                    {
                        asortyment = a;
                        break;
                    }
                }
            }
            else if (!string.IsNullOrEmpty(item.ProductSymbol))
            {
                foreach (var a in DynamicPropertyHelper.SafeGetAll((object)asortymentyManager))
                {
                    if (DynamicPropertyHelper.GetString(a, "Symbol") == item.ProductSymbol)
                    {
                        asortyment = a;
                        break;
                    }
                }
            }

            if (asortyment != null)
            {
                // For returns, quantity should be negative
                var qty = item.QuantityCorrection < 0 ? item.QuantityCorrection : -item.QuantityCorrection;
                var jednostka = DynamicPropertyHelper.GetProperty(asortyment, "JednostkaSprzedazy");
                zwrot.Pozycje.Dodaj(asortyment, qty, jednostka);
            }
        }
    }

    /// <summary>
    /// Maps to lightweight DTO for list views (minimal fields for performance)
    /// </summary>
    private static DocumentListItemDto MapToListItemDto(dynamic dokument)
    {
        // Guard against null document
        if (dokument == null)
        {
            return new DocumentListItemDto { Id = 0, Symbol = "NULL" };
        }

        // Use explicit casting to avoid dynamic binding issues
        int id = DynamicPropertyHelper.GetId(dokument);
        string symbol = DynamicPropertyHelper.GetString(dokument, "Symbol") ?? "";
        string? number = DynamicPropertyHelper.GetString(dokument, "NumerWewnetrzny", "PelnaSygnatura");
        string? externalNumber = DynamicPropertyHelper.GetString(dokument, "NumerZewnetrzny");
        string? referenceNumber = DynamicPropertyHelper.GetString(dokument, "NumerReferencyjny");
        string? title = DynamicPropertyHelper.GetString(dokument, "Tytul");
        DateTime? issueDate = GetDocumentIssueDate(dokument);
        DateTime? saleDate = GetDocumentSaleDate(dokument);
        DateTime? dueDate = GetDocumentDueDate(dokument);
        int? customerId = DynamicPropertyHelper.GetNullableInt(dokument, "PodmiotId") ??
                          DynamicPropertyHelper.GetNullableInt(dokument, "Podmiot", "Id");
        string? customerName = DynamicPropertyHelper.GetString(dokument, "Podmiot", "NazwaSkrocona");
        string? customerNIP = DynamicPropertyHelper.GetString(dokument, "Podmiot", "NIP");
        string? warehouseSymbol = DynamicPropertyHelper.GetString(dokument, "Magazyn", "Symbol");
        decimal totalNet = GetHeaderTotalNet(dokument);
        decimal totalGross = GetHeaderTotalGross(dokument);
        decimal amountToPay = DynamicPropertyHelper.GetDecimal(dokument, "KwotaDoZaplaty");
        // Settlement (rozrachunek) is the source of truth for paid/unpaid - KwotaDoZaplaty is the amount due at issue time
        decimal? remaining = GetSettlementRemainingAmount(dokument);
        decimal outstanding = remaining ?? amountToPay;
        decimal paidAmount = totalGross - outstanding;
        string currency = DynamicPropertyHelper.GetString(dokument, "Waluta", "Symbol") ?? "PLN";
        int? statusId = DynamicPropertyHelper.GetNullableInt(dokument, "StatusDokumentuId") ??
                        DynamicPropertyHelper.GetNullableInt(dokument, "Status", "Id");
        string? statusSymbol = DynamicPropertyHelper.GetString(dokument, "StatusDokumentu", "Symbol");

        return new DocumentListItemDto
        {
            Id = id,
            Symbol = symbol,
            Number = number,
            NumberExtension = DocumentNumberExtension.Read((object)dokument),
            // The foreign key of the loaded row; branchSymbol is filled per page from one read of the units.
            BranchId = DocumentBranch.Id((object)dokument),
            ExternalNumber = externalNumber,
            ReferenceNumber = referenceNumber,
            Title = title,
            IssueDate = issueDate,
            SaleDate = saleDate,
            DueDate = dueDate,
            CustomerId = customerId,
            CustomerName = customerName,
            CustomerNIP = customerNIP,
            WarehouseSymbol = warehouseSymbol,
            TotalNet = totalNet,
            TotalGross = totalGross,
            AmountToPay = amountToPay,
            PaidAmount = paidAmount > 0 ? paidAmount : null,
            Currency = currency,
            StatusId = statusId,
            StatusSymbol = statusSymbol,
            IsPaid = outstanding <= 0,
            IsOverdue = dueDate.HasValue && dueDate.Value < DateTime.Today && outstanding > 0
        };
    }

    /// <summary>
    /// Correction of an existing FS (KFS) or PA (ZW) through the typed <see cref="SalesCorrectionWriter"/>: every line
    /// names a position of the corrected document, the request is all-or-nothing and a refusal comes back with its reasons.
    /// </summary>
    private async Task<ActionResult<ApiResponse<CorrectionDto>>> CreateTypedSalesCorrection(CreateCorrectionRequest request,
        SalesCorrectionWriter.Kind kind)
    {
        var requestErrors = SalesCorrectionWriter.CheckRequest(request, kind);
        if (requestErrors.Count > 0)
        {
            return BadRequest(ApiResponse<CorrectionDto>.Error("The correction request cannot be applied", requestErrors));
        }

        try
        {
            var (outcome, dto) = await _sferaService.ExecuteWithLockAsync<(SalesCorrectionWriter.Outcome Outcome, CorrectionDto? Dto)>(() =>
            {
                var created = SalesCorrectionWriter.Create(_sferaService.GetSfera(), kind, request, _logger);
                // Mapped on the SDK thread: the entity reads lazily.
                return (created, created.Success && !created.DryRun ? MapCorrectionToDto(created.Document!) : null);
            });

            if (outcome.NotFound)
            {
                return NotFound(ApiResponse<CorrectionDto>.Error(outcome.Message));
            }

            if (!outcome.Success)
            {
                var reasons = outcome.Errors.Concat(outcome.Trace.Select(step => $"trace: {step}")).ToList();
                return BadRequest(ApiResponse<CorrectionDto>.Error(outcome.Message, reasons));
            }

            if (outcome.DryRun)
            {
                var checkedOnly = new CorrectionDto { OriginalDocumentId = request.OriginalDocumentId, Trace = outcome.Trace };
                return Ok(ApiResponse<CorrectionDto>.Ok(checkedOnly, outcome.Message));
            }

            if (dto == null)
            {
                return BadRequest(ApiResponse<CorrectionDto>.Error(outcome.Message, outcome.Errors));
            }

            return CreatedAtAction(nameof(GetDocument), new { id = dto.Id }, ApiResponse<CorrectionDto>.Ok(dto, outcome.Message));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating a {Kind} of document {OriginalId}", kind, request.OriginalDocumentId);
            return StatusCode(500, ApiResponse<CorrectionDto>.Error("Error creating the correction"));
        }
    }

    private static CorrectionDto MapCorrectionToDto(dynamic dokument)
    {
        try
        {
            return new CorrectionDto
            {
                Id = DynamicPropertyHelper.GetId(dokument),
                Number = DynamicPropertyHelper.GetString(dokument, "NumerWewnetrzny", "Numer") ?? "",
                FullNumber = DynamicPropertyHelper.GetString(dokument, "NumerWewnetrzny", "PelnaSygnatura"),
                Type = CorrectionType.SalesInvoiceCorrection,
                IssueDate = GetDocumentIssueDate(dokument),
                OriginalDocumentId = DynamicPropertyHelper.GetNullableInt(dokument, "DokumentKorygowany", "Id"),
                OriginalDocumentNumber = DynamicPropertyHelper.GetNestedString(dokument, "DokumentKorygowany", "NumerWewnetrzny", "PelnaSygnatura"),
                CustomerName = DynamicPropertyHelper.GetString(dokument, "Podmiot", "NazwaSkrocona"),
                CustomerNIP = DynamicPropertyHelper.GetString(dokument, "Podmiot", "NIP"),
                WarehouseSymbol = DynamicPropertyHelper.GetString(dokument, "Magazyn", "Symbol"),
                CorrectionNet = GetHeaderTotalNet(dokument),
                CorrectionVat = GetHeaderTotalVat(dokument),
                CorrectionGross = GetHeaderTotalGross(dokument),
                CorrectionReason = DynamicPropertyHelper.GetString(dokument, "PrzyczynaKorekty"),
                Notes = DynamicPropertyHelper.GetString(dokument, "Uwagi"),
                CreatedAt = DynamicPropertyHelper.GetDateTime(dokument, "DataUtworzenia")
            };
        }
        catch
        {
            return new CorrectionDto { Id = DynamicPropertyHelper.GetId(dokument) };
        }
    }

    private static CorrectionDto MapPurchaseCorrectionToDto(dynamic dokument)
    {
        try
        {
            return new CorrectionDto
            {
                Id = DynamicPropertyHelper.GetId(dokument),
                Number = DynamicPropertyHelper.GetString(dokument, "NumerWewnetrzny", "Numer") ?? "",
                FullNumber = DynamicPropertyHelper.GetString(dokument, "NumerWewnetrzny", "PelnaSygnatura"),
                Type = CorrectionType.PurchaseInvoiceCorrection,
                IssueDate = GetDocumentIssueDate(dokument),
                OriginalDocumentId = DynamicPropertyHelper.GetNullableInt(dokument, "DokumentKorygowany", "Id"),
                OriginalDocumentNumber = DynamicPropertyHelper.GetNestedString(dokument, "DokumentKorygowany", "NumerWewnetrzny", "PelnaSygnatura"),
                CustomerName = DynamicPropertyHelper.GetString(dokument, "Podmiot", "NazwaSkrocona"),
                CustomerNIP = DynamicPropertyHelper.GetString(dokument, "Podmiot", "NIP"),
                WarehouseSymbol = DynamicPropertyHelper.GetString(dokument, "Magazyn", "Symbol"),
                CorrectionNet = GetHeaderTotalNet(dokument),
                CorrectionVat = GetHeaderTotalVat(dokument),
                CorrectionGross = GetHeaderTotalGross(dokument),
                CorrectionReason = DynamicPropertyHelper.GetString(dokument, "PrzyczynaKorekty"),
                Notes = DynamicPropertyHelper.GetString(dokument, "Uwagi"),
                CreatedAt = DynamicPropertyHelper.GetDateTime(dokument, "DataUtworzenia")
            };
        }
        catch
        {
            return new CorrectionDto { Id = DynamicPropertyHelper.GetId(dokument) };
        }
    }

    /// <summary>
    /// Symbols of correction documents, the only ones that carry Dokument.DokumentKorygowany. These are the values of
    /// Dokument.Symbol (SDK TypDokumentu: KFS 512, KFZ 2048), not the FSK/FZK names of the document type dictionary.
    /// </summary>
    private static readonly HashSet<string> CorrectionSymbols = new(StringComparer.OrdinalIgnoreCase) { "KFS", "KFZ" };

    /// <summary>
    /// Corrected document of a correction (same reads as <see cref="MapPurchaseCorrectionToDto"/>). Other documents skip the
    /// lookup, so the detail sync of FS and FZ does no extra work under the SDK lock.
    /// </summary>
    private static DocumentCorrectionRefDto? MapCorrectionRef(dynamic dokument, string symbol)
    {
        if (!CorrectionSymbols.Contains(symbol))
        {
            return null;
        }

        return new DocumentCorrectionRefDto
        {
            OriginalDocumentId = DynamicPropertyHelper.GetNullableInt(dokument, "DokumentKorygowany", "Id"),
            OriginalDocumentNumber = DynamicPropertyHelper.GetNestedString(dokument, "DokumentKorygowany", "NumerWewnetrzny", "PelnaSygnatura"),
        };
    }

    private DocumentDto MapDocumentToDto(dynamic dokument)
    {
        try
        {
            var totalGross = GetHeaderTotalGross(dokument);
            var amountToPay = DynamicPropertyHelper.GetDecimal(dokument, "KwotaDoZaplaty");
            var paidAmount = totalGross - amountToPay;

            // MiejsceWprowadzenia: the head office or branch the document belongs to (DocumentBranch).
            var branch = DocumentBranch.Read((object)dokument);

            var dto = new DocumentDto
            {
                // Identity
                Id = DynamicPropertyHelper.GetId(dokument),
                Symbol = DynamicPropertyHelper.GetString(dokument, "Symbol") ?? "",
                Number = DynamicPropertyHelper.GetString(dokument, "NumerWewnetrzny", "Numer") ?? "",
                FullNumber = DynamicPropertyHelper.GetString(dokument, "NumerWewnetrzny", "PelnaSygnatura"),
                NumberExtension = DocumentNumberExtension.Read((object)dokument),
                BranchId = branch.Id,
                BranchSymbol = branch.Symbol,
                ExternalNumber = DynamicPropertyHelper.GetString(dokument, "NumerZewnetrzny"),
                ReferenceNumber = DynamicPropertyHelper.GetString(dokument, "NumerReferencyjny"),
                Title = DynamicPropertyHelper.GetString(dokument, "Tytul"),

                // Status
                StatusId = DynamicPropertyHelper.GetNullableInt(dokument, "StatusDokumentuId") ??
                           DynamicPropertyHelper.GetNullableInt(dokument, "StatusDokumentu", "Id") ??
                           DynamicPropertyHelper.GetNullableInt(dokument, "Status", "Id"),
                Status = DynamicPropertyHelper.GetString(dokument, "StatusDokumentu", "Nazwa"),
                StatusSymbol = DynamicPropertyHelper.GetString(dokument, "StatusDokumentu", "Symbol"),
                ConfigurationId = DynamicPropertyHelper.GetString(dokument, "KonfiguracjaId"),
                ConfigurationSymbol = DynamicPropertyHelper.GetString(dokument, "Konfiguracja", "Symbol"),

                // Dates
                EntryDate = DynamicPropertyHelper.GetDateTime(dokument, "DataWprowadzenia"),
                IssueDate = GetDocumentIssueDate(dokument),
                SaleDate = GetDocumentSaleDate(dokument),
                DueDate = GetDocumentDueDate(dokument),
                Deadline = DynamicPropertyHelper.GetDateTime(dokument, "TerminRealizacji"),
                DeliveryDate = DynamicPropertyHelper.GetDateTime(dokument, "DataDostawy"),
                ReceiptDate = DynamicPropertyHelper.GetDateTime(dokument, "DataPrzyjecia"),

                // Customer
                CustomerId = DynamicPropertyHelper.GetNullableInt(dokument, "PodmiotId") ??
                             DynamicPropertyHelper.GetNullableInt(dokument, "Podmiot", "Id"),
                SelectedCustomerId = DynamicPropertyHelper.GetNullableInt(dokument, "PodmiotWybranyId"),
                CustomerName = DynamicPropertyHelper.GetString(dokument, "Podmiot", "NazwaSkrocona"),
                CustomerNIP = DynamicPropertyHelper.GetString(dokument, "Podmiot", "NIP"),

                // Recipient
                RecipientId = DynamicPropertyHelper.GetNullableInt(dokument, "Odbiorca", "Id"),
                RecipientName = DynamicPropertyHelper.GetString(dokument, "Odbiorca", "NazwaSkrocona"),

                // Warehouse
                WarehouseId = DynamicPropertyHelper.GetNullableInt(dokument, "MagazynId") ??
                              DynamicPropertyHelper.GetNullableInt(dokument, "Magazyn", "Id"),
                WarehouseSymbol = DynamicPropertyHelper.GetString(dokument, "Magazyn", "Symbol"),
                WarehouseName = DynamicPropertyHelper.GetString(dokument, "Magazyn", "Nazwa"),

                // Amounts - Goods
                GoodsAmountNet = DynamicPropertyHelper.GetDecimal(dokument, "WartoscTowarowNetto"),
                GoodsAmountGross = DynamicPropertyHelper.GetDecimal(dokument, "WartoscTowarowBrutto"),

                // Amounts - Services
                ServicesAmountNet = DynamicPropertyHelper.GetDecimal(dokument, "WartoscUslugNetto"),
                ServicesAmountGross = DynamicPropertyHelper.GetDecimal(dokument, "WartoscUslugBrutto"),

                // Amounts - Total
                TotalNet = GetHeaderTotalNet(dokument),
                TotalVat = GetHeaderTotalVat(dokument),
                TotalGross = totalGross,
                AmountToPay = amountToPay,

                // Costs
                GoodsCostBook = DynamicPropertyHelper.GetDecimal(dokument, "KosztEwidencyjnyTowarow"),
                GoodsCostWarehouse = DynamicPropertyHelper.GetDecimal(dokument, "KosztMagazynowyTowarowWydanych") +
                                     DynamicPropertyHelper.GetDecimal(dokument, "KorektaKosztuMagazynowegoTowarowWydanych"),
                ServicesCost = DynamicPropertyHelper.GetDecimal(dokument, "KosztEwidencyjnyUslug"),
                AdditionalCost = DynamicPropertyHelper.GetDecimal(dokument, "KosztDodatkowy") +
                                 DynamicPropertyHelper.GetDecimal(dokument, "KorektaKosztuDodatkowego"),

                // Currency
                Currency = DynamicPropertyHelper.GetString(dokument, "Waluta", "Symbol") ?? "PLN",
                ExchangeRate = DynamicPropertyHelper.GetNullableDecimal(dokument, "Kurs"),
                ExchangeRateDate = DynamicPropertyHelper.GetDateTime(dokument, "DataKursu"),

                // Payment
                PaymentMethod = DynamicPropertyHelper.GetString(dokument, "FormaPlatnosci", "Nazwa"),
                PaymentMethodId = DynamicPropertyHelper.GetNullableInt(dokument, "FormaPlatnosci", "Id"),
                PaymentDate = GetDocumentDueDate(dokument),
                PaymentDays = GetDocumentDueDays(dokument),
                PaidAmount = paidAmount > 0 ? paidAmount : null,
                RemainingAmount = amountToPay > 0 ? amountToPay : null,

                // Payment breakdown
                PaymentBreakdown = MapPaymentBreakdown(dokument),

                // Split payment
                SplitPayment = DynamicPropertyHelper.GetNullableBool(dokument, "MechanizmPodzielonejPlatnosci"),

                // Personnel
                IssuedBy = DynamicPropertyHelper.GetString(dokument, "Wystawil"),
                ReceivedBy = DynamicPropertyHelper.GetString(dokument, "Odebral"),
                CreatedBy = DynamicPropertyHelper.GetString(dokument, "UtworzonePrzez"),
                ModifiedBy = DynamicPropertyHelper.GetString(dokument, "ZmodyfikowanePrzez"),

                // Delivery address
                DeliveryAddress = MapDeliveryAddress(dokument),

                // Intrastat
                SubjectToIntrastat = DynamicPropertyHelper.GetNullableBool(dokument, "PodlegaDeklaracjiIntrastat"),
                IntrastatDate = DynamicPropertyHelper.GetDateTime(dokument, "DataDlaIntrastatu"),

                // JPK
                JpkProductGroup = DynamicPropertyHelper.GetString(dokument, "GrupyTowarowe"),
                JpkProcedure = DynamicPropertyHelper.GetString(dokument, "Procedury"),

                // Notes
                Notes = DynamicPropertyHelper.GetString(dokument, "Uwagi"),
                InternalNotes = DynamicPropertyHelper.GetString(dokument, "UwagiWewnetrzne"),

                // Timestamps
                CreatedAt = DynamicPropertyHelper.GetDateTime(dokument, "DataUtworzenia"),
                ModifiedAt = DynamicPropertyHelper.GetDateTime(dokument, "DataModyfikacji"),

                // Flags
                IsPrinted = DynamicPropertyHelper.GetNullableBool(dokument, "Wydrukowany"),
                IsSent = DynamicPropertyHelper.GetNullableBool(dokument, "Wyslany"),
                IsConfirmed = DynamicPropertyHelper.GetNullableBool(dokument, "Potwierdzony"),
                IsCanceled = DynamicPropertyHelper.GetNullableBool(dokument, "Anulowany"),

                Items = new List<DocumentItemDto>()
            };

            // Calculate total costs
            dto.GoodsCost = dto.GoodsCostBook + dto.GoodsCostWarehouse;

            dto.Correction = MapCorrectionRef(dokument, dto.Symbol);

            // Map items if available
            var pozycje = DynamicPropertyHelper.GetProperty(dokument, "Pozycje");
            if (pozycje != null)
            {
                int lineNum = 1;
                foreach (dynamic poz in pozycje)
                {
                    dto.Items.Add(MapDocumentItemToDto(poz, lineNum++));
                }
            }

            ApplyPaymentInfo(dto, dokument);

            // isCanceled and timestamps from StatusDokumentu.Uniewazniony / Naglowek (Anulowany, DataUtworzenia and
            // DataModyfikacji do not exist on Dokument).
            DocumentReader.EnrichDetail(dto, (object)dokument);
            InvoiceForm.Fill(dto, (object)dokument);
            FillKsefNumber(dto);
            return dto;
        }
        catch
        {
            return new DocumentDto { Id = DynamicPropertyHelper.GetId(dokument) };
        }
    }

    private static PaymentBreakdownDto? MapPaymentBreakdown(dynamic dokument)
    {
        try
        {
            var cash = DynamicPropertyHelper.GetDecimal(dokument, "SumaGotowka");
            var card = DynamicPropertyHelper.GetDecimal(dokument, "SumaKarta");
            var transfer = DynamicPropertyHelper.GetDecimal(dokument, "SumaPrzelew");
            var prepayment = DynamicPropertyHelper.GetDecimal(dokument, "SumaPrzedplata");
            var quickPayment = DynamicPropertyHelper.GetDecimal(dokument, "SumaPlPrzypiszona");
            var ownVoucher = DynamicPropertyHelper.GetDecimal(dokument, "SumaKartaWlasna");
            var externalVoucher = DynamicPropertyHelper.GetDecimal(dokument, "SumaKartaObca");
            var other = DynamicPropertyHelper.GetDecimal(dokument, "SumaInna");

            // Only return if there's actual payment data
            if (cash == 0 && card == 0 && transfer == 0 && prepayment == 0 &&
                quickPayment == 0 && ownVoucher == 0 && externalVoucher == 0 && other == 0)
            {
                return null;
            }

            return new PaymentBreakdownDto
            {
                Cash = cash,
                Card = card,
                BankTransfer = transfer,
                Prepayment = prepayment,
                QuickPayment = quickPayment,
                OwnVoucher = ownVoucher,
                ExternalVoucher = externalVoucher,
                Other = other
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// <c>ksefStatus.ksefNumber</c> of the document detail (<see cref="DocumentKsefNumber"/>). A failed read is logged and
    /// leaves it null: the document is still answered.
    /// </summary>
    private void FillKsefNumber(DocumentDto dto)
    {
        try
        {
            DocumentKsefNumber.Fill(dto, DocumentKsefNumber.Read(_sferaService.GetSfera(), dto.Id));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error reading the KSeF number of document {Id}", dto.Id);
        }
    }

    private static AddressDto? MapDeliveryAddress(dynamic dokument)
    {
        try
        {
            var adresDostawy = DynamicPropertyHelper.GetProperty(dokument, "AdresDostawy");
            if (adresDostawy == null)
            {
                // Try alternative property names
                var ulica = DynamicPropertyHelper.GetString(dokument, "AdresDostawyUlica");
                var miasto = DynamicPropertyHelper.GetString(dokument, "AdresDostawyMiejscowosc");

                if (string.IsNullOrEmpty(ulica) && string.IsNullOrEmpty(miasto))
                {
                    return null;
                }

                return new AddressDto
                {
                    Street = ulica,
                    City = miasto,
                    PostalCode = DynamicPropertyHelper.GetString(dokument, "AdresDostawyKodPocztowy"),
                    Country = DynamicPropertyHelper.GetString(dokument, "AdresDostawyKraj")
                };
            }

            return new AddressDto
            {
                Street = DynamicPropertyHelper.GetString(adresDostawy, "Ulica"),
                Building = DynamicPropertyHelper.GetString(adresDostawy, "NrBudynku"),
                Apartment = DynamicPropertyHelper.GetString(adresDostawy, "NrLokalu"),
                City = DynamicPropertyHelper.GetString(adresDostawy, "Miejscowosc"),
                PostalCode = DynamicPropertyHelper.GetString(adresDostawy, "KodPocztowy"),
                Country = DynamicPropertyHelper.GetString(adresDostawy, "Kraj"),
                CountryCode = DynamicPropertyHelper.GetString(adresDostawy, "KodKraju")
            };
        }
        catch
        {
            return null;
        }
    }

    private static DocumentDto MapSalesDocumentToDto(dynamic dokument)
    {
        try
        {
            var totalGross = GetHeaderTotalGross(dokument);
            var amountToPay = DynamicPropertyHelper.GetDecimal(dokument, "KwotaDoZaplaty");

            // MiejsceWprowadzenia: the head office or branch the document belongs to (DocumentBranch).
            var branch = DocumentBranch.Read((object)dokument);

            var dto = new DocumentDto
            {
                Id = DynamicPropertyHelper.GetId(dokument),
                Symbol = DynamicPropertyHelper.GetString(dokument, "Symbol") ?? "",
                Number = DynamicPropertyHelper.GetString(dokument, "NumerWewnetrzny", "Numer") ?? "",
                FullNumber = DynamicPropertyHelper.GetString(dokument, "NumerWewnetrzny", "PelnaSygnatura"),
                NumberExtension = DocumentNumberExtension.Read((object)dokument),
                BranchId = branch.Id,
                BranchSymbol = branch.Symbol,
                Title = DynamicPropertyHelper.GetString(dokument, "Tytul"),
                Type = DocumentType.SalesInvoice,
                StatusId = DynamicPropertyHelper.GetNullableInt(dokument, "StatusDokumentuId") ??
                           DynamicPropertyHelper.GetNullableInt(dokument, "StatusDokumentu", "Id"),
                Status = DynamicPropertyHelper.GetString(dokument, "StatusDokumentu", "Nazwa"),
                StatusSymbol = DynamicPropertyHelper.GetString(dokument, "StatusDokumentu", "Symbol"),
                IssueDate = GetDocumentIssueDate(dokument),
                SaleDate = GetDocumentSaleDate(dokument),
                DueDate = GetDocumentDueDate(dokument),
                CustomerId = DynamicPropertyHelper.GetNullableInt(dokument, "Podmiot", "Id"),
                CustomerName = DynamicPropertyHelper.GetString(dokument, "Podmiot", "NazwaSkrocona"),
                CustomerNIP = DynamicPropertyHelper.GetString(dokument, "Podmiot", "NIP"),
                WarehouseId = DynamicPropertyHelper.GetNullableInt(dokument, "Magazyn", "Id"),
                WarehouseSymbol = DynamicPropertyHelper.GetString(dokument, "Magazyn", "Symbol"),
                TotalNet = GetHeaderTotalNet(dokument),
                TotalVat = GetHeaderTotalVat(dokument),
                TotalGross = totalGross,
                AmountToPay = amountToPay,
                PaidAmount = totalGross - amountToPay > 0 ? totalGross - amountToPay : null,
                Currency = DynamicPropertyHelper.GetString(dokument, "Waluta", "Symbol") ?? "PLN",
                PaymentMethod = DynamicPropertyHelper.GetString(dokument, "FormaPlatnosci", "Nazwa"),
                SplitPayment = DynamicPropertyHelper.GetNullableBool(dokument, "MechanizmPodzielonejPlatnosci"),
                Notes = DynamicPropertyHelper.GetString(dokument, "Uwagi"),
                CreatedAt = DynamicPropertyHelper.GetDateTime(dokument, "DataUtworzenia"),
                PaymentBreakdown = MapPaymentBreakdown(dokument),
                Items = new List<DocumentItemDto>()
            };

            var pozycje = DynamicPropertyHelper.GetProperty(dokument, "Pozycje");
            if (pozycje != null)
            {
                int lineNum = 1;
                foreach (dynamic poz in pozycje)
                {
                    dto.Items.Add(MapDocumentItemToDto(poz, lineNum++));
                }
            }

            ApplyPaymentInfo(dto, dokument);
            InvoiceForm.Fill(dto, (object)dokument);
            return dto;
        }
        catch
        {
            return new DocumentDto { Id = DynamicPropertyHelper.GetId(dokument) };
        }
    }

    private static DocumentDto MapPurchaseDocumentToDto(dynamic dokument)
    {
        try
        {
            var totalGross = GetHeaderTotalGross(dokument);
            var amountToPay = DynamicPropertyHelper.GetDecimal(dokument, "KwotaDoZaplaty");

            // MiejsceWprowadzenia: the head office or branch the document belongs to (DocumentBranch).
            var branch = DocumentBranch.Read((object)dokument);

            var dto = new DocumentDto
            {
                Id = DynamicPropertyHelper.GetId(dokument),
                Symbol = DynamicPropertyHelper.GetString(dokument, "Symbol") ?? "",
                Number = DynamicPropertyHelper.GetString(dokument, "NumerWewnetrzny", "Numer") ?? "",
                FullNumber = DynamicPropertyHelper.GetString(dokument, "NumerWewnetrzny", "PelnaSygnatura"),
                NumberExtension = DocumentNumberExtension.Read((object)dokument),
                BranchId = branch.Id,
                BranchSymbol = branch.Symbol,
                ExternalNumber = DynamicPropertyHelper.GetString(dokument, "NumerZewnetrzny"),
                Title = DynamicPropertyHelper.GetString(dokument, "Tytul"),
                Type = DocumentType.PurchaseInvoice,
                StatusId = DynamicPropertyHelper.GetNullableInt(dokument, "StatusDokumentuId") ??
                           DynamicPropertyHelper.GetNullableInt(dokument, "StatusDokumentu", "Id"),
                Status = DynamicPropertyHelper.GetString(dokument, "StatusDokumentu", "Nazwa"),
                StatusSymbol = DynamicPropertyHelper.GetString(dokument, "StatusDokumentu", "Symbol"),
                IssueDate = GetDocumentIssueDate(dokument),
                ReceiptDate = DynamicPropertyHelper.GetDateTime(dokument, "DataPrzyjecia"),
                DueDate = GetDocumentDueDate(dokument),
                CustomerId = DynamicPropertyHelper.GetNullableInt(dokument, "Podmiot", "Id"),
                CustomerName = DynamicPropertyHelper.GetString(dokument, "Podmiot", "NazwaSkrocona"),
                CustomerNIP = DynamicPropertyHelper.GetString(dokument, "Podmiot", "NIP"),
                WarehouseId = DynamicPropertyHelper.GetNullableInt(dokument, "Magazyn", "Id"),
                WarehouseSymbol = DynamicPropertyHelper.GetString(dokument, "Magazyn", "Symbol"),
                TotalNet = GetHeaderTotalNet(dokument),
                TotalVat = GetHeaderTotalVat(dokument),
                TotalGross = totalGross,
                AmountToPay = amountToPay,
                PaidAmount = totalGross - amountToPay > 0 ? totalGross - amountToPay : null,
                Currency = DynamicPropertyHelper.GetString(dokument, "Waluta", "Symbol") ?? "PLN",
                PaymentMethod = DynamicPropertyHelper.GetString(dokument, "FormaPlatnosci", "Nazwa"),
                SplitPayment = DynamicPropertyHelper.GetNullableBool(dokument, "MechanizmPodzielonejPlatnosci"),
                SubjectToIntrastat = DynamicPropertyHelper.GetNullableBool(dokument, "PodlegaDeklaracjiIntrastat"),
                Notes = DynamicPropertyHelper.GetString(dokument, "Uwagi"),
                CreatedAt = DynamicPropertyHelper.GetDateTime(dokument, "DataUtworzenia"),
                Items = new List<DocumentItemDto>()
            };

            var pozycje = DynamicPropertyHelper.GetProperty(dokument, "Pozycje");
            if (pozycje != null)
            {
                int lineNum = 1;
                foreach (dynamic poz in pozycje)
                {
                    dto.Items.Add(MapDocumentItemToDto(poz, lineNum++));
                }
            }

            ApplyPaymentInfo(dto, dokument);
            return dto;
        }
        catch
        {
            return new DocumentDto { Id = DynamicPropertyHelper.GetId(dokument) };
        }
    }

    private static DocumentDto MapOrderToDto(dynamic dokument)
    {
        try
        {
            var totalGross = GetHeaderTotalGross(dokument);
            var amountToPay = DynamicPropertyHelper.GetDecimal(dokument, "KwotaDoZaplaty");

            // MiejsceWprowadzenia: the head office or branch the document belongs to (DocumentBranch).
            var branch = DocumentBranch.Read((object)dokument);

            var dto = new DocumentDto
            {
                Id = DynamicPropertyHelper.GetId(dokument),
                Symbol = DynamicPropertyHelper.GetString(dokument, "Symbol") ?? "",
                Number = DynamicPropertyHelper.GetString(dokument, "NumerWewnetrzny", "Numer") ?? "",
                FullNumber = DynamicPropertyHelper.GetString(dokument, "NumerWewnetrzny", "PelnaSygnatura"),
                NumberExtension = DocumentNumberExtension.Read((object)dokument),
                BranchId = branch.Id,
                BranchSymbol = branch.Symbol,
                ExternalNumber = DynamicPropertyHelper.GetString(dokument, "NumerZewnetrzny"),
                ReferenceNumber = DynamicPropertyHelper.GetString(dokument, "NumerReferencyjny"),
                Title = DynamicPropertyHelper.GetString(dokument, "Tytul"),
                Type = DocumentType.CustomerOrder,
                StatusId = DynamicPropertyHelper.GetNullableInt(dokument, "StatusDokumentuId") ??
                           DynamicPropertyHelper.GetNullableInt(dokument, "StatusDokumentu", "Id"),
                Status = DynamicPropertyHelper.GetString(dokument, "StatusDokumentu", "Nazwa"),
                StatusSymbol = DynamicPropertyHelper.GetString(dokument, "StatusDokumentu", "Symbol"),
                IssueDate = GetDocumentIssueDate(dokument),
                Deadline = DynamicPropertyHelper.GetDateTime(dokument, "TerminRealizacji"),
                DeliveryDate = DynamicPropertyHelper.GetDateTime(dokument, "DataDostawy"),
                CustomerId = DynamicPropertyHelper.GetNullableInt(dokument, "Podmiot", "Id"),
                CustomerName = DynamicPropertyHelper.GetString(dokument, "Podmiot", "NazwaSkrocona"),
                CustomerNIP = DynamicPropertyHelper.GetString(dokument, "Podmiot", "NIP"),
                RecipientId = DynamicPropertyHelper.GetNullableInt(dokument, "Odbiorca", "Id"),
                RecipientName = DynamicPropertyHelper.GetString(dokument, "Odbiorca", "NazwaSkrocona"),
                WarehouseId = DynamicPropertyHelper.GetNullableInt(dokument, "Magazyn", "Id"),
                WarehouseSymbol = DynamicPropertyHelper.GetString(dokument, "Magazyn", "Symbol"),
                TotalNet = GetHeaderTotalNet(dokument),
                TotalVat = GetHeaderTotalVat(dokument),
                TotalGross = totalGross,
                AmountToPay = amountToPay,
                Currency = DynamicPropertyHelper.GetString(dokument, "Waluta", "Symbol") ?? "PLN",
                PaymentMethod = DynamicPropertyHelper.GetString(dokument, "FormaPlatnosci", "Nazwa"),
                DeliveryAddress = MapDeliveryAddress(dokument),
                Notes = DynamicPropertyHelper.GetString(dokument, "Uwagi"),
                CreatedAt = DynamicPropertyHelper.GetDateTime(dokument, "DataUtworzenia"),
                IsConfirmed = DynamicPropertyHelper.GetNullableBool(dokument, "Potwierdzony"),
                Items = new List<DocumentItemDto>()
            };

            var pozycje = DynamicPropertyHelper.GetProperty(dokument, "Pozycje");
            if (pozycje != null)
            {
                int lineNum = 1;
                foreach (dynamic poz in pozycje)
                {
                    dto.Items.Add(MapDocumentItemToDto(poz, lineNum++));
                }
            }

            ApplyPaymentInfo(dto, dokument);
            return dto;
        }
        catch
        {
            return new DocumentDto { Id = DynamicPropertyHelper.GetId(dokument) };
        }
    }

    private static DocumentItemDto MapDocumentItemToDto(dynamic poz, int lineNum)
    {
        // Get the effective data object (.Dane if available, otherwise the object itself)
        var dane = DynamicPropertyHelper.GetDane(poz);

        var dto = new DocumentItemDto
        {
            Id = DynamicPropertyHelper.GetId(poz),
            LineNumber = lineNum,

            // AsortymentAktualny = base product (type Asortyment, matches Products API)
            // AsortymentWybrany = historical snapshot (type AsortymentHistoria, different ID!)
            ProductId = DynamicPropertyHelper.GetNullableInt(dane, "AsortymentAktualny", "Id") ??
                        DynamicPropertyHelper.GetNullableInt(poz, "AsortymentAktualny", "Id"),
            ProductSymbol = DynamicPropertyHelper.GetString(dane, "AsortymentAktualny", "Symbol")
                         ?? DynamicPropertyHelper.GetString(dane, "AsortymentWybrany", "Symbol"),
            ProductName = DynamicPropertyHelper.GetString(dane, "AsortymentAktualny", "Nazwa")
                       ?? DynamicPropertyHelper.GetString(dane, "AsortymentWybrany", "Nazwa"),

            // Item details
            Name = DynamicPropertyHelper.GetString(dane, "Nazwa")
                ?? DynamicPropertyHelper.GetString(poz, "Nazwa") ?? "",
            Description = DynamicPropertyHelper.GetString(dane, "Opis")
                       ?? DynamicPropertyHelper.GetString(poz, "Opis"),

            // Quantity and unit
            Quantity = DynamicPropertyHelper.GetDecimalFirstOf(dane, "Ilosc", "IloscJednostek"),
            // SDK: PozycjaDokumentu.JednostkaMiaryAs (JednostkaMiaryAsortymentu) -> JednostkaMiary (dictionary unit)
            Unit = DynamicPropertyHelper.GetLineUnitSymbol(poz) ?? "szt.",
            UnitSymbol = DynamicPropertyHelper.GetLineUnitSymbol(poz),
            UnitName = DynamicPropertyHelper.GetString(DynamicPropertyHelper.GetProperty(dane, "JednostkaMiaryAs"), "JednostkaMiary", "Nazwa"),
            UnitId = DynamicPropertyHelper.GetNullableInt(dane, "JednostkaMiaryAsId"),
            QuantityInBaseUnit = DynamicPropertyHelper.GetNullableDecimal(dane, "IloscWJednostceBazowej"),
            BaseUnit = DynamicPropertyHelper.GetProductBaseUnitSymbol(DynamicPropertyHelper.GetProperty(dane, "AsortymentAktualny")),

            // Prices - Cena sub-object has NettoPoRabacie/BruttoPoRabacie
            PriceNet = DynamicPropertyHelper.GetDecimal(DynamicPropertyHelper.GetProperty(dane, "Cena"), "NettoPoRabacie") > 0
                     ? DynamicPropertyHelper.GetDecimal(DynamicPropertyHelper.GetProperty(dane, "Cena"), "NettoPoRabacie")
                     : DynamicPropertyHelper.GetDecimalFirstOf(dane, "CenaNetto", "CenaJednostkowaNetto", "Cena"),
            PriceGross = DynamicPropertyHelper.GetDecimal(DynamicPropertyHelper.GetProperty(dane, "Cena"), "BruttoPoRabacie") > 0
                       ? DynamicPropertyHelper.GetDecimal(DynamicPropertyHelper.GetProperty(dane, "Cena"), "BruttoPoRabacie")
                       : DynamicPropertyHelper.GetDecimalFirstOf(dane, "CenaBrutto", "CenaJednostkowaBrutto"),
            OriginalPriceNet = DynamicPropertyHelper.GetNullableDecimal(DynamicPropertyHelper.GetProperty(dane, "Cena"), "NettoPrzedRabatem")
                            ?? DynamicPropertyHelper.GetNullableDecimal(dane, "CenaNettoOryginalna"),

            // Discount
            // SDK: discount lives in the Cena sub-object (Cena.RabatProcent / Cena.RabatWartosc)
            DiscountPercent = DynamicPropertyHelper.GetNullableDecimal(DynamicPropertyHelper.GetProperty(dane, "Cena"), "RabatProcent")
                           ?? DynamicPropertyHelper.GetNullableDecimal(dane, "RabatProcent"),
            DiscountValue = DynamicPropertyHelper.GetNullableDecimal(DynamicPropertyHelper.GetProperty(dane, "Cena"), "RabatWartosc")
                         ?? DynamicPropertyHelper.GetNullableDecimal(dane, "RabatWartosc"),

            // VAT
            VatRate = DynamicPropertyHelper.GetString(dane, "StawkaVat", "Symbol")
                   ?? DynamicPropertyHelper.GetString(poz, "StawkaVat", "Symbol") ?? "23%",
            VatRateId = DynamicPropertyHelper.GetNullableInt(dane, "StawkaVat", "Id")
                     ?? DynamicPropertyHelper.GetNullableInt(poz, "StawkaVat", "Id"),
            VatPercent = DynamicPropertyHelper.GetNullableDecimal(dane, "StawkaVat", "Wartosc")
                      ?? DynamicPropertyHelper.GetNullableDecimal(dane, "StawkaVatProcent"),

            // Values - Wartosc sub-object has NettoPoRabacie/BruttoPoRabacie/VatPoRabacie
            ValueNet = DynamicPropertyHelper.GetDecimal(DynamicPropertyHelper.GetProperty(dane, "Wartosc"), "NettoPoRabacie") > 0
                     ? DynamicPropertyHelper.GetDecimal(DynamicPropertyHelper.GetProperty(dane, "Wartosc"), "NettoPoRabacie")
                     : DynamicPropertyHelper.GetDecimalFirstOf(dane, "WartoscNetto", "Wartosc"),
            ValueVat = DynamicPropertyHelper.GetDecimal(DynamicPropertyHelper.GetProperty(dane, "Wartosc"), "VatPoRabacie") > 0
                     ? DynamicPropertyHelper.GetDecimal(DynamicPropertyHelper.GetProperty(dane, "Wartosc"), "VatPoRabacie")
                     : DynamicPropertyHelper.GetDecimalFirstOf(dane, "WartoscVat"),
            ValueGross = DynamicPropertyHelper.GetDecimal(DynamicPropertyHelper.GetProperty(dane, "Wartosc"), "BruttoPoRabacie") > 0
                       ? DynamicPropertyHelper.GetDecimal(DynamicPropertyHelper.GetProperty(dane, "Wartosc"), "BruttoPoRabacie")
                       : DynamicPropertyHelper.GetDecimalFirstOf(dane, "WartoscBrutto"),

            // Cost and margin
            Cost = DynamicPropertyHelper.GetNullableDecimal(dane, "KosztEwidencyjny")
                ?? DynamicPropertyHelper.GetNullableDecimal(poz, "KosztEwidencyjny"),
            CostValue = DynamicPropertyHelper.GetNullableDecimal(dane, "KosztMagazynowy")
                     ?? DynamicPropertyHelper.GetNullableDecimal(poz, "KosztMagazynowy"),
            Margin = DynamicPropertyHelper.GetNullableDecimal(dane, "Marza"),
            MarginPercent = DynamicPropertyHelper.GetNullableDecimal(dane, "MarzaProcent")
        };

        // Fallback: if PriceNet is still 0, try to calculate from ValueNet / Quantity
        if (dto.PriceNet == 0 && dto.ValueNet != 0 && dto.Quantity != 0)
        {
            dto.PriceNet = dto.ValueNet / dto.Quantity;
        }
        if (dto.PriceGross == 0 && dto.ValueGross != 0 && dto.Quantity != 0)
        {
            dto.PriceGross = dto.ValueGross / dto.Quantity;
        }

        // Calculate discount if not available
        if (dto.DiscountPercent == null && dto.DiscountValue == null && dto.OriginalPriceNet.HasValue)
        {
            dto.DiscountValue = dto.OriginalPriceNet.Value - dto.PriceNet;
            if (dto.OriginalPriceNet.Value != 0)
            {
                dto.DiscountPercent = (dto.DiscountValue / dto.OriginalPriceNet.Value) * 100;
            }
        }

        return dto;
    }

    #region Header helpers (property names verified against SDK 61.1.0.9431 metadata)

    // Dokument.Wartosc is a sub-object (Wartosc: NettoPoRabacie/BruttoPoRabacie/VatPoRabacie); flat WartoscNetto/WartoscBrutto/WartoscVat
    // do NOT exist on Dokument - kept only as last-resort fallbacks for exotic document classes.
    private static decimal GetHeaderTotalNet(dynamic dokument)
    {
        var wartosc = DynamicPropertyHelper.GetProperty(dokument, "Wartosc");
        if (wartosc != null)
        {
            decimal? v = DynamicPropertyHelper.GetNullableDecimal(wartosc, "NettoPoRabacie");
            if (v.HasValue) return v.Value;
        }
        return DynamicPropertyHelper.GetDecimal(dokument, "WartoscNetto");
    }

    private static decimal GetHeaderTotalVat(dynamic dokument)
    {
        var wartosc = DynamicPropertyHelper.GetProperty(dokument, "Wartosc");
        if (wartosc != null)
        {
            decimal? v = DynamicPropertyHelper.GetNullableDecimal(wartosc, "VatPoRabacie");
            if (v.HasValue) return v.Value;
        }
        return DynamicPropertyHelper.GetDecimal(dokument, "WartoscVat");
    }

    private static decimal GetHeaderTotalGross(dynamic dokument)
    {
        var wartosc = DynamicPropertyHelper.GetProperty(dokument, "Wartosc");
        if (wartosc != null)
        {
            decimal? v = DynamicPropertyHelper.GetNullableDecimal(wartosc, "BruttoPoRabacie");
            if (v.HasValue) return v.Value;
        }
        return DynamicPropertyHelper.GetDecimal(dokument, "WartoscBrutto");
    }

    // Dates: Dokument.DataWydaniaWystawienia = issue / goods-issue date shown as "Data wystawienia" in Subiekt,
    // Dokument.DataWprowadzenia = entry date, DokumentHandlowy.DataSprzedazy = sale date (FS/FZ/PA only).
    private static DateTime? GetDocumentIssueDate(dynamic dokument) =>
        DynamicPropertyHelper.GetDateTime(dokument, "DataWydaniaWystawienia")
        ?? DynamicPropertyHelper.GetDateTime(dokument, "DataWprowadzenia")
        ?? DynamicPropertyHelper.GetDateTime(dokument, "DataWystawienia");

    private static DateTime? GetDocumentSaleDate(dynamic dokument) =>
        DynamicPropertyHelper.GetDateTime(dokument, "DataSprzedazy")
        ?? DynamicPropertyHelper.GetDateTime(dokument, "DataMagazynowa")
        ?? DynamicPropertyHelper.GetDateTime(dokument, "DataWydaniaWystawienia");

    /// <summary>
    /// Due date of a document: the latest term among its payments (PlatnosciDokumentow[].Termin),
    /// else the settlement term (Rozrachunek.TerminPlatnosci). There is no TerminPlatnosci on Dokument itself.
    /// </summary>
    private static DateTime? GetDocumentDueDate(dynamic dokument)
    {
        DateTime? result = null;
        try
        {
            var platnosci = DynamicPropertyHelper.GetProperty(dokument, "PlatnosciDokumentow");
            if (platnosci != null)
            {
                foreach (var platnosc in platnosci)
                {
                    DateTime? termin = DynamicPropertyHelper.GetDateTime(platnosc, "Termin");
                    if (termin.HasValue && (!result.HasValue || termin.Value > result.Value)) result = termin;
                }
            }
        }
        catch { /* payments not loaded */ }

        if (!result.HasValue)
        {
            var rozrachunek = DynamicPropertyHelper.GetProperty(dokument, "Rozrachunek");
            if (rozrachunek != null) result = DynamicPropertyHelper.GetDateTime(rozrachunek, "TerminPlatnosci");
        }
        return result ?? DynamicPropertyHelper.GetDateTime(dokument, "TerminPlatnosci");
    }

    /// <summary>Term in days of the (first) deferred payment on the document (PlatnoscDokumentu.TerminDni).</summary>
    private static int? GetDocumentDueDays(dynamic dokument)
    {
        try
        {
            var platnosci = DynamicPropertyHelper.GetProperty(dokument, "PlatnosciDokumentow");
            if (platnosci == null) return null;
            int? fallback = null;
            foreach (var platnosc in platnosci)
            {
                int? dni = DynamicPropertyHelper.GetNullableInt(platnosc, "TerminDni");
                if (!dni.HasValue) continue;
                if (DynamicPropertyHelper.GetNullableInt(platnosc, "RodzajPlatnosci") == 3) return dni; // Odroczona
                fallback ??= dni;
            }
            return fallback;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Remaining amount of the document's settlement (Rozrachunek.KwotaPozostala) or null when there is no settlement.</summary>
    private static decimal? GetSettlementRemainingAmount(dynamic dokument)
    {
        var rozrachunek = DynamicPropertyHelper.GetProperty(dokument, "Rozrachunek");
        if (rozrachunek == null) return null;
        return DynamicPropertyHelper.GetNullableDecimal(rozrachunek, "KwotaPozostala");
    }

    private static DocumentSettlementDto? MapDocumentSettlement(dynamic dokument)
    {
        var rozrachunek = DynamicPropertyHelper.GetProperty(dokument, "Rozrachunek");
        if (rozrachunek == null) return null;
        try
        {
            decimal amount = DynamicPropertyHelper.GetDecimal(rozrachunek, "Kwota");
            decimal remaining = DynamicPropertyHelper.GetDecimal(rozrachunek, "KwotaPozostala");
            DateTime? dueDate = DynamicPropertyHelper.GetDateTime(rozrachunek, "TerminPlatnosci");
            int daysOverdue = dueDate.HasValue && dueDate.Value.Date < DateTime.Today && remaining > 0
                ? (int)(DateTime.Today - dueDate.Value.Date).TotalDays
                : 0;
            int typ = DynamicPropertyHelper.GetInt(rozrachunek, "Typ");
            return new DocumentSettlementDto
            {
                Id = DynamicPropertyHelper.GetId(rozrachunek),
                Type = typ == 1 ? "Receivable" : typ == 2 ? "Payable" : null,
                Amount = amount,
                RemainingAmount = remaining,
                UnsettledAmount = DynamicPropertyHelper.GetDecimal(rozrachunek, "KwotaNierozliczona"),
                SettledAmount = amount - remaining,
                Currency = DynamicPropertyHelper.GetString(rozrachunek, "Waluta", "Symbol"),
                DueDate = dueDate,
                LastSettlementDate = DynamicPropertyHelper.GetDateTime(rozrachunek, "DataOstatniegoRozliczenia"),
                IsSettled = remaining <= 0,
                IsOverdue = daysOverdue > 0,
                DaysOverdue = daysOverdue
            };
        }
        catch
        {
            return null;
        }
    }

    private static List<DocumentPaymentDto> MapDocumentPayments(dynamic dokument)
    {
        var result = new List<DocumentPaymentDto>();
        try
        {
            var platnosci = DynamicPropertyHelper.GetProperty(dokument, "PlatnosciDokumentow");
            if (platnosci == null) return result;
            foreach (var platnosc in platnosci)
            {
                int? rodzaj = DynamicPropertyHelper.GetNullableInt(platnosc, "RodzajPlatnosci");
                int? zaplata = DynamicPropertyHelper.GetNullableInt(platnosc, "RodzajZaplaty");
                result.Add(new DocumentPaymentDto
                {
                    Id = DynamicPropertyHelper.GetId(platnosc),
                    Kind = rodzaj switch { 1 => "Prepayment", 2 => "Immediate", 3 => "Deferred", _ => null },
                    PaymentMethod = DynamicPropertyHelper.GetString(platnosc, "FormaPlatnosci", "Nazwa"),
                    PaymentMethodId = DynamicPropertyHelper.GetNullableInt(platnosc, "FormaPlatnosci", "Id"),
                    Amount = DynamicPropertyHelper.GetDecimal(platnosc, "KwotaDokumentu"),
                    AmountInPaymentCurrency = DynamicPropertyHelper.GetNullableDecimal(platnosc, "KwotaPlatnosci"),
                    Percent = DynamicPropertyHelper.GetNullableDecimal(platnosc, "Procent"),
                    DueDate = DynamicPropertyHelper.GetDateTime(platnosc, "Termin"),
                    DueDays = DynamicPropertyHelper.GetNullableInt(platnosc, "TerminDni"),
                    Date = DynamicPropertyHelper.GetDateTime(platnosc, "Data"),
                    SettlementKind = zaplata switch { 0 => "Cash", 1 => "Transfer", _ => null }
                });
            }
        }
        catch { /* payments not loaded */ }
        return result.OrderBy(p => p.DueDate ?? DateTime.MinValue).ToList();
    }

    /// <summary>
    /// A created sales invoice or receipt with its payments and settlement read back in SQL after the save
    /// (<see cref="RequestedPayment.ReadBack"/>) in place of the in-memory ones, and the payment state derived from them as
    /// <see cref="ApplyPaymentInfo"/> does. A failed read keeps the in-memory mapping and is logged.
    /// </summary>
    private DocumentDto WithSavedPayments(DocumentDto dto, int documentId, string tag)
    {
        try
        {
            var (payments, settlement) = RequestedPayment.ReadBack(_sferaService.GetSfera(), documentId);
            dto.Payments = payments;
            dto.Settlement = settlement;

            DateTime? dueDate = payments.Where(p => p.DueDate.HasValue).Select(p => p.DueDate).Max() ?? settlement?.DueDate;
            dto.DueDate = dueDate;
            dto.PaymentDate = dueDate;
            dto.PaymentDays = payments.FirstOrDefault(p => p.Kind == "Deferred" && p.DueDays.HasValue)?.DueDays
                              ?? payments.FirstOrDefault(p => p.DueDays.HasValue)?.DueDays;
            if (settlement != null)
            {
                dto.RemainingAmount = settlement.RemainingAmount > 0 ? settlement.RemainingAmount : null;
                dto.PaidAmount = dto.TotalGross - settlement.RemainingAmount > 0 ? dto.TotalGross - settlement.RemainingAmount : null;
                dto.IsPaid = settlement.IsSettled;
                dto.IsOverdue = settlement.IsOverdue;
            }
            else
            {
                dto.IsPaid = dto.AmountToPay <= 0;
                dto.IsOverdue = dueDate.HasValue && dueDate.Value.Date < DateTime.Today && dto.AmountToPay > 0;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "[{Tag}] Reading the saved payments of document {Id} failed; the response shows them as held in memory",
                tag, documentId);
        }

        return dto;
    }

    /// <summary>
    /// Fills the payment-state part of a DocumentDto from the document's payments and settlement.
    /// </summary>
    private static void ApplyPaymentInfo(DocumentDto dto, dynamic dokument)
    {
        try
        {
            dto.Payments = MapDocumentPayments(dokument);
            dto.Settlement = MapDocumentSettlement(dokument);

            DateTime? dueDate = dto.DueDate ?? dto.Payments.Where(p => p.DueDate.HasValue).Select(p => p.DueDate).Max() ?? dto.Settlement?.DueDate;
            dto.DueDate ??= dueDate;
            dto.PaymentDate ??= dueDate;
            dto.PaymentDays ??= dto.Payments.FirstOrDefault(p => p.Kind == "Deferred" && p.DueDays.HasValue)?.DueDays
                              ?? dto.Payments.FirstOrDefault(p => p.DueDays.HasValue)?.DueDays;

            if (dto.Settlement != null)
            {
                dto.RemainingAmount = dto.Settlement.RemainingAmount > 0 ? dto.Settlement.RemainingAmount : null;
                dto.PaidAmount = dto.TotalGross - dto.Settlement.RemainingAmount > 0 ? dto.TotalGross - dto.Settlement.RemainingAmount : null;
                dto.IsPaid = dto.Settlement.IsSettled;
                dto.IsOverdue = dto.Settlement.IsOverdue;
            }
            else
            {
                dto.IsPaid = dto.AmountToPay <= 0;
                dto.IsOverdue = dueDate.HasValue && dueDate.Value.Date < DateTime.Today && dto.AmountToPay > 0;
            }
        }
        catch
        {
            // payment info is best-effort; never break the main mapping
        }
    }

    #endregion

    private List<string> GetBusinessObjectErrors(dynamic obiekt)
    {
        // Typed first: the entity errors are explicit interface members (ITypedDataErrorInfo), which the late-bound read
        // below cannot see, so it returned no errors for a refused save.
        if ((object?)obiekt is InsERT.Mox.ObiektyBiznesowe.IObiektBiznesowy businessObject)
        {
            var typed = SdkErrors.Of(businessObject);
            if (typed.Count > 0) return typed;
        }

        var errors = new List<string>();
        try
        {
            var invalidData = DynamicPropertyHelper.GetProperty(obiekt, "InvalidData");
            if (invalidData == null) return errors;

            foreach (var encjaZBledami in invalidData)
            {
                // Get the type name for better error messages
                string typeName = "(unknown)";
                try
                {
                    typeName = ((object)encjaZBledami).GetType().Name;
                }
                catch { }

                // Extract entity-level errors (Errors property)
                var entityErrors = DynamicPropertyHelper.GetProperty(encjaZBledami, "Errors");
                if (entityErrors != null)
                {
                    foreach (var blad in entityErrors)
                    {
                        string errorMsg = blad?.ToString() ?? "Unknown error";
                        errors.Add($"{typeName}: {errorMsg}");
                    }
                }

                // Extract field-level errors (MemberErrors property)
                // MemberErrors is IEnumerable<IGrouping<string, string>> where Key = error message, Value = field names
                var memberErrors = DynamicPropertyHelper.GetProperty(encjaZBledami, "MemberErrors");
                if (memberErrors != null)
                {
                    try
                    {
                        // MemberErrors is a collection of IGrouping where Key is the error message
                        foreach (var errorGroup in memberErrors)
                        {
                            try
                            {
                                // Get the error message (Key of the grouping)
                                string? errorMessage = null;
                                var keyProp = ((object)errorGroup).GetType().GetProperty("Key");
                                if (keyProp != null)
                                {
                                    errorMessage = keyProp.GetValue(errorGroup)?.ToString();
                                }

                                // Get the field names (items in the grouping)
                                List<string> fieldNames = new();
                                foreach (var fieldName in errorGroup)
                                {
                                    if (fieldName != null)
                                    {
                                        fieldNames.Add(fieldName.ToString() ?? "");
                                    }
                                }

                                if (!string.IsNullOrEmpty(errorMessage))
                                {
                                    string fieldsStr = fieldNames.Any() 
                                        ? $" on fields: {string.Join(", ", fieldNames.Select(f => $"{typeName}.{f}"))}"
                                        : "";
                                    errors.Add($"{errorMessage}{fieldsStr}");
                                }
                            }
                            catch (Exception groupEx)
                            {
                                // Fallback if we can't parse the grouping
                                errors.Add($"{typeName}: {errorGroup?.ToString() ?? "Unknown field error"}");
                            }
                        }
                    }
                    catch (Exception memberEx)
                    {
                        errors.Add($"{typeName}: Could not parse MemberErrors - {ServerError.Logged(_logger, memberEx, "Reading MemberErrors")}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            errors.Add($"Could not retrieve error details: {ServerError.Logged(_logger, ex, "Reading the errors of the business object")}");
        }
        return errors;
    }

    #endregion

    #region Document Associations

    /// <summary>
    /// Associate a document with another document (creates a link between documents)
    /// Use this to link related documents like RW with PW, or invoices with orders.
    /// </summary>
    /// <param name="id">Source document ID</param>
    /// <param name="request">Association request with target document ID</param>
    /// <returns>Success status</returns>
    /// <summary>
    /// Recalculates a saved FS or PA from gross (Nexo <c>OperacjePrzeliczaniaPozycji.Brutto_ID</c>) with the gross price of
    /// every line; the single payment follows the new total. Number, dates, lines, quantities and stock stay.
    /// </summary>
    /// <remarks>
    /// A line may name its <c>vatRate</c> ("23", "8", "5", "0", "zw", "np"), set before its gross price: a document saved
    /// with the card's rate instead of the one it was issued with (FS 2024/06/54: 8% in ILUO, 23%/5% on 13 cards) keeps its
    /// gross and gets its net and VAT back. Each line reports <c>vatRateBefore</c> / <c>vatRateAfter</c>.
    ///
    /// Dry run unless <c>apply</c>: the changes are computed and discarded. Refused, nothing saved, when a line or quantity
    /// differs from the request, a VAT rate is unknown, Nexo does not keep the calculation from gross, several payments do not
    /// add up, or the totals differ from <c>expectedTotalNet</c> / <c>expectedTotalGross</c>.
    /// </remarks>
    [HttpPost("{id}/recalculate-from-gross")]
    [ProducesResponseType(typeof(ApiResponse<GrossRecalculationDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<GrossRecalculationDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<GrossRecalculationDto>), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<GrossRecalculationDto>>> RecalculateFromGross(int id, [FromBody] RecalculateFromGrossRequest request)
    {
        GrossRecalculationDto result;
        try
        {
            result = await _sferaService.ExecuteWithLockAsync(() =>
                SavedSalesDocuments.RecalculateFromGross(_sferaService.GetSfera(), id, request));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[recalculate-from-gross] {Id}: failed; the outcome is unknown if apply was set", id);
            return StatusCode(500, ApiResponse<GrossRecalculationDto>.Error(
                "Recalculation failed; with apply, read the document before retrying", ServerError.Details(HttpContext)));
        }

        if (result.NotFound)
        {
            return NotFound(ApiResponse<GrossRecalculationDto>.Error(result.Refusals.First(), result.Refusals));
        }

        if (result.Refusals.Count > 0 || (request.Apply && !result.Saved))
        {
            var reasons = result.Refusals.Concat(result.Errors).ToList();
            return BadRequest(new ApiResponse<GrossRecalculationDto>
            {
                Success = false,
                Data = result,
                Message = "Not recalculated; nothing saved",
                Errors = reasons,
            });
        }

        _logger.LogInformation("[recalculate-from-gross] {Id} {Number}: {Net}/{Gross} -> {NetAfter}/{GrossAfter}, saved {Saved}",
            id, result.FullNumber, result.Before?.TotalNet, result.Before?.TotalGross, result.After?.TotalNet, result.After?.TotalGross, result.Saved);
        return Ok(ApiResponse<GrossRecalculationDto>.Ok(result));
    }

    /// <summary>
    /// Replaces the payment of a saved FS, KFS, FZ or KFZ with one deferred payment (form and due date), for the full
    /// amount; removes the KP/KW or bank operation Nexo created for an immediate payment in the same save. With
    /// <c>paymentDate</c> (FS, FZ) an unpaid deferred payment becomes one immediate payment, for which Nexo creates the
    /// KP/KW or bank operation on that date (<see cref="DocumentImmediatePaymentRules"/>).
    /// </summary>
    /// <remarks>
    /// Typed (<see cref="DocumentPaymentTermsWriter"/>), in one <c>ExecuteWithLockAsync</c>: checks, the change and the
    /// one <c>Zapisz()</c>, then the read-back. Refused (400, nothing saved) for a document settled by anything but its
    /// own immediate payment (a BP or BW, a compensation, a KP of several documents), a receipt, a cancelled, fiscal,
    /// foreign-currency or several-instalment document, a sales invoice with a generated e-invoice or in KSeF, and whatever
    /// Nexo refuses (a locked period, a closed cash report). <c>expected</c> that does not match: 409. A document that already has the requested
    /// payment: 200 with <c>changed: false</c>. 404, one message for both: no such document, or one in a branch the API key
    /// was not granted; checked first, so nothing else is said of such a document. 500: <c>Zapisz()</c> threw (read the
    /// document before trying again), or the document was saved but does not hold the requested payment, or could not be
    /// read back (<c>notKept</c>).
    /// </remarks>
    [HttpPut("{id}/payment-terms")]
    [ProducesResponseType(typeof(ApiResponse<DocumentPaymentTermsDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<DocumentPaymentTermsDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<DocumentPaymentTermsDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<DocumentPaymentTermsDto>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<DocumentPaymentTermsDto>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<DocumentPaymentTermsDto>>> ChangePaymentTerms(
        int id, [FromBody] DocumentPaymentTermsRequest request)
    {
        var invalid = DocumentPaymentTermsRules.CheckRequest(request);
        if (invalid.Count > 0)
        {
            return BadRequest(ApiResponse<DocumentPaymentTermsDto>.Error("Invalid payment terms; nothing was saved", invalid));
        }

        var grantedBranches = RequestBranch.Granted(User);
        DocumentPaymentTermsWriter.Outcome outcome;
        try
        {
            outcome = await _sferaService.ExecuteWithLockAsync(() =>
                DocumentPaymentTermsWriter.Change(_sferaService.GetSfera(), id, request, grantedBranches, _logger));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[PaymentTerms] {Id}: failed", id);
            return StatusCode(500, ApiResponse<DocumentPaymentTermsDto>.Error(request.DryRun
                ? "Checking the payment terms failed; nothing was saved"
                : $"Changing the payment terms failed; read GET /api/documents/{id} before trying again"));
        }

        if (outcome is null)
        {
            return StatusCode(500, ApiResponse<DocumentPaymentTermsDto>.Error("Error changing the payment terms"));
        }

        var response = new ApiResponse<DocumentPaymentTermsDto>
        {
            Success = outcome.Status == DocumentPaymentTermsWriter.Status.Ok,
            Data = outcome.Result,
            Message = outcome.Message,
            Errors = outcome.Errors,
        };
        return outcome.Status switch
        {
            DocumentPaymentTermsWriter.Status.Ok => Ok(response),
            DocumentPaymentTermsWriter.Status.NotFound => NotFound(response),
            DocumentPaymentTermsWriter.Status.NotAsExpected => Conflict(response),
            DocumentPaymentTermsWriter.Status.SaveFailed or DocumentPaymentTermsWriter.Status.NotKept => StatusCode(500, response),
            _ => BadRequest(response),
        };
    }

    /// <summary>
    /// Corrects the issue, receipt, purchase and due dates of a saved purchase invoice (FZ). When the receipt date moves
    /// the invoice into another numbering period, Nexo renumbers it into that period's series (next number by its rules, or
    /// <c>number</c>).
    /// </summary>
    /// <remarks>
    /// Typed (<see cref="DocumentDatesWriter"/>), in one <c>ExecuteWithLockAsync</c>: SQL facts, checks, the change on the
    /// business object, Nexo's own validation (<c>MoznaZapisac</c>) and one <c>Zapisz()</c>, then the read-back.
    /// <c>expectedNumber</c> (the current number) is required to save. Refused (400, nothing saved): not an FZ, cancelled,
    /// not PLN, with a KSeF number or a sent KSeF status, with corrections, settled (fully or in part), with an immediate
    /// payment or a prepayment, booked or being booked, a date in Nexo's locked period, a receipt date before the issue
    /// date, a number Nexo would give outside the corrected period, a warehouse date Nexo would move on an invoice with its
    /// own stock document, a VAT flag Nexo would re-evaluate without <c>acceptVatFlagChanges</c>, Nexo's period lock that
    /// cannot be read, and whatever Nexo refuses. 409: <c>expectedNumber</c> does not match, or, when the change moves the
    /// issue or receipt year, another active purchase invoice of the supplier has the same supplier invoice number
    /// (<c>duplicateInvoices</c>, only the key's branches, confirmable with <c>expectedDuplicateIds</c>; one in another
    /// branch blocks too, is not named and cannot be confirmed); without a year move it is a warning. 200 with
    /// <c>changed: false</c>: the invoice already has every requested value. 404, one message for both: no such document,
    /// or one in a branch the API key was not granted. 500: <c>Zapisz()</c> threw (read the document before retrying), or
    /// the invoice was saved but a requested value was not kept (<c>notKept</c>). The response states the VAT register
    /// period before and after (<c>vat</c>); the bridge does not decide whether a JPK_V7 correction is needed.
    /// </remarks>
    [HttpPut("{id}/dates")]
    [ProducesResponseType(typeof(ApiResponse<DocumentDatesDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<DocumentDatesDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<DocumentDatesDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<DocumentDatesDto>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<DocumentDatesDto>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<DocumentDatesDto>>> ChangeDocumentDates(int id, [FromBody] DocumentDatesRequest request)
    {
        var invalid = DocumentDatesRules.CheckRequest(request, DateTime.Today);
        if (invalid.Count > 0)
        {
            return BadRequest(ApiResponse<DocumentDatesDto>.Error("Invalid date correction; nothing was saved", invalid));
        }

        var grantedBranches = RequestBranch.Granted(User);
        DocumentDatesWriter.Outcome outcome;
        try
        {
            outcome = await _sferaService.ExecuteWithLockAsync(() =>
                DocumentDatesWriter.Change(_sferaService.GetSfera(), id, request, grantedBranches, _logger));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[DocumentDates] {Id}: failed", id);
            return StatusCode(500, ApiResponse<DocumentDatesDto>.Error(request.ValidateOnly
                ? "Checking the date correction failed; nothing was saved"
                : $"Correcting the dates failed; read GET /api/documents/{id} before trying again"));
        }

        if (outcome is null)
        {
            return StatusCode(500, ApiResponse<DocumentDatesDto>.Error("Error correcting the dates"));
        }

        var response = new ApiResponse<DocumentDatesDto>
        {
            Success = outcome.Status == DocumentDatesWriter.Status.Ok,
            Data = outcome.Result,
            Message = outcome.Message,
            Errors = outcome.Errors,
        };
        return outcome.Status switch
        {
            DocumentDatesWriter.Status.Ok => Ok(response),
            DocumentDatesWriter.Status.NotFound => NotFound(response),
            DocumentDatesWriter.Status.NotAsExpected or DocumentDatesWriter.Status.Duplicate => Conflict(response),
            DocumentDatesWriter.Status.SaveFailed or DocumentDatesWriter.Status.NotKept => StatusCode(500, response),
            _ => BadRequest(response),
        };
    }

    /// <summary>
    /// Moves one party role of a saved document to another card of the same taxpayer (same NIP): the buyer, recipient or
    /// payer of an FS, the recipient, buyer or payer of a WZ, the seller of an FZ, the supplier of a PZ (e.g. off a duplicate
    /// card before it is deleted). One exception: the supplier of a PZ entered on the own company's card (a placeholder)
    /// moves to the real supplier, another taxpayer.
    /// </summary>
    /// <remarks>
    /// Typed (<see cref="DocumentPartyWriter"/>), in one <c>ExecuteWithLockAsync</c>: SQL facts, checks, Nexo's own party
    /// service (<c>PodmiotyDokumentu.SprobujUstawic…WedlugId</c>) on the business object, Nexo's own validation
    /// (<c>MoznaZapisac</c>) and one <c>Zapisz()</c>, then the read-back in SQL. <c>expectedNumber</c> and
    /// <c>expectedContractorId</c> are required to save. Refused (400, nothing saved): another symbol or role, cancelled,
    /// a KSeF number, a KSeF status other than not generated, paper or not sent, an unreadable one, an e-invoice (also
    /// deleted or linked), an offline invoice form, settled (fully or in part) or a settlement tied to anything else, a
    /// payment that is not deferred or has a finance document, booked or being booked, a date in Nexo's locked period,
    /// corrections, linked to any document either way or links that cannot be read (listed in <c>linkedDocuments</c>), a
    /// target card that is missing, inactive, undefined or one-time, another NIP, none or an implausible one on either card,
    /// another role Nexo would move anywhere but from the previous card to the new one, a printed NIP (contractor,
    /// recipient, payer), amounts, VAT, JPK, exchange rates, transaction, bank account (by number; a cleared one is put
    /// back from the new card when it holds the same number), invoice form, lines or payments Nexo would change with the
    /// contractor, a liability whose repayment account Nexo would clear, and whatever Nexo refuses. 409:
    /// <c>expectedNumber</c> (checked first, also on a replay) or <c>expectedContractorId</c> does not match. 200 with
    /// <c>changed: false</c>: the role already names the card and the document is consistent. 404, one message for both:
    /// no such document, or one in a branch the API key was not granted. 500: <c>Zapisz()</c> threw (read the document
    /// before retrying), or the document was saved (or, on a replay, already names the card) but a role, the printed
    /// contractor data, the totals or a settlement's contractor or repayment account is not as planned (<c>notKept</c>).
    /// <para>
    /// The exception (<c>changeKind: supplier-from-own-company</c>, capabilities <c>documentPartyFromOwnCompany</c>): role
    /// <c>supplier</c> of a PZ whose supplier now is the own company (Nexo's <c>PodmiotMojaFirma</c> card, or a card with
    /// its NIP, read from Nexo) moves to an active card with a valid NIP (a Polish NIP with its check digit or an EU VAT
    /// number) that is neither an own company card nor carries its NIP. Also refused: a PZ with a separate seller
    /// (<c>NabywcaSprzedawca</c>), a seller that would not follow the supplier, a buyer or recipient that would move, a PZ
    /// that does not print the own company's NIP, and printed data Nexo would not take from the target card. Every other
    /// refusal above still applies: an FZ linked to the PZ, a KPZ, the period lock, <c>MoznaZapisac</c>. A PZ's lots, their
    /// receipts and every issue taken from them (<c>stockBefore</c>) are read again after the save (<c>stockAfter</c>); a
    /// record gone or changed, or a new one the save may have made, is 500 <c>notKept</c>, and an issue or reservation
    /// another document took meanwhile is a warning. The change is one way: the endpoint moves the supplier neither back to
    /// the own company nor on to another taxpayer; that is corrected in Subiekt. A replay on a PZ checks the printed NIP and
    /// returns the stock as it is now, with a warning that it was not compared with the stock before the change. An issuing document in a branch the API key was not granted shows without
    /// its id, number and cost (<c>documentAccessible: false</c>), there and in <c>notKept</c>, as in <c>line-links</c>;
    /// a linked document in such a branch is given by symbol and relation only (<c>accessible: false</c>).
    /// </para>
    /// </remarks>
    [HttpPut("{id}/party")]
    [StatesSaved]
    [ProducesResponseType(typeof(ApiResponse<DocumentPartyDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<DocumentPartyDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<DocumentPartyDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<DocumentPartyDto>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<DocumentPartyDto>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<DocumentPartyDto>>> ChangeDocumentParty(int id, [FromBody] DocumentPartyRequest request)
    {
        var invalid = DocumentPartyRules.CheckRequest(request);
        if (invalid.Count > 0)
        {
            var refused = ApiResponse<DocumentPartyDto>.Error("Invalid party change; nothing was saved", invalid);
            refused.Saved = false;
            return BadRequest(refused);
        }

        var grantedBranches = RequestBranch.Granted(User);
        DocumentPartyWriter.Outcome outcome;
        try
        {
            outcome = await _sferaService.ExecuteWithLockAsync(() =>
                DocumentPartyWriter.Change(_sferaService.GetSfera(), id, request, grantedBranches, _logger));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[DocumentParty] {Id}: failed", id);
            var failed = ApiResponse<DocumentPartyDto>.Error(request.ValidateOnly
                ? "Checking the party change failed; nothing was saved"
                : $"Changing the party failed; read GET /api/documents/{id} before trying again");
            failed.Saved = request.ValidateOnly ? false : null;
            return StatusCode(500, failed);
        }

        if (outcome is null)
        {
            return StatusCode(500, ApiResponse<DocumentPartyDto>.Error("Error changing the party"));
        }

        var response = new ApiResponse<DocumentPartyDto>
        {
            Success = outcome.Status == DocumentPartyWriter.Status.Ok,
            Data = outcome.Result,
            Message = outcome.Message,
            Errors = outcome.Errors,
            Saved = DocumentPartyWriter.SavedOf(outcome),
        };
        return outcome.Status switch
        {
            DocumentPartyWriter.Status.Ok => Ok(response),
            DocumentPartyWriter.Status.NotFound => NotFound(response),
            DocumentPartyWriter.Status.NotAsExpected => Conflict(response),
            DocumentPartyWriter.Status.SaveFailed or DocumentPartyWriter.Status.NotKept => StatusCode(500, response),
            _ => BadRequest(response),
        };
    }

    /// <summary>
    /// Cancels (unieważnia) a saved FZ, PZ or WZ: Nexo gives it the cancel status of its type
    /// (<c>StatusDokumentu.Uniewazniony</c>), which must withdraw its stock effect (Brak), the reason goes to its notes
    /// (<c>Uwagi</c>), and the document keeps its number. Off unless <c>DocumentRemoval:Enabled</c> is true (404).
    /// </summary>
    /// <remarks>
    /// Typed (<see cref="DocumentRemovalWriter"/>), in one <c>ExecuteWithLockAsync</c>: SQL facts, checks, the cancel
    /// status and the cancel note set on Nexo's copy (Nexo's own status handlers), Nexo's validation
    /// (<c>MoznaZapisac</c>), the attempt written to the bridge's audit log (<c>DocumentRemoval:AuditLog</c>; no line, no
    /// save) and one <c>Zapisz()</c>, then the read-back in SQL and the outcome line. <c>expectedNumber</c>,
    /// <c>expectedGrossTotal</c> and <c>reason</c> are required to save; <c>statusId</c> only when Nexo has several cancel
    /// statuses for the type. Refused (400, every reason at once, nothing saved): another symbol (an FS is corrected with a
    /// KFS), cancelled already, a KSeF number, a KSeF status other than not generated, paper or not sent, an unreadable
    /// one, an e-invoice (also deleted or linked), an offline invoice form, any settlement or payment, booked or being
    /// booked, sent to the accounting office, a date in Nexo's locked period (Subiekt or accounting), an exported JPK_V7
    /// covering it, corrections, cost corrections, linked to any document either way (also automatic WZ/PZ, RW/DS, a cost
    /// line, correction notes, a sale pickup) or links that cannot be read (listed in <c>linkedDocuments</c>), stock issued
    /// or reserved from its deliveries, an invoice with a stock effect of its own, a receipt whose goods are no longer free
    /// (<c>freeStock</c>), a cancel status whose stock effect is not Brak, notes too long for the cancel note, no cancel
    /// status (or several and no <c>statusId</c>), and whatever Nexo refuses. 409: <c>expectedNumber</c> (checked first)
    /// or <c>expectedGrossTotal</c> does not match. 404, one message for both: no such document, or one in a branch the API
    /// key was not granted; also every request while the endpoint is off. 500: <c>Zapisz()</c> threw (<c>saved</c> absent:
    /// read the document before retrying), the audit log could not be written (nothing saved), or the document was saved
    /// but its status, number, stock effect or notes are not as planned (<c>notKept</c>), or reading it back failed.
    /// </remarks>
    [HttpPost("{id}/cancel")]
    [ConfigurationFlag(DocumentRemovalRules.EnabledKey)]
    [StatesSaved]
    [ProducesResponseType(typeof(ApiResponse<DocumentRemovalDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<DocumentRemovalDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<DocumentRemovalDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<DocumentRemovalDto>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<DocumentRemovalDto>), StatusCodes.Status500InternalServerError)]
    public Task<ActionResult<ApiResponse<DocumentRemovalDto>>> CancelDocument(int id, [FromBody] DocumentRemovalRequest request) =>
        RemoveDocument(id, request, DocumentRemovalRules.Cancel);

    /// <summary>
    /// Deletes a saved FZ, PZ or WZ: Nexo removes it with its stock effect and gives its number back to the counter. An
    /// issued FS is corrected (KFS), never deleted. Off unless <c>DocumentRemoval:Enabled</c> is true (404).
    /// </summary>
    /// <remarks>
    /// The body is the same JSON as for cancel, without <c>statusId</c>. Typed (<see cref="DocumentRemovalWriter"/>):
    /// SQL facts and the same refusals as cancel, then Nexo's <c>MoznaUsunac</c> and <c>Delete()</c> on its copy
    /// (<c>IPrzyjecieZewnetrzne.Usun(UsuwaniePlatnosci)</c>, <c>IWydanieZewnetrzne.Usun(…)</c>, for an FZ
    /// the business object's <c>Delete()</c>), the attempt in the audit log (the reason lives only there once the document
    /// is gone) and one <c>Zapisz()</c>; <c>validateOnly</c> stops before the audit and the save. <c>MoznaZapisac</c> is not
    /// asked about a deleted copy, so a refusal of the save itself shows only at the real deletion.
    /// Read back in SQL: the document is gone. Status codes as for cancel.
    /// </remarks>
    [HttpDelete("{id}")]
    [ConfigurationFlag(DocumentRemovalRules.EnabledKey)]
    [StatesSaved]
    [ProducesResponseType(typeof(ApiResponse<DocumentRemovalDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<DocumentRemovalDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<DocumentRemovalDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<DocumentRemovalDto>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<DocumentRemovalDto>), StatusCodes.Status500InternalServerError)]
    public Task<ActionResult<ApiResponse<DocumentRemovalDto>>> DeleteDocument(int id, [FromBody] DocumentRemovalRequest request) =>
        RemoveDocument(id, request, DocumentRemovalRules.Delete);

    private async Task<ActionResult<ApiResponse<DocumentRemovalDto>>> RemoveDocument(int id, DocumentRemovalRequest request, string operation)
    {
        var verb = operation == DocumentRemovalRules.Cancel ? "cancel" : "deletion";
        var invalid = DocumentRemovalRules.CheckRequest(request, operation);
        if (invalid.Count > 0)
        {
            var refused = ApiResponse<DocumentRemovalDto>.Error($"Invalid document {verb}; nothing was saved", invalid);
            refused.Saved = false;
            return BadRequest(refused);
        }

        var grantedBranches = RequestBranch.Granted(User);
        var audit = new DocumentRemovalAudit.Context(DocumentRemovalAudit.PathFrom(_configuration), User.FindFirst("ApiKeyName")?.Value);
        DocumentRemovalWriter.Outcome outcome;
        try
        {
            outcome = await _sferaService.ExecuteWithLockAsync(() => operation == DocumentRemovalRules.Cancel
                ? DocumentRemovalWriter.Cancel(_sferaService.GetSfera(), id, request, grantedBranches, audit, _logger)
                : DocumentRemovalWriter.Delete(_sferaService.GetSfera(), id, request, grantedBranches, audit, _logger));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[DocumentRemoval] {Id} {Operation}: failed", id, operation);
            var failed = ApiResponse<DocumentRemovalDto>.Error(request.ValidateOnly
                ? $"Checking the document {verb} failed; nothing was saved"
                : $"The document {verb} failed; read GET /api/documents/{id} before trying again");
            failed.Saved = request.ValidateOnly ? false : null;
            return StatusCode(500, failed);
        }

        if (outcome is null)
        {
            return StatusCode(500, ApiResponse<DocumentRemovalDto>.Error($"Error in the document {verb}"));
        }

        var response = new ApiResponse<DocumentRemovalDto>
        {
            Success = outcome.Status == DocumentRemovalWriter.Status.Ok,
            Data = outcome.Result,
            Message = outcome.Message,
            Errors = outcome.Errors,
            Saved = DocumentRemovalWriter.SavedOf(outcome),
        };
        return StatusCode(DocumentRemovalWriter.HttpStatusOf(outcome.Status), response);
    }

    /// <summary>
    /// Issues the goods of a saved sales invoice (WZ): moves it to a status that creates automatic documents with an issue
    /// effect (default 15 "Wydany towar i wykonane usługi"), and Nexo issues the goods on save.
    /// </summary>
    /// <remarks>
    /// Historical invoices used to be created with status 4 "Bez rezerwacji" (no automatic documents), so they never issued
    /// stock. Dry run unless <c>apply</c>. Nothing changes for an invoice that already issued (<c>alreadyIssued</c>: a
    /// linked WZ or a warehouse cost) or has no stock-tracked line (<c>nothingToIssue</c>), so a dry run also checks a new
    /// invoice. Cards short of free stock on the invoice date are listed in <c>shortages</c> and refuse the issue, dry run
    /// included: Nexo itself refuses such a save without a validation message. An invoice whose status already creates
    /// automatic documents but has no WZ is refused for a look in Subiekt. <c>warehouseDate</c> dates the WZ later than the
    /// invoice (goods delivered after an invoice issued ahead); stock is then checked on that day.
    /// </remarks>
    [HttpPost("{id}/issue-stock")]
    [ProducesResponseType(typeof(ApiResponse<StockIssueDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<StockIssueDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<StockIssueDto>), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<StockIssueDto>>> IssueInvoiceStock(int id, [FromBody] IssueStockRequest request)
    {
        StockIssueDto result;
        try
        {
            result = await _sferaService.ExecuteWithLockAsync(() =>
                InvoiceStockIssue.Issue(_sferaService.GetSfera(), id, request.StatusId, request.WarehouseDate, request.Apply));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[issue-stock] {Id}: failed; with apply the outcome is unknown", id);
            return StatusCode(500, ApiResponse<StockIssueDto>.Error(
                "Stock issue failed; with apply, read the document before retrying", ServerError.Details(HttpContext)));
        }

        if (result.NotFound)
        {
            return NotFound(ApiResponse<StockIssueDto>.Error(result.Refusals.First(), result.Refusals));
        }

        var settled = result.AlreadyIssued || result.NothingToIssue;
        if (result.Refusals.Count > 0 || (request.Apply && !settled && (!result.Saved || !result.Issued)))
        {
            var reasons = result.Refusals.Concat(result.Errors).ToList();
            if (request.Apply && result.Saved && !result.Issued)
            {
                reasons.Add("Saved with the new status, but no WZ and no warehouse cost appeared.");
            }

            return BadRequest(new ApiResponse<StockIssueDto>
            {
                Success = false,
                Data = result,
                Message = result.Saved ? "Saved, but the goods were not issued" : "Not issued; nothing saved",
                Errors = reasons,
            });
        }

        _logger.LogInformation("[issue-stock] {Id} {Number}: {Before} -> {After}, cost {Cost}, WZ {Wz}",
            id, result.FullNumber, result.StatusBefore, result.StatusAfter, result.WarehouseCostAfter, string.Join("; ", result.IssuingDocumentsAfter));
        return Ok(ApiResponse<StockIssueDto>.Ok(result));
    }

    /// <summary>
    /// Releases (<c>release</c>) or restores (<c>restore</c>) the reservations of a saved reserving document. A customer
    /// order (ZK) with a reservation type is released whole by a status without reservation, which drops the
    /// supplementary reservation too; a ZK whose status reserves nothing is restored by <c>statusId</c>. Other documents:
    /// line by line, optionally only the lines of given products.
    /// </summary>
    /// <remarks>
    /// Dry run unless <c>apply</c>; every answer lists what each line holds before (delivery, stock, supplementary) and
    /// the products' reserved quantity counters. After a save both are read back; a release that left a reservation on a
    /// released line answers 500 with <c>notReleased</c>. A document outside the API key's branches is answered as missing.
    /// </remarks>
    [HttpPost("{id}/reservations")]
    [ProducesResponseType(typeof(ApiResponse<ReservationChangeDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ReservationChangeDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<ReservationChangeDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<ReservationChangeDto>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<ReservationChangeDto>>> ChangeReservations(int id, [FromBody] ReservationChangeRequest request)
    {
        var grantedBranches = RequestBranch.Granted(User);
        ReservationChangeDto result;
        try
        {
            result = await _sferaService.ExecuteWithLockAsync(() =>
                DocumentReservations.Change(_sferaService.GetSfera(), id, request, grantedBranches, _logger));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[reservations] {Id}: failed; with apply the outcome is unknown", id);
            return StatusCode(500, ApiResponse<ReservationChangeDto>.Error(
                "Reservation change failed; with apply, read the document before retrying", ServerError.Details(HttpContext)));
        }

        if (result.NotFound)
        {
            return NotFound(ApiResponse<ReservationChangeDto>.Error(result.Refusals.First(), result.Refusals));
        }

        if (result.SaveFailed)
        {
            return StatusCode(500, new ApiResponse<ReservationChangeDto>
            {
                Success = false,
                Data = result,
                Message = "Saving failed and the outcome is unknown; read the document (statusBefore, linesBefore) before retrying",
                Errors = result.Errors,
            });
        }

        if (result.Refusals.Count > 0 || (request.Apply && !result.Saved))
        {
            return BadRequest(new ApiResponse<ReservationChangeDto>
            {
                Success = false,
                Data = result,
                Message = "Reservations not changed; nothing saved",
                Errors = result.Refusals.Concat(result.Errors).ToList(),
            });
        }

        if (result.NotReleased.Count > 0)
        {
            _logger.LogWarning("[reservations] {Id} {Number}: saved by {Method}, still held: {NotReleased}",
                id, result.FullNumber, result.Method, string.Join("; ", result.NotReleased));
            return StatusCode(500, new ApiResponse<ReservationChangeDto>
            {
                Success = false,
                Data = result,
                Message = "The document was saved, but released lines still hold reservations; see notReleased and linesAfter",
                Errors = result.NotReleased,
            });
        }

        _logger.LogInformation("[reservations] {Id} {Number}: {Action} by {Method} {Lines}, saved {Saved}, status {Before} -> {After}",
            id, result.FullNumber, result.Action, result.Method, string.Join("; ", result.Lines), result.Saved,
            result.StatusBefore, result.StatusAfter);
        return Ok(ApiResponse<ReservationChangeDto>.Ok(result));
    }

    /// <summary>
    /// Moves one line of a saved purchase invoice (FZ) to another product card with the same quantity and net price;
    /// Nexo carries the change to the linked PZ.
    /// </summary>
    /// <remarks>
    /// Same rules as <c>POST /api/warehouse-documents/{id}/line-product</c>, which a PZ linked to an invoice cannot use.
    /// All or nothing; dry run unless <c>apply</c>.
    /// </remarks>
    [HttpPost("{id}/line-product")]
    [ProducesResponseType(typeof(ApiResponse<ReceiptLineProductDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ReceiptLineProductDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<ReceiptLineProductDto>), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<ReceiptLineProductDto>>> ReplacePurchaseInvoiceLineProduct(int id, [FromBody] ReceiptLineProductRequest request)
    {
        ReceiptLineProductDto result;
        try
        {
            result = await _sferaService.ExecuteWithLockAsync(() =>
                ReceiptLineProduct.ReplaceOnPurchaseInvoice(_sferaService.GetSfera(), id, request, _logger));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[line-product] FZ {Id}: failed; with apply the outcome is unknown", id);
            return StatusCode(500, ApiResponse<ReceiptLineProductDto>.Error(
                "Line product change failed; with apply, read the document before retrying", ServerError.Details(HttpContext)));
        }

        if (result.NotFound)
        {
            return NotFound(ApiResponse<ReceiptLineProductDto>.Error(result.Refusals.First(), result.Refusals));
        }

        if (result.Refusals.Count > 0 || result.CanSave == false || (request.Apply && !result.Saved))
        {
            return BadRequest(new ApiResponse<ReceiptLineProductDto>
            {
                Success = false,
                Data = result,
                Message = "Line product not changed",
                Errors = result.Refusals.Concat(result.Errors).ToList(),
            });
        }

        _logger.LogInformation("[line-product] FZ {Id} {Number}: line {Line} {Before} -> {After}, apply {Apply}",
            id, result.FullNumber, result.LineId, result.ProductBefore, result.ProductAfter, request.Apply);
        return Ok(ApiResponse<ReceiptLineProductDto>.Ok(result, request.Apply ? "Line product changed" : "Dry run: the change can be saved"));
    }

    /// <summary>
    /// Associates <c>targetDocumentId</c> with the document ("dokumenty skojarzone"): the older form of
    /// <c>POST /api/documents/{id}/associations</c> with <c>apply: true</c>.
    /// </summary>
    /// <remarks>
    /// Written as a <c>Skojarzenie</c> (<see cref="DocumentSkojarzenie.Associate"/>) and read back. This endpoint used to add
    /// the target to <c>DokumentyPowiazane</c> on a loaded entity and answer success without saving anything
    /// (<c>saved = true</c> when the save failed). Only <c>relationType: related</c> (the default) is written; realization
    /// and correction links are Nexo's own (400). 404, one message for both: no such document, or one in a branch the API
    /// key was not granted. 500: the association is not in the database after the save. An existing association (either
    /// way round) answers 200 with <c>alreadyAssociated: true</c>.
    /// </remarks>
    [HttpPost("{id}/associate")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<object>>> AssociateDocument(int id, [FromBody] DocumentAssociationRequest request)
    {
        if (DocumentSkojarzenie.LegacyRequestRefusal(id, request) is { } refusal)
        {
            return refusal;
        }

        var targetDocumentId = request.TargetDocumentId;
        var grantedBranches = RequestBranch.Granted(User);
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
                DocumentSkojarzenie.AssociateLegacy(_sferaService.GetSfera(), id, targetDocumentId, grantedBranches, _logger));
            return DocumentSkojarzenie.LegacyAnswer(id, targetDocumentId, result, _logger);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error associating documents {SourceId} with {TargetId}", id, targetDocumentId);
            return StatusCode(500, ApiResponse<object>.Error(
                "Error associating documents; read GET /api/documents/{id}/associations before trying again", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Get documents associated with a document
    /// </summary>
    /// <remarks>
    /// Lists the documents Nexo links to this one (<c>DokumentyPowiazane</c>, <c>relationType</c> null; documents realizing
    /// it, <c>realization</c>) and, once each, the documents associated with it either way round ("dokumenty skojarzone",
    /// <c>Skojarzenie</c>, <c>relationType: related</c>: what <c>POST {id}/associations</c> and <c>POST {id}/associate</c>
    /// write). Scoped to the API key's branches (<see cref="DocumentReadScope"/>): 404, one message for both, when there is
    /// no such document or it is in a branch the key was not granted; a listed document outside those branches is left
    /// out, and <c>message</c> says how many were. A document without a unit belongs to no branch: every key reads it.
    /// Whole or not at all: a 200 is the complete list (WolfFire's <c>SyncOrderLinksFromNexoJob</c> deletes every link
    /// missing from it), so a collection that cannot be loaded or a document that cannot be read answers 500
    /// (<see cref="DocumentSkojarzenie.AssociationsUnreadable"/>), never a shorter list.
    /// </remarks>
    /// <param name="id">Document ID</param>
    /// <returns>List of associated documents</returns>
    [HttpGet("{id}/associations")]
    [ProducesResponseType(typeof(ApiResponse<List<DocumentListItemDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<List<DocumentListItemDto>>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<List<DocumentListItemDto>>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<List<DocumentListItemDto>>>> GetDocumentAssociations(int id)
    {
        var grantedBranches = RequestBranch.Granted(User);
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync<(bool Found, List<DocumentListItemDto> Associations, string? Message)>(() =>
            {
                var sfera = _sferaService.GetSfera();

                // A document outside the key's branches is answered exactly as a missing one, before it is read.
                var document = DocumentReadScope.Find(sfera, id, grantedBranches);
                if (document == null)
                {
                    return (false, new List<DocumentListItemDto>(), null);
                }

                // Whole or not at all: WolfFire takes a 200 as the complete list and deletes every link missing from it, so
                // nothing here is skipped. A collection that cannot be loaded, or a document read without its id, throws and
                // the request answers 500.
                // Nexo's own links: related documents (DokumentyPowiazane), then the documents realizing this one.
                var linked = DocumentSkojarzenie.WholeOrThrow(document.DokumentyPowiazane.ToList()
                    .Select(d => (DocumentListItemDto)MapToListItemDto(d))
                    .ToList(), "related documents");
                var realizing = DocumentSkojarzenie.WholeOrThrow(document.DokumentyRealizujace.ToList()
                    .Select(d => (DocumentListItemDto)MapToListItemDto(d))
                    .ToList(), "realizing documents");
                foreach (var dto in realizing)
                {
                    dto.RelationType = "realization";
                }

                linked.AddRange(realizing);

                // Then the associations ("dokumenty skojarzone"), either way round, in the order they were made.
                var associated = DocumentSkojarzenie.WholeOrThrow(DocumentSkojarzenie.AssociatedDocuments(sfera, id)
                    .Select(d => (DocumentListItemDto)MapToListItemDto(d))
                    .ToList(), "associated documents");
                var associations = DocumentSkojarzenie.WithAssociated(linked, associated);

                var (visible, hidden) = DocumentReadScope.Visible(associations, a => a.Id,
                    DocumentReadScope.Branches(sfera, associations.Select(a => a.Id), grantedBranches), grantedBranches);
                FillBranchSymbols(sfera, visible);
                return (true, visible, DocumentReadScope.HiddenMessage(hidden));
            });

            if (!result.Found)
            {
                return NotFound(ApiResponse<List<DocumentListItemDto>>.Error(RequestBranch.NotAccessible("Document", id)));
            }

            return Ok(ApiResponse<List<DocumentListItemDto>>.Ok(result.Associations, result.Message));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting document associations for {Id}", id);
            return StatusCode(500, ApiResponse<List<DocumentListItemDto>>.Error(
                DocumentSkojarzenie.AssociationsUnreadable, ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Removes the association ("dokumenty skojarzone", <c>Skojarzenie</c>) between the document and <c>targetId</c>,
    /// either way round.
    /// </summary>
    /// <remarks>
    /// <see cref="DocumentSkojarzenie.Remove"/>: deleted through <c>Skojarzenia().Znajdz(...).Usun()</c> and read back. This
    /// endpoint used to remove the target from <c>DokumentyPowiazane</c> on a loaded entity and answer success without
    /// saving anything. 400: the documents are linked by Nexo itself (related or realizing documents), which the bridge does
    /// not remove. 404: no such document, one outside the API key's branches, or no association between the two. 500: an
    /// association is still there after the deletion.
    /// </remarks>
    /// <param name="id">Source document ID</param>
    /// <param name="targetId">Target document ID to disassociate</param>
    [HttpDelete("{id}/associations/{targetId}")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<object>>> RemoveDocumentAssociation(int id, int targetId)
    {
        var grantedBranches = RequestBranch.Granted(User);
        try
        {
            var removal = await _sferaService.ExecuteWithLockAsync(() =>
                DocumentSkojarzenie.Remove(_sferaService.GetSfera(), id, targetId, grantedBranches, _logger));

            switch (removal.Status)
            {
                case DocumentSkojarzenie.RemovalStatus.Removed:
                    _logger.LogInformation("[Skojarzenie] {Id} - {Target}: removed {Removed}", id, targetId, string.Join(", ", removal.RemovedIds));
                    return Ok(ApiResponse<object>.Ok(new { RemovedAssociation = targetId, RemovedAssociationIds = removal.RemovedIds }, removal.Message));
                case DocumentSkojarzenie.RemovalStatus.SystemLink:
                    return BadRequest(ApiResponse<object>.Error(removal.Message));
                case DocumentSkojarzenie.RemovalStatus.Failed:
                    _logger.LogError("[Skojarzenie] {Id} - {Target}: not removed: {Errors}", id, targetId, string.Join("; ", removal.Errors));
                    return StatusCode(500, ApiResponse<object>.Error(removal.Message, removal.Errors));
                default:
                    return NotFound(ApiResponse<object>.Error(removal.Message));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing document association between {SourceId} and {TargetId}", id, targetId);
            return StatusCode(500, ApiResponse<object>.Error(
                "Error removing association; read the document before trying again", ServerError.Details(HttpContext)));
        }
    }

    #endregion
}
