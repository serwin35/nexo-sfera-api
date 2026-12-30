using System.Linq;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using InsERT.Moria.Dokumenty.Logistyka;
using NexoSferaApi.Filters;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using NexoSferaApi.Models.Responses;
using NexoSferaApi.Services;
using NexoSferaApi.Helpers;
using Model = InsERT.Moria.ModelDanych;

namespace NexoSferaApi.Controllers;

/// <summary>
/// Warehouse documents (WZ, PZ, RW, PW, MM) management endpoints
/// </summary>
[ApiController]
[Route("api/warehouse-documents")]
[Authorize]
[Tags("Warehouse Documents")]
public class WarehouseDocumentsController : ControllerBase
{
    private readonly ISferaService _sferaService;
    private readonly ILogger<WarehouseDocumentsController> _logger;
    private readonly StockValidationHelper _stockHelper;

    public WarehouseDocumentsController(
        ISferaService sferaService,
        ILogger<WarehouseDocumentsController> logger,
        StockValidationHelper stockHelper)
    {
        _sferaService = sferaService;
        _logger = logger;
        _stockHelper = stockHelper;
    }

    /// <summary>
    /// Get warehouse documents with filtering
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<PagedResponse<WarehouseDocumentDto>>> GetWarehouseDocuments([FromQuery] WarehouseDocumentQueryRequest query)
    {
        try
        {
            var response = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var documents = new List<WarehouseDocumentDto>();
                var totalCount = 0;

                // Query WZ documents
                if (!query.Type.HasValue || query.Type == WarehouseDocumentType.WZ)
                {
                    var wzManager = _sferaService.GetManager("WydaniaZewnetrzne");
                    if (wzManager != null)
                    {
                        var allWz = new List<object>();
                        foreach (var d in DynamicPropertyHelper.SafeGetAll((object)wzManager))
                        {
                            bool include = true;

                            if (!string.IsNullOrEmpty(query.WarehouseSymbol))
                            {
                                var magazyn = DynamicPropertyHelper.GetProperty(d, "Magazyn");
                                if (magazyn == null || DynamicPropertyHelper.GetString(magazyn, "Symbol") != query.WarehouseSymbol)
                                    include = false;
                            }

                            if (include && query.DateFrom.HasValue)
                            {
                                if (DynamicPropertyHelper.GetDateTime(d, "DataWystawienia") < query.DateFrom.Value)
                                    include = false;
                            }

                            if (include && query.DateTo.HasValue)
                            {
                                if (DynamicPropertyHelper.GetDateTime(d, "DataWystawienia") > query.DateTo.Value)
                                    include = false;
                            }

                            if (include)
                                allWz.Add(d);
                        }

                        totalCount += allWz.Count;
                        var wzDocs = allWz
                            .OrderByDescending(d => DynamicPropertyHelper.GetDateTime(d, "DataWystawienia"))
                            .Take(query.PageSize)
                            .ToList();
                        foreach (var d in wzDocs)
                        {
                            documents.Add(MapWZToDto(d));
                        }
                    }
                }

                // Query PZ documents
                if (!query.Type.HasValue || query.Type == WarehouseDocumentType.PZ)
                {
                    var pzManager = _sferaService.GetManager("PrzyjeciaZewnetrzne");
                    if (pzManager != null)
                    {
                        var allPz = new List<object>();
                        foreach (var d in DynamicPropertyHelper.SafeGetAll((object)pzManager))
                        {
                            bool include = true;

                            if (!string.IsNullOrEmpty(query.WarehouseSymbol))
                            {
                                var magazyn = DynamicPropertyHelper.GetProperty(d, "Magazyn");
                                if (magazyn == null || DynamicPropertyHelper.GetString(magazyn, "Symbol") != query.WarehouseSymbol)
                                    include = false;
                            }

                            if (include && query.DateFrom.HasValue)
                            {
                                if (DynamicPropertyHelper.GetDateTime(d, "DataWystawienia") < query.DateFrom.Value)
                                    include = false;
                            }

                            if (include && query.DateTo.HasValue)
                            {
                                if (DynamicPropertyHelper.GetDateTime(d, "DataWystawienia") > query.DateTo.Value)
                                    include = false;
                            }

                            if (include)
                                allPz.Add(d);
                        }

                        totalCount += allPz.Count;
                        var pzDocs = allPz
                            .OrderByDescending(d => DynamicPropertyHelper.GetDateTime(d, "DataWystawienia"))
                            .Take(query.PageSize)
                            .ToList();
                        foreach (var d in pzDocs)
                        {
                            documents.Add(MapPZToDto(d));
                        }
                    }
                }

                return new PagedResponse<WarehouseDocumentDto>
                {
                    Data = documents.OrderByDescending(d => d.IssueDate).Take(query.PageSize).ToList(),
                    Page = query.Page,
                    PageSize = query.PageSize,
                    TotalCount = totalCount
                };
            });

