using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Responses;
using NexoSferaApi.Services;

namespace NexoSferaApi.Controllers;

/// <summary>
/// Receipts with the buyer's NIP that need a sales invoice "do paragonu" (read only):
/// <c>GET /api/documents/receipts-to-invoice</c>. Kept out of <c>DocumentsController</c> so the route stays one small
/// file; it shares <c>/api/documents</c>.
/// </summary>
[ApiController]
[Route("api/documents")]
[Authorize]
[Tags("Documents")]
public class ReceiptsToInvoiceController : ControllerBase
{
    private readonly ISferaService _sferaService;
    private readonly ILogger<ReceiptsToInvoiceController> _logger;

    public ReceiptsToInvoiceController(ISferaService sferaService, ILogger<ReceiptsToInvoiceController> logger)
    {
        _sferaService = sferaService;
        _logger = logger;
    }

    /// <summary>
    /// Receipts (PA) entered from <c>dateFrom</c> to <c>dateTo</c> that need a sales invoice "do paragonu" under Subiekt
    /// 63's rule (list "Paragony i faktury uproszczone", column "Wymaga fakturowania"); read only.
    /// </summary>
    /// <remarks>
    /// The rule (<see cref="ReceiptInvoicingRules"/>): a receipt of the configurations Paragon, Paragon imienny or Paragon
    /// fiskalny, entered on or after 1 January 2027, issued to a company, whose buyer is a NIP typed on the receipt or a
    /// card with a NIP (NIP, formatted NIP or EU NIP) is <c>required</c> until a sales invoice is issued "do paragonu"
    /// (<c>DokumentDS_DokumentPochodny_Id</c>), then <c>invoiced</c>. An invoice issued separately does not count, as in
    /// Subiekt. Works on the databases of nexo 62 and 63. Days are the local days of <c>DataWprowadzenia</c>; rows by entry
    /// time. Cancelled receipts are listed with <c>isCanceled</c>. A receipt outside the API key's branches is not listed;
    /// an invoice outside them leaves <c>invoiceForReceipt</c> null. 400: <c>dateFrom</c> missing, a day not yyyy-MM-dd,
    /// <c>dateTo</c> before <c>dateFrom</c>, or more than 366 days. 503: no connection to Nexo, or the query failed (the
    /// bridge log has the details); never an empty list in their place.
    /// </remarks>
    /// <param name="dateFrom">First day, yyyy-MM-dd (required).</param>
    /// <param name="dateTo">Last day, yyyy-MM-dd; today when absent.</param>
    /// <param name="includeInvoiced">Also list receipts already invoiced "do paragonu" (<c>invoiced</c>).</param>
    /// <param name="cancellationToken">Aborted request.</param>
    [HttpGet("receipts-to-invoice")]
    [ProducesResponseType(typeof(ApiResponse<List<ReceiptToInvoiceDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<List<ReceiptToInvoiceDto>>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<List<ReceiptToInvoiceDto>>), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<ApiResponse<List<ReceiptToInvoiceDto>>>> GetReceiptsToInvoice(
        [FromQuery] string? dateFrom,
        [FromQuery] string? dateTo,
        [FromQuery] bool includeInvoiced = false,
        CancellationToken cancellationToken = default)
    {
        var invalid = ReceiptInvoicingRules.CheckRequest(dateFrom, dateTo, DateTime.Today, out var range);
        if (invalid.Count > 0 || range == null)
        {
            return BadRequest(ApiResponse<List<ReceiptToInvoiceDto>>.Error("Invalid receipts-to-invoice request", invalid));
        }

        var grantedBranches = RequestBranch.Granted(User);
        try
        {
            var connectionString = _sferaService.GetConnectionString();
            if (string.IsNullOrEmpty(connectionString))
            {
                return StatusCode(503, ApiResponse<List<ReceiptToInvoiceDto>>.Error("Not connected to Nexo"));
            }

            var candidates = await ReceiptInvoicingReader.ReadRangeAsync(
                connectionString, range, ReceiptInvoicingRules.Threshold, cancellationToken);
            return Ok(ApiResponse<List<ReceiptToInvoiceDto>>.Ok(ReceiptInvoicingRules.Rows(
                candidates, ReceiptInvoicingRules.Threshold, includeInvoiced, grantedBranches)));
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "[ReceiptsToInvoice] {From:yyyy-MM-dd}..{To:yyyy-MM-dd}: reading failed", range.From, range.To);
            return StatusCode(503, ApiResponse<List<ReceiptToInvoiceDto>>.Error(
                "Receipts to invoice could not be read; the bridge log has the details"));
        }
    }
}
