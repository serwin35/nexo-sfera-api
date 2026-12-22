using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using NexoSferaApi.Models.Responses;
using NexoSferaApi.Services;

namespace NexoSferaApi.Controllers;

/// <summary>An assembly order (ZPM) with the caller's own components, realized on save into an RW and a PW.</summary>
/// <remarks>
/// Separate from <c>AssemblyController</c> on purpose: a bridge without this route answers 404 and saves nothing, while a new
/// field on <c>realize</c> would be ignored there and the kit assembled with the components of its card.
/// </remarks>
[ApiController]
[Route("api/assembly")]
[Authorize]
[Tags("Assembly (ZPM / ZPR)")]
public class AssemblyProductionController : ControllerBase
{
    private readonly ISferaService _sferaService;
    private readonly ILogger<AssemblyProductionController> _logger;

    public AssemblyProductionController(ISferaService sferaService, ILogger<AssemblyProductionController> logger)
    {
        _sferaService = sferaService;
        _logger = logger;
    }

    /// <summary>
    /// Assemble a kit from its card (<c>composition: card</c>) or from the listed components only (<c>list</c>).
    /// </summary>
    /// <remarks>
    /// Prototype: there is no idempotency key yet, so a repeated <c>apply</c> assembles the kits again. 200: dry run, nothing
    /// saved (the default). 201: saved; <c>state</c> and <c>differences</c> say whether the RW and the PW came out as
    /// requested. 400: the request is malformed. 422: Nexo cannot assemble it as asked; nothing was saved. 500: with
    /// <c>apply</c> the outcome is unknown.
    /// </remarks>
    [HttpPost("production")]
    [ProducesResponseType(typeof(ApiResponse<AssemblyProductionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<AssemblyProductionDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<AssemblyProductionDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<AssemblyProductionDto>), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> CreateProduction([FromBody] AssemblyProductionRequest? request)
    {
        var (errors, order) = AssemblyProductionRules.Validate(request);
        if (order == null)
        {
            return BadRequest(ApiResponse<AssemblyProductionDto>.Error("Invalid assembly; nothing was saved", errors));
        }

        AssemblyProductionDto result;
        try
        {
            result = await _sferaService.ExecuteWithLockAsync(() =>
                AssemblyProduction.Create(_sferaService.GetSfera(), order, _logger));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[assembly production] Kit {Kit} x{Quantity}, apply {Apply}: failed; with apply the outcome is unknown",
                order.KitId, order.Quantity, order.Apply);
            return StatusCode(StatusCodes.Status500InternalServerError, ApiResponse<AssemblyProductionDto>.Error(
                "Assembly failed; with apply, look for the order in Subiekt before retrying", ServerError.Details(HttpContext)));
        }

        if (result.Saved)
        {
            _logger.LogInformation("[assembly production] Kit {Kit} x{Quantity}: {State}, order {Order}, RW {Issue}, PW {Receipt}",
                order.KitId, order.Quantity, result.State, result.Order?.Number, result.Issue?.Number, result.Receipt?.Number);
            return StatusCode(StatusCodes.Status201Created, ApiResponse<AssemblyProductionDto>.Ok(result, $"Saved: {result.State}"));
        }

        if (result.Refusals.Count > 0 || result.CanSave == false)
        {
            return UnprocessableEntity(new ApiResponse<AssemblyProductionDto>
            {
                Success = false,
                Data = result,
                Message = "Nexo cannot assemble the kit as requested; nothing was saved",
                Errors = result.Refusals,
            });
        }

        return Ok(ApiResponse<AssemblyProductionDto>.Ok(result, "Dry run: nothing saved"));
    }
}
