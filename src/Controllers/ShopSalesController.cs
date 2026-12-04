using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NexoSferaApi.Filters;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using NexoSferaApi.Models.Responses;
using NexoSferaApi.Services;

namespace NexoSferaApi.Controllers;

/// <summary>
/// FS or PA for a shop order without a ZK, with an idempotency key (<c>Dokument.NumerReferencyjny</c>), and the read of
/// a document by that key. Contract: <c>docs/shop-sale.md</c>.
/// </summary>
/// <remarks>
/// Separate from <c>DocumentsController</c> on purpose: <c>sales-invoice</c> and <c>receipt</c> keep their dynamic
/// paths for the ILUO migration, and this path shares none of their helpers. No response carries exception text; the
/// details are in the log.
/// </remarks>
[ApiController]
[Route("api/documents")]
[Authorize]
[Tags("Documents")]
public class ShopSalesController : ControllerBase
{
    private const string NothingCreated = "nothing was created";

    private readonly ISferaService _sferaService;
    private readonly ILogger<ShopSalesController> _logger;

    public ShopSalesController(ISferaService sferaService, ILogger<ShopSalesController> logger)
    {
        _sferaService = sferaService;
        _logger = logger;
    }

    /// <summary>
    /// Issue an FS or a PA for one shop order (no ZK in Nexo), once per <c>referenceKey</c>.
    /// </summary>
    /// <remarks>
    /// <para>201: created. 200 with <c>replayed: true</c>: the key is already on a document of the same type (and, for FS,
    /// buyer); nothing was created. 409: the key is on another type or buyer, or on several documents; <c>data</c> lists
    /// them. 400: the request is malformed (nothing reached Nexo). 422: Nexo cannot issue it as asked (unknown product,
    /// warehouse or payment form, another price after <c>Przelicz()</c>, missing stock, a refused <c>Zapisz()</c>); nothing
    /// was saved and no number was used. 503: the key could not be searched; nothing was attempted. 500: the outcome is
    /// unknown; ask <c>GET by-reference</c> before retrying.</para>
    /// </remarks>
    [HttpPost("shop-sale")]
    [AppliesInvoiceForm]
    [ProducesResponseType(typeof(ApiResponse<ShopSaleDocumentDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<ShopSaleDocumentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<List<ShopSaleExistingDocumentDto>>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> CreateShopSale([FromBody] ShopSaleRequest? request)
    {
        var (errors, sale) = ShopSaleRules.Validate(request, DateTime.Today);
        if (sale == null)
        {
            return BadRequest(ApiResponse<object>.Error($"Invalid shop sale; {NothingCreated}", errors));
        }

        ShopSaleOutcome? outcome;
        try
        {
            outcome = await _sferaService.ExecuteWithLockAsync<ShopSaleOutcome>(() =>
                ShopSaleCreator.Create(_sferaService.GetSfera(), sale, DateTime.Now, _logger));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[shop-sale] {Key}: the request failed; the outcome is unknown", sale.ReferenceKey);
            return Unknown();
        }

        if (outcome == null)
        {
            return Unknown();
        }

        switch (outcome.Result)
        {
            case ShopSaleResult.Created when outcome.Document != null:
                // Not CreatedAtAction: LowercaseUrls would lower-case the key in the link.
                return Created($"/api/documents/by-reference/{Uri.EscapeDataString(sale.ReferenceKey)}",
                    ApiResponse<ShopSaleDocumentDto>.Ok(outcome.Document, "Document created"));
            case ShopSaleResult.Replayed when outcome.Document != null:
                return Ok(ApiResponse<ShopSaleDocumentDto>.Ok(outcome.Document,
                    $"The key is already on this document; {NothingCreated}"));
            case ShopSaleResult.Conflict:
                return Conflict(new ApiResponse<List<ShopSaleExistingDocumentDto>>
                {
                    Success = false,
                    Data = outcome.Existing,
                    Message = $"The key is on another document type or buyer, or on several documents; {NothingCreated}",
                });
            case ShopSaleResult.Refused:
                return UnprocessableEntity(ApiResponse<object>.Error(
                    $"Nexo cannot issue the document as requested; {NothingCreated} and no number was used", outcome.Reasons));
            case ShopSaleResult.SearchFailed:
                return SearchFailed($"; {NothingCreated}");
            default:
                // SaveFailed: Zapisz() threw.
                return Unknown();
        }
    }

    /// <summary>
    /// Get the document that carries a key (<c>Dokument.NumerReferencyjny</c>), with its type, buyer and cancellation.
    /// </summary>
    /// <remarks>
    /// 404 only after a search that worked; 503 when the search failed (never read as "not found"). 409 when several
    /// documents carry the key, or one carries it in another letter case; <c>data</c> lists them.
    /// </remarks>
    [HttpGet("by-reference/{key}")]
    [ProducesResponseType(typeof(ApiResponse<ShopSaleDocumentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<List<ShopSaleExistingDocumentDto>>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetByReference(string key)
    {
        if (!ShopSaleRules.IsReference(key))
        {
            return BadRequest(ApiResponse<object>.Error(
                $"key: 1 to {ShopSaleRules.MaxReferenceLength} of A-Z a-z 0-9 : _ -."));
        }

        DocumentByReference.ReferenceLookup? lookup;
        try
        {
            lookup = await _sferaService.ExecuteWithLockAsync<DocumentByReference.ReferenceLookup>(() =>
                DocumentByReference.Lookup(_sferaService.GetSfera(), key, _logger));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[shop-sale] {Key}: the search by key failed", key);
            return SearchFailed(string.Empty);
        }

        if (lookup == null || lookup.SearchFailed)
        {
            return SearchFailed(string.Empty);
        }

        // Several documents, or one whose key differs in case (the database compares keys without case).
        if (lookup.Matches.Count > 0 && lookup.Document == null)
        {
            return Conflict(new ApiResponse<List<ShopSaleExistingDocumentDto>>
            {
                Success = false,
                Data = lookup.Matches,
                Message = "Several documents carry the key, or one carries it in another letter case",
            });
        }

        return lookup.Document == null
            ? NotFound(ApiResponse<object>.Error("No document carries the key"))
            : Ok(ApiResponse<ShopSaleDocumentDto>.Ok(lookup.Document));
    }

    private ObjectResult SearchFailed(string consequence) => StatusCode(StatusCodes.Status503ServiceUnavailable,
        ApiResponse<object>.Error($"Searching Nexo for the key failed{consequence}. Retry later"));

    private ObjectResult Unknown() => StatusCode(StatusCodes.Status500InternalServerError, ApiResponse<object>.Error(
        "The request failed and its outcome is unknown; ask GET /api/documents/by-reference/{key} before retrying. Details are in the bridge log"));
}
