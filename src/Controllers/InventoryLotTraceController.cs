using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using InsERT.Moria.Sfera;
using Microsoft.Data.SqlClient;
using NexoSferaApi.Filters;
using NexoSferaApi.Models.Responses;
using NexoSferaApi.Services;

namespace NexoSferaApi.Controllers;

/// <summary>
/// Which issues and reservations took each delivery of a product (read only).
/// </summary>
/// <remarks>
/// A back-dated RW, FS or PA is refused when <c>IloscWolna</c> on its day is too low: every delivery received up to
/// that day may already be taken by a later issue (WZ, RW) or a reservation, because Nexo links each
/// <c>Rozchody</c> row to the receipt it came from (<c>PrzychodZrodlowy_Id</c>). This endpoint lists, per receipt
/// (<c>Przychody</c>), the document that brought it in and every issue that took from it, with that issue's
/// document (through <c>Wydania</c>) or reservation document (through <c>Rezerwacje</c>). It only reads.
/// </remarks>
[ApiController]
[Route("api/inventory")]
[Authorize]
[Tags("Inventory")]
public class InventoryLotTraceController : ControllerBase
{
    private const string Schema = "ModelDanychContainer";

    private const string ReceiptsSql = $@"
SELECT pr.Id, pr.Data, pr.Ilosc, pr.RozchodZrodlowy_Id,
       (SELECT STRING_AGG(d.NumerWewnetrzny_PelnaSygnatura, ', ')
          FROM {Schema}.PozycjeDokumentu pd
          JOIN {Schema}.Dokumenty d ON d.Id = pd.Dokument_Id
         WHERE pa.Przyjecie_Id IS NOT NULL AND pd.Przyjecie_Id = pa.Przyjecie_Id) AS Dokumenty
  FROM {Schema}.Przychody pr
  JOIN {Schema}.Asortymenty a ON a.Id = pr.Asortyment_Id
  JOIN {Schema}.Magazyny m ON m.Id = pr.Magazyn_Id
  LEFT JOIN {Schema}.Partie pa ON pa.Id = pr.Partia_Id
 WHERE a.Symbol = @symbol AND m.Symbol = @warehouse
 ORDER BY pr.Data, pr.Id";

    private const string IssuesSql = $@"
SELECT ro.Id, ro.Data, ro.Ilosc, ro.PrzychodZrodlowy_Id, ro.Wydanie_Id, ro.Rezerwacja_Id,
       (SELECT STRING_AGG(d.NumerWewnetrzny_PelnaSygnatura, ', ')
          FROM {Schema}.PozycjeDokumentu pd
          JOIN {Schema}.Dokumenty d ON d.Id = pd.Dokument_Id
         WHERE ro.Wydanie_Id IS NOT NULL AND pd.Wydanie_Id = ro.Wydanie_Id) AS DokumentyWydania,
       (SELECT STRING_AGG(d.NumerWewnetrzny_PelnaSygnatura, ', ')
          FROM {Schema}.PozycjeDokumentu pd
          JOIN {Schema}.Dokumenty d ON d.Id = pd.Dokument_Id
         WHERE ro.Rezerwacja_Id IS NOT NULL AND pd.Rezerwacja_Id = ro.Rezerwacja_Id) AS DokumentyRezerwacji,
       ro.SesjaRezerwujaca
  FROM {Schema}.Rozchody ro
  JOIN {Schema}.Asortymenty a ON a.Id = ro.Asortyment_Id
  JOIN {Schema}.Magazyny m ON m.Id = ro.Magazyn_Id
 WHERE a.Symbol = @symbol AND m.Symbol = @warehouse
 ORDER BY ro.Data, ro.Id";

    private readonly ISferaService _sferaService;
    private readonly ILogger<InventoryLotTraceController> _logger;

    public InventoryLotTraceController(ISferaService sferaService, ILogger<InventoryLotTraceController> logger)
    {
        _sferaService = sferaService;
        _logger = logger;
    }

