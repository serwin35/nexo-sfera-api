using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Responses;
using NexoSferaApi.Services;
using Rules = NexoSferaApi.Helpers.StockHistoryRules;

namespace NexoSferaApi.Controllers;

/// <summary>
/// Stock of every product of a warehouse at the end of a day (read only): <c>GET /api/inventory/stock-history</c>. Kept
/// out of <c>InventoryController</c> so the route stays one small file; it shares <c>/api/inventory</c>.
/// </summary>
[ApiController]
[Route("api/inventory")]
[Authorize]
[Tags("Inventory")]
public class InventoryStockHistoryController : ControllerBase
{
    private readonly ISferaService _sferaService;
    private readonly ILogger<InventoryStockHistoryController> _logger;

    public InventoryStockHistoryController(ISferaService sferaService, ILogger<InventoryStockHistoryController> logger)
    {
        _sferaService = sferaService;
        _logger = logger;
    }

    /// <summary>
    /// Per product of the warehouse, the stock at the end of <c>date</c>, counted from Nexo's stock movements as Nexo's
    /// "Remanent na dzień" counts them, with quantities received and issued and values at Nexo's warehouse cost. Read only.
    /// </summary>
    /// <remarks>
    /// Receipts (<c>Przychody</c>, returns and transfers in included) dated up to the end of the day, minus the issues
    /// taken from them (<c>Rozchody</c> with <c>Wydanie</c>) dated up to it; reservations and dispositions never count;
    /// movements of cancelled documents are left out and listed in <c>cancelledDocumentMovements</c>. Quantities in each
    /// product's warehouse unit; values in PLN at the delivery's cost on the day (last cost correction dated up to it, else
    /// the original cost, plus additional costs), rounded to 2 decimals. Products by symbol, <c>pageSize</c> per page
    /// (default 1000, at most 20000); <c>totals</c> and <c>warnings</c> cover every page. <c>onlyNonZero</c> drops products
    /// with stock 0. 404, one message for both: no such warehouse, or one whose organization units
    /// (<c>Magazyn.JednostkiOrganizacyjne</c>) include none of the API key's branches (a warehouse no unit uses is read by
    /// every key); 404 for an unknown <c>productSymbol</c>. Every page reads all products
    /// again (at most 6 SQL queries, 8 with the breakdown), so ask for big pages. Before trusting a past date, compare
    /// today's answer with <c>GET /api/inventory/stock/product/{id}</c> (README, docs/stock-history.md).
    /// With <c>groupBy=documentSymbol</c> each item also carries <c>byDocumentSymbol</c>: its movements dated from
    /// <c>from</c> (default: the first movement) to the end of <c>date</c>, received and issued per type symbol of the
    /// document line that holds each movement (<c>Dokument.Symbol</c>: PZ, WZ, MMW, MMP, KWZ…), <c>unknown</c> when Nexo
    /// links a movement to no line; <c>breakdownAddsUp</c> false marks a product whose breakdown does not add up to its
    /// period movements. The stock figures always count from the first movement.
    /// </remarks>
    /// <param name="date">The day, yyyy-MM-dd; the stock at its end.</param>
    /// <param name="warehouse">Warehouse symbol; MG when absent.</param>
    /// <param name="productSymbol">Only this product (exact symbol); answered with zeros when it has no movement.</param>
    /// <param name="page">1-based page of products.</param>
    /// <param name="pageSize">Products per page, 1–20000.</param>
    /// <param name="onlyNonZero">Leave out products whose stock on the day is 0.</param>
    /// <param name="from">First day of the breakdown, yyyy-MM-dd (needs <c>groupBy</c>); the first movement when absent.</param>
    /// <param name="groupBy"><c>documentSymbol</c>: break the period's movements down by document type symbol.</param>
    [HttpGet("stock-history")]
    [ProducesResponseType(typeof(ApiResponse<StockHistoryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<StockHistoryDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<StockHistoryDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<StockHistoryDto>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<StockHistoryDto>>> GetStockHistory(
        [FromQuery] string? date,
        [FromQuery] string? warehouse,
        [FromQuery] string? productSymbol,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = Rules.DefaultPageSize,
        [FromQuery] bool onlyNonZero = false,
        [FromQuery] string? from = null,
        [FromQuery] string? groupBy = null)
    {
        var invalid = Rules.CheckRequest(date, warehouse, productSymbol, page, pageSize, onlyNonZero, from, groupBy, out var request);
        if (invalid.Count > 0 || request == null)
        {
            return BadRequest(ApiResponse<StockHistoryDto>.Error("Invalid stock-history request", invalid));
        }

        var grantedBranches = RequestBranch.Granted(User);
        StockHistory.Outcome outcome;
        try
        {
            outcome = await _sferaService.ExecuteWithLockAsync(() =>
                StockHistory.Read(_sferaService.GetSfera(), request, grantedBranches));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[StockHistory] {Warehouse} on {Date}: reading failed", request.WarehouseSymbol, date);
            return StatusCode(500, ApiResponse<StockHistoryDto>.Error(
                "The stock history could not be read; the bridge log has the details"));
        }

        switch (outcome.Status)
        {
            case StockHistory.Status.Ok:
                return Ok(ApiResponse<StockHistoryDto>.Ok(outcome.Result!));
            case StockHistory.Status.TooManyCancelled:
                _logger.LogWarning("[StockHistory] {Warehouse} on {Date}: {Problem}", request.WarehouseSymbol, date, outcome.Message);
                return StatusCode(500, ApiResponse<StockHistoryDto>.Error(outcome.Message ?? "The stock history could not be counted"));
            default:
                return NotFound(ApiResponse<StockHistoryDto>.Error(outcome.Message ?? "Not found"));
        }
    }
}
