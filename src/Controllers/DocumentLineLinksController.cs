using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Responses;
using NexoSferaApi.Services;
using Rules = NexoSferaApi.Helpers.DocumentLineLinksRules;

namespace NexoSferaApi.Controllers;

/// <summary>
/// Line-level links of a saved document (read only): <c>GET /api/documents/{id}/line-links</c>. Kept out of
/// <c>DocumentsController</c> so the route stays one small file; it shares <c>/api/documents</c>.
/// </summary>
[ApiController]
[Route("api/documents")]
[Authorize]
[Tags("Documents")]
public class DocumentLineLinksController : ControllerBase
{
    private readonly ISferaService _sferaService;
    private readonly ILogger<DocumentLineLinksController> _logger;

    public DocumentLineLinksController(ISferaService sferaService, ILogger<DocumentLineLinksController> logger)
    {
        _sferaService = sferaService;
        _logger = logger;
    }

    /// <summary>
    /// Per line of a saved document: the lines of other documents it realizes or is realized by, its warehouse ↔
    /// commercial pair, its corrections, and the deliveries (lots) it brought in or took from. Read only.
    /// </summary>
    /// <remarks>
    /// Answers, before a write on a PZ, FZ, WZ or FS, "is this PZ line invoiced, by which FZ line, and has its stock left?":
    /// the PZ line's <c>realizedBy</c> names the FZ lines, its <c>deliveriesIn</c> give each delivery's <c>remaining</c>.
    /// Lines by line number, <c>pageSize</c> per page (default 100, at most 500); <c>lineId</c> reads one line. Link and
    /// stock quantities are in the base unit. A linked document in a branch the API key was not granted keeps its link,
    /// type symbol and quantities, with <c>accessible: false</c> and no id or number. 404, one message for both: no such
    /// document, or one in a branch the key was not granted; also 404 for a <c>lineId</c> not on the document. Nothing is
    /// written; the queries run as SQL, at most 9 per request whatever the number of lines.
    /// </remarks>
    /// <param name="id">Document id (<c>Dokument.Id</c>).</param>
    /// <param name="lineId">Only this line (<c>PozycjaDokumentu.Id</c>).</param>
    /// <param name="page">1-based page of lines.</param>
    /// <param name="pageSize">Lines per page, 1–500.</param>
    [HttpGet("{id}/line-links")]
    [ProducesResponseType(typeof(ApiResponse<DocumentLineLinksDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<DocumentLineLinksDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<DocumentLineLinksDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<DocumentLineLinksDto>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<DocumentLineLinksDto>>> GetLineLinks(
        int id,
        [FromQuery] int? lineId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = Rules.DefaultPageSize)
    {
        var invalid = Rules.CheckRequest(lineId, page, pageSize);
        if (invalid.Count > 0)
        {
            return BadRequest(ApiResponse<DocumentLineLinksDto>.Error("Invalid line-links request", invalid));
        }

        var grantedBranches = RequestBranch.Granted(User);
        DocumentLineLinks.Outcome outcome;
        try
        {
            outcome = await _sferaService.ExecuteWithLockAsync(() =>
                DocumentLineLinks.Read(_sferaService.GetSfera(), id, lineId, page, pageSize, grantedBranches));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[LineLinks] {Id}: reading failed", id);
            return StatusCode(500, ApiResponse<DocumentLineLinksDto>.Error(
                "The line links could not be read; the bridge log has the details"));
        }

        return outcome.Status switch
        {
            DocumentLineLinks.Status.Ok => Ok(ApiResponse<DocumentLineLinksDto>.Ok(outcome.Result!)),
            _ => NotFound(ApiResponse<DocumentLineLinksDto>.Error(outcome.Message ?? $"Document with ID {id} not found")),
        };
    }
}