    /// <summary>
    /// Every delivery of a product in a warehouse and the issues that took from it (read only).
    /// </summary>
    /// <param name="symbol">Product symbol (Asortymenty.Symbol).</param>
    /// <param name="warehouse">Warehouse symbol, default MG.</param>
    [HttpGet("lot-trace")]
    [ProducesResponseType(typeof(ApiResponse<LotTraceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LotTraceDto>>> GetLotTrace(
        [FromQuery] string? symbol,
        [FromQuery] string? warehouse)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            return BadRequest(ApiResponse<LotTraceDto>.Error("symbol is required"));
        }

        var productSymbol = symbol.Trim();
        var warehouseSymbol = string.IsNullOrWhiteSpace(warehouse) ? "MG" : warehouse.Trim();
        var connectionString = _sferaService.GetConnectionString();
        if (string.IsNullOrEmpty(connectionString))
        {
            return StatusCode(503, ApiResponse<LotTraceDto>.Error("Not connected to Nexo"));
        }

        try
        {
            var receipts = new List<LotTraceReceiptDto>();
            var issues = new List<LotTraceIssueDto>();
            await using (var connection = new SqlConnection(connectionString))
            {
                await connection.OpenAsync();
                // Read only: nothing below writes, and the transaction is rolled back at the end.
                await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);

                await using (var cmd = new SqlCommand(ReceiptsSql, connection, transaction))
                {
                    cmd.CommandTimeout = 60;
                    cmd.Parameters.Add(new SqlParameter("@symbol", System.Data.SqlDbType.NVarChar, 255) { Value = productSymbol });
                    cmd.Parameters.Add(new SqlParameter("@warehouse", System.Data.SqlDbType.NVarChar, 255) { Value = warehouseSymbol });
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        receipts.Add(new LotTraceReceiptDto
                        {
                            ReceiptId = reader.GetInt32(0),
                            Date = reader.IsDBNull(1) ? null : reader.GetDateTime(1),
                            Quantity = reader.IsDBNull(2) ? 0m : reader.GetDecimal(2),
                            ReturnOfIssueId = reader.IsDBNull(3) ? null : reader.GetInt32(3),
                            Documents = reader.IsDBNull(4) ? null : reader.GetString(4)
                        });
                    }
                }

                await using (var cmd = new SqlCommand(IssuesSql, connection, transaction))
                {
                    cmd.CommandTimeout = 60;
                    cmd.Parameters.Add(new SqlParameter("@symbol", System.Data.SqlDbType.NVarChar, 255) { Value = productSymbol });
                    cmd.Parameters.Add(new SqlParameter("@warehouse", System.Data.SqlDbType.NVarChar, 255) { Value = warehouseSymbol });
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        issues.Add(new LotTraceIssueDto
                        {
                            IssueId = reader.GetInt32(0),
                            Date = reader.IsDBNull(1) ? null : reader.GetDateTime(1),
                            Quantity = reader.IsDBNull(2) ? 0m : reader.GetDecimal(2),
                            SourceReceiptId = reader.IsDBNull(3) ? null : reader.GetInt32(3),
                            IssueDocuments = reader.IsDBNull(6) ? null : reader.GetString(6),
                            ReservationDocuments = reader.IsDBNull(7) ? null : reader.GetString(7),
                            IsReservation = !reader.IsDBNull(5) && reader.IsDBNull(4),
                            ReservingSession = reader.IsDBNull(8) ? null : Convert.ToString(reader.GetValue(8), System.Globalization.CultureInfo.InvariantCulture)
                        });
                    }
                }

                await transaction.RollbackAsync();
            }

            return Ok(ApiResponse<LotTraceDto>.Ok(LotTrace.Build(productSymbol, warehouseSymbol, receipts, issues)));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error tracing lots of {Symbol} in {Warehouse}", productSymbol, warehouseSymbol);
            return StatusCode(500, ApiResponse<LotTraceDto>.Error(
                "Lot trace could not be read; the bridge log has the details", new List<string>()));
        }
    }
}