            return Ok(response);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting warehouse documents");
            return StatusCode(500, ApiResponse<object>.Error("Error retrieving warehouse documents", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Changes header fields of a saved warehouse document (WZ, PZ, RW, PW, MMW): <c>wystawil</c>, <c>odebral</c>,
    /// <c>notes</c> (<c>Uwagi</c>) and <c>externalNumber</c> (<c>NumerZewnetrzny</c>).
    /// </summary>
    /// <remarks>
    /// Typed (<see cref="DocumentHeaderWriter"/>), all or nothing: the document is opened by the manager of its kind
    /// (<c>PrzyjeciaZewnetrzne().Znajdz</c> and so on), then Nexo's own validation (<c>MoznaZapisac</c>), one
    /// <c>Zapisz()</c> and the read-back. A field that is not sent is not touched; an empty string clears a text field.
    /// <c>validateOnly</c> checks and saves nothing. Before, the endpoint called <c>Edytuj</c>, which the managers do not
    /// have, so every request was refused. Refused (400, nothing saved): <c>externalDocumentDate</c> (no SDK 62 member),
    /// <c>description</c> (a Nexo document has none), <c>wystawilaOsobaId</c> (never bound), an unknown field, and whatever
    /// Nexo refuses. 404, one message for both: no such warehouse document, or one in a branch the API key was not granted.
    /// 500: <c>Zapisz()</c> threw, or the document was saved without a requested value.
    /// </remarks>
    [HttpPatch("{id}")]
    [ProducesResponseType(typeof(ApiResponse<WarehouseDocumentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<WarehouseDocumentDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<WarehouseDocumentDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<WarehouseDocumentDto>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<WarehouseDocumentDto>>> UpdateWarehouseDocument(int id, [FromBody] UpdateWarehouseDocumentRequest request)
    {
        var invalid = DocumentHeaderRules.CheckRequest(request);
        if (invalid.Count > 0)
        {
            return BadRequest(ApiResponse<WarehouseDocumentDto>.Error("Warehouse document not changed; nothing was saved", invalid));
        }

        var grantedBranches = RequestBranch.Granted(User);
        DocumentHeaderWriter.Outcome<WarehouseDocumentDto> outcome;
        try
        {
            outcome = await _sferaService.ExecuteWithLockAsync(() =>
                DocumentHeaderWriter.UpdateWarehouseDocument(_sferaService.GetSfera(), id, request, grantedBranches,
                    MapUpdatedHeader, _logger));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[DocumentHeader] warehouse {Id}: failed", id);
            return StatusCode(500, ApiResponse<WarehouseDocumentDto>.Error(request.ValidateOnly
                ? "Checking the change failed; nothing was saved"
                : $"Updating the warehouse document failed; read GET /api/documents/{id} before trying again"));
        }

        var response = new ApiResponse<WarehouseDocumentDto>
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

    /// <summary>The header of a warehouse document changed by PATCH: WZ, PZ and MMW through their mappers, RW and PW in brief.</summary>
    private static WarehouseDocumentDto MapUpdatedHeader(Model.Dokument header) => header switch
    {
        Model.DokumentWZ => MapWZToDto(header),
        Model.DokumentPZ => MapPZToDto(header),
        Model.DokumentMMW => MapMMToDto(header),
        _ => new WarehouseDocumentDto
        {
            Id = header.Id,
            Number = SdkMember.Text(() => header.NumerWewnetrzny.PelnaSygnatura) ?? string.Empty,
            FullNumber = SdkMember.Text(() => header.NumerWewnetrzny.PelnaSygnatura),
            Type = header is Model.DokumentPW ? WarehouseDocumentType.PW : WarehouseDocumentType.RW,
            IssueDate = SdkMember.Read<DateTime?>(() => header.DataWydaniaWystawienia, null),
            Notes = header.Uwagi,
        },
    };

    /// <summary>
    /// Dates a saved external receipt (PZ) on the day its goods entered stock (<c>Przychody.Data</c>).
    /// </summary>
    /// <remarks>
    /// A header date does not move stock: Nexo keeps the receipts' and the primary cost's own dates, so a PZ moved to
    /// another day leaves its goods where they were (PZ MG/2024/07/38, 4.12.2026). This only brings a header back in line
    /// with its stock. Dry run unless <c>apply</c>. Refused for any other day, another month (the number carries it), a PZ
    /// whose receipts have several dates or none, or a document other than PZ. Only <c>DataWydaniaWystawienia</c> changes.
    /// </remarks>
    [HttpPost("{id}/receipt-date")]
    [ProducesResponseType(typeof(ApiResponse<ReceiptDateDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ReceiptDateDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<ReceiptDateDto>), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<ReceiptDateDto>>> MoveReceiptDate(int id, [FromBody] ReceiptDateRequest request)
    {
        ReceiptDateDto result;
        try
        {
            result = await _sferaService.ExecuteWithLockAsync(() =>
                ReceiptDate.Move(_sferaService.GetSfera(), id, request.Date, request.Apply));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[receipt-date] {Id}: failed; with apply the outcome is unknown", id);
            return StatusCode(500, ApiResponse<ReceiptDateDto>.Error(
                "Receipt date change failed; with apply, read the document before retrying", ServerError.Details(HttpContext)));
        }

        if (result.NotFound)
        {
            return NotFound(ApiResponse<ReceiptDateDto>.Error(result.Refusals.First(), result.Refusals));
        }

        if (result.Refusals.Count > 0 || result.CanSave == false || (request.Apply && !result.Saved))
        {
            return BadRequest(new ApiResponse<ReceiptDateDto>
            {
                Success = false,
                Data = result,
                Message = "Receipt date not changed",
                Errors = result.Refusals.Concat(result.Errors).ToList(),
            });
        }

        _logger.LogInformation("[receipt-date] {Id} {Number}: {Before:yyyy-MM-dd} -> {After:yyyy-MM-dd}, apply {Apply}",
            id, result.FullNumber, result.IssueDateBefore, result.IssueDateAfter ?? result.Date, request.Apply);
        return Ok(ApiResponse<ReceiptDateDto>.Ok(result, request.Apply ? "Receipt date changed" : "Dry run: the change can be saved"));
    }

    /// <summary>
    /// Corrects a saved external receipt that no purchase invoice realizes (KPZ of a PZ): quantities and net prices of
    /// named positions, and a product swap. Same contract as <c>POST /api/documents/purchase-invoice-correction</c>, typed,
    /// all or nothing, read back before and after the save; <c>validateOnly</c> saves nothing.
    /// </summary>
    /// <remarks>
    /// An invoiced PZ is corrected through its invoice: Nexo locks editing a KPZ linked with a purchase invoice or its
    /// correction (<c>KorektaPrzyjeciaZewnetrznegoBO.ZablokujJesliJestHandlowy</c>). The bridge refuses a KPZ of any PZ
    /// linked with an FZ or KFZ, stricter than that lock, and points to the KFZ. A KPZ states <c>issueDate</c> and, to save, <c>expectedNumber</c> and <c>expectedNetChange</c>; the KFZ fields
    /// (<c>externalNumber</c>, <c>receiptDate</c>, <c>warehouseDate</c>, <c>expectedGrossChange</c>) are refused.
    /// </remarks>
    [HttpPost("pz-correction")]
    [ProducesResponseType(typeof(ApiResponse<PurchaseCorrectionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<PurchaseCorrectionDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<PurchaseCorrectionDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<PurchaseCorrectionDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<PurchaseCorrectionDto>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<PurchaseCorrectionDto>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<PurchaseCorrectionDto>>> CreateReceiptCorrection([FromBody] PurchaseCorrectionRequest request) =>
        await DocumentsController.CreatePurchaseCorrection(PurchaseCorrectionRules.Kind.ReceiptCorrection, request, _sferaService, _logger, this);

    /// <summary>
    /// Moves one line of a saved PZ to another product card with the same quantity and net price (a receipt booked on
    /// the wrong card).
    /// </summary>
    /// <remarks>
    /// All or nothing: refused unless the line holds <c>expectedProductSymbol</c>, both products share the unit, and every
    /// other line and the receipt's totals come out unchanged. Nexo refuses the save when the old line's stock was already
    /// issued. Dry run unless <c>apply</c>; after a save the response lists the PZ's stock dates.
    /// </remarks>
    [HttpPost("{id}/line-product")]
    [ProducesResponseType(typeof(ApiResponse<ReceiptLineProductDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ReceiptLineProductDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<ReceiptLineProductDto>), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<ReceiptLineProductDto>>> ReplaceReceiptLineProduct(int id, [FromBody] ReceiptLineProductRequest request)
    {
        ReceiptLineProductDto result;
        try
        {
            result = await _sferaService.ExecuteWithLockAsync(() =>
                ReceiptLineProduct.Replace(_sferaService.GetSfera(), id, request, _logger));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[line-product] {Id}: failed; with apply the outcome is unknown", id);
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

        _logger.LogInformation("[line-product] {Id} {Number}: line {Line} {Before} -> {After}, apply {Apply}",
            id, result.FullNumber, result.LineId, result.ProductBefore, result.ProductAfter, request.Apply);
        return Ok(ApiResponse<ReceiptLineProductDto>.Ok(result, request.Apply ? "Line product changed" : "Dry run: the change can be saved"));
    }

    /// <summary>
    /// Changes the net price (<c>priceNet</c>) or the net value (<c>valueNet</c>) of one line of a saved internal receipt
    /// (PW), e.g. a PW booked at another cost than the RW it was produced from.
    /// </summary>
    /// <remarks>
    /// All or nothing (<see cref="ReceiptLinePrice"/>): refused unless the line holds <c>expectedProductSymbol</c>,
    /// <c>expectedQuantity</c> and <c>expectedPriceNet</c> and has no discount, and unless only that line's price and value
    /// and the totals (by the same amount) change. Only PW: a PZ is corrected by a KPZ (<c>pz-correction</c>), an FZ by a
    /// KFZ. Nexo rounds and computes; the response gives its price, value and totals, and whether it rounded the request
    /// (<c>roundedByNexo</c>). A price is rounded to the document's price precision and the value follows it; a value is
    /// kept and the price follows it. The response lists the issues that took from the line's lot and, when there are
    /// any, the <c>POST /api/inventory/cost-correction</c> range their warehouse cost needs; this endpoint does not run
    /// it. Dry run unless <c>apply</c>. A refusal by Nexo (when it opens the PW, on the change, or in its validation)
    /// is a 400 with Nexo's own message; 500 only when Nexo threw on the save itself (outcome unknown) or saved other
    /// figures than were checked.
    /// </remarks>
    [HttpPost("{id}/line-price")]
    [ProducesResponseType(typeof(ApiResponse<ReceiptLinePriceDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ReceiptLinePriceDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<ReceiptLinePriceDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<ReceiptLinePriceDto>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<ReceiptLinePriceDto>>> ChangeReceiptLinePrice(int id, [FromBody] ReceiptLinePriceRequest request)
    {
        var grantedBranches = RequestBranch.Granted(User);
        ReceiptLinePriceDto result;
        try
        {
            result = await _sferaService.ExecuteWithLockAsync(() =>
                ReceiptLinePrice.Change(_sferaService.GetSfera(), id, request, grantedBranches, _logger));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[line-price] {Id}: failed; with apply the outcome is unknown", id);
            return StatusCode(500, ApiResponse<ReceiptLinePriceDto>.Error(
                "Line price change failed; with apply, read the document before retrying", ServerError.Details(HttpContext)));
        }

        if (result.NotFound)
        {
            return NotFound(ApiResponse<ReceiptLinePriceDto>.Error(result.Refusals.First(), result.Refusals));
        }

        if (result.Refusals.Count > 0 || result.CanSave == false || (request.Apply && !result.Saved))
        {
            return BadRequest(new ApiResponse<ReceiptLinePriceDto>
            {
                Success = false,
                Data = result,
                Message = "Line price not changed",
                Errors = result.Refusals.Concat(result.Errors).ToList(),
            });
        }

        if (result.Saved && result.Errors.Count > 0)
        {
            _logger.LogError("[line-price] {Id} {Number}: line {Line} saved, but the read-back differs: {Errors}",
                id, result.FullNumber, result.LineId, string.Join(" | ", result.Errors));
            return StatusCode(500, new ApiResponse<ReceiptLinePriceDto>
            {
                Success = false,
                Data = result,
                Message = "Line price saved, but Nexo holds other figures than were checked; read the document",
                Errors = result.Errors,
            });
        }

        _logger.LogInformation("[line-price] {Id} {Number}: line {Line} {Changed} {Requested}: price {PriceBefore} -> {PriceAfter}, "
            + "value {ValueBefore} -> {ValueAfter}, total {TotalBefore} -> {TotalAfter}, {Issues} issue(s), apply {Apply}",
            id, result.FullNumber, result.LineId, result.Changed, result.Requested, result.PriceNetBefore, result.PriceNetAfter,
            result.ValueNetBefore, result.ValueNetAfter, result.TotalNetBefore, result.TotalNetAfter, result.Issues.Count, request.Apply);
        var message = request.Apply ? "Line price changed" : "Dry run: the change can be saved";
        if (result.CostCorrection != null)
        {
            message += "; the issues listed need POST /api/inventory/cost-correction";
        }

        return Ok(ApiResponse<ReceiptLinePriceDto>.Ok(result, message));
    }

    /// <summary>
    /// Changes the lines of a saved external receipt (PZ) in one save: <c>change</c> a line's quantity and/or net price,
    /// <c>add</c> a line, <c>remove</c> a line. For a placeholder PZ turned into the supplier's real delivery.
    /// </summary>
    /// <remarks>
    /// Typed (<see cref="ReceiptLinesWriter"/>), in one <c>ExecuteWithLockAsync</c>: SQL facts, stock and checks; Nexo's copy
    /// checked against the SQL read (lines, links, KPZ, payments); the operations, <c>Przelicz()</c>, Nexo's own validation
    /// (<c>MoznaZapisac</c>); the stock read again; one <c>Zapisz()</c>; the read-back in SQL. <c>expectedNumber</c> and
    /// <c>expectedLines</c> (every line now: id, product, quantity, net price; a <c>validateOnly</c> response lists them) are
    /// required to save. <c>add</c> is not idempotent: sent again with a fresh <c>expectedLines</c> it adds the line twice.
    /// Refused (400, every reason at once, nothing saved): another type (PW has <c>line-price</c>, FZ a KFZ), cancelled, not
    /// in PLN, calculated from gross, VAT or the amount to pay not calculated by Nexo (<c>WyliczVAT</c>,
    /// <c>WyliczKwoteDoZaplaty</c>), booked or being booked, sent to the accounting office (<c>StatusWysylki</c> 2), with a
    /// KPZ, linked with any trade document (FZ, KFZ, FW, KFW…, in any relation), realizing or realized by another document,
    /// automatic, adding cost to another document or with cost added to its lines, paid or settled, in Nexo's locked period;
    /// a price change on a line with anything taken from its delivery (issues or dispositions: Nexo refuses it and never
    /// recalculates the issues' cost), a quantity below what was taken, removing a line with anything taken; any change of a
    /// discounted line; a price with more than 2 decimals; a quantity or price above 10 000 000; a changed line whose own
    /// receipts or delivery cost do not match it (a cost correction or cost added); a product that is missing, ambiguous, in
    /// the recycle bin, a service, or without the unit named; stock the change takes out (net per product) that is not free
    /// (on the receipt's day and now) or that quantity reservations hold; anything linked, corrected or paid between the SQL
    /// read and the opening; any difference between Nexo's copy and the plan (other lines, header, net and gross per line,
    /// totals as Nexo totals the receipt (<c>OperacjePrzeliczaniaDokumentu</c>: from the lines or per VAT rate; another or
    /// an unreadable method refuses), amount to pay, a discount on a new line); a plan that no longer fits the stock read
    /// right before the save;
    /// and whatever Nexo refuses. The issues of a line are listed in <c>linesBefore[].issues</c>, with the
    /// <c>cost-correction</c> range they need once moved (<c>POST /api/inventory/lot-swap</c>) and repriced; the stock in
    /// <c>stockBefore</c> and <c>stockAfter</c> (an issuing document of another branch without its id, number and cost).
    /// 409: <c>expectedNumber</c> or <c>expectedLines</c> does not match. 404, one message for both: no such document, or
    /// one in a branch the API key was not granted. 500: an error before the save (<c>saved: false</c>), <c>Zapisz()</c>
    /// threw (no <c>saved</c>: read the document before retrying), or the receipt was saved but holds other figures or stock
    /// than were checked (<c>notKept</c>; an issue another document took meanwhile is only a warning).
    /// </remarks>
    [HttpPut("{id}/receipt-lines")]
    [StatesSaved]
    [ProducesResponseType(typeof(ApiResponse<ReceiptLinesDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ReceiptLinesDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<ReceiptLinesDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<ReceiptLinesDto>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<ReceiptLinesDto>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<ReceiptLinesDto>>> ChangeReceiptLines(int id, [FromBody] ReceiptLinesRequest request)
    {
        var invalid = ReceiptLinesRules.CheckRequest(request);
        if (invalid.Count > 0)
        {
            var refused = ApiResponse<ReceiptLinesDto>.Error("Invalid receipt line change; nothing was saved", invalid);
            refused.Saved = false;
            return BadRequest(refused);
        }

        var grantedBranches = RequestBranch.Granted(User);
        ReceiptLinesWriter.Outcome outcome;
        try
        {
            outcome = await _sferaService.ExecuteWithLockAsync(() =>
                ReceiptLinesWriter.Change(_sferaService.GetSfera(), id, request, grantedBranches, _logger));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[ReceiptLines] {Id}: failed", id);
            var failed = ApiResponse<ReceiptLinesDto>.Error(request.ValidateOnly
                ? "Checking the receipt line change failed; nothing was saved"
                : $"Changing the receipt lines failed; read GET /api/documents/{id} before trying again", ServerError.Details(HttpContext));
            failed.Saved = request.ValidateOnly ? false : null;
            return StatusCode(500, failed);
        }

        var response = new ApiResponse<ReceiptLinesDto>
        {
            Success = outcome.Status == ReceiptLinesWriter.Status.Ok,
            Data = outcome.Result,
            Message = outcome.Message,
            Errors = outcome.Errors,
            Saved = ReceiptLinesWriter.SavedOf(outcome),
        };
        if (outcome.Status is ReceiptLinesWriter.Status.Ok or ReceiptLinesWriter.Status.NotKept or ReceiptLinesWriter.Status.SaveFailed
            or ReceiptLinesWriter.Status.Failed)
        {
            var log = outcome.Status == ReceiptLinesWriter.Status.Ok ? LogLevel.Information : LogLevel.Error;
            _logger.Log(log, "[ReceiptLines] {Id} {Number}: {Status}, validateOnly {ValidateOnly}, {Operations} operation(s), "
                + "net {NetBefore} -> {NetAfter}: {Message} {Errors}",
                id, outcome.Result?.FullNumber, outcome.Status, request.ValidateOnly, request.Operations?.Count,
                outcome.Result?.TotalNetBefore, outcome.Result?.TotalNetAfter, outcome.Message, string.Join(" | ", outcome.Errors));
        }

        return outcome.Status switch
        {
            ReceiptLinesWriter.Status.Ok => Ok(response),
            ReceiptLinesWriter.Status.NotFound => NotFound(response),
            ReceiptLinesWriter.Status.NotAsExpected => Conflict(response),
            ReceiptLinesWriter.Status.SaveFailed or ReceiptLinesWriter.Status.NotKept or ReceiptLinesWriter.Status.Failed => StatusCode(500, response),
            _ => BadRequest(response),
        };
    }

    /// <summary>
    /// Create external release (WZ - Wydanie zewnętrzne)
    /// </summary>
    /// <remarks>
    /// IMPORTANT: This endpoint requires WindowsFormsSynchronizationContext on the SDK thread.
    /// The document creation pattern is:
    /// 1. Set warehouse on Dokument.Magazyn
    /// 2. Call ZarezerwujNumer() to reserve document number
    /// 3. Add items using Pozycje.Dodaj(towarId)
    /// 4. Call Zapisz() to save
    /// </remarks>
    [HttpPost("wz")]
    [AppliesRequestBranch]
    public async Task<ActionResult<ApiResponse<WarehouseDocumentDto>>> CreateWZ([FromBody] CreateWarehouseDocumentRequest request)
    {
        try
        {
            // The branch to create the document in: branchSymbol when the API key may name it (RequestBranch).
            var branch = RequestBranch.Apply(HttpContext, request.BranchSymbol);
            if (branch.Refusal != null)
            {
                return BadRequest(ApiResponse<WarehouseDocumentDto>.Error(branch.Refusal, new List<string> { branch.Refusal }));
            }

            var withoutProduct = LinesWithoutAProduct(request.Items);
            if (withoutProduct.Count > 0)
            {
                return BadRequest(ApiResponse<WarehouseDocumentDto>.Error(LinesNotAdded, withoutProduct));
            }

            var notApplied = FieldsNotApplied("POST /api/warehouse-documents/wz", request, ("relatedDocumentNumber", request.RelatedDocumentNumber));
            if (notApplied.Count > 0)
            {
                return BadRequest(ApiResponse<WarehouseDocumentDto>.Error(NotApplied, notApplied));
            }

            // Validate stock availability for outgoing document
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
                    _logger.LogWarning("WZ creation failed - insufficient stock: {Errors}", string.Join("; ", stockValidation.Errors));
                    return BadRequest(ApiResponse<WarehouseDocumentDto>.Error("Insufficient stock for WZ", stockValidation.Errors));
                }
            }

            // Use thread-safe execution - EF6 is NOT thread-safe
            var result = await _sferaService.ExecuteWithLockAsync<(bool Success, WarehouseDocumentDto? Data, string Message, List<string> Errors)>(() =>
            {
                var wydania = _sferaService.GetManager("WydaniaZewnetrzne");
                if (wydania == null)
                {
                    return (false, null, "Failed to get WydaniaZewnetrzne manager", new List<string>());
                }

                // An unknown warehouse refuses the WZ before it is created (it used to go to the default warehouse).
                var warehouseErrors = new List<string>();
                var warehouse = CustomerOrderCreator.ResolveWarehouse(_sferaService.GetSfera(), request.WarehouseSymbol, warehouseErrors);
                if (warehouseErrors.Count > 0)
                {
                    return (false, null, UnknownWarehouse, warehouseErrors);
                }

                // A named branch: the document is created in it outright (RequestBranch); otherwise as before.
                var inBranch = RequestBranch.Create(_sferaService.GetSfera(), branch, warehouse?.Symbol, RequestBranch.Kind.ExternalIssue);
                if (inBranch.Refusal != null)
                {
                    return (false, null, inBranch.Refusal, new List<string> { inBranch.Refusal });
                }

                using (var wz = inBranch.Document ?? wydania.UtworzWydanieZewnetrzne())
                {
                    // SDK Pattern: Set contractor (Odbiorca) using PodmiotyDokumentu
                    if (SetWZContractor((object)wz, request.ContractorSymbol, request.ContractorNIP, request.ContractorId) is { } contractorRefusal)
                    {
                        return (false, null, contractorRefusal, new List<string> { contractorRefusal });
                    }

                    // CRITICAL: Set warehouse on Dokument (not Dane!) - required for document numbering (e.g., "WZ MG/2026/01/1")
                    if (warehouse != null)
                    {
                        wz.Dokument.Magazyn = warehouse;
                    }

                    // CRITICAL: Set date BEFORE reserving number (number depends on date!)
                    if (request.IssueDate.HasValue)
                    {
                        _logger.LogInformation("Setting WZ IssueDate to: {Date}", request.IssueDate.Value);
                        wz.Dane.DataWydaniaWystawienia = request.IssueDate.Value;
                        wz.Dane.DataWprowadzenia = request.IssueDate.Value;
                    }

                    if (RequestBranch.Check(branch, (object)wz.Dane, RequestBranch.Kind.ExternalIssue, "before the number", _logger) is { } branchRefusal)
                    {
                        return (false, null, branchRefusal, new List<string> { branchRefusal });
                    }

                    // Reserve number AFTER setting date (number format includes year/month)
                    // Only if ReserveNumber flag is true - otherwise number is auto-assigned during Zapisz()
                    // Given back on every way out that surely saved nothing; kept when Zapisz() threw (NumberReservation).
                    using var reservation = new NumberReservation(() => ReservedNumberRelease.Release((object)wz, "WZ", _logger));
                    if (request.ReserveNumber)
                    {
                        wz.ZarezerwujNumer();
                        reservation.Reserved();
                        _logger.LogInformation("Reserved WZ number: {Number}", (string?)wz.PodajPodgladNumeru()?.ToString() ?? "");
                    }
                    else
                    {
                        _logger.LogInformation("WZ number will be auto-assigned during save (preview: {Number})", (string?)wz.PodajPodgladNumeru()?.ToString() ?? "Auto");
                    }

                    if (!string.IsNullOrEmpty(request.Notes))
                    {
                        wz.Dane.Uwagi = request.Notes;
                    }

                    // CRITICAL: Validate ALL products exist before adding any items
                    if (request.Items != null && request.Items.Any())
                    {
                        var missingProducts = ValidateProductsExist(request.Items);
                        if (missingProducts.Any())
                        {
                            _logger.LogWarning("WZ creation failed - {Count} product(s) not found: {Products}",
                                (object)missingProducts.Count, (object)string.Join(", ", missingProducts));
                            var errorList = new List<string>
                            {
                                $"Cannot create document - the following products were not found: {string.Join(", ", missingProducts)}"
                            };
                            return (false, null, "Products not found - document not created", errorList);
                        }
                        var unitErrors = ValidateRequestedUnits(request.Items);
                        if (unitErrors.Any())
                        {
                            _logger.LogWarning("Document creation failed - unknown units: {Errors}", (object)string.Join("; ", unitErrors));
                            return (false, null, "Unknown unit of measure - document not created", unitErrors);
                        }
                    }

                    // Add items using SDK pattern (symbol first, then fallback)
                    var failures = new List<InterWarehouseTransferRules.ItemFailure>();
                    AddWarehouseDocumentItemsById((object)wz, request.Items, failures);
                    if (failures.Count > 0)
                    {
                        return (false, null, LinesNotAdded, InterWarehouseTransferRules.ItemErrors(failures));
                    }

                    // SDK Pattern: Przelicz() before Zapisz()
                    wz.Przelicz();
                    _logger.LogInformation("WZ recalculated before save");

                    if (RequestBranch.Check(branch, (object)wz.Dane, RequestBranch.Kind.ExternalIssue, "before Zapisz()", _logger) is { } saveBranchRefusal)
                    {
                        return (false, null, saveBranchRefusal, new List<string> { saveBranchRefusal });
                    }

                    reservation.SaveAttempted();
                    if ((bool)wz.Zapisz())
                    {
                        reservation.Saved();
                        string docNumber = wz.PodajPodgladNumeru()?.ToString() ?? "";
                        int docId = (int)wz.Dokument.Id;
                        _logger.LogInformation("Created WZ {Number}, Id={Id}", docNumber, docId);

                        return (true, MapWZToDto(wz.Dane), "WZ created successfully", new List<string>());
                    }
                    else
                    {
                        reservation.NotSaved();
                        var errors = GetBusinessObjectErrors(wz);
                        return (false, null, "Failed to create WZ", errors);
                    }
                }
            });

            if (result.Success)
            {
                return CreatedAtAction(nameof(GetWarehouseDocuments), ApiResponse<WarehouseDocumentDto>.Ok(result.Data!, result.Message));
            }
            else if (result.Errors.Any())
            {
                return BadRequest(ApiResponse<WarehouseDocumentDto>.Error(result.Message, result.Errors));
            }
            else
            {
                return StatusCode(500, ApiResponse<WarehouseDocumentDto>.Error(result.Message));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating WZ");
            return StatusCode(500, ApiResponse<WarehouseDocumentDto>.Error("Error creating WZ", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Create external receipt (PZ - Przyjęcie zewnętrzne)
    /// </summary>
    /// <remarks>
    /// IMPORTANT: This endpoint requires WindowsFormsSynchronizationContext on the SDK thread.
    /// The document creation pattern is:
    /// 1. Set warehouse on Dokument.Magazyn
    /// 2. Call ZarezerwujNumer() to reserve document number
    /// 3. Add items using Pozycje.Dodaj(towarId)
    /// 4. Call Zapisz() to save
    ///
    /// <c>priceNet</c> is the net unit price the line is saved at: Nexo's automatic discount is taken off the line. When Nexo
    /// still computes another price, nothing is saved and the 400 names the line, both prices and the discount
    /// (<see cref="RequestedReceiptPriceRules"/>). Nexo's rounding to 2 or more decimals is accepted and named in
    /// <c>message</c>. A line without <c>priceNet</c> keeps Nexo's own price and discount.
    /// </remarks>
    [HttpPost("pz")]
    [AppliesRequestBranch]
    public async Task<ActionResult<ApiResponse<WarehouseDocumentDto>>> CreatePZ([FromBody] CreateWarehouseDocumentRequest request)
    {
        try
        {
            // The branch to create the document in: branchSymbol when the API key may name it (RequestBranch).
            var branch = RequestBranch.Apply(HttpContext, request.BranchSymbol);
            if (branch.Refusal != null)
            {
                return BadRequest(ApiResponse<WarehouseDocumentDto>.Error(branch.Refusal, new List<string> { branch.Refusal }));
            }

            var withoutProduct = LinesWithoutAProduct(request.Items);
            if (withoutProduct.Count > 0)
            {
                return BadRequest(ApiResponse<WarehouseDocumentDto>.Error(LinesNotAdded, withoutProduct));
            }

            var notApplied = FieldsNotApplied("POST /api/warehouse-documents/pz", request);
            if (notApplied.Count > 0)
            {
                return BadRequest(ApiResponse<WarehouseDocumentDto>.Error(NotApplied, notApplied));
            }

            // Use thread-safe execution - EF6 is NOT thread-safe
            var result = await _sferaService.ExecuteWithLockAsync<(bool Success, WarehouseDocumentDto? Data, string Message, List<string> Errors)>(() =>
            {
                var przyjecia =_sferaService.GetManager("PrzyjeciaZewnetrzne");
                if (przyjecia == null)
                {
                    return (false, null, "Failed to get PrzyjeciaZewnetrzne manager", new List<string>());
                }

                // An unknown warehouse refuses the PZ before it is created (it used to go to the default warehouse).
                var warehouseErrors = new List<string>();
                var warehouse = CustomerOrderCreator.ResolveWarehouse(_sferaService.GetSfera(), request.WarehouseSymbol, warehouseErrors);
                if (warehouseErrors.Count > 0)
                {
                    return (false, null, UnknownWarehouse, warehouseErrors);
                }

                // WORKAROUND for EF6 TransakcjaVAT materialization error in .NET 8:
                // Get PZ configuration and create document with Utworz(Konfiguracja) to avoid VAT loading issues
                // The standard UtworzPrzyjecieZewnetrzne() triggers VAT transaction loading which fails due to
                // EF6 column ordinal mismatch after SDK v59 schema changes (new WystepowanieFakturKsef column)
                dynamic? pzKonfiguracja = null;
                try
                {
                    var konfiguracje = _sferaService.GetManager("Konfiguracje");
                    if (konfiguracje?.DaneDomyslne != null)
                    {
                        // Try to get the standard PZ configuration (without VAT in name)
                        pzKonfiguracja = konfiguracje.DaneDomyslne.PrzyjecieZewnetrzne;
                        string configSymbol = pzKonfiguracja?.Symbol?.ToString() ?? "default";
                        _logger.LogInformation("Using PZ configuration: {Config}", (object)configSymbol);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Could not get PZ configuration: {Error}. Falling back to standard creation.", ex.Message);
                }

                // A named branch: the document is created in it outright (RequestBranch); otherwise as before.
                var inBranch = RequestBranch.Create(_sferaService.GetSfera(), branch, warehouse?.Symbol, RequestBranch.Kind.ExternalReceipt);
                if (inBranch.Refusal != null)
                {
                    return (false, null, inBranch.Refusal, new List<string> { inBranch.Refusal });
                }

                // Try to create document using configuration to avoid VAT initialization issues
                dynamic pz;
                Exception? firstAttemptError = null;
                try
                {
                    if (inBranch.Document != null)
                    {
                        pz = inBranch.Document;
                        _logger.LogInformation("Created PZ in branch {Branch} (branchSymbol)", branch.Branch);
                    }
                    else if (pzKonfiguracja != null)
                    {
                        // Use Utworz(Konfiguracja) - may avoid some VAT loading paths
                        pz = przyjecia.Utworz(pzKonfiguracja);
                        _logger.LogInformation("Created PZ using Utworz(Konfiguracja)");
                    }
                    else
                    {
                        // Fallback to standard method
                        pz = przyjecia.UtworzPrzyjecieZewnetrzne();
                        _logger.LogInformation("Created PZ using UtworzPrzyjecieZewnetrzne()");
                    }
                }
                catch (Exception createEx)
                {
                    firstAttemptError = createEx;
                    // Check if this is the TransakcjaVAT EF6 error
                    bool isVatError = createEx.ToString().Contains("TransakcjaVAT") ||
                                      createEx.ToString().Contains("IdWInstancji") ||
                                      createEx.ToString().Contains("Byte[]");

                    if (isVatError)
                    {
                        _logger.LogError(createEx, "EF6 TransakcjaVAT materialization error during PZ creation. " +
                            "This is likely caused by SDK/database version mismatch. " +
                            "Ensure SDK v59 DLLs are deployed and server was restarted.");

                        // Return specific error for VAT issue
                        return (false, null,
                            "PZ creation failed due to EF6 TransakcjaVAT error. " +
                            "This is caused by SDK/database version mismatch (column WystepowanieFakturKsef). " +
                            "Ensure SDK v59 DLLs are deployed and application was restarted.",
                            new List<string> { ServerError.Logged(_logger, createEx, "[PZ] Creating the document") });
                    }

                    // If configuration-based creation fails with different error, try standard method
                    _logger.LogWarning("Utworz(Konfiguracja) failed: {Error}. Trying UtworzPrzyjecieZewnetrzne().", createEx.Message);
                    try
                    {
                        pz = przyjecia.UtworzPrzyjecieZewnetrzne();
                        _logger.LogInformation("Created PZ using UtworzPrzyjecieZewnetrzne() as fallback");
                    }
                    catch (Exception fallbackEx)
                    {
                        // Both methods failed
                        _logger.LogError(fallbackEx, "Both PZ creation methods failed. First error: {FirstError}",
                            firstAttemptError?.Message);

                        bool isFallbackVatError = fallbackEx.ToString().Contains("TransakcjaVAT") ||
                                                  fallbackEx.ToString().Contains("IdWInstancji");

                        if (isFallbackVatError)
                        {
                            return (false, null,
                                "PZ creation failed due to EF6 TransakcjaVAT error. " +
                                "This is caused by SDK/database version mismatch. " +
                                "Ensure SDK v59 DLLs are deployed and application was restarted.",
                                new List<string> { ServerError.Logged(_logger, fallbackEx, "[PZ] Creating the document the standard way") });
                        }

                        throw; // Re-throw for outer handler
                    }
                }

                using (pz)
                {
                    // WORKAROUND: Try to disable financial aspect to prevent VAT transaction loading
                    // This may help avoid the EF6 materialization error on TransakcjaVAT.IdWInstancji
                    try
                    {
                        // Try setting on Dane
                        pz.Dane.PosiadaAspektFinansowy = false;
                        _logger.LogInformation("Set PosiadaAspektFinansowy=false on Dane");
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug("Could not set PosiadaAspektFinansowy on Dane: {Error}", ex.Message);
                    }

                    try
                    {
                        // Try setting on Dokument
                        pz.Dokument.PosiadaAspektFinansowy = false;
                        _logger.LogInformation("Set PosiadaAspektFinansowy=false on Dokument");
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug("Could not set PosiadaAspektFinansowy on Dokument: {Error}", ex.Message);
                    }

                    // SDK Pattern: Set contractor (Dostawca) using PodmiotyDokumentu
                    if (SetPZContractor((object)pz, request.ContractorSymbol, request.ContractorNIP, request.ContractorId) is { } contractorRefusal)
                    {
                        return (false, null, contractorRefusal, new List<string> { contractorRefusal });
                    }

                    // CRITICAL: Set warehouse on Dokument (not Dane!) - required for document numbering (e.g., "PZ MG/2026/01/1")
                    if (warehouse != null)
                    {
                        pz.Dokument.Magazyn = warehouse;
                    }

                    // CRITICAL: Set date BEFORE reserving number (number depends on date!)
                    if (request.IssueDate.HasValue)
                    {
                        _logger.LogInformation("Setting PZ IssueDate to: {Date}", request.IssueDate.Value);
                        pz.Dane.DataWydaniaWystawienia = request.IssueDate.Value;
                        pz.Dane.DataWprowadzenia = request.IssueDate.Value;
                    }

                    if (RequestBranch.Check(branch, (object)pz.Dane, RequestBranch.Kind.ExternalReceipt, "before the number", _logger) is { } branchRefusal)
                    {
                        return (false, null, branchRefusal, new List<string> { branchRefusal });
                    }

                    // Reserve number AFTER setting date (number format includes year/month)
                    // Only if ReserveNumber flag is true - otherwise number is auto-assigned during Zapisz()
                    // Given back on every way out that surely saved nothing; kept when Zapisz() threw (NumberReservation).
                    using var reservation = new NumberReservation(() => ReservedNumberRelease.Release((object)pz, "PZ", _logger));
                    if (request.ReserveNumber)
                    {
                        pz.ZarezerwujNumer();
                        reservation.Reserved();
                        _logger.LogInformation("Reserved PZ number: {Number}", (string?)pz.PodajPodgladNumeru()?.ToString() ?? "");
                    }
                    else
                    {
                        _logger.LogInformation("PZ number will be auto-assigned during save (preview: {Number})", (string?)pz.PodajPodgladNumeru()?.ToString() ?? "Auto");
                    }

                    if (!string.IsNullOrEmpty(request.RelatedDocumentNumber))
                    {
                        // NumerZewnetrzny - correct property name for external document number
                        try
                        {
                            pz.Dane.NumerZewnetrzny = request.RelatedDocumentNumber;
                            _logger.LogInformation("Set NumerZewnetrzny: {Value}", request.RelatedDocumentNumber);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Could not set NumerZewnetrzny");
                            const string numberRefusal = "relatedDocumentNumber: Nexo did not take the number; nothing was saved.";
                            return (false, null, numberRefusal, new List<string> { numberRefusal });
                        }
                    }

                    // CRITICAL for VAT: Set external document date (DataDokumentuZewnetrznego)
                    // This date is used for VAT settlement period and is required for PZ with financial aspect.
                    // A requested externalDocumentDate is refused above (FieldsNotApplied): no member is known to hold it.
                    var externalDocDate = request.IssueDate ?? DateTime.Now;
                    try
                    {
                        // Try setting DataDokumentuZewnetrznego (primary property name)
                        pz.Dane.DataDokumentuZewnetrznego = externalDocDate;
                        _logger.LogInformation("Set DataDokumentuZewnetrznego: {Date}", externalDocDate);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug("Could not set DataDokumentuZewnetrznego: {Error}", ex.Message);
                        // Try alternative property names
                        try
                        {
                            pz.Dane.DataZewnetrzna = externalDocDate;
                            _logger.LogInformation("Set DataZewnetrzna (alternative): {Date}", externalDocDate);
                        }
                        catch
                        {
                            try
                            {
                                pz.Dane.DataOtrzymania = externalDocDate;
                                _logger.LogInformation("Set DataOtrzymania (alternative): {Date}", externalDocDate);
                            }
                            catch
                            {
                                _logger.LogWarning("Could not set external document date on PZ");
                            }
                        }
                    }

                    if (!string.IsNullOrEmpty(request.Notes))
                    {
                        pz.Dane.Uwagi = request.Notes;
                    }

                    // CRITICAL: Validate ALL products exist before adding any items
                    if (request.Items != null && request.Items.Any())
                    {
                        var missingProducts = ValidateProductsExist(request.Items);
                        if (missingProducts.Any())
                        {
                            _logger.LogWarning("PZ creation failed - {Count} product(s) not found: {Products}",
                                (object)missingProducts.Count, (object)string.Join(", ", missingProducts));
                            var errorList = new List<string>
                            {
                                $"Cannot create document - the following products were not found: {string.Join(", ", missingProducts)}"
                            };
                            return (false, null, "Products not found - document not created", errorList);
                        }
                        var unitErrors = ValidateRequestedUnits(request.Items);
                        if (unitErrors.Any())
                        {
                            _logger.LogWarning("Document creation failed - unknown units: {Errors}", (object)string.Join("; ", unitErrors));
                            return (false, null, "Unknown unit of measure - document not created", unitErrors);
                        }
                    }

                    // Add items using SDK pattern (symbol first, then fallback)
                    var priced = new List<PricedLine>();
                    var failures = new List<InterWarehouseTransferRules.ItemFailure>();
                    AddWarehouseDocumentItemsById((object)pz, request.Items, failures, priced);
                    if (failures.Count > 0)
                    {
                        return (false, null, LinesNotAdded, InterWarehouseTransferRules.ItemErrors(failures));
                    }

                    // SDK Pattern: Przelicz() before Zapisz()
                    pz.Przelicz();
                    _logger.LogInformation("PZ recalculated before save");

                    var prices = ReadPrices(priced);
                    var priceRefusals = RequestedReceiptPriceRules.Refusals(prices);
                    if (priceRefusals.Count > 0)
                    {
                        return (false, null, PriceNotKept, priceRefusals);
                    }

                    if (RequestBranch.Check(branch, (object)pz.Dane, RequestBranch.Kind.ExternalReceipt, "before Zapisz()", _logger) is { } saveBranchRefusal)
                    {
                        return (false, null, saveBranchRefusal, new List<string> { saveBranchRefusal });
                    }

                    reservation.SaveAttempted();
                    if ((bool)pz.Zapisz())
                    {
                        reservation.Saved();
                        string docNumber = pz.PodajPodgladNumeru()?.ToString() ?? "";
                        int docId = (int)pz.Dokument.Id;
                        _logger.LogInformation("Created PZ {Number}, Id={Id}", docNumber, docId);

                        return (true, MapPZToDto(pz.Dane), CreatedMessage("PZ created successfully", prices), new List<string>());
                    }
                    else
                    {
                        reservation.NotSaved();
                        var errors = GetBusinessObjectErrors(pz);
                        return (false, null, "Failed to create PZ", errors);
                    }
                }
            });

            if (result.Success)
            {
                return CreatedAtAction(nameof(GetWarehouseDocuments), ApiResponse<WarehouseDocumentDto>.Ok(result.Data!, result.Message));
            }
            else if (result.Errors.Any())
            {
                return BadRequest(ApiResponse<WarehouseDocumentDto>.Error(result.Message, result.Errors));
            }
            else
            {
                return StatusCode(500, ApiResponse<WarehouseDocumentDto>.Error(result.Message));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating PZ");
            return StatusCode(500, ApiResponse<WarehouseDocumentDto>.Error("Error creating PZ", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Create internal consumption (RW - Rozchód wewnętrzny)
    /// </summary>
    /// <remarks>
    /// IMPORTANT: This endpoint requires WindowsFormsSynchronizationContext on the SDK thread.
    /// The document creation pattern is:
    /// 1. Set warehouse on Dokument.Magazyn
    /// 2. Call ZarezerwujNumer() to reserve document number
    /// 3. Add items using Pozycje.Dodaj(towarId)
    /// 4. Call Zapisz() to save
    /// </remarks>
    [HttpPost("rw")]
    [AppliesRequestBranch]
    public async Task<ActionResult<ApiResponse<WarehouseDocumentDto>>> CreateRW([FromBody] CreateWarehouseDocumentRequest request)
    {
        try
        {
            // The branch to create the document in: branchSymbol when the API key may name it (RequestBranch).
            var branch = RequestBranch.Apply(HttpContext, request.BranchSymbol);
            if (branch.Refusal != null)
            {
                return BadRequest(ApiResponse<WarehouseDocumentDto>.Error(branch.Refusal, new List<string> { branch.Refusal }));
            }

            var withoutProduct = LinesWithoutAProduct(request.Items);
            if (withoutProduct.Count > 0)
            {
                return BadRequest(ApiResponse<WarehouseDocumentDto>.Error(LinesNotAdded, withoutProduct));
            }

            var notApplied = FieldsNotApplied("POST /api/warehouse-documents/rw", request, FieldsOfExternalDocuments(request));
            if (notApplied.Count > 0)
            {
                return BadRequest(ApiResponse<WarehouseDocumentDto>.Error(NotApplied, notApplied));
            }

            // Validate stock availability for outgoing document
            // NOTE: Stock validation only works for current-date documents.
            // For historical documents, the SDK validates during Zapisz() using historical stock levels.
            bool isHistoricalDocument = request.IssueDate.HasValue && request.IssueDate.Value.Date < DateTime.Today.AddDays(-7);

            if (!isHistoricalDocument && request.Items != null && request.Items.Any() && !string.IsNullOrEmpty(request.WarehouseSymbol))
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
                    _logger.LogWarning("RW creation failed - insufficient stock: {Errors}", string.Join("; ", stockValidation.Errors));
                    return BadRequest(ApiResponse<WarehouseDocumentDto>.Error("Insufficient stock for RW", stockValidation.Errors));
                }
            }
            else if (isHistoricalDocument)
            {
                _logger.LogInformation("RW with historical date {Date} - skipping current stock validation, SDK will validate historical stock", request.IssueDate);
            }

            // Use thread-safe execution - EF6 is NOT thread-safe
            var result = await _sferaService.ExecuteWithLockAsync<(bool Success, WarehouseDocumentDto? Data, string Message, List<string> Errors)>(() =>
            {
                var rozchody = _sferaService.GetManager("RozchodyWewnetrzne");
                if (rozchody == null)
                {
                    return (false, null, "Failed to get RozchodyWewnetrzne manager", new List<string>());
                }

                // An unknown warehouse refuses the RW before it is created (it used to go to the default warehouse).
                var warehouseErrors = new List<string>();
                var warehouse = CustomerOrderCreator.ResolveWarehouse(_sferaService.GetSfera(), request.WarehouseSymbol, warehouseErrors);
                if (warehouseErrors.Count > 0)
                {
                    return (false, null, UnknownWarehouse, warehouseErrors);
                }

                // Get default configuration
                var konfiguracje = _sferaService.GetManager("Konfiguracje");
                dynamic? konfig = konfiguracje?.DaneDomyslne?.RozchodWewnetrzny;

                // A named branch: the document is created in it outright (RequestBranch); otherwise as before.
                var inBranch = RequestBranch.Create(_sferaService.GetSfera(), branch, warehouse?.Symbol, RequestBranch.Kind.InternalIssue);
                if (inBranch.Refusal != null)
                {
                    return (false, null, inBranch.Refusal, new List<string> { inBranch.Refusal });
                }

                using (var rw = inBranch.Document ?? (konfig != null ? rozchody.Utworz(konfig) : rozchody.Utworz()))
                {
                    // CRITICAL: Set warehouse on Dokument (not Dane!) - required for document numbering (e.g., "RW MG/2026/01/1")
                    if (warehouse != null)
                    {
                        rw.Dokument.Magazyn = warehouse;
                    }

                    // CRITICAL: Set date BEFORE reserving number (number depends on date!)
                    if (request.IssueDate.HasValue)
                    {
                        _logger.LogInformation("Setting RW IssueDate to: {Date}", request.IssueDate.Value);

                        // Log available properties on both Dane and Dokument for debugging
                        var daneType = ((object)rw.Dane).GetType();
                        var daneProps = daneType.GetProperties()
                            .Where(p => p.Name.Contains("Data") || p.Name.Contains("Date"))
                            .Select(p => $"Dane.{p.Name}")
                            .ToList();

                        var dokType = ((object)rw.Dokument).GetType();
                        var dokProps = dokType.GetProperties()
                            .Where(p => p.Name.Contains("Data") || p.Name.Contains("Date"))
                            .Select(p => $"Dokument.{p.Name}")
                            .ToList();

                        _logger.LogInformation("RW date properties: {Props}", string.Join(", ", daneProps.Concat(dokProps)));

                        // Set both issue date AND entry date (for numbering)
                        // DataWydaniaWystawienia = display/issue date
                        // DataWprowadzenia = entry date (may affect numbering)
                        try
                        {
                            rw.Dane.DataWydaniaWystawienia = request.IssueDate.Value;
                            _logger.LogInformation("Direct assignment Dane.DataWydaniaWystawienia: Success");
                        }
                        catch (Exception ex)
                        {
                            _logger.LogInformation("Direct assignment Dane.DataWydaniaWystawienia: Failed - {Error}", ex.Message);
                        }

                        // Also set DataWprowadzenia (entry date) - this may affect document numbering
                        try
                        {
                            rw.Dane.DataWprowadzenia = request.IssueDate.Value;
                            _logger.LogInformation("Direct assignment Dane.DataWprowadzenia: Success");
                        }
                        catch (Exception ex)
                        {
                            _logger.LogInformation("Direct assignment Dane.DataWprowadzenia: Failed - {Error}", ex.Message);
                        }

                        // Try on Dokument as well
                        try
                        {
                            rw.Dokument.DataWydaniaWystawienia = request.IssueDate.Value;
                            _logger.LogInformation("Direct assignment Dokument.DataWydaniaWystawienia: Success");
                        }
                        catch (Exception ex)
                        {
                            _logger.LogInformation("Direct assignment Dokument.DataWydaniaWystawienia: Failed - {Error}", ex.Message);
                        }
                    }

                    if (RequestBranch.Check(branch, (object)rw.Dane, RequestBranch.Kind.InternalIssue, "before the number", _logger) is { } branchRefusal)
                    {
                        return (false, null, branchRefusal, new List<string> { branchRefusal });
                    }

                    // Reserve number AFTER setting date (number format includes year/month)
                    // Only if ReserveNumber flag is true - otherwise number is auto-assigned during Zapisz()
                    // Given back on every way out that surely saved nothing; kept when Zapisz() threw (NumberReservation).
                    using var reservation = new NumberReservation(() => ReservedNumberRelease.Release((object)rw, "RW", _logger));
                    if (request.ReserveNumber)
                    {
                        rw.ZarezerwujNumer();
                        reservation.Reserved();
                        _logger.LogInformation("Reserved RW number: {Number}", (string?)rw.PodajPodgladNumeru()?.ToString() ?? "");
                    }
                    else
                    {
                        _logger.LogInformation("RW number will be auto-assigned during save (preview: {Number})", (string?)rw.PodajPodgladNumeru()?.ToString() ?? "Auto");
                    }

                    if (!string.IsNullOrEmpty(request.Notes))
                    {
                        bool notesSet = DynamicPropertyHelper.TrySetProperty(rw.Dane, "Uwagi", request.Notes);
                        _logger.LogInformation("TrySetProperty Uwagi: {Result}", notesSet);
                    }

                    // CRITICAL: Validate ALL products exist before adding any items
                    if (request.Items != null && request.Items.Any())
                    {
                        var missingProducts = ValidateProductsExist(request.Items);
                        if (missingProducts.Any())
                        {
                            _logger.LogWarning("RW creation failed - {Count} product(s) not found: {Products}",
                                (object)missingProducts.Count, (object)string.Join(", ", missingProducts));
                            var errorList = new List<string>
                            {
                                $"Cannot create document - the following products were not found: {string.Join(", ", missingProducts)}"
                            };
                            return (false, null, "Products not found - document not created", errorList);
                        }
                        var unitErrors = ValidateRequestedUnits(request.Items);
                        if (unitErrors.Any())
                        {
                            _logger.LogWarning("Document creation failed - unknown units: {Errors}", (object)string.Join("; ", unitErrors));
                            return (false, null, "Unknown unit of measure - document not created", unitErrors);
                        }
                    }

                    // A back-dated RW: today's quantity reservations must not block the stock of its own date
                    // (QuantityReservationBypass). Lifted before the lines go in, then checked on the document's own
                    // lines and warehouse: kept only while the reservations keep their stock today.
                    bool reservationBlockLifted = QuantityReservationBypass.Applies(request.IssueDate, DateTime.Today)
                        && QuantityReservationBypass.SetLifted((object)rw, true);

                    // Today's stock is read before the lines go in: adding a line disposes its stock.
                    Dictionary<int, QuantityReservationBypass.StockToday>? stockBeforeLines = reservationBlockLifted
                        ? ReadStockBeforeLines((InsERT.Moria.ModelDanych.Dokument)rw.Dokument, request.Items ?? new())
                        : null;

                    // Add items using product ID (all validated to exist)
                    var failures = new List<InterWarehouseTransferRules.ItemFailure>();
                    AddWarehouseDocumentItemsById((object)rw, request.Items, failures);
                    if (failures.Count > 0)
                    {
                        return (false, null, LinesNotAdded, InterWarehouseTransferRules.ItemErrors(failures));
                    }

                    if (reservationBlockLifted)
                    {
                        var (lines, unreadable) = QuantityReservationBypass.Read((InsERT.Moria.ModelDanych.Dokument)rw.Dokument, stockBeforeLines!);
                        var (outcome, details) = QuantityReservationBypass.Decide(lines, unreadable);
                        if (outcome == QuantityReservationBypass.Outcome.KeepBlock && !QuantityReservationBypass.SetLifted((object)rw, false))
                        {
                            (outcome, details) = (QuantityReservationBypass.Outcome.Refuse,
                                new List<string> { "The quantity-reservation block could not be put back" });
                        }

                        if (outcome == QuantityReservationBypass.Outcome.Refuse)
                        {
                            _logger.LogWarning("RW dated {Date:yyyy-MM-dd} refused, quantity reservations today: {Details}",
                                request.IssueDate, string.Join("; ", details));
                            return (false, null, "The back-dated RW would take stock that today's quantity reservations need, or a line could not be checked - document not created", details);
                        }

                        if (outcome == QuantityReservationBypass.Outcome.Lift)
                        {
                            _logger.LogWarning("RW dated {Date:yyyy-MM-dd}: quantity-reservation block lifted for {Products}",
                                request.IssueDate, string.Join(", ", details));
                        }
                    }

                    _logger.LogInformation("RW: Calling Zapisz() with {Count} positions", request.Items?.Count ?? 0);

                    if (RequestBranch.Check(branch, (object)rw.Dane, RequestBranch.Kind.InternalIssue, "before Zapisz()", _logger) is { } saveBranchRefusal)
                    {
                        return (false, null, saveBranchRefusal, new List<string> { saveBranchRefusal });
                    }

                    reservation.SaveAttempted();
                    try
                    {
                        bool saveResult = (bool)rw.Zapisz();
                        _logger.LogInformation("RW Zapisz() returned: {Result}", saveResult);

                        if (saveResult)
                        {
                            reservation.Saved();
                            string docNumber = rw.PodajPodgladNumeru()?.ToString() ?? "";
                            int docId = (int)rw.Dokument.Id;
                            _logger.LogInformation("Created RW {Number}, Id={Id}", docNumber, docId);

                            return (true, MapRWToDto(rw), "RW created successfully", new List<string>());
                        }
                        else
                        {
                            reservation.NotSaved();
                            List<string> errors = GetBusinessObjectErrors(rw);
                            _logger.LogWarning("RW Zapisz() failed. InvalidData errors: {Errors}", (object)string.Join("; ", errors));

                            // Try to get more error details from different sources
                            try
                            {
                                var validationErrors = rw.WalidujDane();
                                if (validationErrors != null)
                                {
                                    foreach (var err in validationErrors)
                                    {
                                        string errStr = (string)(err?.ToString() ?? "Unknown validation error");
                                        _logger.LogWarning("RW validation error: {Error}", (object)errStr);
                                        if (!errors.Contains(errStr))
                                            errors.Add(errStr);
                                    }
                                }
                            }
                            catch (Exception vex)
                            {
                                _logger.LogInformation("Could not call WalidujDane: {Error}", (object)vex.Message);
                            }

                            // Add context for historical documents
                            string message = "Failed to create RW";
                            if (isHistoricalDocument)
                            {
                                message = $"Failed to create RW for historical date {request.IssueDate:yyyy-MM-dd}. Products may not have had sufficient stock on that date.";
                            }

                            return (false, null, message, errors);
                        }
                    }
                    catch (Exception saveEx)
                    {
                        _logger.LogError(saveEx, "RW Zapisz() threw exception");
                        // Validation messages go back (400); a failure without them (SQL timeout, deadlock) is a 500:
                        // the client can tell a refusal from a transient error. The exception text stays in the log.
                        var saveErrors = ((object)rw) is InsERT.Mox.ObiektyBiznesowe.IObiektBiznesowy rwObject
                            ? SdkErrors.Of(rwObject)
                            : new List<string>();
                        return (false, null, "RW save failed; the bridge log has the details", saveErrors);
                    }
                }
            });

            if (result.Success)
            {
                return CreatedAtAction(nameof(GetWarehouseDocuments), ApiResponse<WarehouseDocumentDto>.Ok(result.Data!, result.Message));
            }
            else if (result.Errors.Any())
            {
                return BadRequest(ApiResponse<WarehouseDocumentDto>.Error(result.Message, result.Errors));
            }
            else
            {
                return StatusCode(500, ApiResponse<WarehouseDocumentDto>.Error(result.Message));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating RW");
            return StatusCode(500, ApiResponse<WarehouseDocumentDto>.Error("Error creating RW", ServerError.Details(HttpContext)));
        }
    }


    /// <summary>
    /// Create an internal issue (RW) that realizes a customer order (ZK) - the SDK links the RW lines to the order lines
    /// so the order's realization state is updated (IRozchodWewnetrzny.WypelnijNaPodstawieZK).
    /// Pass LineIds to realize only selected order lines; omit to realize the whole order.
    /// </summary>
    [HttpPost("rw/from-order")]
    [ProducesResponseType(typeof(ApiResponse<WarehouseDocumentDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<WarehouseDocumentDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<WarehouseDocumentDto>), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<WarehouseDocumentDto>>> CreateRWFromOrder([FromBody] CreateRwFromOrderRequest request)
    {
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync<(string Status, WarehouseDocumentDto? Data, string Message, List<string> Errors)>(() =>
            {
                var zamowienia = _sferaService.GetManager("ZamowieniaOdKlientow");
                var rozchody = _sferaService.GetManager("RozchodyWewnetrzne");
                if (zamowienia == null || rozchody == null)
                {
                    return ("error", null, "Failed to get ZamowieniaOdKlientow/RozchodyWewnetrzne manager", new List<string>());
                }

                dynamic? order = DynamicPropertyHelper.FindById(zamowienia, request.OrderId);
                if (order == null)
                {
                    return ("notFound", null, $"Customer order with ID {request.OrderId} not found", new List<string>());
                }

                // The requested warehouse, else the order's; an unknown requested one refuses the RW before it is created.
                var warehouseErrors = new List<string>();
                var warehouse = CustomerOrderCreator.ResolveWarehouse(_sferaService.GetSfera(), request.WarehouseSymbol, warehouseErrors);
                if (warehouseErrors.Count > 0)
                {
                    return ("badRequest", null, UnknownWarehouse, warehouseErrors);
                }

                warehouse ??= CustomerOrderCreator.ResolveWarehouse(
                    _sferaService.GetSfera(), (string?)DynamicPropertyHelper.GetString(order, "Magazyn", "Symbol"), new List<string>());

                // Selected order lines (typed PozycjaDokumentu[] so the SDK overload IEnumerable<PozycjaDokumentu> binds)
                var selected = new List<object>();
                foreach (var pozycja in order.Pozycje)
                {
                    if (request.LineIds == null || request.LineIds.Count == 0 || request.LineIds.Contains(DynamicPropertyHelper.GetId(pozycja)))
                    {
                        selected.Add(pozycja);
                    }
                }
                if (selected.Count == 0)
                {
                    return ("badRequest", null, "None of the requested LineIds belong to the order", new List<string>());
                }

                Type? pozycjaType = null;
                Type? parametryType = null;
                Type? metodaType = null;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm.FullName?.Contains("InsERT.Moria") != true) continue;
                    pozycjaType ??= asm.GetType("InsERT.Moria.ModelDanych.PozycjaDokumentu");
                    parametryType ??= asm.GetType("InsERT.Moria.Dokumenty.Logistyka.ParametryGrupowaniaPodstawowe");
                    metodaType ??= asm.GetType("InsERT.Moria.Dokumenty.Logistyka.MetodaGrupowaniaPozycji");
                }
                if (pozycjaType == null || parametryType == null || metodaType == null)
                {
                    return ("error", null, "SDK types for order realization not found (PozycjaDokumentu / ParametryGrupowaniaPodstawowe)", new List<string>());
                }

                var pozycjeArray = Array.CreateInstance(pozycjaType, selected.Count);
                for (int i = 0; i < selected.Count; i++)
                {
                    pozycjeArray.SetValue(selected[i], i);
                }

                dynamic parametry = Activator.CreateInstance(parametryType)!;
                string metodaName = request.ConsolidationMethod switch
                {
                    PositionConsolidationMethod.ConsolidateByUnit => "KonsolidacjaWJednostceMiary",
                    PositionConsolidationMethod.ConsolidateIgnoreUnit => "KonsolidacjaBezWzgleduNaJednostkeMiary",
                    PositionConsolidationMethod.ConsolidateByUnitAndPrice => "KonsolidacjaWJednostceMiaryICenie",
                    _ => "BezKonsolidacji"
                };
                parametryType.GetProperty("MetodaGrupowaniaPozycji")?.SetValue(parametry, Enum.Parse(metodaType, metodaName));

                var konfiguracje = _sferaService.GetManager("Konfiguracje");
                dynamic? konfig = konfiguracje?.DaneDomyslne?.RozchodWewnetrzny;
                using (var rw = konfig != null ? rozchody.Utworz(konfig) : rozchody.Utworz())
                {
                    // Warehouse: explicit request (checked above) > order's warehouse
                    if (warehouse != null)
                    {
                        rw.Dokument.Magazyn = warehouse;
                    }

                    if (request.IssueDate.HasValue)
                    {
                        DynamicPropertyHelper.TrySetProperty(rw.Dane, "DataWydaniaWystawienia", request.IssueDate.Value);
                    }

                    try
                    {
                        // (dynamic) cast: the binder would otherwise use the static type System.Array, which does not
                        // convert to the SDK's IEnumerable<PozycjaDokumentu> parameter (RuntimeBinderException).
                        rw.WypelnijNaPodstawieZK((dynamic)pozycjeArray, order, parametry);
                    }
                    catch (Exception fillEx)
                    {
                        _logger.LogError(fillEx, "RW from order {OrderId}: WypelnijNaPodstawieZK failed", request.OrderId);
                        // As the save path: validation messages of the RW go back (400), a failure without them is a
                        // 500, and the exception text stays in the log.
                        var fillErrors = ((object)rw) is InsERT.Mox.ObiektyBiznesowe.IObiektBiznesowy fillObject
                            ? SdkErrors.Of(fillObject)
                            : new List<string>();
                        if (fillErrors.Count > 0)
                        {
                            return ("badRequest", null, "Cannot realize order into RW", fillErrors);
                        }

                        return ("error", null, "Cannot realize order into RW; the bridge log has the details", new List<string>());
                    }

                    if (!string.IsNullOrEmpty(request.Notes))
                    {
                        DynamicPropertyHelper.TrySetProperty(rw.Dane, "Uwagi", request.Notes);
                    }
                    // Given back on every way out that surely saved nothing; kept when Zapisz() threw (NumberReservation).
                    using var reservation = new NumberReservation(() => ReservedNumberRelease.Release((object)rw, "RW", _logger));
                    if (request.ReserveNumber)
                    {
                        rw.ZarezerwujNumer();
                        reservation.Reserved();
                    }

                    try
                    {
                        rw.Przelicz();
                    }
                    catch (Exception recalcEx)
                    {
                        _logger.LogDebug("RW from order: Przelicz() failed: {Msg}", (object)recalcEx.Message);
                    }

                    bool saved;
                    reservation.SaveAttempted();
                    try
                    {
                        saved = (bool)rw.Zapisz();
                    }
                    catch (Exception saveEx)
                    {
                        _logger.LogError(saveEx, "RW from customer order {OrderId}: Zapisz() threw exception", request.OrderId);
                        // As in CreateRW: validation messages go back (400), a failure without them is a 500, and the
                        // exception text stays in the log.
                        var saveErrors = ((object)rw) is InsERT.Mox.ObiektyBiznesowe.IObiektBiznesowy rwObject
                            ? SdkErrors.Of(rwObject)
                            : new List<string>();
                        if (saveErrors.Count > 0)
                        {
                            return ("badRequest", null, "Failed to create RW from customer order", saveErrors);
                        }

                        return ("error", null, "RW save failed; the bridge log has the details", new List<string>());
                    }

                    if (saved)
                    {
                        reservation.Saved();
                        _logger.LogInformation("Created RW {Number} from customer order {OrderId} ({Lines} lines)",
                            (string?)rw.PodajPodgladNumeru()?.ToString() ?? "", request.OrderId, selected.Count);
                        return ("ok", MapRWToDto(rw), "RW created from customer order", new List<string>());
                    }

                    reservation.NotSaved();
                    List<string> errors = GetBusinessObjectErrors(rw);
                    return ("badRequest", null, "Failed to create RW from customer order", errors);
                }
            });

            if (result.Status == "ok")
            {
                return CreatedAtAction(nameof(GetWarehouseDocuments), ApiResponse<WarehouseDocumentDto>.Ok(result.Data!, result.Message));
            }
            if (result.Status == "notFound")
            {
                return NotFound(ApiResponse<WarehouseDocumentDto>.Error(result.Message));
            }
            if (result.Status == "badRequest")
            {
                return BadRequest(ApiResponse<WarehouseDocumentDto>.Error(result.Message, result.Errors));
            }
            return StatusCode(500, ApiResponse<WarehouseDocumentDto>.Error(result.Message, result.Errors));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating RW from customer order {OrderId}", request.OrderId);
            return StatusCode(500, ApiResponse<WarehouseDocumentDto>.Error(
                "Error creating RW from customer order; the bridge log has the details", new List<string>()));
        }
    }

    /// <summary>
    /// Create internal receipt (PW - Przychód wewnętrzny)
    /// </summary>
    /// <remarks>
    /// IMPORTANT: This endpoint requires WindowsFormsSynchronizationContext on the SDK thread.
    /// The document creation pattern is:
    /// 1. Set warehouse on Dokument.Magazyn
    /// 2. Call ZarezerwujNumer() to reserve document number
    /// 3. Add items using Pozycje.Dodaj(towarId)
    /// 4. Call Zapisz() to save
    ///
    /// <c>priceNet</c> is the net unit price the line is saved at: Nexo's automatic discount is taken off the line. When Nexo
    /// still computes another price, nothing is saved and the 400 names the line, both prices and the discount
    /// (<see cref="RequestedReceiptPriceRules"/>). Nexo's rounding to 2 or more decimals is accepted and named in
    /// <c>message</c>. A line without <c>priceNet</c> keeps Nexo's own price and discount.
    /// </remarks>
    [HttpPost("pw")]
    [AppliesRequestBranch]
    public async Task<ActionResult<ApiResponse<WarehouseDocumentDto>>> CreatePW([FromBody] CreateWarehouseDocumentRequest request)
    {
        try
        {
            // The branch to create the document in: branchSymbol when the API key may name it (RequestBranch).
            var branch = RequestBranch.Apply(HttpContext, request.BranchSymbol);
            if (branch.Refusal != null)
            {
                return BadRequest(ApiResponse<WarehouseDocumentDto>.Error(branch.Refusal, new List<string> { branch.Refusal }));
            }

            var withoutProduct = LinesWithoutAProduct(request.Items);
            if (withoutProduct.Count > 0)
            {
                return BadRequest(ApiResponse<WarehouseDocumentDto>.Error(LinesNotAdded, withoutProduct));
            }

            var notApplied = FieldsNotApplied("POST /api/warehouse-documents/pw", request, FieldsOfExternalDocuments(request));
            if (notApplied.Count > 0)
            {
                return BadRequest(ApiResponse<WarehouseDocumentDto>.Error(NotApplied, notApplied));
            }

            // Use thread-safe execution - EF6 is NOT thread-safe
            var result = await _sferaService.ExecuteWithLockAsync<(bool Success, WarehouseDocumentDto? Data, string Message, List<string> Errors)>(() =>
            {
                var przychody =_sferaService.GetManager("PrzychodyWewnetrzne");
                if (przychody == null)
                {
                    return (false, null, "Failed to get PrzychodyWewnetrzne manager", new List<string>());
                }

                // An unknown warehouse refuses the PW before it is created (it used to go to the default warehouse).
                var warehouseErrors = new List<string>();
                var warehouse = CustomerOrderCreator.ResolveWarehouse(_sferaService.GetSfera(), request.WarehouseSymbol, warehouseErrors);
                if (warehouseErrors.Count > 0)
                {
                    return (false, null, UnknownWarehouse, warehouseErrors);
                }

                // Get default configuration
                var konfiguracje = _sferaService.GetManager("Konfiguracje");
                dynamic? konfig = konfiguracje?.DaneDomyslne?.PrzychodWewnetrzny;

                // A named branch: the document is created in it outright (RequestBranch); otherwise as before.
                var inBranch = RequestBranch.Create(_sferaService.GetSfera(), branch, warehouse?.Symbol, RequestBranch.Kind.InternalReceipt);
                if (inBranch.Refusal != null)
                {
                    return (false, null, inBranch.Refusal, new List<string> { inBranch.Refusal });
                }

                using (var pw = inBranch.Document ?? (konfig != null ? przychody.Utworz(konfig) : przychody.Utworz()))
                {
                    // CRITICAL: Set warehouse on Dokument (not Dane!) - required for document numbering (e.g., "PW MG/2026/01/1")
                    if (warehouse != null)
                    {
                        pw.Dokument.Magazyn = warehouse;
                    }

                    // CRITICAL: Set date BEFORE reserving number (number depends on date!)
                    if (request.IssueDate.HasValue)
                    {
                        _logger.LogInformation("Setting PW IssueDate to: {Date}", request.IssueDate.Value);

                        // Log available properties on both Dane and Dokument for debugging
                        var daneType = ((object)pw.Dane).GetType();
                        var daneProps = daneType.GetProperties()
                            .Where(p => p.Name.Contains("Data") || p.Name.Contains("Date"))
                            .Select(p => $"Dane.{p.Name}")
                            .ToList();

                        var dokType = ((object)pw.Dokument).GetType();
                        var dokProps = dokType.GetProperties()
                            .Where(p => p.Name.Contains("Data") || p.Name.Contains("Date"))
                            .Select(p => $"Dokument.{p.Name}")
                            .ToList();

                        _logger.LogInformation("PW date properties: {Props}", string.Join(", ", daneProps.Concat(dokProps)));

                        // Set both issue date AND entry date (for numbering)
                        // DataWydaniaWystawienia = display/issue date
                        // DataWprowadzenia = entry date (may affect numbering)
                        try
                        {
                            pw.Dane.DataWydaniaWystawienia = request.IssueDate.Value;
                            _logger.LogInformation("Direct assignment Dane.DataWydaniaWystawienia: Success");
                        }
                        catch (Exception ex)
                        {
                            _logger.LogInformation("Direct assignment Dane.DataWydaniaWystawienia: Failed - {Error}", ex.Message);
                        }

                        // Also set DataWprowadzenia (entry date) - this may affect document numbering
                        try
                        {
                            pw.Dane.DataWprowadzenia = request.IssueDate.Value;
                            _logger.LogInformation("Direct assignment Dane.DataWprowadzenia: Success");
                        }
                        catch (Exception ex)
                        {
                            _logger.LogInformation("Direct assignment Dane.DataWprowadzenia: Failed - {Error}", ex.Message);
                        }

                        // Try on Dokument as well
                        try
                        {
                            pw.Dokument.DataWydaniaWystawienia = request.IssueDate.Value;
                            _logger.LogInformation("Direct assignment Dokument.DataWydaniaWystawienia: Success");
                        }
                        catch (Exception ex)
                        {
                            _logger.LogInformation("Direct assignment Dokument.DataWydaniaWystawienia: Failed - {Error}", ex.Message);
                        }
                    }

                    if (RequestBranch.Check(branch, (object)pw.Dane, RequestBranch.Kind.InternalReceipt, "before the number", _logger) is { } branchRefusal)
                    {
                        return (false, null, branchRefusal, new List<string> { branchRefusal });
                    }

                    // Reserve number AFTER setting date (number format includes year/month)
                    // Only if ReserveNumber flag is true - otherwise number is auto-assigned during Zapisz()
                    // Given back on every way out that surely saved nothing; kept when Zapisz() threw (NumberReservation).
                    using var reservation = new NumberReservation(() => ReservedNumberRelease.Release((object)pw, "PW", _logger));
                    if (request.ReserveNumber)
                    {
                        pw.ZarezerwujNumer();
                        reservation.Reserved();
                        _logger.LogInformation("Reserved PW number: {Number}", (string?)pw.PodajPodgladNumeru()?.ToString() ?? "");
                    }
                    else
                    {
                        _logger.LogInformation("PW number will be auto-assigned during save (preview: {Number})", (string?)pw.PodajPodgladNumeru()?.ToString() ?? "Auto");
                    }

                    if (!string.IsNullOrEmpty(request.Notes))
                    {
                        bool notesSet = DynamicPropertyHelper.TrySetProperty(pw.Dane, "Uwagi", request.Notes);
                        _logger.LogInformation("TrySetProperty Uwagi: {Result}", notesSet);
                    }

                    // CRITICAL: Validate ALL products exist before adding any items
                    if (request.Items != null && request.Items.Any())
                    {
                        var missingProducts = ValidateProductsExist(request.Items);
                        if (missingProducts.Any())
                        {
                            _logger.LogWarning("PW creation failed - {Count} product(s) not found: {Products}",
                                (object)missingProducts.Count, (object)string.Join(", ", missingProducts));
                            var errorList = new List<string>
                            {
                                $"Cannot create document - the following products were not found: {string.Join(", ", missingProducts)}"
                            };
                            return (false, null, "Products not found - document not created", errorList);
                        }
                        var unitErrors = ValidateRequestedUnits(request.Items);
                        if (unitErrors.Any())
                        {
                            _logger.LogWarning("Document creation failed - unknown units: {Errors}", (object)string.Join("; ", unitErrors));
                            return (false, null, "Unknown unit of measure - document not created", unitErrors);
                        }
                    }

                    // Add items using product ID (all validated to exist)
                    var priced = new List<PricedLine>();
                    var failures = new List<InterWarehouseTransferRules.ItemFailure>();
                    AddWarehouseDocumentItemsById((object)pw, request.Items, failures, priced);
                    if (failures.Count > 0)
                    {
                        return (false, null, LinesNotAdded, InterWarehouseTransferRules.ItemErrors(failures));
                    }

                    if (priced.Count > 0)
                    {
                        ((object)pw as IPrzelicz)?.Przelicz();
                    }

                    var prices = ReadPrices(priced);
                    var priceRefusals = RequestedReceiptPriceRules.Refusals(prices);
                    if (priceRefusals.Count > 0)
                    {
                        return (false, null, PriceNotKept, priceRefusals);
                    }

                    if (RequestBranch.Check(branch, (object)pw.Dane, RequestBranch.Kind.InternalReceipt, "before Zapisz()", _logger) is { } saveBranchRefusal)
                    {
                        return (false, null, saveBranchRefusal, new List<string> { saveBranchRefusal });
                    }

                    reservation.SaveAttempted();
                    if ((bool)pw.Zapisz())
                    {
                        reservation.Saved();
                        string docNumber = pw.PodajPodgladNumeru()?.ToString() ?? "";
                        int docId = (int)pw.Dokument.Id;
                        _logger.LogInformation("Created PW {Number}, Id={Id}", docNumber, docId);

                        return (true, MapPWToDto(pw), CreatedMessage("PW created successfully", prices), new List<string>());
                    }
                    else
                    {
                        reservation.NotSaved();
                        var errors = GetBusinessObjectErrors(pw);
                        return (false, null, "Failed to create PW", errors);
                    }
                }
            });

            if (result.Success)
            {
                return CreatedAtAction(nameof(GetWarehouseDocuments), ApiResponse<WarehouseDocumentDto>.Ok(result.Data!, result.Message));
            }
            else if (result.Errors.Any())
            {
                return BadRequest(ApiResponse<WarehouseDocumentDto>.Error(result.Message, result.Errors));
            }
            else
            {
                return StatusCode(500, ApiResponse<WarehouseDocumentDto>.Error(result.Message));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating PW");
            return StatusCode(500, ApiResponse<WarehouseDocumentDto>.Error("Error creating PW", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Create an inter-warehouse transfer (MM) in one step: the issue (MMW) from <c>warehouseSymbol</c> and the receipt (MMP)
    /// into <c>targetWarehouseSymbol</c>, saved together by one <c>Zapisz()</c>, so the goods reach the target warehouse with
    /// this call (<see cref="InterWarehouseTransfer"/>).
    /// </summary>
    /// <remarks>
    /// All or nothing. 422, nothing saved: a missing, unknown or equal warehouse symbol (no fall-back to the default
    /// configuration's warehouse), notes over 4 000 characters, any line Nexo would not add (every such line listed with its
    /// index, never skipped), or Nexo's own refusal. 400 as before: <c>branchSymbol</c> not granted or another branch, too
    /// little stock in the source warehouse, an unknown product or unit. 500 with <c>saved: false</c>: the pair Nexo built
    /// is not the one requested; with <c>saved: true</c>: saved, but the pair read back from the database differs (lines per
    /// product, warehouses, notes, issue date, one-step flag); stop and read both documents. 201: both documents as read
    /// back from the database. A request model validation refuses (a missing <c>warehouseSymbol</c>, notes over the
    /// model's 2 000 characters, no items) is a 400 with <c>saved: false</c> (<see cref="StatesSavedAttribute"/>). Only an
    /// unexpected 500 has no <c>saved</c>: check with a GET.
    /// </remarks>
    [HttpPost("mm")]
    [AppliesRequestBranch]
    [StatesSaved]
    [ProducesResponseType(typeof(ApiResponse<InterWarehouseTransferDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<InterWarehouseTransferDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<InterWarehouseTransferDto>), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ApiResponse<InterWarehouseTransferDto>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<InterWarehouseTransferDto>>> CreateMM([FromBody] CreateWarehouseDocumentRequest request)
    {
        var requestErrors = InterWarehouseTransferRules.RequestErrors(request.WarehouseSymbol, request.TargetWarehouseSymbol, request.Notes);
        if (requestErrors.Count > 0)
        {
            return UnprocessableEntity(Unsaved("Invalid MM; nothing was saved", requestErrors));
        }

        // The branch to create the MM in: branchSymbol when the API key may name it (RequestBranch).
        var branch = RequestBranch.Apply(HttpContext, request.BranchSymbol);
        if (branch.Refusal != null)
        {
            return BadRequest(Unsaved(branch.Refusal, new List<string> { branch.Refusal }));
        }

        try
        {
            // Use thread-safe execution - EF6 is NOT thread-safe
            var result = await _sferaService.ExecuteWithLockAsync<(int Status, string Message, List<string> Errors, InterWarehouseTransfer.Result? Transfer)>(() =>
            {
                var items = request.Items ?? new List<CreateWarehouseDocumentItemRequest>();

                // An unknown warehouse first: the stock check below would read it as no stock.
                var unknownWarehouses = InterWarehouseTransfer.UnknownWarehouses(_sferaService.GetSfera(), request.WarehouseSymbol, request.TargetWarehouseSymbol!);
                if (unknownWarehouses.Count > 0)
                {
                    return (StatusCodes.Status422UnprocessableEntity, "Unknown warehouse; nothing was saved", unknownWarehouses, null);
                }

                // Validate stock availability in SOURCE warehouse for outgoing transfer
                if (items.Count > 0)
                {
                    var stockValidation = _stockHelper.ValidateStock(
                        items,
                        request.WarehouseSymbol, // Source warehouse
                        item => item.ProductId,
                        item => item.ProductSymbol,
                        item => item.ProductEan,
                        item => item.Quantity);

                    if (!stockValidation.AllItemsAvailable)
                    {
                        _logger.LogWarning("MM creation failed - insufficient stock in source warehouse: {Errors}", string.Join("; ", stockValidation.Errors));
                        return (StatusCodes.Status400BadRequest, $"Insufficient stock in source warehouse '{request.WarehouseSymbol}' for MM", stockValidation.Errors, null);
                    }
                }

                if (items.Count > 0)
                {
                    var missingProducts = ValidateProductsExist(items);
                    if (missingProducts.Any())
                    {
                        _logger.LogWarning("MM creation failed - {Count} product(s) not found: {Products}",
                            (object)missingProducts.Count, (object)string.Join(", ", missingProducts));
                        return (StatusCodes.Status400BadRequest, "Products not found - document not created", new List<string>
                        {
                            $"Cannot create document - the following products were not found: {string.Join(", ", missingProducts)}"
                        }, null);
                    }
                    var unitErrors = ValidateRequestedUnits(items);
                    if (unitErrors.Any())
                    {
                        _logger.LogWarning("Document creation failed - unknown units: {Errors}", (object)string.Join("; ", unitErrors));
                        return (StatusCodes.Status400BadRequest, "Unknown unit of measure - document not created", unitErrors, null);
                    }
                }

                var created = InterWarehouseTransfer.Create(
                    _sferaService.GetSfera(),
                    request,
                    branch,
                    RequestedTransferLines(items),
                    receipt =>
                    {
                        var failures = new List<InterWarehouseTransferRules.ItemFailure>();
                        AddWarehouseDocumentItemsById(receipt, items, failures);
                        return failures;
                    },
                    _logger);
                return (0, created.Message, created.Errors, created);
            });

            if (result.Transfer == null)
            {
                return StatusCode(result.Status, Unsaved(result.Message, result.Errors));
            }

            var transfer = result.Transfer;
            var response = new ApiResponse<InterWarehouseTransferDto>
            {
                Success = transfer.Outcome == InterWarehouseTransfer.Outcome.Created,
                Data = transfer.Data,
                Message = transfer.Message,
                Errors = transfer.Errors.Count > 0 ? transfer.Errors : null,
                Saved = transfer.Saved,
            };
            return transfer.Outcome switch
            {
                InterWarehouseTransfer.Outcome.Created => CreatedAtAction(nameof(GetWarehouseDocuments), response),
                InterWarehouseTransfer.Outcome.Refused => UnprocessableEntity(response),
                _ => StatusCode(StatusCodes.Status500InternalServerError, response),
            };
        }
        catch (Exception ex)
        {
            // Whether Nexo saved is unknown here: no saved flag, read the documents with a GET.
            _logger.LogError(ex, "Error creating MM");
            return StatusCode(500, ApiResponse<InterWarehouseTransferDto>.Error(
                "Error creating MM; the bridge log has the details. Check with a GET whether an MMP or MMW was saved",
                new List<string>()));
        }
    }

    /// <summary>A refusal that saved nothing (<c>saved: false</c>).</summary>
    private static ApiResponse<InterWarehouseTransferDto> Unsaved(string message, List<string> errors)
    {
        var response = ApiResponse<InterWarehouseTransferDto>.Error(message, errors);
        response.Saved = false;
        return response;
    }

    /// <summary>
    /// The request's MM lines by the exact symbol of the product each names (by id, else symbol, else EAN, as
    /// <see cref="FindAsortyment"/>), for the comparison with what Nexo holds.
    /// </summary>
    private List<InterWarehouseTransferRules.Line> RequestedTransferLines(List<CreateWarehouseDocumentItemRequest> items)
    {
        var lines = new List<InterWarehouseTransferRules.Line>();
        if (items.Count == 0) return lines;

        var asortymentyManager = _sferaService.GetManager("Asortymenty");
        foreach (var item in items)
        {
            string? symbol = !item.ProductId.HasValue && !string.IsNullOrEmpty(item.ProductSymbol)
                ? item.ProductSymbol
                : asortymentyManager == null
                    ? null
                    : DynamicPropertyHelper.GetString(FindAsortyment(asortymentyManager, item.ProductId, item.ProductSymbol, item.ProductEan), "Symbol");
            lines.Add(new InterWarehouseTransferRules.Line(symbol ?? $"(product {item.ProductId?.ToString() ?? item.ProductEan ?? "?"})", item.Quantity));
        }

        return lines;
    }

    /// <summary>
    /// Associate two documents (e.g., link RW with PW): an alias of <c>POST /api/documents/{id}/associate</c>.
    /// </summary>
    /// <remarks>
    /// Written as a <c>Skojarzenie</c> ("dokumenty skojarzone", <see cref="DocumentSkojarzenie.AssociateLegacy"/>) and read
    /// back, exactly as <c>POST /api/documents/{id}/associate</c>. This endpoint used to add the target to
    /// <c>DokumentyPowiazane</c> through <c>dynamic</c> calls and save the whole document again, with no read-back and no
    /// branch check; Subiekt does not show such a link under "dokumenty skojarzone". Only <c>relationType: related</c> (the
    /// default) is written (400 otherwise). 404, one message for both: no such document, or one in a branch the API key
    /// was not granted. 500: the association is not in the database after the save. An existing association (either way
    /// round) answers 200 with <c>alreadyAssociated: true</c>.
    /// </remarks>
    /// <param name="id">Source document ID</param>
    /// <param name="request">Association request with target document ID</param>
    /// <returns>Success status</returns>
    [HttpPost("{id}/associate")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<object>>> AssociateDocuments(int id, [FromBody] DocumentAssociationRequest request)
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
            _logger.LogError(ex, "Error associating warehouse documents {SourceId} with {TargetId}", id, targetDocumentId);
            return StatusCode(500, ApiResponse<object>.Error(
                "Error associating documents; read GET /api/documents/{id}/associations before trying again", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Sets the WZ contractor (Odbiorca) with <c>PodmiotyDokumentu.UstawOdbiorceWedlugId</c>, the card resolved by the bridge
    /// (<see cref="ResolveContractor"/>). Returns the refusal of a card that cannot be resolved or that Nexo refuses (e.g.
    /// <c>NieUdaloSieUstawicPodmiotuException</c> for an inactive or blocked card); null when it is set or none is named.
    /// The bridge does not assign the contractor on the header past Nexo's refusal, and no failure is only logged: the WZ
    /// used to be saved without a contractor then.
    /// </summary>
    private string? SetWZContractor(dynamic wz, string? contractorSymbol, string? contractorNIP, int? contractorId)
    {
        var (contractor, field, refusal) = ResolveContractor("WZ", contractorSymbol, contractorNIP, contractorId);
        if (contractor == null) return refusal;

        try
        {
            wz.PodmiotyDokumentu.UstawOdbiorceWedlugId(contractor.Id);
            _logger.LogInformation("[WZ] Set contractor via PodmiotyDokumentu.UstawOdbiorceWedlugId({Id})", contractor.Id);
            return null;
        }
        catch (Exception ex)
        {
            var refused = CustomerNipRules.RefusedOnDocumentMessage(field, contractor.Id,
                SdkRejection.Text(ex, _logger, $"[WZ] Setting contractor {contractor.Id}"));
            _logger.LogWarning(ex, "[WZ] {Refusal}", refused);
            return refused;
        }
    }

    /// <summary>As <see cref="SetWZContractor"/>, for the PZ contractor (Dostawca): <c>PodmiotyDokumentu.UstawDostawceWedlugId</c>.</summary>
    private string? SetPZContractor(dynamic pz, string? contractorSymbol, string? contractorNIP, int? contractorId)
    {
        var (contractor, field, refusal) = ResolveContractor("PZ", contractorSymbol, contractorNIP, contractorId);
        if (contractor == null) return refusal;

        try
        {
            pz.PodmiotyDokumentu.UstawDostawceWedlugId(contractor.Id);
            _logger.LogInformation("[PZ] Set contractor via PodmiotyDokumentu.UstawDostawceWedlugId({Id})", contractor.Id);
            return null;
        }
        catch (Exception ex)
        {
            var refused = CustomerNipRules.RefusedOnDocumentMessage(field, contractor.Id,
                SdkRejection.Text(ex, _logger, $"[PZ] Setting contractor {contractor.Id}"));
            _logger.LogWarning(ex, "[PZ] {Refusal}", refused);
            return refused;
        }
    }

    /// <summary>
    /// The card a WZ or PZ request names by <c>contractorId</c>, <c>contractorNIP</c> or <c>contractorSymbol</c>
    /// (<see cref="CustomerReader.ContractorByIdNipOrSymbol"/>) and the field that names it; no card with the refusal when
    /// there is none, several or the fields name different cards; no card and no refusal when none is named.
    /// </summary>
    private (Model.Podmiot? Contractor, string Field, string? Refusal) ResolveContractor(
        string kind, string? contractorSymbol, string? contractorNIP, int? contractorId)
    {
        var errors = new List<string>();
        var contractor = CustomerReader.ContractorByIdNipOrSymbol(_sferaService.GetSfera(), contractorId, contractorNIP, contractorSymbol,
            "contractorId", "contractorNIP", "contractorSymbol", errors);
        if (errors.Count > 0)
        {
            _logger.LogWarning("[{Kind}] {Refusal}", kind, errors[0]);
        }

        var field = contractorId.HasValue ? "contractorId" : string.IsNullOrWhiteSpace(contractorNIP) ? "contractorSymbol" : "contractorNIP";
        return (contractor, field, errors.FirstOrDefault());
    }

    private void AddWarehouseDocumentItems(dynamic dokument, List<CreateWarehouseDocumentItemRequest> items)
    {
        var asortymentyManager = _sferaService.GetManager("Asortymenty");
        if (asortymentyManager == null)
            return;

        foreach (var item in items)
        {
            var asortyment = FindAsortyment(asortymentyManager, item.ProductId, item.ProductSymbol, item.ProductEan);

            if (asortyment != null)
            {
                var jednostka = DynamicPropertyHelper.GetProperty(asortyment, "JednostkaSprzedazy");
                var pozycja = dokument.Pozycje.Dodaj(asortyment, item.Quantity, jednostka);

                if (item.PriceNet.HasValue && pozycja != null)
                {
                    // Try various property names used by different document types
                    if (!DynamicPropertyHelper.TrySetProperty(pozycja, "Cena", item.PriceNet.Value))
                    {
                        if (!DynamicPropertyHelper.TrySetProperty(pozycja, "CenaJednostkowa", item.PriceNet.Value))
                        {
                            DynamicPropertyHelper.TrySetProperty(pozycja, "WartoscJednostkowa", item.PriceNet.Value);
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Add items to warehouse document using product ID (required for EF6 compatibility)
    /// CRITICAL: This pattern works correctly with WindowsFormsSynchronizationContext
    /// </summary>
    /// <summary>
    /// Validates that all products in the request exist before document creation.
    /// Returns a list of missing product identifiers.
    /// </summary>

    /// <summary>
    /// Checks that every requested line unit exists on its product (Asortyment.JednostkiMiar).
    /// Returns human-readable errors; an empty list means all units are valid (or none were requested).
    /// </summary>
    private List<string> ValidateRequestedUnits(List<CreateWarehouseDocumentItemRequest>? items)
    {
        var errors = new List<string>();
        if (items == null) return errors;
        var asortymentyManager = _sferaService.GetManager("Asortymenty");
        if (asortymentyManager == null) return errors;

        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.Unit)) continue;
            var asortyment = FindAsortyment(asortymentyManager, item.ProductId, item.ProductSymbol, item.ProductEan);
            if (asortyment == null) continue; // reported by ValidateProductsExist
            if (DynamicPropertyHelper.FindProductUnit(asortyment, item.Unit) != null) continue;

            var available = new List<string>();
            try
            {
                var units = DynamicPropertyHelper.GetProperty(asortyment, "JednostkiMiar");
                if (units != null)
                {
                    foreach (var jma in units)
                    {
                        var symbol = DynamicPropertyHelper.GetString(jma, "JednostkaMiary", "Symbol");
                        if (!string.IsNullOrEmpty(symbol)) available.Add(symbol);
                    }
                }
            }
            catch { /* best effort */ }

            string productKey = DynamicPropertyHelper.GetString(asortyment, "Symbol") ?? item.ProductSymbol ?? item.ProductId?.ToString() ?? "?";
            errors.Add($"Product {productKey} has no unit of measure '{item.Unit}' (available: {(available.Count > 0 ? string.Join(", ", available) : "none")})");
        }
        return errors;
    }

    /// <summary>
    /// Today's stock of the items' products (<see cref="QuantityReservationBypass.ReadStockToday"/>), the products found
    /// as <see cref="FindAsortyment"/> finds them: by id, else by symbol, else by EAN.
    /// </summary>
    private Dictionary<int, QuantityReservationBypass.StockToday> ReadStockBeforeLines(
        InsERT.Moria.ModelDanych.Dokument document, List<CreateWarehouseDocumentItemRequest> items)
    {
        var ids = items.Where(i => i.ProductId.HasValue).Select(i => i.ProductId!.Value).ToList();
        var symbols = items
            .Where(i => !i.ProductId.HasValue && !string.IsNullOrEmpty(i.ProductSymbol))
            .Select(i => i.ProductSymbol!)
            .ToList();
        var eanOnly = items
            .Where(i => !i.ProductId.HasValue && string.IsNullOrEmpty(i.ProductSymbol) && !string.IsNullOrEmpty(i.ProductEan))
            .ToList();
        var asortymentyManager = eanOnly.Count > 0 ? _sferaService.GetManager("Asortymenty") : null;
        foreach (var item in eanOnly)
        {
            var asortyment = asortymentyManager == null ? null : FindAsortyment(asortymentyManager, null, null, item.ProductEan);
            if (asortyment != null)
            {
                ids.Add((int)DynamicPropertyHelper.GetId(asortyment));
            }
        }

        return QuantityReservationBypass.ReadStockToday(_sferaService.GetSfera(), document, ids, symbols);
    }

    private List<string> ValidateProductsExist(List<CreateWarehouseDocumentItemRequest> items)
    {
        var missingProducts = new List<string>();

        var asortymentyManager = _sferaService.GetManager("Asortymenty");
        if (asortymentyManager == null)
        {
            _logger.LogError("Asortymenty manager is null - cannot validate products!");
            missingProducts.Add("Unable to access products catalog");
            return missingProducts;
        }

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var asortyment = FindAsortyment(asortymentyManager, item.ProductId, item.ProductSymbol, item.ProductEan);

            if (asortyment == null)
            {
                // The field FindAsortyment looked the product up by.
                missingProducts.Add(item.ProductId.HasValue ? $"items[{i}].productId {item.ProductId}"
                    : !string.IsNullOrEmpty(item.ProductSymbol) ? $"items[{i}].productSymbol {item.ProductSymbol}"
                    : $"items[{i}].productEan {item.ProductEan}");
                continue;
            }

            // The card is found by productId and the line is added by productSymbol: they must name the same product.
            string? cardSymbol = DynamicPropertyHelper.GetString(asortyment, "Symbol");
            if (item.ProductId.HasValue && !string.IsNullOrWhiteSpace(item.ProductSymbol)
                && !string.Equals(cardSymbol, item.ProductSymbol.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                missingProducts.Add($"items[{i}].productSymbol {item.ProductSymbol} (productId {item.ProductId} is product {cardSymbol})");
            }
        }

        return missingProducts;
    }

    /// <summary>The lines of a WZ, PZ, RW or PW that name no product, one refusal each, before anything reaches Nexo.</summary>
    private static List<string> LinesWithoutAProduct(List<CreateWarehouseDocumentItemRequest>? items)
    {
        var errors = new List<string>();
        for (var i = 0; i < (items?.Count ?? 0); i++)
        {
            var item = items![i];
            if (item == null || (!item.ProductId.HasValue && string.IsNullOrWhiteSpace(item.ProductSymbol) && string.IsNullOrWhiteSpace(item.ProductEan)))
            {
                errors.Add($"items[{i}]: productId, productSymbol or productEan is required.");
            }
        }

        return errors;
    }

    /// <summary>
    /// The fields of a WZ, PZ, RW or PW request that its endpoint does not write to Nexo, one refusal each, before anything
    /// reaches Nexo: the document used to be saved without them. <paramref name="fields"/>: those of this endpoint only.
    /// </summary>
    private static List<string> FieldsNotApplied(
        string endpoint, CreateWarehouseDocumentRequest request, params (string Name, object? Value)[] fields)
    {
        var errors = UnappliedFields.Check(endpoint, null, fields);
        errors.AddRange(UnappliedFields.Check(endpoint, null,
            ("targetWarehouseSymbol", request.TargetWarehouseSymbol),
            ("operationDate", request.OperationDate)));
        if (request.ExternalDocumentDate.HasValue) errors.Add(DocumentHeaderRules.ExternalDocumentDateRefused);

        for (var i = 0; i < request.Items.Count; i++)
        {
            var item = request.Items[i];
            errors.AddRange(UnappliedFields.Check(endpoint, null,
                ($"items[{i}].batchNumber", item.BatchNumber),
                ($"items[{i}].serialNumber", item.SerialNumber),
                ($"items[{i}].expirationDate", item.ExpirationDate),
                ($"items[{i}].productionDate", item.ProductionDate),
                ($"items[{i}].sourceLocation", item.SourceLocation),
                ($"items[{i}].targetLocation", item.TargetLocation)));
        }

        return errors;
    }

    /// <summary>The fields only a document with a contractor (WZ, PZ) can hold; an RW and a PW have none.</summary>
    private static (string Name, object? Value)[] FieldsOfExternalDocuments(CreateWarehouseDocumentRequest request) => new (string, object?)[]
    {
        ("contractorId", request.ContractorId),
        ("contractorNIP", request.ContractorNIP),
        ("contractorSymbol", request.ContractorSymbol),
        ("relatedDocumentNumber", request.RelatedDocumentNumber),
    };

    private const string NotApplied = "Fields this endpoint does not apply - document not created";

    private const string PriceNotKept ="Nexo does not keep the requested priceNet - document not created";

    /// <summary>A PZ or PW line added with a <c>priceNet</c>: its index in <c>items</c>, the product as requested, the price.</summary>
    private sealed record PricedLine(int Index, string Product, decimal PriceNet, Model.PozycjaDokumentu? Line);

    /// <summary>What Nexo computed for the lines added with a price, after <c>Przelicz()</c>.</summary>
    private static List<RequestedReceiptPriceRules.Line> ReadPrices(List<PricedLine> priced) => priced
        .Select(p => new RequestedReceiptPriceRules.Line(p.Index, p.Product, p.PriceNet,
            SdkMember.Read<decimal?>(() => p.Line!.Cena.NettoPoRabacie, null),
            SdkMember.Read(() => p.Line!.Cena.RabatProcent, 0m),
            SdkMember.Read(() => p.Line!.Cena.RabatWartosc, 0m)))
        .ToList();

    private static string CreatedMessage(string message, List<RequestedReceiptPriceRules.Line> prices) =>
        string.Join("; ", RequestedReceiptPriceRules.RoundingNotes(prices).Prepend(message));

    private const string UnknownWarehouse = "Unknown warehouse - document not created";

    private const string LinesNotAdded = "Not every line could be added - document not created";

    /// <param name="failures">
    /// Every line Nexo did not add as requested is recorded here, with its index, and the caller refuses the whole document
    /// before <c>Zapisz()</c>. WZ, PZ, RW and PW used to skip such a line and save the document with the others.
    /// </param>
    /// <param name="priced">
    /// PZ and PW only, where the caller's price is meant to hold: the automatic discount is taken off a line that has a
    /// <c>priceNet</c>, and the line is added here for the check before <c>Zapisz()</c> (<see cref="ReadPrices"/>). Without
    /// it (WZ, RW, MM) Nexo values the document itself and the lines are handled as before.
    /// </param>
    private void AddWarehouseDocumentItemsById(dynamic dokument, List<CreateWarehouseDocumentItemRequest>? items,
        List<InterWarehouseTransferRules.ItemFailure> failures, List<PricedLine>? priced = null)
    {
        if (items == null || !items.Any())
        {
            _logger.LogWarning("[WH-SDK] No items to add");
            return;
        }

        var asortymentyManager = _sferaService.GetManager("Asortymenty");
        if (asortymentyManager == null)
        {
            _logger.LogError("Asortymenty manager is null - cannot add items!");
            failures.AddRange(items.Select((item, i) => new InterWarehouseTransferRules.ItemFailure(
                i, item.ProductSymbol ?? item.ProductId?.ToString() ?? item.ProductEan ?? "unknown", "the product catalogue is not available")));
            return;
        }

        const string QuantityNotTaken = "Nexo did not take the quantity of the line; the bridge log has its message";
        int addedCount = 0;

        int index = -1;
        foreach (var item in items)
        {
            index++;
            string searchKey = item.ProductSymbol ?? item.ProductId?.ToString() ?? item.ProductEan ?? "unknown";
            _logger.LogInformation("[WH-SDK] Adding item: Symbol={Symbol}, ProductId={Id}, Qty={Qty}",
                (object)(item.ProductSymbol ?? "(null)"), (object)(item.ProductId?.ToString() ?? "(null)"), item.Quantity);

            dynamic? pozycja = null;
            // Pattern U (unit requested): Dodaj(asortyment, ilosc, jednostkaMiaryAsortymentu) - the only overload that
            // lets the line be expressed in a non-default unit (e.g. "m" for a product stocked in "szt")
            if (!string.IsNullOrWhiteSpace(item.Unit))
            {
                var asortymentForUnit = FindAsortyment(asortymentyManager, item.ProductId, item.ProductSymbol, item.ProductEan);
                var requestedUnit = DynamicPropertyHelper.FindProductUnit(asortymentForUnit, item.Unit);
                if (asortymentForUnit == null || requestedUnit == null)
                {
                    // ValidateRequestedUnits() should have rejected this earlier - never silently fall back to the base unit
                    failures.Add(new InterWarehouseTransferRules.ItemFailure(index, searchKey, $"the product has no unit of measure '{item.Unit}'"));
                    continue;
                }
                try
                {
                    pozycja = dokument.Pozycje.Dodaj(asortymentForUnit, item.Quantity, requestedUnit);
                    _logger.LogDebug("[WH-SDK] Dodaj(asortyment, qty, unit={Unit}) succeeded for {Key}", (object)item.Unit, (object)searchKey);
                }
                catch (Exception exU)
                {
                    _logger.LogWarning("[WH-SDK] Dodaj(asortyment, qty, unit) failed for {Key}: {Msg}", (object)searchKey, (object)exU.Message);
                }

                if (pozycja == null)
                {
                    // The patterns below add the line in the product's default unit, so they are no fallback for this one.
                    failures.Add(new InterWarehouseTransferRules.ItemFailure(index, searchKey,
                        $"Nexo did not add the line in unit '{item.Unit}'; the bridge log has its message"));
                    continue;
                }
            }
            // Pattern 0 (SDK Pattern): Dodaj(symbol) - simplest SDK pattern from examples
            if (pozycja == null && !string.IsNullOrEmpty(item.ProductSymbol))
            {
                try
                {
                    pozycja = dokument.Pozycje.Dodaj(item.ProductSymbol);
                    if (pozycja != null)
                    {
                        pozycja.Ilosc = item.Quantity;
                        _logger.LogDebug("[WH-SDK] Dodaj(symbol) + Ilosc succeeded for {Symbol}", (object)item.ProductSymbol);
                    }
                }
                catch (Exception ex0)
                {
                    _logger.LogDebug("[WH-SDK] Dodaj(symbol) failed: {Msg}", ex0.Message);
                    if (pozycja != null)
                    {
                        failures.Add(new InterWarehouseTransferRules.ItemFailure(index, searchKey, QuantityNotTaken));
                        continue;
                    }
                }
            }

            // Pattern 1: Lookup asortyment and use Dodaj(towarId)
            if (pozycja == null)
            {
                var asortyment = FindAsortyment(asortymentyManager, item.ProductId, item.ProductSymbol, item.ProductEan);

                if (asortyment == null)
                {
                    _logger.LogError("[WH-SDK] Product NOT FOUND: {Search} - this should have been caught by validation!", (object)searchKey);
                    failures.Add(new InterWarehouseTransferRules.ItemFailure(index, searchKey, "product not found"));
                    continue;
                }

                int towarId = DynamicPropertyHelper.GetId(asortyment);
                string towarSymbol = DynamicPropertyHelper.GetString(asortyment, "Symbol") ?? towarId.ToString();

                _logger.LogDebug("[WH-SDK] Found product: Id={Id}, Symbol={Symbol}", towarId, (object)towarSymbol);

                try
                {
                    pozycja = dokument.Pozycje.Dodaj(towarId);
                    if (pozycja != null)
                    {
                        pozycja.Ilosc = item.Quantity;
                        _logger.LogDebug("[WH-SDK] Dodaj(towarId) + Ilosc succeeded for {Symbol}", (object)towarSymbol);
                    }
                }
                catch (Exception ex1)
                {
                    _logger.LogDebug("[WH-SDK] Dodaj(towarId) failed: {Msg}", ex1.Message);
                    if (pozycja != null)
                    {
                        failures.Add(new InterWarehouseTransferRules.ItemFailure(index, searchKey, QuantityNotTaken));
                        continue;
                    }
                }
            }

            if (pozycja == null)
            {
                _logger.LogWarning("[WH-SDK] All Dodaj patterns failed for: {SearchKey}", searchKey);
                failures.Add(new InterWarehouseTransferRules.ItemFailure(index, searchKey, "Nexo did not add the line; the bridge log has its message"));
                continue;
            }

            // Position added successfully - now set additional properties (price)
            // NOTE: Ilosc is already set in the Dodaj patterns above

            // Try to set price - warehouse documents use complex Cena type
            // NOTE: Internal documents (PW/RW) may ignore manual pricing and use inventory valuation instead
            if (item.PriceNet.HasValue)
            {
                if (priced != null)
                {
                    priced.Add(new PricedLine(index, searchKey, item.PriceNet.Value, (object)pozycja as Model.PozycjaDokumentu));
                    try
                    {
                        RequestedReceiptPriceRules.RemoveDiscount(pozycja.Cena);
                    }
                    catch (Exception ex)
                    {
                        // Not fatal here: the check before Zapisz() refuses the document when the discount stays.
                        _logger.LogWarning(ex, "[WH-SDK] Could not remove the discount of items[{Index}]", index);
                    }
                }

                // Log available price properties for debugging
                var pozType = ((object)pozycja).GetType();
                var priceProps = pozType.GetProperties()
                    .Where(p => p.Name.Contains("Cena") || p.Name.Contains("Wartosc") || p.Name.Contains("Price"))
                    .Select(p => $"{p.Name}({p.PropertyType.Name})")
                    .ToList();
                _logger.LogDebug("[WH-SDK] Position price properties: {Props}", string.Join(", ", priceProps));

                // Try multiple approaches to set price
                bool priceSet = false;

                // 1. Try Cena.NettoPrzedRabatem (Net before discount)
                try
                {
                    var cenaObj = pozycja.Cena;
                    if (cenaObj != null)
                    {
                        try
                        {
                            cenaObj.NettoPrzedRabatem = item.PriceNet.Value;
                            priceSet = true;
                            _logger.LogDebug("[WH-SDK] Set Cena.NettoPrzedRabatem={Price}", item.PriceNet.Value);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogDebug("[WH-SDK] Cena.NettoPrzedRabatem failed: {Error}", ex.Message);
                        }

                        if (!priceSet)
                        {
                            try
                            {
                                cenaObj.NettoPoRabacie = item.PriceNet.Value;
                                priceSet = true;
                                _logger.LogDebug("[WH-SDK] Set Cena.NettoPoRabacie={Price}", item.PriceNet.Value);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogDebug("[WH-SDK] Cena.NettoPoRabacie failed: {Error}", ex.Message);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug("[WH-SDK] Could not access Cena object: {Error}", ex.Message);
                }

                // 2. Try CenaEwidencyjna (record/accounting price)
                if (!priceSet)
                {
                    try
                    {
                        pozycja.CenaEwidencyjna = item.PriceNet.Value;
                        priceSet = true;
                        _logger.LogDebug("[WH-SDK] Set CenaEwidencyjna={Price}", item.PriceNet.Value);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug("[WH-SDK] CenaEwidencyjna failed: {Error}", ex.Message);
                    }
                }

                // 3. Try CenaZCennika (price from price list)
                if (!priceSet)
                {
                    try
                    {
                        pozycja.CenaZCennika = item.PriceNet.Value;
                        priceSet = true;
                        _logger.LogDebug("[WH-SDK] Set CenaZCennika={Price}", item.PriceNet.Value);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug("[WH-SDK] CenaZCennika failed: {Error}", ex.Message);
                    }
                }

                // If no price property worked, it's likely an internal document using inventory valuation
                if (!priceSet)
                {
                    _logger.LogDebug("[WH-SDK] Could not set price on position - document may use inventory valuation");
                }
            }

            addedCount++;
            _logger.LogInformation("[WH-SDK] Added item successfully: {SearchKey}, Qty={Qty}", (object)searchKey, item.Quantity);
        }

        _logger.LogInformation("[WH-SDK] AddWarehouseDocumentItemsById completed: {Added} added, {Refused} refused out of {Total} items",
            addedCount, failures.Count, items.Count);
    }

    private static dynamic? FindAsortyment(dynamic asortymentyManager, int? productId, string? productSymbol, string? productEan)
    {
        foreach (var a in DynamicPropertyHelper.SafeGetAll((object)asortymentyManager))
        {
            if (productId.HasValue)
            {
                if (DynamicPropertyHelper.GetId(a) == productId.Value)
                    return a;
            }
            else if (!string.IsNullOrEmpty(productSymbol))
            {
                if (DynamicPropertyHelper.GetString(a, "Symbol") == productSymbol)
                    return a;
            }
            else if (!string.IsNullOrEmpty(productEan))
            {
                if (DynamicPropertyHelper.GetString(a, "KodKreskowy") == productEan)
                    return a;
            }
        }
        return null;
    }

    private static WarehouseDocumentDto MapWZToDto(dynamic dokument)
    {
        var numerWewnetrzny = DynamicPropertyHelper.GetProperty(dokument, "NumerWewnetrzny");
        var podmiot = DynamicPropertyHelper.GetProperty(dokument, "Podmiot");
        var magazyn = DynamicPropertyHelper.GetProperty(dokument, "Magazyn");

        var dto = new WarehouseDocumentDto
        {
            Id = DynamicPropertyHelper.GetId(dokument),
            Number = numerWewnetrzny != null ? DynamicPropertyHelper.GetInt(numerWewnetrzny, "Numer").ToString() : "",
            FullNumber = numerWewnetrzny != null ? DynamicPropertyHelper.GetString(numerWewnetrzny, "PelnaSygnatura") : null,
            Type = WarehouseDocumentType.WZ,
            IssueDate = DynamicPropertyHelper.GetDateTime(dokument, "DataWystawienia"),
            ContractorName = podmiot != null ? DynamicPropertyHelper.GetString(podmiot, "NazwaSkrocona") : null,
            ContractorNIP = podmiot != null ? DynamicPropertyHelper.GetString(podmiot, "NIP") : null,
            WarehouseSymbol = magazyn != null ? DynamicPropertyHelper.GetString(magazyn, "Symbol") : null,
            WarehouseName = magazyn != null ? DynamicPropertyHelper.GetString(magazyn, "Nazwa") : null,
            TotalNet = DynamicPropertyHelper.GetDecimal(dokument, "WartoscNetto"),
            TotalGross = DynamicPropertyHelper.GetDecimal(dokument, "WartoscBrutto"),
            Notes = DynamicPropertyHelper.GetString(dokument, "Uwagi"),
            CreatedAt = DynamicPropertyHelper.GetDateTime(dokument, "DataUtworzenia"),
            Items = new List<WarehouseDocumentItemDto>()
        };

        var pozycje = DynamicPropertyHelper.GetCollection((object)dokument, "Pozycje");
        int lineNum = 1;
        foreach (var poz in pozycje)
        {
            var dane = DynamicPropertyHelper.GetDane(poz);
            var asortyment = DynamicPropertyHelper.GetProperty(dane, "AsortymentAktualny")
                          ?? DynamicPropertyHelper.GetProperty(poz, "AsortymentAktualny")
                          ?? DynamicPropertyHelper.GetProperty(dane, "AsortymentWybrany");
            var jednostka = DynamicPropertyHelper.GetProperty(dane, "JednostkaMiaryAs") != null
                         ? DynamicPropertyHelper.GetProperty(DynamicPropertyHelper.GetProperty(dane, "JednostkaMiaryAs"), "JednostkaMiary")
                         : DynamicPropertyHelper.GetProperty(DynamicPropertyHelper.GetProperty(poz, "JednostkaMiaryAs"), "JednostkaMiary");

            var quantity = DynamicPropertyHelper.GetDecimalFirstOf(dane, "Ilosc", "IloscJednostek");
            var priceNet = DynamicPropertyHelper.GetDecimalFirstOf(dane, "CenaNetto", "CenaJednostkowaNetto", "CenaJednostkowa", "Cena", "CenaEwidencyjna");
            var valueNet = DynamicPropertyHelper.GetDecimalFirstOf(dane, "WartoscNetto", "Wartosc");
            var valueGross = DynamicPropertyHelper.GetDecimalFirstOf(dane, "WartoscBrutto");

            dto.TotalQuantity += quantity;
            dto.Items.Add(new WarehouseDocumentItemDto
            {
                Id = DynamicPropertyHelper.GetId(poz),
                LineNumber = lineNum++,
                ProductId = asortyment != null ? DynamicPropertyHelper.GetId(asortyment) : null,
                ProductSymbol = asortyment != null ? DynamicPropertyHelper.GetString(asortyment, "Symbol") : null,
                Name = DynamicPropertyHelper.GetString(dane, "Nazwa") ?? DynamicPropertyHelper.GetString(poz, "Nazwa"),
                Quantity = quantity,
                Unit = (jednostka != null ? DynamicPropertyHelper.GetString(jednostka, "Symbol") : null) ?? "szt.",
                UnitId = DynamicPropertyHelper.GetNullableInt(dane, "JednostkaMiaryAsId"),
                QuantityInBaseUnit = DynamicPropertyHelper.GetNullableDecimal(dane, "IloscWJednostceBazowej"),
                BaseUnit = DynamicPropertyHelper.GetProductBaseUnitSymbol(asortyment),
                PriceNet = priceNet != 0 ? priceNet : (valueNet != 0 && quantity != 0 ? valueNet / quantity : 0),
                ValueNet = valueNet,
                ValueGross = valueGross
            });
        }

        return dto;
    }

    private static WarehouseDocumentDto MapPZToDto(dynamic dokument)
    {
        var numerWewnetrzny = DynamicPropertyHelper.GetProperty(dokument, "NumerWewnetrzny");
        var podmiot = DynamicPropertyHelper.GetProperty(dokument, "Podmiot");
        var magazyn = DynamicPropertyHelper.GetProperty(dokument, "Magazyn");

        var dto = new WarehouseDocumentDto
        {
            Id = DynamicPropertyHelper.GetId(dokument),
            Number = numerWewnetrzny != null ? DynamicPropertyHelper.GetInt(numerWewnetrzny, "Numer").ToString() : "",
            FullNumber = numerWewnetrzny != null ? DynamicPropertyHelper.GetString(numerWewnetrzny, "PelnaSygnatura") : null,
            Type = WarehouseDocumentType.PZ,
            IssueDate = DynamicPropertyHelper.GetDateTime(dokument, "DataWystawienia"),
            ContractorName = podmiot != null ? DynamicPropertyHelper.GetString(podmiot, "NazwaSkrocona") : null,
            ContractorNIP = podmiot != null ? DynamicPropertyHelper.GetString(podmiot, "NIP") : null,
            WarehouseSymbol = magazyn != null ? DynamicPropertyHelper.GetString(magazyn, "Symbol") : null,
            WarehouseName = magazyn != null ? DynamicPropertyHelper.GetString(magazyn, "Nazwa") : null,
            RelatedDocumentNumber = DynamicPropertyHelper.GetString(dokument, "NumerZewnetrzny")
                                 ?? DynamicPropertyHelper.GetString(dokument, "NumerObcy"),
            TotalNet = DynamicPropertyHelper.GetDecimal(dokument, "WartoscNetto"),
            TotalGross = DynamicPropertyHelper.GetDecimal(dokument, "WartoscBrutto"),
            Notes = DynamicPropertyHelper.GetString(dokument, "Uwagi"),
            CreatedAt = DynamicPropertyHelper.GetDateTime(dokument, "DataUtworzenia"),
            Items = new List<WarehouseDocumentItemDto>()
        };

        var pozycje = DynamicPropertyHelper.GetCollection((object)dokument, "Pozycje");
        int lineNum = 1;
        foreach (var poz in pozycje)
        {
            var dane = DynamicPropertyHelper.GetDane(poz);
            var asortyment = DynamicPropertyHelper.GetProperty(dane, "AsortymentAktualny")
                          ?? DynamicPropertyHelper.GetProperty(poz, "AsortymentAktualny")
                          ?? DynamicPropertyHelper.GetProperty(dane, "AsortymentWybrany");
            var jednostka = DynamicPropertyHelper.GetProperty(dane, "JednostkaMiaryAs") != null
                         ? DynamicPropertyHelper.GetProperty(DynamicPropertyHelper.GetProperty(dane, "JednostkaMiaryAs"), "JednostkaMiary")
                         : DynamicPropertyHelper.GetProperty(DynamicPropertyHelper.GetProperty(poz, "JednostkaMiaryAs"), "JednostkaMiary");

            var quantity = DynamicPropertyHelper.GetDecimalFirstOf(dane, "Ilosc", "IloscJednostek");
            var priceNet = DynamicPropertyHelper.GetDecimalFirstOf(dane, "CenaNetto", "CenaJednostkowaNetto", "CenaJednostkowa", "Cena", "CenaEwidencyjna");
            var valueNet = DynamicPropertyHelper.GetDecimalFirstOf(dane, "WartoscNetto", "Wartosc");
            var valueGross = DynamicPropertyHelper.GetDecimalFirstOf(dane, "WartoscBrutto");

            dto.TotalQuantity += quantity;
            dto.Items.Add(new WarehouseDocumentItemDto
            {
                Id = DynamicPropertyHelper.GetId(poz),
                LineNumber = lineNum++,
                ProductId = asortyment != null ? DynamicPropertyHelper.GetId(asortyment) : null,
                ProductSymbol = asortyment != null ? DynamicPropertyHelper.GetString(asortyment, "Symbol") : null,
                Name = DynamicPropertyHelper.GetString(dane, "Nazwa") ?? DynamicPropertyHelper.GetString(poz, "Nazwa"),
                Quantity = quantity,
                Unit = (jednostka != null ? DynamicPropertyHelper.GetString(jednostka, "Symbol") : null) ?? "szt.",
                UnitId = DynamicPropertyHelper.GetNullableInt(dane, "JednostkaMiaryAsId"),
                QuantityInBaseUnit = DynamicPropertyHelper.GetNullableDecimal(dane, "IloscWJednostceBazowej"),
                BaseUnit = DynamicPropertyHelper.GetProductBaseUnitSymbol(asortyment),
                PriceNet = priceNet != 0 ? priceNet : (valueNet != 0 && quantity != 0 ? valueNet / quantity : 0),
                ValueNet = valueNet,
                ValueGross = valueGross
            });
        }

        return dto;
    }

    private static WarehouseDocumentDto MapMMToDto(dynamic dokument)
    {
        var numerWewnetrzny = DynamicPropertyHelper.GetProperty(dokument, "NumerWewnetrzny");
        var magazyn = DynamicPropertyHelper.GetProperty(dokument, "Magazyn");
        var magazynDocelowy = DynamicPropertyHelper.GetProperty(dokument, "MagazynDocelowy");

        var dto = new WarehouseDocumentDto
        {
            Id = DynamicPropertyHelper.GetId(dokument),
            Number = numerWewnetrzny != null ? DynamicPropertyHelper.GetInt(numerWewnetrzny, "Numer").ToString() : "",
            FullNumber = numerWewnetrzny != null ? DynamicPropertyHelper.GetString(numerWewnetrzny, "PelnaSygnatura") : null,
            Type = WarehouseDocumentType.MM,
            IssueDate = DynamicPropertyHelper.GetDateTime(dokument, "DataWystawienia"),
            WarehouseSymbol = magazyn != null ? DynamicPropertyHelper.GetString(magazyn, "Symbol") : null,
            WarehouseName = magazyn != null ? DynamicPropertyHelper.GetString(magazyn, "Nazwa") : null,
            TargetWarehouseSymbol = magazynDocelowy != null ? DynamicPropertyHelper.GetString(magazynDocelowy, "Symbol") : null,
            TargetWarehouseName = magazynDocelowy != null ? DynamicPropertyHelper.GetString(magazynDocelowy, "Nazwa") : null,
            Notes = DynamicPropertyHelper.GetString(dokument, "Uwagi"),
            CreatedAt = DynamicPropertyHelper.GetDateTime(dokument, "DataUtworzenia"),
            Items = new List<WarehouseDocumentItemDto>()
        };

        var pozycje = DynamicPropertyHelper.GetCollection((object)dokument, "Pozycje");
        int lineNum = 1;
        foreach (var poz in pozycje)
        {
            var dane = DynamicPropertyHelper.GetDane(poz);
            var asortyment = DynamicPropertyHelper.GetProperty(dane, "AsortymentAktualny")
                          ?? DynamicPropertyHelper.GetProperty(poz, "AsortymentAktualny")
                          ?? DynamicPropertyHelper.GetProperty(dane, "AsortymentWybrany");
            var jednostka = DynamicPropertyHelper.GetProperty(dane, "JednostkaMiaryAs") != null
                         ? DynamicPropertyHelper.GetProperty(DynamicPropertyHelper.GetProperty(dane, "JednostkaMiaryAs"), "JednostkaMiary")
                         : DynamicPropertyHelper.GetProperty(DynamicPropertyHelper.GetProperty(poz, "JednostkaMiaryAs"), "JednostkaMiary");

            var quantity = DynamicPropertyHelper.GetDecimalFirstOf(dane, "Ilosc", "IloscJednostek");
            dto.TotalQuantity += quantity;
            dto.Items.Add(new WarehouseDocumentItemDto
            {
                Id = DynamicPropertyHelper.GetId(poz),
                LineNumber = lineNum++,
                ProductId = asortyment != null ? DynamicPropertyHelper.GetId(asortyment) : null,
                ProductSymbol = asortyment != null ? DynamicPropertyHelper.GetString(asortyment, "Symbol") : null,
                Name = DynamicPropertyHelper.GetString(dane, "Nazwa") ?? DynamicPropertyHelper.GetString(poz, "Nazwa"),
                Quantity = quantity,
                Unit = (jednostka != null ? DynamicPropertyHelper.GetString(jednostka, "Symbol") : null) ?? "szt.",
                UnitId = DynamicPropertyHelper.GetNullableInt(dane, "JednostkaMiaryAsId"),
                QuantityInBaseUnit = DynamicPropertyHelper.GetNullableDecimal(dane, "IloscWJednostceBazowej"),
                BaseUnit = DynamicPropertyHelper.GetProductBaseUnitSymbol(asortyment)
            });
        }

        return dto;
    }

    /// <summary>
    /// Map RW business object to DTO
    /// Works with both rw.Dane and rw.Dokument (uses dynamic to access properties)
    /// </summary>
    private static WarehouseDocumentDto MapRWToDto(dynamic rw)
    {
        // RW uses Dokument for document data and Dane for warehouse-related data
        var dokument = DynamicPropertyHelper.GetProperty(rw, "Dokument");
        var dane = DynamicPropertyHelper.GetProperty(rw, "Dane");
        var magazyn = dokument != null ? DynamicPropertyHelper.GetProperty(dokument, "Magazyn") : null;

        string fullNumber = "";
        try
        {
            fullNumber = rw.PodajPodgladNumeru()?.ToString() ?? "";
        }
        catch
        {
            // Fallback if PodajPodgladNumeru() is not available
        }

        var dto = new WarehouseDocumentDto
        {
            Id = dokument != null ? DynamicPropertyHelper.GetId(dokument) : 0,
            Number = fullNumber,
            FullNumber = fullNumber,
            Type = WarehouseDocumentType.RW,
            IssueDate = dane != null ? DynamicPropertyHelper.GetDateTime(dane, "DataWystawienia") : DateTime.Now,
            WarehouseSymbol = magazyn != null ? DynamicPropertyHelper.GetString(magazyn, "Symbol") : null,
            WarehouseName = magazyn != null ? DynamicPropertyHelper.GetString(magazyn, "Nazwa") : null,
            Notes = dane != null ? DynamicPropertyHelper.GetString(dane, "Uwagi") : null,
            CreatedAt = DateTime.Now,
            Items = new List<WarehouseDocumentItemDto>()
        };

        try
        {
            var pozycje = rw.Pozycje;
            int lineNum = 1;
            foreach (var poz in pozycje)
            {
                var pozDane = DynamicPropertyHelper.GetDane(poz);
                var asortyment = DynamicPropertyHelper.GetProperty(pozDane, "AsortymentAktualny")
                              ?? DynamicPropertyHelper.GetProperty(poz, "AsortymentAktualny")
                              ?? DynamicPropertyHelper.GetProperty(pozDane, "AsortymentWybrany");
                var jednostka = DynamicPropertyHelper.GetProperty(pozDane, "JednostkaMiaryAs") != null
                             ? DynamicPropertyHelper.GetProperty(DynamicPropertyHelper.GetProperty(pozDane, "JednostkaMiaryAs"), "JednostkaMiary")
                             : DynamicPropertyHelper.GetProperty(DynamicPropertyHelper.GetProperty(poz, "JednostkaMiaryAs"), "JednostkaMiary");

                var quantity = DynamicPropertyHelper.GetDecimalFirstOf(pozDane, "Ilosc", "IloscJednostek");
                var priceNet = DynamicPropertyHelper.GetDecimalFirstOf(pozDane, "CenaNetto", "CenaJednostkowaNetto", "CenaJednostkowa", "Cena", "CenaEwidencyjna");
                var valueNet = DynamicPropertyHelper.GetDecimalFirstOf(pozDane, "WartoscNetto", "Wartosc");

                dto.TotalQuantity += quantity;
                dto.Items.Add(new WarehouseDocumentItemDto
                {
                    Id = DynamicPropertyHelper.GetId(poz),
                    LineNumber = lineNum++,
                    ProductId = asortyment != null ? DynamicPropertyHelper.GetId(asortyment) : null,
                    ProductSymbol = asortyment != null ? DynamicPropertyHelper.GetString(asortyment, "Symbol") : null,
                    Name = DynamicPropertyHelper.GetString(pozDane, "Nazwa")
                        ?? DynamicPropertyHelper.GetString(poz, "Nazwa"),
                    Quantity = quantity,
                    Unit = (jednostka != null ? DynamicPropertyHelper.GetString(jednostka, "Symbol") : null) ?? "szt.",
                    UnitId = DynamicPropertyHelper.GetNullableInt(pozDane, "JednostkaMiaryAsId"),
                    QuantityInBaseUnit = DynamicPropertyHelper.GetNullableDecimal(pozDane, "IloscWJednostceBazowej"),
                    BaseUnit = DynamicPropertyHelper.GetProductBaseUnitSymbol(asortyment),
                    PriceNet = priceNet != 0 ? priceNet : (valueNet != 0 && quantity != 0 ? valueNet / quantity : 0),
                    ValueNet = valueNet,
                    ValueGross = DynamicPropertyHelper.GetDecimalFirstOf(pozDane, "WartoscBrutto")
                });
            }
        }
        catch
        {
            // Ignore errors when reading positions
        }

        return dto;
    }

    /// <summary>
    /// Map PW business object to DTO
    /// </summary>
    private static WarehouseDocumentDto MapPWToDto(dynamic pw)
    {
        var dokument = DynamicPropertyHelper.GetProperty(pw, "Dokument");
        var dane = DynamicPropertyHelper.GetProperty(pw, "Dane");
        var magazyn = dokument != null ? DynamicPropertyHelper.GetProperty(dokument, "Magazyn") : null;

        string fullNumber = "";
        try
        {
            fullNumber = pw.PodajPodgladNumeru()?.ToString() ?? "";
        }
        catch { }

        var dto = new WarehouseDocumentDto
        {
            Id = dokument != null ? DynamicPropertyHelper.GetId(dokument) : 0,
            Number = fullNumber,
            FullNumber = fullNumber,
            Type = WarehouseDocumentType.PW,
            IssueDate = dane != null ? DynamicPropertyHelper.GetDateTime(dane, "DataWystawienia") : DateTime.Now,
            WarehouseSymbol = magazyn != null ? DynamicPropertyHelper.GetString(magazyn, "Symbol") : null,
            WarehouseName = magazyn != null ? DynamicPropertyHelper.GetString(magazyn, "Nazwa") : null,
            Notes = dane != null ? DynamicPropertyHelper.GetString(dane, "Uwagi") : null,
            CreatedAt = DateTime.Now,
            Items = new List<WarehouseDocumentItemDto>()
        };

        try
        {
            var pozycje = pw.Pozycje;
            int lineNum = 1;
            foreach (var poz in pozycje)
            {
                var pozDane = DynamicPropertyHelper.GetDane(poz);
                var asortyment = DynamicPropertyHelper.GetProperty(pozDane, "AsortymentAktualny")
                              ?? DynamicPropertyHelper.GetProperty(poz, "AsortymentAktualny")
                              ?? DynamicPropertyHelper.GetProperty(pozDane, "AsortymentWybrany");
                var jednostka = DynamicPropertyHelper.GetProperty(pozDane, "JednostkaMiaryAs") != null
                             ? DynamicPropertyHelper.GetProperty(DynamicPropertyHelper.GetProperty(pozDane, "JednostkaMiaryAs"), "JednostkaMiary")
                             : DynamicPropertyHelper.GetProperty(DynamicPropertyHelper.GetProperty(poz, "JednostkaMiaryAs"), "JednostkaMiary");

                var quantity = DynamicPropertyHelper.GetDecimalFirstOf(pozDane, "Ilosc", "IloscJednostek");
                var priceNet = DynamicPropertyHelper.GetDecimalFirstOf(pozDane, "CenaNetto", "CenaJednostkowaNetto", "CenaJednostkowa", "Cena", "CenaEwidencyjna");
                var valueNet = DynamicPropertyHelper.GetDecimalFirstOf(pozDane, "WartoscNetto", "Wartosc");

                dto.TotalQuantity += quantity;
                dto.Items.Add(new WarehouseDocumentItemDto
                {
                    Id = DynamicPropertyHelper.GetId(poz),
                    LineNumber = lineNum++,
                    ProductId = asortyment != null ? DynamicPropertyHelper.GetId(asortyment) : null,
                    ProductSymbol = asortyment != null ? DynamicPropertyHelper.GetString(asortyment, "Symbol") : null,
                    Name = DynamicPropertyHelper.GetString(pozDane, "Nazwa")
                        ?? DynamicPropertyHelper.GetString(poz, "Nazwa"),
                    Quantity = quantity,
                    Unit = (jednostka != null ? DynamicPropertyHelper.GetString(jednostka, "Symbol") : null) ?? "szt.",
                    UnitId = DynamicPropertyHelper.GetNullableInt(pozDane, "JednostkaMiaryAsId"),
                    QuantityInBaseUnit = DynamicPropertyHelper.GetNullableDecimal(pozDane, "IloscWJednostceBazowej"),
                    BaseUnit = DynamicPropertyHelper.GetProductBaseUnitSymbol(asortyment),
                    PriceNet = priceNet != 0 ? priceNet : (valueNet != 0 && quantity != 0 ? valueNet / quantity : 0),
                    ValueNet = valueNet,
                    ValueGross = DynamicPropertyHelper.GetDecimalFirstOf(pozDane, "WartoscBrutto")
                });
            }
        }
        catch { }

        return dto;
    }

    private List<string> GetBusinessObjectErrors(dynamic obiekt)
    {
        // Typed first: the entity errors are explicit interface members (ITypedDataErrorInfo), which the late-bound read
        // below cannot see. RW MG/24/07/000013 (ILUO, 4.12.2026) came back only as "Validation failed for:
        // KWEUDRH02882_3 (qty: 3)" with free stock on its day and no Braki, so the refusal had no reason. The late-bound
        // read stays for its list of refused positions (symbol and quantity), which the typed messages do not name.
        var typed = ((object?)obiekt) is InsERT.Mox.ObiektyBiznesowe.IObiektBiznesowy businessObject
            ? SdkErrors.Of(businessObject)
            : new List<string>();
        foreach (var message in typed)
        {
            _logger.LogWarning("SDK validation error: {Error}", (object)message);
        }

        List<string> lateBound = GetLateBoundErrors(obiekt);
        return typed.Concat(lateBound.Where(message => !typed.Contains(message))).ToList();
    }

    private List<string> GetLateBoundErrors(dynamic obiekt)
    {
        var errors = new List<string>();
        try
        {
            // Try InvalidData property (standard SDK pattern)
            var invalidData = DynamicPropertyHelper.GetProperty(obiekt, "InvalidData");
            if (invalidData != null)
            {
                _logger.LogInformation("Found InvalidData property");

                // Log InvalidData type and count
                try
                {
                    var invalidDataType = ((object)invalidData).GetType();
                    _logger.LogInformation("InvalidData type: {Type}", (object)invalidDataType.FullName);

                    // Try to get count
                    var countProp = invalidDataType.GetProperty("Count");
                    if (countProp != null)
                    {
                        object? countValue = countProp.GetValue(invalidData);
                        string countStr = countValue?.ToString() ?? "null";
                        _logger.LogInformation("InvalidData count: {Count}", (object)countStr);
                    }

                    // Log all properties of InvalidData for debugging
                    var props = invalidDataType.GetProperties().Select(p => p.Name).ToList();
                    _logger.LogInformation("InvalidData properties: {Props}", (object)string.Join(", ", props));
                }
                catch (Exception ex)
                {
                    _logger.LogInformation("Could not inspect InvalidData: {Error}", (object)ex.Message);
                }

                int entityIndex = 0;
                var invalidProducts = new List<string>(); // Track which products are invalid
                foreach (var encjaZBledami in invalidData)
                {
                    entityIndex++;
                    _logger.LogInformation("Processing InvalidData entity #{Index}", (object)entityIndex);

                    // Log entity type for debugging
                    try
                    {
                        var entityType = ((object)encjaZBledami).GetType();
                        _logger.LogInformation("Entity type: {Type}", (object)entityType.Name);

                        // FIRST: Try to identify the product and quantity of the invalid position
                        string productSymbol = "unknown";
                        string productId = "?";
                        string quantity = "?";

                        try
                        {
                            var asortyment = DynamicPropertyHelper.GetProperty(encjaZBledami, "AsortymentWybrany")
                                ?? DynamicPropertyHelper.GetProperty(encjaZBledami, "AsortymentAktualny");
                            if (asortyment != null)
                            {
                                productSymbol = DynamicPropertyHelper.GetString(asortyment, "Symbol") ?? "unknown";
                                productId = DynamicPropertyHelper.GetId(asortyment).ToString();
                            }

                            var ilosc = DynamicPropertyHelper.GetDecimal(encjaZBledami, "Ilosc");
                            quantity = ilosc.ToString("0.##");
                        }
                        catch { }

                        _logger.LogWarning("INVALID POSITION: Product={Symbol} (Id={Id}), Qty={Qty}",
                            (object)productSymbol, (object)productId, (object)quantity);

                        // Track the invalid product
                        if (productSymbol != "unknown")
                            invalidProducts.Add($"{productSymbol} (qty: {quantity})");

                        // Check IDataErrorInfo.Error property (standard .NET validation)
                        try
                        {
                            var errorProp = entityType.GetProperty("Error");
                            if (errorProp != null)
                            {
                                var errorVal = errorProp.GetValue(encjaZBledami);
                                if (errorVal != null && !string.IsNullOrWhiteSpace(errorVal.ToString()))
                                {
                                    string errMsg = $"{productSymbol}: {errorVal}";
                                    _logger.LogWarning("IDataErrorInfo.Error: {Error}", (object)errorVal.ToString());
                                    if (!errors.Contains(errMsg))
                                        errors.Add(errMsg);
                                }
                            }
                        }
                        catch { }

                        // Check IDataErrorInfo indexer for specific properties
                        try
                        {
                            var indexer = entityType.GetProperty("Item", typeof(string), new[] { typeof(string) });
                            if (indexer != null)
                            {
                                var propsToCheck = new[] { "Ilosc", "Cena", "CenaEwidencyjna", "Asortyment", "Magazyn", "Stan", "Braki" };
                                foreach (var propToCheck in propsToCheck)
                                {
                                    try
                                    {
                                        var err = indexer.GetValue(encjaZBledami, new object[] { propToCheck });
                                        if (err != null && !string.IsNullOrWhiteSpace(err.ToString()))
                                        {
                                            string errMsg = $"{productSymbol}.{propToCheck}: {err}";
                                            _logger.LogWarning("Position[{Prop}]: {Error}", (object)propToCheck, (object)err.ToString());
                                            if (!errors.Contains(errMsg))
                                                errors.Add(errMsg);
                                        }
                                    }
                                    catch { }
                                }
                            }
                        }
                        catch { }

                        // Check for Braki (shortages) on the position
                        try
                        {
                            var braki = DynamicPropertyHelper.GetProperty(encjaZBledami, "Braki");
                            if (braki != null)
                            {
                                _logger.LogWarning("Position has Braki (shortages): {Braki}", (object)(braki.ToString() ?? "yes"));
                            }
                        }
                        catch { }

                        // Check Rozbieznosc (discrepancy)
                        try
                        {
                            var rozbieznosc = DynamicPropertyHelper.GetProperty(encjaZBledami, "Rozbieznosc");
                            if (rozbieznosc != null)
                            {
                                _logger.LogWarning("Position has Rozbieznosc: {Rozbieznosc}", (object)(rozbieznosc.ToString() ?? "yes"));
                            }
                        }
                        catch { }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogInformation("Could not inspect entity: {Error}", (object)ex.Message);
                    }

                    var entityErrors = DynamicPropertyHelper.GetProperty(encjaZBledami, "Errors");
                    if (entityErrors != null)
                    {
                        _logger.LogInformation("Found Errors collection on entity");
                        foreach (var blad in entityErrors)
                        {
                            string errStr = (string)(blad?.ToString() ?? "Unknown error");
                            _logger.LogWarning("InvalidData.Errors: {Error}", (object)errStr);
                            errors.Add(errStr);
                        }
                    }
                    else
                    {
                        _logger.LogInformation("No Errors collection on entity");
                    }

                    var memberErrors = DynamicPropertyHelper.GetProperty(encjaZBledami, "MemberErrors");
                    if (memberErrors != null)
                    {
                        _logger.LogInformation("Found MemberErrors collection on entity");
                        foreach (var bladNaPolach in memberErrors)
                        {
                            try
                            {
                                var key = DynamicPropertyHelper.GetProperty(bladNaPolach, "Key");
                                string errStr = $"{key}: {bladNaPolach}";
                                _logger.LogWarning("InvalidData.MemberErrors: {Error}", (object)errStr);
                                errors.Add(errStr);
                            }
                            catch
                            {
                                string errStr = (string)(bladNaPolach?.ToString() ?? "Unknown error");
                                _logger.LogWarning("InvalidData.MemberErrors: {Error}", (object)errStr);
                                errors.Add(errStr);
                            }
                        }
                    }
                    else
                    {
                        _logger.LogInformation("No MemberErrors collection on entity");
                    }
                }

                if (entityIndex == 0)
                {
                    _logger.LogInformation("InvalidData collection is empty (no entities)");
                }
                else if (errors.Count == 0)
                {
                    // InvalidData has entities but no error messages extracted - add helpful message with product list
                    string productsInfo = invalidProducts.Count > 0
                        ? string.Join(", ", invalidProducts)
                        : $"{entityIndex} position(s)";
                    errors.Add($"Validation failed for: {productsInfo}. Check product data, prices, and stock availability.");
                }
            }

            // Try Bledy property (alternative error collection)
            try
            {
                var bledy = DynamicPropertyHelper.GetProperty(obiekt, "Bledy");
                if (bledy != null)
                {
                    _logger.LogInformation("Found Bledy property");
                    foreach (var blad in bledy)
                    {
                        string errStr = (string)(blad?.ToString() ?? "Unknown error");
                        _logger.LogWarning("Bledy: {Error}", (object)errStr);
                        if (!errors.Contains(errStr))
                            errors.Add(errStr);
                    }
                }
            }
            catch { }

            // Try Errors property (English naming)
            try
            {
                var errorsCol = DynamicPropertyHelper.GetProperty(obiekt, "Errors");
                if (errorsCol != null)
                {
                    _logger.LogInformation("Found Errors property");
                    foreach (var err in errorsCol)
                    {
                        string errStr = (string)(err?.ToString() ?? "Unknown error");
                        _logger.LogWarning("Errors: {Error}", (object)errStr);
                        if (!errors.Contains(errStr))
                            errors.Add(errStr);
                    }
                }
            }
            catch { }

            // Try to check Dokument and Dane for errors
            try
            {
                var dokument = DynamicPropertyHelper.GetProperty(obiekt, "Dokument");
                if (dokument != null)
                {
                    var dokInvalidData = DynamicPropertyHelper.GetProperty(dokument, "InvalidData");
                    if (dokInvalidData != null)
                    {
                        _logger.LogInformation("Found InvalidData on Dokument");
                        foreach (var err in dokInvalidData)
                        {
                            string errStr = (string)(err?.ToString() ?? "Unknown document error");
                            if (!errors.Contains(errStr))
                            {
                                _logger.LogWarning("Dokument.InvalidData: {Error}", (object)errStr);
                                errors.Add(errStr);
                            }
                        }
                    }
                }
            }
            catch { }

            // Try to check Pozycje for errors
            try
            {
                var pozycje = DynamicPropertyHelper.GetProperty(obiekt, "Pozycje");
                if (pozycje != null)
                {
                    int pozIndex = 0;
                    foreach (var poz in pozycje)
                    {
                        pozIndex++;
                        var pozInvalidData = DynamicPropertyHelper.GetProperty(poz, "InvalidData");
                        if (pozInvalidData != null)
                        {
                            foreach (var err in pozInvalidData)
                            {
                                string errStr = $"Pozycja #{pozIndex}: {err?.ToString() ?? "Unknown error"}";
                                if (!errors.Contains(errStr))
                                {
                                    _logger.LogWarning("Pozycja.InvalidData: {Error}", (object)errStr);
                                    errors.Add(errStr);
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            // Try Braki (shortages) property - visible in BO properties list
            try
            {
                var braki = DynamicPropertyHelper.GetProperty(obiekt, "Braki");
                if (braki != null)
                {
                    _logger.LogInformation("Found Braki property");
                    foreach (var brak in braki)
                    {
                        string brakStr = brak?.ToString() ?? "Unknown shortage";
                        _logger.LogWarning("Braki: {Brak}", (object)brakStr);
                        if (!errors.Contains(brakStr))
                            errors.Add(brakStr);
                    }
                }
            }
            catch { }

            // Log available properties for debugging if no errors found
            if (errors.Count == 0)
            {
                try
                {
                    var objType = ((object)obiekt).GetType();
                    var props = objType.GetProperties()
                        .Where(p => p.Name.Contains("Error") || p.Name.Contains("Blad") || p.Name.Contains("Invalid") || p.Name.Contains("Valid") || p.Name.Contains("Brak"))
                        .Select(p => p.Name)
                        .ToList();
                    _logger.LogInformation("Available error-related properties: {Props}", (object)string.Join(", ", props));

                    // Also log ALL properties for deeper debugging
                    var allProps = objType.GetProperties().Select(p => p.Name).ToList();
                    _logger.LogInformation("All BO properties: {Props}", (object)string.Join(", ", allProps));
                }
                catch { }
            }
        }
        catch (Exception ex)
        {
            errors.Add($"Could not retrieve error details: {ServerError.Logged(_logger, ex, "Reading the errors of the business object")}");
        }
        return errors;
    }
}
