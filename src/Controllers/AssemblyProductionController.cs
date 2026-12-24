using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using NexoSferaApi.Models.Responses;
using NexoSferaApi.Services;
using ReadStatus = NexoSferaApi.Helpers.AssemblyOrderReader.ReadStatus;

namespace NexoSferaApi.Controllers;

/// <summary>
/// An assembly order (ZPM) with the caller's own components, realized on save into an RW and a PW, once per key, and the
/// reads that go with it. Contract: <c>docs/assembly-production.md</c>.
/// </summary>
/// <remarks>
/// Separate from <c>AssemblyController</c> on purpose: a bridge without this route answers 404 and saves nothing, while a new
/// field on <c>realize</c> would be ignored there and the kit assembled with the components of its card. A technical
/// error answers with an error id only (<see cref="ServerError"/>); what Nexo refuses is quoted (<see cref="SdkRejection"/>).
/// </remarks>
[ApiController]
[Route("api/assembly")]
[Authorize]
[Tags("Assembly (ZPM / ZPR)")]
public class AssemblyProductionController : ControllerBase
{
    private const string NothingCreated = "nothing was created";

    private readonly ISferaService _sferaService;
    private readonly ILogger<AssemblyProductionController> _logger;

    public AssemblyProductionController(ISferaService sferaService, ILogger<AssemblyProductionController> logger)
    {
        _sferaService = sferaService;
        _logger = logger;
    }