/// <summary>
/// Moves part of an issued quantity (one <c>Rozchody</c> row of a WZ/RW/FS...) from the receipt it took to another
/// receipt of the same product and warehouse, through Nexo's executor (<c>IWydanie.Wycofaj</c> then
/// <c>IWydanie.Zadysponuj</c>, saved by <c>IMagazynier.Zapisz</c>), so costs and stock stay Nexo's own.
/// </summary>
/// <remarks>
/// Why: a later issue that took an old delivery blocks a back-dated document of the ILUO migration (the old
/// delivery is not free on its day). Swapping the later issue to a newer delivery frees the old one.
/// The document, its date and quantity do not change; its warehouse cost follows the new delivery.
/// Without <c>apply=true</c> nothing is called on the executor: the answer only says what would change.
/// </remarks>
[ApiController]
[Route("api/inventory")]
[Authorize]
[Tags("Inventory")]
public class InventoryLotSwapController : ControllerBase
{
    private readonly ISferaService _sferaService;
    private readonly ILogger<InventoryLotSwapController> _logger;
    private readonly IConfiguration _configuration;

    public InventoryLotSwapController(ISferaService sferaService, ILogger<InventoryLotSwapController> logger,
        IConfiguration configuration)
    {
        _sferaService = sferaService;
        _logger = logger;
        _configuration = configuration;
    }

