using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using NexoSferaApi.Configuration;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Responses;
using NexoSferaApi.Services;
using NexoSferaApi.Filters;

namespace NexoSferaApi.Controllers;

/// <summary>
/// Configuration and settings management endpoints
/// </summary>
[ApiController]
[Route("api/settings")]
[Authorize]
[Tags("Settings")]
public class SettingsController : ControllerBase
{
    private readonly IConfiguration _configuration;
    private readonly IOptionsMonitor<SferaSettings> _sferaSettings;
    private readonly ISferaService _sferaService;
    private readonly ILogger<SettingsController> _logger;
    private readonly IWebHostEnvironment _environment;

    public SettingsController(
        IConfiguration configuration,
        IOptionsMonitor<SferaSettings> sferaSettings,
        ISferaService sferaService,
        ILogger<SettingsController> logger,
        IWebHostEnvironment environment)
    {
        _configuration = configuration;
        _sferaSettings = sferaSettings;
        _sferaService = sferaService;
        _logger = logger;
        _environment = environment;
    }

    /// <summary>
    /// Get current connection settings (passwords masked)
    /// </summary>
    [HttpGet("connection")]
    [ProducesResponseType(typeof(ApiResponse<ConnectionSettingsDto>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<ConnectionSettingsDto>> GetConnectionSettings()
    {
        var settings = _sferaSettings.CurrentValue;

        var dto = new ConnectionSettingsDto
        {
            Server = settings.Server,
            Database = settings.Database,
            UseWindowsAuth = settings.UseWindowsAuth,
            SqlLogin = settings.UseWindowsAuth ? null : MaskValue(settings.SqlLogin),
            NexoLogin = settings.NexoLogin,
            Product = settings.Product,
            IsConnected = _sferaService.IsConnected,
            Environment = _environment.EnvironmentName
        };

        return Ok(ApiResponse<ConnectionSettingsDto>.Ok(dto));
    }

    /// <summary>
    /// Get API health and version info, with the effective configuration: the environment, the configuration files in
    /// use, every feature switch and list, and the log levels. No secrets, no connection strings.
    /// </summary>
    [HttpGet("info")]
    [ProducesResponseType(typeof(ApiResponse<ApiInfoDto>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<ApiInfoDto>> GetApiInfo()
    {
        var assembly = typeof(SettingsController).Assembly;
        var version = assembly.GetName().Version?.ToString() ?? "1.0.0";

        var dto = new ApiInfoDto
        {
            Name = "Nexo Sfera REST API",
            Version = version,
            Environment = _environment.EnvironmentName,
            DotNetVersion = Environment.Version.ToString(),
            ServerTime = DateTime.UtcNow,
            IsConnected = _sferaService.IsConnected,
            Configuration = HostSettings.Describe(_configuration, _environment)
        };

        return Ok(ApiResponse<ApiInfoDto>.Ok(dto));
    }

    /// <summary>
    /// Test database connection with current settings
    /// </summary>
    [HttpPost("connection/test")]
    [ProducesResponseType(typeof(ApiResponse<ConnectionTestResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ConnectionTestResultDto>>> TestConnection()
    {
        var result = new ConnectionTestResultDto();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            if (!_sferaService.IsConnected)
            {
                await _sferaService.InitializeAsync();
            }

            // Try to access Sfera to verify connection
            var sfera = _sferaService.GetSfera();
            result.Success = true;
            result.Message = "Connection successful";
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Message = $"Connection failed: {ServerError.Logged(_logger, ex, "Connection test failed")}";
        }

        stopwatch.Stop();
        result.ResponseTimeMs = stopwatch.ElapsedMilliseconds;

        return Ok(ApiResponse<ConnectionTestResultDto>.Ok(result));
    }

    /// <summary>
    /// Reconnect to Sfera with current settings
    /// </summary>
    [HttpPost("connection/reconnect")]
    [EnableRateLimiting("reconnect")]
    [ProducesResponseType(typeof(ApiResponse<ConnectionTestResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ConnectionTestResultDto>>> Reconnect()
    {
        var result = new ConnectionTestResultDto();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            // Reinitialize on the SDK STA thread - never dispose the singleton service itself,
            // that would permanently kill the work queue for the whole application.
            await _sferaService.ReinitializeAsync();

            result.Success = true;
            result.Message = "Reconnection successful";
            _logger.LogInformation("Sfera reconnected successfully");
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Message = $"Reconnection failed: {ServerError.Logged(_logger, ex, "Reconnection failed")}";
        }

        stopwatch.Stop();
        result.ResponseTimeMs = stopwatch.ElapsedMilliseconds;

        return Ok(ApiResponse<ConnectionTestResultDto>.Ok(result));
    }

    /// <summary>
    /// Update connection settings: writes the Sfera section of appsettings.Secrets.json in the bridge's folder (the
    /// host-only secrets file), keeping its other keys and the API keys. Applies after a restart of the service.
    /// Needs <c>Settings:ConnectionWriteEnabled</c> (404 otherwise) and a bridge-admin API key (403 otherwise).
    /// </summary>
    [HttpPut("connection")]
    [ConfigurationFlag("Settings:ConnectionWriteEnabled")]
    [AdminKey]
    [ProducesResponseType(typeof(ApiResponse<UpdateSettingsResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<UpdateSettingsResultDto>), StatusCodes.Status500InternalServerError)]
    public ActionResult<ApiResponse<UpdateSettingsResultDto>> UpdateConnectionSettings(
        [FromBody] UpdateConnectionSettingsRequest request)
    {
        var result = new UpdateSettingsResultDto();

        // Validate request
        if (string.IsNullOrWhiteSpace(request.Server))
        {
            return BadRequest(ApiResponse<object>.Error("Server is required"));
        }
        if (string.IsNullOrWhiteSpace(request.Database))
        {
            return BadRequest(ApiResponse<object>.Error("Database is required"));
        }
        if (!request.UseWindowsAuth && string.IsNullOrWhiteSpace(request.SqlLogin))
        {
            return BadRequest(ApiResponse<object>.Error("SQL Login is required when not using Windows auth"));
        }
        if (!request.UseWindowsAuth && string.IsNullOrWhiteSpace(request.SqlPassword))
        {
            return BadRequest(ApiResponse<object>.Error("SQL Password is required when not using Windows auth"));
        }

        // Never appsettings.json: it is tracked in the repository and every deploy replaces it.
        try
        {
            var values = new Dictionary<string, JsonNode?>
            {
                ["Server"] = request.Server,
                ["Database"] = request.Database,
                ["UseWindowsAuth"] = request.UseWindowsAuth,
                ["SqlLogin"] = request.UseWindowsAuth ? null : request.SqlLogin,
                ["SqlPassword"] = request.UseWindowsAuth ? null : request.SqlPassword,
            };
            // Not sent = unchanged.
            if (request.NexoLogin != null) values["NexoLogin"] = request.NexoLogin;
            if (request.NexoPassword != null) values["NexoPassword"] = request.NexoPassword;
            if (request.Product != null) values["Product"] = request.Product;

            if (!HostSettings.UpdateSecretsSection(
                    Path.Combine(_environment.ContentRootPath, HostSettings.SecretsFileName), "Sfera", values))
            {
                return BadRequest(ApiResponse<object>.Error(
                    $"{HostSettings.SecretsFileName}, or the {HostSettings.SecretsFileName}.tmp left in its place, does not hold a "
                    + "JSON object; nothing was saved. Fix it on the host"));
            }

            result.Updated = true;
            result.RequiresRestart = true;
            result.Message = $"Saved to {HostSettings.SecretsFileName}. Restart the bridge service to apply it: the "
                + "connection pool keeps the settings it started with.";

            _logger.LogInformation("Connection settings updated via API in {SecretsFile}", HostSettings.SecretsFileName);
        }
        catch (Exception ex)
        {
            result.Updated = false;
            result.Message = $"Failed to update settings: {ServerError.Logged(_logger, ex, "Failed to update settings file")}";
            return StatusCode(500, new ApiResponse<UpdateSettingsResultDto> { Success = false, Data = result, Message = result.Message });
        }

        return Ok(ApiResponse<UpdateSettingsResultDto>.Ok(result));
    }

    private static string? MaskValue(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        if (value.Length <= 4) return "****";
        return value[..2] + "****" + value[^2..];
    }
}

#region DTOs

public class ConnectionSettingsDto
{
    public string Server { get; set; } = string.Empty;
    public string Database { get; set; } = string.Empty;
    public bool UseWindowsAuth { get; set; }
    public string? SqlLogin { get; set; }
    public string NexoLogin { get; set; } = string.Empty;
    public string Product { get; set; } = string.Empty;
    public bool IsConnected { get; set; }
    public string Environment { get; set; } = string.Empty;
}

public class ApiInfoDto
{
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Environment { get; set; } = string.Empty;
    public string DotNetVersion { get; set; } = string.Empty;
    public DateTime ServerTime { get; set; }
    public bool IsConnected { get; set; }

    /// <summary>The effective configuration without secrets (HostSettings.Describe).</summary>
    public ConfigurationSummary Configuration { get; set; } = new();
}

public class ConnectionTestResultDto
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public long ResponseTimeMs { get; set; }
}

public class UpdateConnectionSettingsRequest
{
    public string Server { get; set; } = string.Empty;
    public string Database { get; set; } = string.Empty;
    public bool UseWindowsAuth { get; set; } = true;
    public string? SqlLogin { get; set; }
    public string? SqlPassword { get; set; }
    public string? NexoLogin { get; set; }
    public string? NexoPassword { get; set; }
    public string? Product { get; set; }
}

public class UpdateSettingsResultDto
{
    public bool Updated { get; set; }
    public string Message { get; set; } = string.Empty;
    public bool RequiresRestart { get; set; }
}

#endregion
