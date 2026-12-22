using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Responses;
using NexoSferaApi.Services;
using NexoSferaApi.Helpers;

namespace NexoSferaApi.Controllers;

/// <summary>
/// Organization structure (head office and branches, Centra Kosztow) endpoints
/// </summary>
[ApiController]
[Route("api/organization")]
[Authorize]
[Tags("Organization")]
public class OrganizationController : ControllerBase
{
    private readonly ISferaService _sferaService;
    private readonly ILogger<OrganizationController> _logger;

    public OrganizationController(ISferaService sferaService, ILogger<OrganizationController> logger)
    {
        _sferaService = sferaService;
        _logger = logger;
    }

    #region Branches

    /// <summary>
    /// Organisational units: the head office (Centrala) first, then every branch (Oddzial)
    /// </summary>
    /// <remarks>
    /// Each unit has <c>id</c>, <c>symbol</c>, <c>name</c>, <c>isHeadOffice</c>, <c>isActive</c>, <c>parentId</c> (a branch's
    /// head office) and <c>address</c> (one line). A document's <c>branchId</c> is one of these ids. Nexo has no active flag
    /// for units: <c>isActive</c> is false only for a branch Nexo marks deleted (see <see cref="OrganizationUnits"/>).
    /// </remarks>
    [HttpGet("branches")]
    [ProducesResponseType(typeof(ApiResponse<List<BranchDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<List<BranchDto>>>> GetBranches()
    {
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() => OrganizationUnits.ReadAll(_sferaService.GetSfera()));
            return Ok(ApiResponse<List<BranchDto>>.Ok(result));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting branches");
            return StatusCode(500, ApiResponse<List<BranchDto>>.Error("Error retrieving branches", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Organisational unit by ID: the head office or a branch
    /// </summary>
    [HttpGet("branches/{id}")]
    [ProducesResponseType(typeof(ApiResponse<BranchDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<BranchDto>), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<BranchDto>>> GetBranch(int id)
    {
        try
        {
            var dto = await _sferaService.ExecuteWithLockAsync(() =>
                OrganizationUnits.ReadAll(_sferaService.GetSfera()).FirstOrDefault(u => u.Id == id));

            if (dto == null)
                return NotFound(ApiResponse<BranchDto>.Error($"Branch with ID {id} not found"));

            return Ok(ApiResponse<BranchDto>.Ok(dto));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting branch {Id}", id);
            return StatusCode(500, ApiResponse<BranchDto>.Error("Error retrieving branch", ServerError.Details(HttpContext)));
        }
    }

    #endregion

    #region Cost Centers

    /// <summary>
    /// Get all cost centers
    /// </summary>
    [HttpGet("cost-centers")]
    [ProducesResponseType(typeof(ApiResponse<List<CostCenterDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<List<CostCenterDto>>>> GetCostCenters()
    {
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var manager = _sferaService.GetManager("CentraKosztow");
                if (manager == null) return (List<CostCenterDto>?)null;

                var allCenters = DynamicPropertyHelper.SafeGetAll((object)manager);

                var items = new List<CostCenterDto>();
                foreach (var c in allCenters.OrderBy(c => DynamicPropertyHelper.GetString(c, "Symbol") ?? ""))
                {
                    items.Add(MapCostCenter(c));
                }

                return items;
            });

            if (result == null)
                return StatusCode(500, ApiResponse<object>.Error("CentraKosztow manager not available"));

            return Ok(ApiResponse<List<CostCenterDto>>.Ok(result));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting cost centers");
            return StatusCode(500, ApiResponse<List<CostCenterDto>>.Error("Error retrieving cost centers", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Get cost center by ID
    /// </summary>
    [HttpGet("cost-centers/{id}")]
    [ProducesResponseType(typeof(ApiResponse<CostCenterDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<CostCenterDto>), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<CostCenterDto>>> GetCostCenter(int id)
    {
        try
        {
            var (managerNull, dto) = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var manager = _sferaService.GetManager("CentraKosztow");
                if (manager == null) return (true, (CostCenterDto?)null);

                var allCenters = DynamicPropertyHelper.SafeGetAll((object)manager);
                var center = allCenters.FirstOrDefault(c => DynamicPropertyHelper.GetId(c) == id);

                if (center == null)
                    return (false, (CostCenterDto?)null);

                return (false, MapCostCenter(center));
            });

            if (managerNull)
                return StatusCode(500, ApiResponse<object>.Error("CentraKosztow manager not available"));

            if (dto == null)
                return NotFound(ApiResponse<CostCenterDto>.Error($"Cost center with ID {id} not found"));

            return Ok(ApiResponse<CostCenterDto>.Ok(dto));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting cost center {Id}", id);
            return StatusCode(500, ApiResponse<CostCenterDto>.Error("Error retrieving cost center", ServerError.Details(HttpContext)));
        }
    }

    #endregion

    #region Mapping

    private static CostCenterDto MapCostCenter(dynamic c)
    {
        return new CostCenterDto
        {
            Id = DynamicPropertyHelper.GetId(c),
            Name = DynamicPropertyHelper.GetString(c, "Nazwa"),
            Symbol = DynamicPropertyHelper.GetString(c, "Symbol"),
            Description = DynamicPropertyHelper.GetString(c, "Opis"),
            IsActive = DynamicPropertyHelper.GetBool(c, "Aktywny")
        };
    }

    #endregion
}