    /// <summary>
    /// Assemble a kit once per <c>referenceKey</c>, from its card (<c>composition: card</c>) or from the listed components
    /// only (<c>list</c>).
    /// </summary>
    /// <remarks>
    /// 200: dry run, nothing saved (the default), or with <c>replayed: true</c> the key is already on this order; read
    /// <c>isCanceled</c> before linking it. 201: saved; <c>state</c> and <c>differences</c> say whether the RW and the PW came
    /// out as requested. 400: the request is malformed. 409: the key is on another document or on several; <c>data</c> lists
    /// them. 422: Nexo cannot assemble it as asked (<c>errors</c>, <c>data.shortages</c>); nothing was saved. 503: the key could
    /// not be searched; nothing was attempted. 500: the outcome is unknown; ask <c>GET by-reference</c> before retrying.
    /// </remarks>
    [HttpPost("production")]
    [ProducesResponseType(typeof(ApiResponse<AssemblyProductionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<AssemblyProductionDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<List<ShopSaleExistingDocumentDto>>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<AssemblyProductionDto>), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> CreateProduction([FromBody] AssemblyProductionRequest? request)
    {
        var (errors, order) = AssemblyProductionRules.Validate(request);
        if (order == null)
        {
            return BadRequest(ApiResponse<object>.Error($"Invalid assembly; {NothingCreated}", errors));
        }

        var grantedBranches = RequestBranch.Granted(User);
        AssemblyProductionOutcome? outcome;
        var started = false;
        try
        {
            outcome = await _sferaService.ExecuteWithLockAsync<AssemblyProductionOutcome>(() =>
            {
                started = true;
                return AssemblyProduction.Create(_sferaService.GetSfera(), order, DateTime.Today, grantedBranches, _logger);
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[assembly production] {Key}: the request failed; started: {Started}", order.ReferenceKey, started);

            // The connection to Nexo is opened before the work starts; a failure there attempted nothing and never will.
            return started
                ? Unknown(ServerError.Details(HttpContext))
                : ReadFailed($"The bridge could not reach Nexo; {NothingCreated}. Retry later", ServerError.Details(HttpContext));
        }

        var assembly = outcome?.Assembly;
        _logger.LogInformation("[assembly production] {Key}: {Result}, kit {Kit} x{Quantity}, {State}, order {Order}, RW {Issue}, PW {Receipt}",
            order.ReferenceKey, outcome?.Result, order.KitId, order.Quantity, assembly?.State, assembly?.Order?.Id, assembly?.Issue?.Id, assembly?.Receipt?.Id);
        switch (outcome?.Result)
        {
            case AssemblyProductionResult.Saved when assembly != null:
                // Not CreatedAtAction: LowercaseUrls would lower-case the key in the link.
                return Created($"/api/assembly/by-reference/{Uri.EscapeDataString(order.ReferenceKey)}",
                    ApiResponse<AssemblyProductionDto>.Ok(assembly, $"Saved: {assembly.State}"));
            case AssemblyProductionResult.Replayed when assembly != null:
                return Ok(ApiResponse<AssemblyProductionDto>.Ok(assembly, $"The key is already on this order; {NothingCreated}"));
            case AssemblyProductionResult.DryRun when assembly != null:
                return Ok(ApiResponse<AssemblyProductionDto>.Ok(assembly, "Dry run: nothing saved"));
            case AssemblyProductionResult.Conflict:
                return KeyConflict(outcome.Holders, $"The key is on another document, on several, or on one this API key may not see; {NothingCreated}");
            case AssemblyProductionResult.Refused when assembly != null:
                return UnprocessableEntity(new ApiResponse<AssemblyProductionDto>
                {
                    Success = false,
                    Data = assembly,
                    Message = $"Nexo cannot assemble the kit as requested; {NothingCreated} and no number was used",
                    Errors = assembly.Refusals,
                });
            case AssemblyProductionResult.SearchFailed:
                return ReadFailed($"Searching Nexo for the key failed; {NothingCreated}. Retry later", outcome.Assembly?.Refusals);
            default:
                return Unknown();
        }
    }

    /// <summary>Get the assembly order that carries a key (<c>Dokument.NumerReferencyjny</c>), with its RW and PW.</summary>
    /// <remarks>
    /// 404 only after a search that worked; 503 when the search or a read failed (never "not found"). 409 when several documents
    /// carry the key, one carries it in another letter case, or the one that does is not an assembly order; <c>data</c> lists them.
    /// </remarks>
    [HttpGet("by-reference/{key}")]
    [ProducesResponseType(typeof(ApiResponse<AssemblyOrderDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<List<ShopSaleExistingDocumentDto>>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetByReference(string key)
    {
        if (!DocumentKey.IsValid(key))
        {
            return BadRequest(ApiResponse<object>.Error($"key: {DocumentKey.Rule}."));
        }

        return await Read(AssemblyOrderReader.ByKey, key, lookup => lookup switch
        {
            { Status: ReadStatus.Found, Order: { } order } => Ok(ApiResponse<AssemblyOrderDto>.Ok(order)),
            { Status: ReadStatus.NotFound } => NotFound(ApiResponse<object>.Error("No document carries the key")),
            { Status: ReadStatus.Conflict } => KeyConflict(lookup.Holders,
                "Several documents carry the key, one carries it in another letter case, it is not on an assembly order, or this API key may not see it"),
            _ => ReadFailed(),
        });
    }

    /// <summary>List every assembly order (ZPM) of a kit dated on a day or later, cancelled ones included.</summary>
    /// <remarks>
    /// By the dates on the order: one entered later with an earlier date is not listed, Nexo keeps no day of entry. The list is
    /// complete, or the answer is an error: 503 when the search failed, 403 when an order lies in a branch the API
    /// key was not granted, 404 when there is no such product. <paramref name="from"/> is required, <c>yyyy-MM-dd</c>.
    /// </remarks>
    [HttpGet("by-kit/{kitId:int}")]
    [ProducesResponseType(typeof(ApiResponse<List<AssemblyOfKitDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetByKit(int kitId, [FromQuery] string? from = null)
    {
        if (!StockAtDate.TryParseDay(from, out var day))
        {
            return BadRequest(ApiResponse<object>.Error($"from: required, {StockAtDate.DateFormat}."));
        }

        return await Read((sfera, id, branches) => AssemblyOrderReader.OfKit(sfera, id, day, branches), kitId, Answer);
    }

    /// <summary>Say whether an assembly order, its RW and its PW are still in Nexo, and whether they are cancelled.</summary>
    /// <remarks>
    /// Any one, two or three of the ids. <c>exists: false</c> only after a search that worked. 409 when an id belongs to another
    /// kind of document, 403 when a document lies in a branch the API key was not granted, 503 when the search failed.
    /// </remarks>
    [HttpGet("documents")]
    [ProducesResponseType(typeof(ApiResponse<AssemblyDocumentsDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetDocuments([FromQuery] int? orderId = null, [FromQuery] int? issueId = null, [FromQuery] int? receiptId = null)
    {
        var ids = new[] { orderId, issueId, receiptId }.Where(id => id != null).ToList();
        if (ids.Count == 0 || ids.Any(id => id <= 0))
        {
            return BadRequest(ApiResponse<object>.Error("orderId, issueId, receiptId: at least one, each greater than 0."));
        }

        return await Read((sfera, asked, branches) =>
            AssemblyOrderReader.States(sfera, asked.orderId, asked.issueId, asked.receiptId, branches), (orderId, issueId, receiptId), Answer);
    }

    /// <summary>One read on the SDK thread within the branches of the API key; 503 when it failed.</summary>
    private async Task<IActionResult> Read<TArgument, TResult>(
        Func<InsERT.Moria.Sfera.Uchwyt, TArgument, IReadOnlyCollection<string>, TResult> read, TArgument argument,
        Func<TResult, IActionResult> answer)
    {
        var grantedBranches = RequestBranch.Granted(User);
        try
        {
            return answer(await _sferaService.ExecuteWithLockAsync<TResult>(() => read(_sferaService.GetSfera(), argument, grantedBranches)));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[assembly production] Reading {Argument} failed", argument);
            return ReadFailed(errors: ServerError.Details(HttpContext));
        }
    }

    private IActionResult Answer<T>(AssemblyOrderReader.ReadResult<T> result) where T : class => result switch
    {
        { Status: ReadStatus.Found, Data: { } data } => Ok(ApiResponse<T>.Ok(data)),
        { Status: ReadStatus.NotFound } => NotFound(ApiResponse<object>.Error(result.Message!)),
        { Status: ReadStatus.Conflict } => Conflict(ApiResponse<object>.Error(result.Message!)),
        { Status: ReadStatus.Forbidden } => StatusCode(StatusCodes.Status403Forbidden, ApiResponse<object>.Error(result.Message!)),
        _ => ReadFailed(),
    };

    private IActionResult KeyConflict(List<ShopSaleExistingDocumentDto>? holders, string message) =>
        Conflict(new ApiResponse<List<ShopSaleExistingDocumentDto>> { Success = false, Data = holders ?? new(), Message = message });

    private ObjectResult ReadFailed(string message = "Reading Nexo failed; this does not mean there is no document. Retry later",
        List<string>? errors = null) =>
        StatusCode(StatusCodes.Status503ServiceUnavailable, ApiResponse<object>.Error(message, errors));

    private ObjectResult Unknown(List<string>? errors = null) => StatusCode(StatusCodes.Status500InternalServerError, ApiResponse<object>.Error(
        "The request failed and its outcome is unknown; ask GET /api/assembly/by-reference/{key} before retrying", errors));
}