    /// <summary>
    /// Database of the current request's connection when writes are allowed there
    /// (<c>Inventory:LotSwapDatabases</c>, e.g. a restored test copy first); null otherwise.
    /// </summary>
    private string? WriteBlockedReason()
    {
        var connectionString = _sferaService.GetConnectionString();
        var database = string.IsNullOrEmpty(connectionString)
            ? null
            : new SqlConnectionStringBuilder(connectionString).InitialCatalog;
        var allowed = _configuration.GetSection("Inventory:LotSwapDatabases").Get<string[]>() ?? Array.Empty<string>();
        if (database != null && allowed.Contains(database, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        return $"Writes are not allowed on database '{database ?? "?"}' (Inventory:LotSwapDatabases); dry runs work everywhere";
    }

    /// <summary>Move an issue from one delivery to another (dry run unless apply=true).</summary>
    /// <remarks>Off unless <c>Inventory:LotSwapEnabled=true</c>: each apply changes an existing production document's
    /// warehouse issue and needs the owner's order for that document. Document cost fields
    /// (<c>PozycjeDokumentu.KosztMagazynowy</c>) are not recalculated by the executor.</remarks>
    [HttpPost("lot-swap")]
    [ConfigurationFlag("Inventory:LotSwapEnabled")]
    [ProducesResponseType(typeof(ApiResponse<LotSwapResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LotSwapResultDto>>> SwapLot([FromBody] LotSwapRequest request)
    {
        if (request == null || request.IssueId <= 0 || request.ToReceiptId <= 0 || request.Quantity <= 0)
        {
            return BadRequest(ApiResponse<LotSwapResultDto>.Error("issueId, toReceiptId and a positive quantity are required"));
        }

        if (request.Apply && WriteBlockedReason() is { } blocked)
        {
            return StatusCode(403, ApiResponse<LotSwapResultDto>.Error(blocked));
        }

        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var sfera = _sferaService.GetSfera();
                var magazynier = sfera.PodajObiektTypu<InsERT.Moria.EgzekutorMagazynowy.IMagazynier>();
                var rozchod = magazynier.Dane.Rozchody("Wydanie", "PrzychodZrodlowy", "Asortyment", "Magazyn", "Rezerwacja")
                    .FirstOrDefault(r => r.Id == request.IssueId);
                if (rozchod == null)
                {
                    return LotSwapOutcome.Refused(404, $"Issue (Rozchody.Id) {request.IssueId} not found");
                }

                var target = magazynier.Dane.Przychody("Asortyment", "Magazyn")
                    .FirstOrDefault(p => p.Id == request.ToReceiptId);
                if (target == null)
                {
                    return LotSwapOutcome.Refused(404, $"Receipt (Przychody.Id) {request.ToReceiptId} not found");
                }

                var dto = new LotSwapResultDto
                {
                    IssueId = rozchod.Id,
                    IssueDate = rozchod.Data,
                    IssueQuantity = rozchod.Ilosc,
                    FromReceiptId = rozchod.PrzychodZrodlowy?.Id,
                    FromReceiptDate = rozchod.PrzychodZrodlowy?.Data,
                    ToReceiptId = target.Id,
                    ToReceiptDate = target.Data,
                    Quantity = request.Quantity,
                    Applied = false
                };

                var issueId = rozchod.Id;
                var targetId = target.Id;
                // A return of an issue is a new Przychody row, so what is left on the target is its quantity minus
                // every issue (or disposition) that took from it.
                var targetTaken = magazynier.Dane.Rozchody().Where(r => r.PrzychodZrodlowy.Id == targetId)
                    .Select(r => (decimal?)r.Ilosc).Sum() ?? 0m;
                dto.ToReceiptFree = target.Ilosc - targetTaken;

                var refusal = LotSwapRules.Check(
                    issueIsWarehouseIssue: rozchod.Wydanie != null,
                    issueQuantity: rozchod.Ilosc,
                    quantity: request.Quantity,
                    sameProduct: rozchod.Asortyment?.Id == target.Asortyment?.Id,
                    sameWarehouse: rozchod.Magazyn?.Id == target.Magazyn?.Id,
                    sameReceipt: rozchod.PrzychodZrodlowy?.Id == target.Id,
                    issueDate: rozchod.Data,
                    targetDate: target.Data,
                    hasSourceReceipt: rozchod.PrzychodZrodlowy != null,
                    belongsToReservation: rozchod.Rezerwacja != null,
                    wasReturned: magazynier.Dane.Przychody().Any(p => p.RozchodZrodlowy.Id == issueId),
                    isSessionDisposition: rozchod.SesjaRezerwujaca != null,
                    targetFree: dto.ToReceiptFree.Value);
                if (refusal != null)
                {
                    return LotSwapOutcome.Refused(400, refusal, dto);
                }

                if (!request.Apply)
                {
                    dto.Message = "Dry run: nothing changed. Send apply=true to move the quantity.";
                    return LotSwapOutcome.Done(dto);
                }

                _logger.LogWarning("LOT SWAP apply: issue {IssueId} ({IssueDate:o}) {Quantity} from receipt {From} ({FromDate:o}) to receipt {To} ({ToDate:o})",
                    issueId, rozchod.Data, request.Quantity, rozchod.PrzychodZrodlowy!.Id, rozchod.PrzychodZrodlowy.Data, targetId, target.Data);
                var wydanie = magazynier.Znajdz(rozchod.Wydanie);
                InsERT.Moria.ModelDanych.Rozchod? created = null;
                try
                {
                    wydanie.Wycofaj(request.Quantity, rozchod.PrzychodZrodlowy, rozchod.Data);
                    created = wydanie.Zadysponuj(request.Quantity, target, rozchod.Data);
                    if (!magazynier.Zapisz())
                    {
                        throw new InvalidOperationException("IMagazynier.Zapisz returned false");
                    }
                }
                catch (Exception)
                {
                    // Release a disposition made for this session so it cannot hold the target receipt or be saved
                    // by a later Zapisz; then the bridge log and a lot-trace read show what stayed.
                    if (created != null)
                    {
                        try
                        {
                            sfera.PodajObiektTypu<InsERT.Moria.EgzekutorMagazynowy.IEgzekutor>().AnulujDyspozycje(created);
                        }
                        catch (Exception cleanup)
                        {
                            _logger.LogError(cleanup, "LOT SWAP cleanup failed for issue {IssueId}: reconnect the bridge and check lot-trace", issueId);
                        }
                    }

                    throw;
                }

                _logger.LogWarning("LOT SWAP saved: issue {IssueId} moved {Quantity} to receipt {To}", issueId, request.Quantity, targetId);
                dto.Applied = true;
                dto.Message = "Moved.";
                return LotSwapOutcome.Done(dto);
            });

            return result.StatusCode switch
            {
                200 => Ok(ApiResponse<LotSwapResultDto>.Ok(result.Dto!)),
                404 => NotFound(ApiResponse<LotSwapResultDto>.Error(result.Error!)),
                409 => Conflict(ApiResponse<LotSwapResultDto>.Error(result.Error!)),
                _ => BadRequest(ApiResponse<LotSwapResultDto>.Error(result.Error!))
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lot swap failed for issue {IssueId} to receipt {ReceiptId}", request.IssueId, request.ToReceiptId);
            return StatusCode(500, ApiResponse<LotSwapResultDto>.Error(
                "Lot swap failed; the bridge log has the details", new List<string> { ex.Message }));
        }
    }

    /// <summary>
    /// Nexo's "korekta kosztów magazynowych" (KK) for a warehouse and a date range: <c>Przelicz</c> finds every
    /// document whose warehouse cost changed (e.g. after a lot swap) and adds a cost correction to its positions;
    /// the documents themselves are not edited. Dry run (calculate, do not save) unless apply=true.
    /// </summary>
    [HttpPost("cost-correction")]
    [ConfigurationFlag("Inventory:LotSwapEnabled")]
    [ProducesResponseType(typeof(ApiResponse<CostCorrectionResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CostCorrectionResultDto>>> CorrectCosts([FromBody] CostCorrectionRequest request)
    {
        if (request == null || request.DateFrom == default || request.DateTo == default || request.DateTo < request.DateFrom)
        {
            return BadRequest(ApiResponse<CostCorrectionResultDto>.Error("dateFrom and dateTo (dateTo >= dateFrom) are required"));
        }

        if (request.Apply && WriteBlockedReason() is { } blocked)
        {
            return StatusCode(403, ApiResponse<CostCorrectionResultDto>.Error(blocked));
        }

        var warehouseSymbol = string.IsNullOrWhiteSpace(request.Warehouse) ? "MG" : request.Warehouse.Trim();
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var sfera = _sferaService.GetSfera();
                var magazyn = sfera.Magazyny().Dane.Wszystkie().FirstOrDefault(m => m.Symbol == warehouseSymbol);
                if (magazyn == null)
                {
                    return (status: 404, dto: (CostCorrectionResultDto?)null, errors: new List<string> { $"Warehouse '{warehouseSymbol}' not found" });
                }

                var kk = sfera.KorektyKosztow().UtworzKorekteKosztowMagazynowych();
                try
                {
                    kk.Dane.Magazyn = magazyn;
                    kk.Dane.DataPoczatkowa = request.DateFrom.Date;
                    kk.Dane.DataKoncowa = request.DateTo.Date;
                    kk.Przelicz();

                    var dto = new CostCorrectionResultDto
                    {
                        Warehouse = warehouseSymbol,
                        DateFrom = request.DateFrom.Date,
                        DateTo = request.DateTo.Date,
                        Documents = kk.Dane.KorektyKosztowDokumentow
                            .Select(d => new CostCorrectionDocumentDto
                            {
                                DocumentId = d.DokumentId,
                                Correction = Convert.ToString(d.KorektaKosztuMagazynowegoWWalucieSystemowej, System.Globalization.CultureInfo.InvariantCulture)
                            })
                            .ToList()
                    };

                    if (!request.Apply || dto.Documents.Count == 0)
                    {
                        dto.Message = dto.Documents.Count == 0
                            ? "Nothing to correct in this range."
                            : "Dry run: nothing saved. Send apply=true to save the cost correction.";
                        return (status: 200, dto: (CostCorrectionResultDto?)dto, errors: new List<string>());
                    }

                    _logger.LogWarning("COST CORRECTION apply: {Warehouse} {From:yyyy-MM-dd}..{To:yyyy-MM-dd}, {Count} documents",
                        warehouseSymbol, dto.DateFrom, dto.DateTo, dto.Documents.Count);
                    if (!kk.Zapisz())
                    {
                        var errors = kk.Bledy.Select(b => b?.ToString() ?? "Unknown error").ToList();
                        return (status: 422, dto: (CostCorrectionResultDto?)dto, errors);
                    }

                    dto.Saved = true;
                    dto.Message = "Saved.";
                    return (status: 200, dto: (CostCorrectionResultDto?)dto, errors: new List<string>());
                }
                finally
                {
                    (kk as IDisposable)?.Dispose();
                }
            });

            return result.status switch
            {
                200 => Ok(ApiResponse<CostCorrectionResultDto>.Ok(result.dto!)),
                404 => NotFound(ApiResponse<CostCorrectionResultDto>.Error(result.errors[0])),
                _ => UnprocessableEntity(ApiResponse<CostCorrectionResultDto>.Error("Nexo did not save the cost correction", result.errors))
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Cost correction failed for {Warehouse} {From}..{To}", warehouseSymbol, request.DateFrom, request.DateTo);
            return StatusCode(500, ApiResponse<CostCorrectionResultDto>.Error(
                "Cost correction failed; the bridge log has the details", new List<string> { ex.Message }));
        }
    }

    private sealed record LotSwapOutcome(int StatusCode, LotSwapResultDto? Dto, string? Error)
    {
        public static LotSwapOutcome Done(LotSwapResultDto dto) => new(200, dto, null);
        public static LotSwapOutcome Refused(int status, string error, LotSwapResultDto? dto = null) => new(status, dto, error);
    }
}

/// <summary>Checks before a lot swap; no database access, so it is unit-testable.</summary>
public static class LotSwapRules
{
    public static string? Check(bool issueIsWarehouseIssue, decimal issueQuantity, decimal quantity, bool sameProduct,
        bool sameWarehouse, bool sameReceipt, DateTime issueDate, DateTime targetDate, bool hasSourceReceipt = true,
        bool belongsToReservation = false, bool wasReturned = false, bool isSessionDisposition = false,
        decimal? targetFree = null)
    {
        if (!issueIsWarehouseIssue)
        {
            return "The issue is not part of a warehouse issue (it may be a reservation); only issues of WZ/RW/FS... can be swapped";
        }

        if (!hasSourceReceipt)
        {
            return "The issue has no source receipt";
        }

        if (belongsToReservation)
        {
            return "The issue realizes a reservation (e.g. a WZ from a ZK); withdrawing it could give the quantity back to the reservation";
        }

        if (wasReturned)
        {
            return "The issue was returned or moved already (a receipt points to it as its source)";
        }

        if (isSessionDisposition)
        {
            return "The issue is an unconfirmed disposition of an application session";
        }

        if (quantity > issueQuantity)
        {
            return $"Quantity {quantity} is more than the issue holds ({issueQuantity})";
        }

        if (!sameProduct)
        {
            return "The target receipt is another product";
        }

        if (!sameWarehouse)
        {
            return "The target receipt is in another warehouse";
        }

        if (sameReceipt)
        {
            return "The issue already takes from that receipt";
        }

        // Full time, not the day: Nexo refuses an issue dated before its source receipt (DataRozchoduPrzedPrzychoduZrodlowego).
        if (targetDate > issueDate)
        {
            return $"The target receipt ({targetDate:yyyy-MM-dd HH:mm:ss}) comes after the issue ({issueDate:yyyy-MM-dd HH:mm:ss}); Nexo issues only from earlier receipts";
        }

        if (targetFree.HasValue && targetFree.Value < quantity)
        {
            return $"The target receipt has {targetFree.Value} left, less than {quantity}";
        }

        return null;
    }
}

public class CostCorrectionRequest
{
    public string? Warehouse { get; set; }
    public DateTime DateFrom { get; set; }
    public DateTime DateTo { get; set; }
    /// <summary>False (default): calculate only. True: save the cost correction document.</summary>
    public bool Apply { get; set; }
}

public class CostCorrectionResultDto
{
    public string Warehouse { get; set; } = "";
    public DateTime DateFrom { get; set; }
    public DateTime DateTo { get; set; }
    public List<CostCorrectionDocumentDto> Documents { get; set; } = new();
    public bool Saved { get; set; }
    public string? Message { get; set; }
}

public class CostCorrectionDocumentDto
{
    public int? DocumentId { get; set; }
    /// <summary>Correction of the warehouse cost in PLN, as Nexo computed it.</summary>
    public string? Correction { get; set; }
}

public class LotSwapRequest
{
    /// <summary>Rozchody.Id of the issue to move (from GET /api/inventory/lot-trace).</summary>
    public int IssueId { get; set; }
    /// <summary>Przychody.Id of the receipt to take from instead.</summary>
    public int ToReceiptId { get; set; }
    /// <summary>Quantity to move, in the warehouse unit; at most the issue's quantity.</summary>
    public decimal Quantity { get; set; }
    /// <summary>False (default): only check. True: move it.</summary>
    public bool Apply { get; set; }
}

public class LotSwapResultDto
{
    public int IssueId { get; set; }
    public DateTime IssueDate { get; set; }
    public decimal IssueQuantity { get; set; }
    public int? FromReceiptId { get; set; }
    public DateTime? FromReceiptDate { get; set; }
    public int ToReceiptId { get; set; }
    public DateTime ToReceiptDate { get; set; }
    public decimal Quantity { get; set; }
    /// <summary>What is left on the target receipt before the swap.</summary>
    public decimal? ToReceiptFree { get; set; }
    public bool Applied { get; set; }
    public string? Message { get; set; }
}

/// <summary>Groups issues under the receipt they took from; no database access, so it is unit-testable.</summary>
public static class LotTrace
{
    public static LotTraceDto Build(string symbol, string warehouse, IReadOnlyList<LotTraceReceiptDto> receipts,
        IReadOnlyList<LotTraceIssueDto> issues)
    {
        var bySource = issues.Where(i => i.SourceReceiptId.HasValue)
            .GroupBy(i => i.SourceReceiptId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderBy(i => i.Date).ThenBy(i => i.IssueId).ToList());

        foreach (var receipt in receipts)
        {
            receipt.Issues = bySource.TryGetValue(receipt.ReceiptId, out var taken) ? taken : new List<LotTraceIssueDto>();
            receipt.Remaining = receipt.Quantity - receipt.Issues.Sum(i => i.Quantity);
        }

        var known = receipts.Select(r => r.ReceiptId).ToHashSet();
        return new LotTraceDto
        {
            ProductSymbol = symbol,
            WarehouseSymbol = warehouse,
            Receipts = receipts.ToList(),
            IssuesWithoutKnownReceipt = issues
                .Where(i => !i.SourceReceiptId.HasValue || !known.Contains(i.SourceReceiptId.Value))
                .ToList()
        };
    }
}

public class LotTraceDto
{
    public string ProductSymbol { get; set; } = "";
    public string WarehouseSymbol { get; set; } = "";
    public List<LotTraceReceiptDto> Receipts { get; set; } = new();
    /// <summary>Issues whose source receipt is not one of this product's receipts in this warehouse.</summary>
    public List<LotTraceIssueDto> IssuesWithoutKnownReceipt { get; set; } = new();
}

public class LotTraceReceiptDto
{
    public int ReceiptId { get; set; }
    public DateTime? Date { get; set; }
    public decimal Quantity { get; set; }
    /// <summary>Quantity of this receipt not taken by any issue or reservation.</summary>
    public decimal Remaining { get; set; }
    /// <summary>Documents whose positions brought this receipt in (PZ, PW, FZ...).</summary>
    public string? Documents { get; set; }
    /// <summary>Set when the receipt is a return of an earlier issue.</summary>
    public int? ReturnOfIssueId { get; set; }
    public List<LotTraceIssueDto> Issues { get; set; } = new();
}

public class LotTraceIssueDto
{
    public int IssueId { get; set; }
    public DateTime? Date { get; set; }
    public decimal Quantity { get; set; }
    public int? SourceReceiptId { get; set; }
    /// <summary>Documents whose positions issued this (WZ, RW...).</summary>
    public string? IssueDocuments { get; set; }
    /// <summary>Documents holding the reservation this issue belongs to (ZK, FS...).</summary>
    public string? ReservationDocuments { get; set; }
    /// <summary>A reservation that is not issued yet: it holds the delivery without a WZ/RW.</summary>
    public bool IsReservation { get; set; }
    /// <summary>Rozchody.SesjaRezerwujaca: set for a disposition of an application session that is not confirmed yet.</summary>
    public string? ReservingSession { get; set; }
}
