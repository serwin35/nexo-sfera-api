using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using InsERT.Moria.Sfera;
using Microsoft.Data.SqlClient;
using NexoSferaApi.Filters;
using NexoSferaApi.Helpers;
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
/// <para>
/// A key limited to some branches (<see cref="RequestBranch.Granted"/>) sees the number of a document only when the
/// document is in one of them; another branch's document keeps its place, type symbol and quantities, not its number
/// (<see cref="LotTrace.Documents"/>), as <c>GET /api/documents/{id}/line-links</c> answers it.
/// </para>
/// </remarks>
[ApiController]
[Route("api/inventory")]
[Authorize]
[Tags("Inventory")]
public class InventoryLotTraceController : ControllerBase
{
    private const string Schema = "ModelDanychContainer";

    /// <summary>
    /// One document of an aggregated list: full number, type symbol, unit symbol (<c>Dokumenty.MiejsceWprowadzeniaId</c>
    /// → <c>JednostkiOrganizacyjne.Symbol</c>) and whether it has a unit at all (<see cref="LotTrace.NoUnit"/> when
    /// <c>MiejsceWprowadzeniaId</c> is null, else "1"; a unit the join misses keeps "1" and an empty symbol, so it stays
    /// closed), split by <see cref="LotTrace.FieldSeparator"/>. Every document is listed, as before: the number column is
    /// <c>NOT NULL</c> (default empty, gate-B review of #126), so one without a number gives an empty number field; a NULL
    /// would leave the entry out, as the old <c>STRING_AGG</c> of the bare number did. <c>nvarchar(max)</c>: no 8000-byte
    /// limit on the aggregate.
    /// </summary>
    private const string DocumentEntry =
        "CAST(d.NumerWewnetrzny_PelnaSygnatura + @fieldSeparator + ISNULL(d.Symbol, N'') + @fieldSeparator + ISNULL(jo.Symbol, N'')"
        + " + @fieldSeparator + CASE WHEN d.MiejsceWprowadzeniaId IS NULL THEN N'0' ELSE N'1' END AS nvarchar(max))";

    private const string ReceiptsSql = $@"
SELECT pr.Id, pr.Data, pr.Ilosc, pr.RozchodZrodlowy_Id,
       (SELECT STRING_AGG({DocumentEntry}, @recordSeparator)
          FROM {Schema}.PozycjeDokumentu pd
          JOIN {Schema}.Dokumenty d ON d.Id = pd.Dokument_Id
          LEFT JOIN {Schema}.JednostkiOrganizacyjne jo ON jo.Id = d.MiejsceWprowadzeniaId
         WHERE pa.Przyjecie_Id IS NOT NULL AND pd.Przyjecie_Id = pa.Przyjecie_Id) AS Dokumenty
  FROM {Schema}.Przychody pr
  JOIN {Schema}.Asortymenty a ON a.Id = pr.Asortyment_Id
  JOIN {Schema}.Magazyny m ON m.Id = pr.Magazyn_Id
  LEFT JOIN {Schema}.Partie pa ON pa.Id = pr.Partia_Id
 WHERE a.Symbol = @symbol AND m.Symbol = @warehouse
 ORDER BY pr.Data, pr.Id";

    private const string IssuesSql = $@"
SELECT ro.Id, ro.Data, ro.Ilosc, ro.PrzychodZrodlowy_Id, ro.Wydanie_Id, ro.Rezerwacja_Id,
       (SELECT STRING_AGG({DocumentEntry}, @recordSeparator)
          FROM {Schema}.PozycjeDokumentu pd
          JOIN {Schema}.Dokumenty d ON d.Id = pd.Dokument_Id
          LEFT JOIN {Schema}.JednostkiOrganizacyjne jo ON jo.Id = d.MiejsceWprowadzeniaId
         WHERE ro.Wydanie_Id IS NOT NULL AND pd.Wydanie_Id = ro.Wydanie_Id) AS DokumentyWydania,
       (SELECT STRING_AGG({DocumentEntry}, @recordSeparator)
          FROM {Schema}.PozycjeDokumentu pd
          JOIN {Schema}.Dokumenty d ON d.Id = pd.Dokument_Id
          LEFT JOIN {Schema}.JednostkiOrganizacyjne jo ON jo.Id = d.MiejsceWprowadzeniaId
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

        var grantedBranches = RequestBranch.Granted(User);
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
                    AddSeparators(cmd);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        receipts.Add(new LotTraceReceiptDto
                        {
                            ReceiptId = reader.GetInt32(0),
                            Date = reader.IsDBNull(1) ? null : reader.GetDateTime(1),
                            Quantity = reader.IsDBNull(2) ? 0m : reader.GetDecimal(2),
                            ReturnOfIssueId = reader.IsDBNull(3) ? null : reader.GetInt32(3),
                            Documents = LotTrace.Documents(reader.IsDBNull(4) ? null : reader.GetString(4), grantedBranches)
                        });
                    }
                }

                await using (var cmd = new SqlCommand(IssuesSql, connection, transaction))
                {
                    cmd.CommandTimeout = 60;
                    cmd.Parameters.Add(new SqlParameter("@symbol", System.Data.SqlDbType.NVarChar, 255) { Value = productSymbol });
                    cmd.Parameters.Add(new SqlParameter("@warehouse", System.Data.SqlDbType.NVarChar, 255) { Value = warehouseSymbol });
                    AddSeparators(cmd);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        issues.Add(new LotTraceIssueDto
                        {
                            IssueId = reader.GetInt32(0),
                            Date = reader.IsDBNull(1) ? null : reader.GetDateTime(1),
                            Quantity = reader.IsDBNull(2) ? 0m : reader.GetDecimal(2),
                            SourceReceiptId = reader.IsDBNull(3) ? null : reader.GetInt32(3),
                            IssueDocuments = LotTrace.Documents(reader.IsDBNull(6) ? null : reader.GetString(6), grantedBranches),
                            ReservationDocuments = LotTrace.Documents(reader.IsDBNull(7) ? null : reader.GetString(7), grantedBranches),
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

    /// <summary>The separators of <see cref="DocumentEntry"/>, as parameters: <c>STRING_AGG</c> takes a variable.</summary>
    private static void AddSeparators(SqlCommand cmd)
    {
        cmd.Parameters.Add(new SqlParameter("@recordSeparator", System.Data.SqlDbType.NVarChar, 1) { Value = LotTrace.RecordSeparator.ToString() });
        cmd.Parameters.Add(new SqlParameter("@fieldSeparator", System.Data.SqlDbType.NVarChar, 1) { Value = LotTrace.FieldSeparator.ToString() });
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
/// <para>
/// Every action, dry run included, needs a key of the whole company (<see cref="RequestBranch.CoversCompany"/>; 403
/// otherwise): the branches share the warehouse's deliveries and KKs, so it changes, and answers with, documents of any
/// branch.
/// </para>
/// </remarks>
[ApiController]
[Route("api/inventory")]
[Authorize]
[Tags("Inventory")]
public class InventoryLotSwapController : ControllerBase
{
    private const string LotSwapNeedsCompanyKey =
        "A lot swap changes deliveries and cost corrections (KK) that every branch shares, so only a key of the whole company runs one";

    private const string CostCorrectionNeedsCompanyKey =
        "A cost correction (KK) covers the documents of every branch in the warehouse, so only a key of the whole company runs one";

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

    /// <summary>
    /// Null when the request's API key acts for the whole company, else the refusal (403). Call it first in the action,
    /// so a limited key learns nothing from a later 400/404. Units that cannot be read refuse a limited key too.
    /// </summary>
    private async Task<string?> CompanyWideRefusalAsync(string why)
    {
        var grantedBranches = RequestBranch.Granted(User);
        if (grantedBranches.Count == 0)
        {
            return null;
        }

        List<string?>? units = null;
        try
        {
            units = await _sferaService.ExecuteWithLockAsync(() =>
                OrganizationUnits.ReadAll(_sferaService.GetSfera()).Select(u => u.Symbol).ToList());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read the company's branches; the lot swap or cost correction is refused");
        }

        return RequestBranch.CompanyWideRefusal(why, grantedBranches, units);
    }

    /// <summary>Move an issue from one delivery to another (dry run unless apply=true).</summary>
    /// <remarks>Off unless <c>Inventory:LotSwapEnabled=true</c>: each apply changes an existing production document's
    /// warehouse issue and needs the owner's order for that document. Document cost fields
    /// (<c>PozycjeDokumentu.KosztMagazynowy</c>) are not recalculated by the executor.</remarks>
    [HttpPost("lot-swap")]
    [ConfigurationFlag("Inventory:LotSwapEnabled")]
    [ProducesResponseType(typeof(ApiResponse<LotSwapResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<LotSwapResultDto>), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ApiResponse<LotSwapResultDto>>> SwapLot([FromBody] LotSwapRequest request)
    {
        if (await CompanyWideRefusalAsync(LotSwapNeedsCompanyKey) is { } refused)
        {
            return StatusCode(StatusCodes.Status403Forbidden, ApiResponse<LotSwapResultDto>.Error(refused));
        }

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
                var rozchod = magazynier.Dane.Rozchody("Wydanie", "PrzychodZrodlowy", "Asortyment", "Magazyn", "Rezerwacja",
                        "KorektyKosztowRuchuMagazynowego.KorektaKosztowPozycji.KorektaKosztowDokumentu.KorektaKosztow")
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
                    CostCorrectionRows = rozchod.KorektyKosztowRuchuMagazynowego.Count,
                    CostCorrectionAmount = rozchod.KorektyKosztowRuchuMagazynowego.Sum(k => k.KorektaKosztu),
                    CostCorrections = CostCorrectionsOf(rozchod),
                    IsReservation = rozchod.Wydanie == null && rozchod.Rezerwacja != null,
                    Applied = false
                };

                var issueId = rozchod.Id;
                var targetId = target.Id;
                // A return of an issue is a new Przychody row, so what is left on the target is its quantity minus
                // every issue (or disposition) that took from it.
                var targetTaken = magazynier.Dane.Rozchody().Where(r => r.PrzychodZrodlowy.Id == targetId)
                    .Select(r => (decimal?)r.Ilosc).Sum() ?? 0m;
                dto.ToReceiptFree = target.Ilosc - targetTaken;

                // Receipts pointing at the issue as their source: its returns (e.g. a KWZ), or a transfer's receipt.
                var returnRows = magazynier.Dane.Przychody("RozchodZrodlowy", "Zwrot", "KorektyKosztowRuchuMagazynowego")
                    .Where(p => p.RozchodZrodlowy != null && p.RozchodZrodlowy.Id == issueId)
                    .ToList()
                    .OrderBy(p => p.Id)
                    .ToList();
                var returnReceiptIds = returnRows.Select(p => p.Id).ToList();
                var takenFromReturns = returnReceiptIds.Count == 0
                    ? new List<(int ReceiptId, decimal Quantity)>()
                    : magazynier.Dane.Rozchody()
                        .Where(r => r.PrzychodZrodlowy != null && returnReceiptIds.Contains(r.PrzychodZrodlowy.Id))
                        .Select(r => new { ReceiptId = r.PrzychodZrodlowy.Id, r.Ilosc })
                        .ToList()
                        .Select(r => (ReceiptId: r.ReceiptId, Quantity: r.Ilosc))
                        .ToList();
                dto.ReturnReceiptIds = returnReceiptIds;
                dto.ReturnDate = returnRows.FirstOrDefault()?.Data;
                dto.ReturnDocument = DocumentNumberOfReturn(returnRows.FirstOrDefault()?.Zwrot);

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
                    wasReturned: returnRows.Count > 0,
                    isSessionDisposition: rozchod.SesjaRezerwujaca != null,
                    targetFree: dto.ToReceiptFree.Value,
                    costCorrectionRows: dto.CostCorrectionRows,
                    moveReservation: request.MoveReservation,
                    moveReturn: request.MoveReturn)
                    ?? ReturnMoveRules.Check(
                        rozchod.Ilosc,
                        returnRows.Select(p => new ReturnReceiptFacts(p.Id, p.Ilosc, p.Data, issueId, p.Zwrot?.Id,
                            takenFromReturns.Where(t => t.ReceiptId == p.Id).Sum(t => t.Quantity))).ToList(),
                        returnRows.Sum(p => p.KorektyKosztowRuchuMagazynowego.Count));
                if (refusal != null)
                {
                    return LotSwapOutcome.Refused(400, refusal, dto);
                }

                var kkNumbers = string.Join(", ", dto.CostCorrections.Select(c => c.Number ?? c.CostCorrectionId.ToString()).Distinct());
                if (!request.Apply)
                {
                    dto.Message = "Dry run: nothing changed. Send apply=true to move the quantity."
                        + (dto.CostCorrectionRows > 0
                            ? $" The issue has {dto.CostCorrectionRows} cost-correction row(s) on {kkNumbers}: apply needs "
                              + "withdrawCostCorrections=true, which takes those KKs' correction of this document out first; "
                              + "run cost-correction for the issue day afterwards to correct the document again."
                            : "")
                        + (returnRows.Count > 0
                            ? $" Return {dto.ReturnDocument ?? "?"} ({dto.ReturnDate:yyyy-MM-dd}) comes off the issue and is added "
                              + "again on its day for the moved part and the part that stays; run cost-correction for the "
                              + "issue day and the return day afterwards."
                            : "");
                    return LotSwapOutcome.Done(dto);
                }

                if (LotSwapRules.CostCorrectionGate(dto.CostCorrectionRows, request.WithdrawCostCorrections) is { } gate)
                {
                    return LotSwapOutcome.Refused(409, $"{gate} ({kkNumbers})", dto);
                }

                _logger.LogWarning("LOT SWAP apply: issue {IssueId} ({IssueDate:o}) {Quantity} from receipt {From} ({FromDate:o}) to receipt {To} ({ToDate:o})",
                    issueId, rozchod.Data, request.Quantity, rozchod.PrzychodZrodlowy!.Id, rozchod.PrzychodZrodlowy.Data, targetId, target.Data);
                if (returnRows.Count > 0)
                {
                    _logger.LogWarning("LOT SWAP apply moves return {ReturnDocument} ({ReturnDate:o}, receipts {Receipts}) with issue {IssueId}",
                        dto.ReturnDocument, dto.ReturnDate, string.Join(",", returnReceiptIds), issueId);
                }

                if (dto.CostCorrections.Count > 0)
                {
                    // Wycofaj deletes the issue row, and a KK row pointing at it blocks the delete
                    // (FK_RozchodKorektaKosztowRuchuMagazynowego). Only the KK's own business object may change its rows
                    // (re-pointing them from here is refused), so its correction of this document comes out first.
                    WithdrawCostCorrections(sfera, dto.CostCorrections);
                    dto.WithdrawnCostCorrections = true;
                }

                InsERT.Moria.ModelDanych.Rozchod? created = null;
                try
                {
                    if (dto.IsReservation)
                    {
                        // A reservation row (e.g. of a ZK) moves the same way: the reservation keeps its document
                        // position, quantity and date; only the delivery it holds changes.
                        var rezerwacja = magazynier.Znajdz(LoadRezerwacja(magazynier, rozchod.Rezerwacja!.Id));
                        rezerwacja.Wycofaj(request.Quantity, InMemory(ReservationRowOf(rezerwacja.Dane, issueId)), true, false);
                        created = rezerwacja.Zadysponuj(request.Quantity, target, rozchod.Data);
                    }
                    else if (returnRows.Count > 0)
                    {
                        // A fully returned issue (e.g. a WZ its KWZ gave back): Nexo does not withdraw returned pieces,
                        // so the return comes off first and goes back on its own day for the moved part and the part
                        // that stays. The same Zwrot adds it, so the return document keeps its link.
                        var wydanie = magazynier.Znajdz(LoadWydanie(magazynier, rozchod.Wydanie!.Id));
                        var returnId = returnRows[0].Zwrot!.Id;
                        var zwrot = magazynier.Znajdz(magazynier.Dane.Zwroty("Przychody", "Przychody.RozchodZrodlowy", "Przychody.Magazyn")
                            .First(z => z.Id == returnId));
                        var returnDate = returnRows[0].Data;
                        var row = RowOf(wydanie.Dane, issueId);
                        var warehouse = row.Magazyn
                            ?? throw new InvalidOperationException($"Issue {issueId} has no loaded warehouse");
                        var issued = row.Ilosc;
                        zwrot.Wycofaj(issued, row, returnDate, warehouse);
                        wydanie.Wycofaj(request.Quantity, InMemory(row), true);
                        var moved = wydanie.Zadysponuj(request.Quantity, target, rozchod.Data);
                        created = moved;
                        zwrot.DodajPrzychod(request.Quantity, moved, returnDate, warehouse);
                        if (issued > request.Quantity)
                        {
                            zwrot.DodajPrzychod(issued - request.Quantity, RowOf(wydanie.Dane, issueId), returnDate, warehouse);
                        }

                        dto.MovedReturn = true;
                    }
                    else
                    {
                        var wydanie = magazynier.Znajdz(LoadWydanie(magazynier, rozchod.Wydanie!.Id));
                        wydanie.Wycofaj(request.Quantity, InMemory(RowOf(wydanie.Dane, issueId)), true);
                        created = wydanie.Zadysponuj(request.Quantity, target, rozchod.Data);
                    }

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

                    if (dto.WithdrawnCostCorrections)
                    {
                        _logger.LogError("LOT SWAP failed after KK {Kk} lost its correction of document(s) {Documents}: run cost-correction for {Periods}",
                            kkNumbers, string.Join(",", dto.CostCorrections.Select(c => c.DocumentId).Distinct()),
                            string.Join(", ", dto.CostCorrections.Select(c => $"{c.PeriodFrom:yyyy-MM-dd}..{c.PeriodTo:yyyy-MM-dd}").Distinct()));
                    }

                    throw;
                }

                _logger.LogWarning("LOT SWAP saved: issue {IssueId} moved {Quantity} to receipt {To}", issueId, request.Quantity, targetId);
                dto.Applied = true;
                dto.Message = dto.MovedReturn
                    ? "Moved with its return. Run cost-correction for the issue day and the return day."
                    : "Moved.";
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
    /// Untangle "issued on old deliveries, returned in full, issued again": the returned position (e.g. WZ 2026/09/32,
    /// returned by its correction) takes over the delivery of the reissue (e.g. WZ 2026/09/34 from PZ 2026/09/53) and
    /// keeps its return; the reissue takes the new return receipts. Dry run unless apply=true.
    /// </summary>
    /// <remarks>
    /// A return makes new receipts dated on the return day, so the old deliveries stay used by the returned issue and
    /// a back-dated document cannot take them. After this, the old deliveries are free on their own dates, the
    /// returned document still nets to zero and the reissue keeps its quantity and date. All steps run on one
    /// <c>IMagazynier</c> and are saved by one <c>Zapisz</c>: the reissue gives its delivery back, the return is
    /// withdrawn, the returned position moves to that delivery, the return is added again on its day (same
    /// <c>Zwrot</c>, so the correction document keeps its link) and the reissue takes the new return receipt.
    /// Warehouse costs of the returned document and its correction change by the same amount; run cost-correction
    /// for that day afterwards.
    /// </remarks>
    [HttpPost("lot-swap/returned-reissue")]
    [ConfigurationFlag("Inventory:LotSwapEnabled")]
    [ProducesResponseType(typeof(ApiResponse<ReturnedReissueSwapResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ReturnedReissueSwapResultDto>), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ApiResponse<ReturnedReissueSwapResultDto>>> SwapReturnedReissue(
        [FromBody] ReturnedReissueSwapRequest request)
    {
        if (await CompanyWideRefusalAsync(LotSwapNeedsCompanyKey) is { } refused)
        {
            return StatusCode(StatusCodes.Status403Forbidden, ApiResponse<ReturnedReissueSwapResultDto>.Error(refused));
        }

        if (request == null || request.ReturnedIssueId <= 0 || request.ReissueIssueId <= 0)
        {
            return BadRequest(ApiResponse<ReturnedReissueSwapResultDto>.Error("returnedIssueId and reissueIssueId are required"));
        }

        if (request.Apply && WriteBlockedReason() is { } blocked)
        {
            return StatusCode(403, ApiResponse<ReturnedReissueSwapResultDto>.Error(blocked));
        }

        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var sfera = _sferaService.GetSfera();
                var magazynier = sfera.PodajObiektTypu<InsERT.Moria.EgzekutorMagazynowy.IMagazynier>();

                var anchor = magazynier.Dane.Rozchody("Wydanie", "Magazyn").FirstOrDefault(r => r.Id == request.ReturnedIssueId);
                if (anchor?.Wydanie == null)
                {
                    return ReissueOutcome.Refused(404, $"Issue (Rozchody.Id) {request.ReturnedIssueId} not found or not part of a warehouse issue");
                }

                var reissue = magazynier.Dane.Rozchody("Wydanie", "PrzychodZrodlowy", "Asortyment", "Magazyn", "Rezerwacja")
                    .FirstOrDefault(r => r.Id == request.ReissueIssueId);
                if (reissue == null)
                {
                    return ReissueOutcome.Refused(404, $"Issue (Rozchody.Id) {request.ReissueIssueId} not found");
                }

                // Every issue of the returned position moves, so the whole returned quantity frees its deliveries.
                var returnedWydanieId = anchor.Wydanie.Id;
                var returnedRows = magazynier.Dane.Rozchody("Wydanie", "PrzychodZrodlowy", "Asortyment", "Magazyn", "Rezerwacja",
                        "KorektyKosztowRuchuMagazynowego")
                    .Where(r => r.Wydanie.Id == returnedWydanieId)
                    .ToList()
                    .OrderBy(r => r.Data).ThenBy(r => r.Id)
                    .ToList();
                var returnedIds = returnedRows.Select(r => r.Id).ToList();
                var returnRows = magazynier.Dane.Przychody("RozchodZrodlowy", "Zwrot", "KorektyKosztowRuchuMagazynowego")
                    .Where(p => p.RozchodZrodlowy != null && returnedIds.Contains(p.RozchodZrodlowy.Id))
                    .ToList()
                    .OrderBy(p => p.Id)
                    .ToList();
                var returnReceiptIds = returnRows.Select(p => p.Id).ToList();
                var takenFromReturns = magazynier.Dane.Rozchody()
                    .Where(r => r.PrzychodZrodlowy != null && returnReceiptIds.Contains(r.PrzychodZrodlowy.Id))
                    .Select(r => new { ReceiptId = r.PrzychodZrodlowy.Id, r.Ilosc })
                    .ToList();
                var reissueId = reissue.Id;
                // Every row of the reissue position gives back and takes the new return receipt: one on a delivery, and
                // possibly rows that already took the returned pieces back from this return's receipts.
                var reissueWydanieId = reissue.Wydanie?.Id;
                var reissueRows = reissueWydanieId == null
                    ? new List<InsERT.Moria.ModelDanych.Rozchod> { reissue }
                    : magazynier.Dane.Rozchody("Wydanie", "PrzychodZrodlowy", "Asortyment", "Magazyn", "Rezerwacja")
                        .Where(r => r.Wydanie.Id == reissueWydanieId)
                        .ToList()
                        .OrderBy(r => r.Data).ThenBy(r => r.Id)
                        .ToList();
                var reissueIds = reissueRows.Select(r => r.Id).ToList();
                var reissueWasReturned = magazynier.Dane.Przychody()
                    .Any(p => p.RozchodZrodlowy != null && reissueIds.Contains(p.RozchodZrodlowy.Id));
                var sharedRow = reissueRows.FirstOrDefault(r =>
                    r.PrzychodZrodlowy != null && !returnReceiptIds.Contains(r.PrzychodZrodlowy.Id));

                var returnedFacts = returnedRows.Select(IssueFactsOf).ToList();
                var returnFacts = returnRows.Select(p => new ReturnReceiptFacts(
                    p.Id, p.Ilosc, p.Data, p.RozchodZrodlowy!.Id, p.Zwrot?.Id,
                    takenFromReturns.Where(t => t.ReceiptId == p.Id).Sum(t => t.Ilosc))).ToList();
                var reissueFacts = reissueRows.Select(IssueFactsOf).ToList();

                var dto = new ReturnedReissueSwapResultDto
                {
                    ReturnedIssueIds = returnedIds,
                    ReturnedFromReceiptIds = returnedRows.Select(r => r.PrzychodZrodlowy?.Id).ToList(),
                    ReturnReceiptIds = returnReceiptIds,
                    ReturnId = returnRows.FirstOrDefault()?.Zwrot?.Id,
                    ReturnDocument = DocumentNumberOfReturn(returnRows.FirstOrDefault()?.Zwrot),
                    ReissueIssueId = reissueId,
                    ReissueIssueIds = reissueIds,
                    SharedReceiptId = sharedRow?.PrzychodZrodlowy?.Id,
                    SharedReceiptDate = sharedRow?.PrzychodZrodlowy?.Data,
                    Quantity = returnedRows.Sum(r => r.Ilosc),
                    ReturnedIssueDate = returnedRows.FirstOrDefault()?.Data,
                    ReturnDate = returnRows.FirstOrDefault()?.Data,
                    ReissueDate = reissue.Data,
                    Applied = false
                };

                var reissueCorrections = magazynier.Dane.Rozchody("KorektyKosztowRuchuMagazynowego")
                    .Where(r => reissueIds.Contains(r.Id))
                    .Select(r => r.KorektyKosztowRuchuMagazynowego.Count)
                    .ToList()
                    .Sum();
                var costCorrectionRows = returnedRows.Sum(r => r.KorektyKosztowRuchuMagazynowego.Count)
                    + returnRows.Sum(p => p.KorektyKosztowRuchuMagazynowego.Count)
                    + reissueCorrections;
                var refusal = ReturnedReissueRules.Check(returnedFacts, returnFacts, reissueFacts, reissueWasReturned,
                    costCorrectionRows);
                if (refusal != null)
                {
                    return ReissueOutcome.Refused(400, refusal, dto);
                }

                var quantity = dto.Quantity;
                var shared = sharedRow!.PrzychodZrodlowy!;
                var magazyn = anchor.Magazyn;
                var returnedDate = returnedRows[0].Data;
                var returnDate = returnRows[0].Data;
                dto.Steps = new List<string>
                {
                    $"the reissue position gives back {string.Join(", ", reissueRows.Select(r => $"issue {r.Id}: {r.Ilosc} to receipt {r.PrzychodZrodlowy?.Id}"))}",
                    $"return {dto.ReturnId} withdrawn from issues {string.Join(", ", returnedIds)} (receipts {string.Join(", ", returnReceiptIds)})",
                    $"issues {string.Join(", ", returnedIds)} give their deliveries back ({string.Join(", ", dto.ReturnedFromReceiptIds)})",
                    $"the returned position takes {quantity} from receipt {shared.Id} on {returnedDate:yyyy-MM-dd HH:mm:ss}",
                    $"return {dto.ReturnId} adds {quantity} back on {returnDate:yyyy-MM-dd HH:mm:ss} as one new receipt",
                    $"the reissue position takes {quantity} from that new receipt on {reissue.Data:yyyy-MM-dd HH:mm:ss}",
                    "one Zapisz; then run cost-correction for the day"
                };

                if (!request.Apply)
                {
                    dto.Message = "Dry run: nothing changed. Send apply=true to run these steps.";
                    return ReissueOutcome.Done(dto);
                }

                _logger.LogWarning("RETURNED REISSUE apply: returned issues {Returned} (return {ReturnId}, receipts {Returns}), reissue {Reissue} from receipt {Shared}, quantity {Quantity}",
                    string.Join(",", returnedIds), dto.ReturnId, string.Join(",", returnReceiptIds), reissueId, shared.Id, quantity);
                var created = new List<InsERT.Moria.ModelDanych.Rozchod>();
                var step = "open the issues and the return";
                try
                {
                    // The executor works on the loaded rows of an issue (Wydanie.Rozchody) and of a return
                    // (Zwrot.Przychody); load them fully, then hand Wycofaj exactly the row to withdraw.
                    var reissueWydanieEntity = LoadWydanie(magazynier, reissue.Wydanie.Id);
                    var returnedWydanieEntity = LoadWydanie(magazynier, returnedWydanieId);
                    var returnId = returnRows[0].Zwrot!.Id;
                    var zwrotEntity = magazynier.Dane.Zwroty("Przychody", "Przychody.RozchodZrodlowy", "Przychody.Magazyn")
                        .First(z => z.Id == returnId);
                    var reissueWydanie = magazynier.Znajdz(reissueWydanieEntity);
                    var returnedWydanie = magazynier.Znajdz(returnedWydanieEntity);
                    var zwrot = magazynier.Znajdz(zwrotEntity);

                    // Rows, receipt and warehouse as the executor's own context holds them (IWydanie.Dane): entities
                    // read through magazynier.Dane are detached from it, so Wycofaj cannot match or change them.
                    var reissueRowsInContext = reissueIds.Select(id => RowOf(reissueWydanie.Dane, id)).ToList();
                    var sharedRowInContext = reissueRowsInContext.First(r => r.Id == sharedRow.Id);
                    var sharedReceipt = sharedRowInContext.PrzychodZrodlowy
                        ?? throw new InvalidOperationException($"Issue {sharedRow.Id} has no loaded source receipt");
                    var warehouse = sharedRowInContext.Magazyn
                        ?? throw new InvalidOperationException($"Issue {sharedRow.Id} has no loaded warehouse");
                    var returnedRowsInContext = returnedIds.Select(id => RowOf(returnedWydanie.Dane, id)).ToList();

                    // Rows on the return's receipts give back first, so the return can be withdrawn.
                    foreach (var row in reissueRowsInContext)
                    {
                        step = $"issue {row.Id} gives {row.Ilosc} back to its receipt";
                        reissueWydanie.Wycofaj(row.Ilosc, InMemory(row), true);
                    }
                    foreach (var row in returnedRowsInContext)
                    {
                        step = $"return {dto.ReturnId} withdrawn from issue {row.Id}";
                        zwrot.Wycofaj(row.Ilosc, row, returnDate, warehouse);
                    }

                    foreach (var row in returnedRowsInContext)
                    {
                        step = $"issue {row.Id} gives {row.Ilosc} back to its receipt";
                        returnedWydanie.Wycofaj(row.Ilosc, InMemory(row), true);
                    }

                    step = $"the returned position takes {quantity} from receipt {shared.Id}";
                    var movedIssue = returnedWydanie.Zadysponuj(quantity, sharedReceipt, returnedDate);
                    created.Add(movedIssue);
                    step = $"return {dto.ReturnId} adds {quantity} back";
                    var newReturn = zwrot.DodajPrzychod(quantity, movedIssue, returnDate, warehouse);
                    step = $"the reissue position takes {quantity} from the new return receipt";
                    created.Add(reissueWydanie.Zadysponuj(quantity, newReturn, reissue.Data));
                    step = "Zapisz";
                    if (!magazynier.Zapisz())
                    {
                        throw new InvalidOperationException("IMagazynier.Zapisz returned false");
                    }

                    dto.NewReturnReceiptId = newReturn.Id;
                }
                catch (Exception ex)
                {
                    var egzekutor = sfera.PodajObiektTypu<InsERT.Moria.EgzekutorMagazynowy.IEgzekutor>();
                    foreach (var disposition in created)
                    {
                        try
                        {
                            egzekutor.AnulujDyspozycje(disposition);
                        }
                        catch (Exception cleanup)
                        {
                            _logger.LogError(cleanup, "RETURNED REISSUE cleanup failed: reconnect the bridge and check lot-trace");
                        }
                    }

                    throw new InvalidOperationException($"Step '{step}' failed, nothing saved: {ex.Message}", ex);
                }

                _logger.LogWarning("RETURNED REISSUE saved: returned issues {Returned} now take receipt {Shared}, reissue {Reissue} takes return receipt {NewReturn}",
                    string.Join(",", returnedIds), shared.Id, reissueId, dto.NewReturnReceiptId);
                dto.Applied = true;
                dto.Message = "Done. Run cost-correction for the day.";
                return ReissueOutcome.Done(dto);
            });

            return result.StatusCode switch
            {
                200 => Ok(ApiResponse<ReturnedReissueSwapResultDto>.Ok(result.Dto!)),
                404 => NotFound(ApiResponse<ReturnedReissueSwapResultDto>.Error(result.Error!)),
                _ => BadRequest(new ApiResponse<ReturnedReissueSwapResultDto> { Success = false, Data = result.Dto, Message = result.Error })
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Returned reissue swap failed for issues {Returned} / {Reissue}", request.ReturnedIssueId, request.ReissueIssueId);
            return StatusCode(500, ApiResponse<ReturnedReissueSwapResultDto>.Error(
                "Returned reissue swap failed; the bridge log has the details", new List<string> { ex.Message }));
        }
    }

    /// <summary>The KK documents whose correction of the issue's document holds rows of this issue.</summary>
    private static List<LotSwapCostCorrectionDto> CostCorrectionsOf(InsERT.Moria.ModelDanych.Rozchod rozchod) =>
        rozchod.KorektyKosztowRuchuMagazynowego
            .GroupBy(k => k.KorektaKosztowPozycji.KorektaKosztowDokumentu)
            .Select(g => new LotSwapCostCorrectionDto
            {
                CostCorrectionId = g.Key.KorektaKosztow.Id,
                Number = g.Key.KorektaKosztow.Numer?.PelnaSygnatura,
                EnteredOn = g.Key.KorektaKosztow.DataWprowadzenia,
                PeriodFrom = g.Key.KorektaKosztow.DataPoczatkowa,
                PeriodTo = g.Key.KorektaKosztow.DataKoncowa,
                DocumentCorrectionId = g.Key.Id,
                DocumentId = g.Key.DokumentId,
                DocumentGoodsIssuedCorrection = g.Key.KorektaKosztuMagazynowegoWWalucieSystemowej?.KosztTowarowWydanych ?? 0m,
                IssueRows = g.Count(),
                IssueAmount = g.Sum(k => k.KorektaKosztu)
            })
            .OrderBy(c => c.CostCorrectionId)
            .ToList();

    /// <summary>
    /// Takes each KK's correction of the issue's document out (<c>IKorektaKosztow.Usun</c>) and saves the KK. The
    /// document is then uncorrected until a cost correction for the issue day computes it again.
    /// </summary>
    private void WithdrawCostCorrections(InsERT.Moria.Sfera.Uchwyt sfera, IReadOnlyList<LotSwapCostCorrectionDto> parts)
    {
        var manager = sfera.KorektyKosztow();
        foreach (var kkParts in parts.GroupBy(p => p.CostCorrectionId))
        {
            var number = kkParts.First().Number ?? kkParts.Key.ToString();
            var entity = manager.Dane.Wszystkie().First(k => k.Id == kkParts.Key);
            var kk = manager.Znajdz(entity);
            try
            {
                foreach (var part in kkParts)
                {
                    var own = kk.Dane.KorektyKosztowDokumentow.FirstOrDefault(d => d.Id == part.DocumentCorrectionId)
                        ?? throw new InvalidOperationException(
                            $"KK {number} has no correction {part.DocumentCorrectionId} of document {part.DocumentId}");
                    kk.Usun(own);
                }

                _logger.LogWarning("LOT SWAP withdraws KK {Kk}: corrections {Parts} of document(s) {Documents}",
                    number, string.Join(",", kkParts.Select(p => p.DocumentCorrectionId)),
                    string.Join(",", kkParts.Select(p => p.DocumentId)));
                if (!kk.Zapisz())
                {
                    var errors = string.Join("; ", kk.Bledy.Select(b => b?.ToString() ?? "Unknown error"));
                    throw new InvalidOperationException($"KK {number} was not saved without its correction: {errors}");
                }
            }
            finally
            {
                (kk as IDisposable)?.Dispose();
            }
        }
    }

    /// <summary>A warehouse issue with its rows, their source receipts and returns loaded.</summary>
    private static InsERT.Moria.ModelDanych.Wydanie LoadWydanie(InsERT.Moria.EgzekutorMagazynowy.IMagazynier magazynier, int wydanieId) =>
        magazynier.Dane.Wydania("Rozchody", "Rozchody.PrzychodZrodlowy", "Rozchody.Przychody", "Rozchody.Magazyn")
            .First(w => w.Id == wydanieId);

    /// <summary>A reservation with its rows and their source receipts loaded.</summary>
    private static InsERT.Moria.ModelDanych.Rezerwacja LoadRezerwacja(InsERT.Moria.EgzekutorMagazynowy.IMagazynier magazynier, int rezerwacjaId) =>
        magazynier.Dane.Rezerwacje("Rozchody", "Rozchody.PrzychodZrodlowy", "Rozchody.Magazyn")
            .First(r => r.Id == rezerwacjaId);

    /// <summary>A row of a reservation as the executor's context holds it (pass <c>IRezerwacja.Dane</c>).</summary>
    private static InsERT.Moria.ModelDanych.Rozchod ReservationRowOf(InsERT.Moria.ModelDanych.Rezerwacja rezerwacja, int rowId) =>
        rezerwacja.Rozchody.FirstOrDefault(r => r.Id == rowId)
        ?? throw new InvalidOperationException(
            $"Row {rowId} is not among the {rezerwacja.Rozchody.Count} loaded rows of Rezerwacja {rezerwacja.Id}");

    /// <summary>A row of an issue as the executor's context holds it (pass <c>IWydanie.Dane</c>).</summary>
    private static InsERT.Moria.ModelDanych.Rozchod RowOf(InsERT.Moria.ModelDanych.Wydanie wydanie, int issueId) =>
        wydanie.Rozchody.FirstOrDefault(r => r.Id == issueId)
        ?? throw new InvalidOperationException(
            $"Issue {issueId} is not among the {wydanie.Rozchody.Count} loaded rows of Wydanie {wydanie.Id}");

    /// <summary>
    /// One row as the ordered query IWydanie.Wycofaj(ilosc, rozchody, czyUsunac) takes. In memory, not a store query:
    /// Wycofaj calls Reverse() on it, which LINQ to Entities cannot translate.
    /// </summary>
    private static IOrderedQueryable<InsERT.Moria.ModelDanych.Rozchod> InMemory(InsERT.Moria.ModelDanych.Rozchod row) =>
        new[] { row }.AsQueryable().OrderBy(r => r.Id);

    private static IssueFacts IssueFactsOf(InsERT.Moria.ModelDanych.Rozchod r) => new(
        r.Id, r.Ilosc, r.Data, r.PrzychodZrodlowy?.Id, r.PrzychodZrodlowy?.Data, r.Wydanie?.Id, r.Asortyment?.Id,
        r.Magazyn?.Id, r.Rezerwacja != null, r.SesjaRezerwujaca != null);

    private string? DocumentNumberOfReturn(InsERT.Moria.ModelDanych.Zwrot? zwrot)
    {
        try
        {
            return zwrot?.PozycjaDokumentu?.Dokument?.NumerWewnetrzny?.PelnaSygnatura;
        }
        catch (Exception ex)
        {
            _logger.LogDebug("Return document number not loaded: {Message}", ex.Message);
            return null;
        }
    }

    private sealed record ReissueOutcome(int StatusCode, ReturnedReissueSwapResultDto? Dto, string? Error)
    {
        public static ReissueOutcome Done(ReturnedReissueSwapResultDto dto) => new(200, dto, null);
        public static ReissueOutcome Refused(int status, string error, ReturnedReissueSwapResultDto? dto = null) => new(status, dto, error);
    }

    /// <summary>
    /// Nexo's "korekta kosztów magazynowych" (KK) for a warehouse and a date range: <c>Przelicz</c> finds every
    /// document whose warehouse cost changed (e.g. after a lot swap) and adds a cost correction to its positions;
    /// the documents themselves are not edited. Dry run (calculate, do not save) unless apply=true. Both need a key of
    /// the whole company, checked before anything is calculated (<see cref="CompanyWideRefusalAsync"/>).
    /// </summary>
    [HttpPost("cost-correction")]
    [ConfigurationFlag("Inventory:LotSwapEnabled")]
    [ProducesResponseType(typeof(ApiResponse<CostCorrectionResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<CostCorrectionResultDto>), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ApiResponse<CostCorrectionResultDto>>> CorrectCosts([FromBody] CostCorrectionRequest request)
    {
        if (await CompanyWideRefusalAsync(CostCorrectionNeedsCompanyKey) is { } refused)
        {
            return StatusCode(StatusCodes.Status403Forbidden, ApiResponse<CostCorrectionResultDto>.Error(refused));
        }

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
                                DocumentNumber = d.Dokument?.NumerWewnetrzny?.PelnaSygnatura,
                                Correction = CostCorrectionAmountDto.From(d.KorektaKosztuMagazynowegoWWalucieSystemowej)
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
    /// <summary>An apply that would change KK documents needs the caller to say so.</summary>
    public static string? CostCorrectionGate(int costCorrectionRows, bool withdrawCostCorrections) =>
        costCorrectionRows > 0 && !withdrawCostCorrections
            ? $"The issue has {costCorrectionRows} cost-correction row(s); send withdrawCostCorrections=true to take its KKs' "
              + "correction of this document out before the swap, then run cost-correction for the issue day"
            : null;

    public static string? Check(bool issueIsWarehouseIssue, decimal issueQuantity, decimal quantity, bool sameProduct,
        bool sameWarehouse, bool sameReceipt, DateTime issueDate, DateTime targetDate, bool hasSourceReceipt = true,
        bool belongsToReservation = false, bool wasReturned = false, bool isSessionDisposition = false,
        decimal? targetFree = null, int costCorrectionRows = 0, bool moveReservation = false, bool moveReturn = false)
    {
        // A row without a warehouse issue that belongs to a reservation is the reservation itself (e.g. of a ZK).
        var isReservationRow = !issueIsWarehouseIssue && belongsToReservation;
        if (!issueIsWarehouseIssue && !isReservationRow)
        {
            return "The issue is not part of a warehouse issue or a reservation; only issues of WZ/RW/FS... and reservations can be swapped";
        }

        if (isReservationRow && !moveReservation)
        {
            return "The row is a reservation (e.g. of a ZK); send moveReservation=true to move it to the target delivery";
        }

        if (!hasSourceReceipt)
        {
            return "The issue has no source receipt";
        }

        if (belongsToReservation && !isReservationRow)
        {
            return "The issue realizes a reservation (e.g. a WZ from a ZK); withdrawing it could give the quantity back to the reservation";
        }

        if (wasReturned && !moveReturn)
        {
            return "The issue was returned or moved already (a receipt points to it as its source); if a return (e.g. a KWZ) "
                + "gave it back in full, send moveReturn=true to move the return with it";
        }

        if (isSessionDisposition)
        {
            return "The issue is an unconfirmed disposition of an application session";
        }

        if (quantity > issueQuantity)
        {
            return $"Quantity {quantity} is more than the issue holds ({issueQuantity})";
        }

        if (costCorrectionRows > 0 && quantity < issueQuantity)
        {
            return $"The issue carries {costCorrectionRows} cost-correction row(s) (KK); move its whole quantity ({issueQuantity}) so they move with it";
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

/// <summary>
/// Checks before a lot swap moves an issue together with its return (<c>moveReturn=true</c>); no database access, so
/// it is unit-testable.
/// </summary>
/// <remarks>
/// WZ MG/2026/09/10 issued 3 Dragon helmets (KIXUDRH01372) from PZ MG/2024/11/32 and was returned in full by KWZ
/// MG/2026/09/3, so the ILUO FS 24/12/00105 (27.12.2024) found the 2024 delivery taken. The issue and its return net to
/// zero, so the delivery the issue takes changes neither stock nor the documents' quantities; only their warehouse
/// costs move, by the same amount.
/// </remarks>
public static class ReturnMoveRules
{
    /// <summary>
    /// Null when the issue has no receipts pointing at it, or when one return gave it back in full on one day and
    /// nothing took from the return receipts since.
    /// </summary>
    public static string? Check(decimal issueQuantity, IReadOnlyList<ReturnReceiptFacts> returns, int returnCostCorrectionRows = 0)
    {
        if (returns.Count == 0)
        {
            return null;
        }

        if (returns.Any(p => p.ReturnId == null))
        {
            return "A receipt points at the issue without a return (e.g. a warehouse transfer); only a return moves with the issue";
        }

        if (returns.Select(p => p.ReturnId).Distinct().Count() != 1)
        {
            return "The issue's returns do not belong to one Zwrot";
        }

        var back = returns.Sum(p => p.Quantity);
        if (back != issueQuantity)
        {
            return $"The issue is not returned in full ({back} of {issueQuantity}); only a fully returned issue moves with its return";
        }

        if (returns.Any(p => p.Date != returns[0].Date))
        {
            return "The return receipts have different dates";
        }

        var taken = returns.Sum(p => p.Taken);
        if (taken > 0)
        {
            return $"Later issues took {taken} from the return receipts; move those first";
        }

        if (returnCostCorrectionRows > 0)
        {
            return $"{returnCostCorrectionRows} cost-correction row(s) (KK) point at the return receipts; the swap cannot move them";
        }

        return null;
    }
}

/// <summary>What the returned-reissue checks need to know about one issue (<c>Rozchody</c> row).</summary>
public sealed record IssueFacts(int Id, decimal Quantity, DateTime Date, int? SourceReceiptId, DateTime? SourceReceiptDate,
    int? WydanieId, int? ProductId, int? WarehouseId, bool BelongsToReservation, bool IsSessionDisposition);

/// <summary>A receipt made by a return (<c>Przychody.RozchodZrodlowy</c> set) and how much later issues took from it.</summary>
public sealed record ReturnReceiptFacts(int Id, decimal Quantity, DateTime Date, int ReturnOfIssueId, int? ReturnId, decimal Taken);

/// <summary>Checks before a returned-reissue swap; no database access, so it is unit-testable.</summary>
public static class ReturnedReissueRules
{
    /// <summary>
    /// Null when the returned position can take over the reissue's delivery. <paramref name="reissue"/> is every row of
    /// the reissue position: rows on one delivery, and possibly rows on this return's receipts (the reissue took the
    /// returned pieces back). Those rows give their receipts back first, so they must be all that took from the return.
    /// </summary>
    public static string? Check(IReadOnlyList<IssueFacts> returned, IReadOnlyList<ReturnReceiptFacts> returns,
        IReadOnlyList<IssueFacts> reissue, bool reissueWasReturned, int costCorrectionRows = 0)
    {
        if (costCorrectionRows > 0)
        {
            return $"{costCorrectionRows} cost-correction row(s) (KK) point at the issues or return receipts this swap withdraws; "
                + "it cannot move them, so Nexo would refuse the delete";
        }

        if (returned.Count == 0 || returned.Any(r => r.WydanieId == null))
        {
            return "The returned position has no warehouse issues";
        }

        var first = returned[0];
        if (returned.Any(r => r.WydanieId != first.WydanieId || r.ProductId != first.ProductId || r.WarehouseId != first.WarehouseId))
        {
            return "The returned issues are not one position of one product in one warehouse";
        }

        if (returned.Any(r => r.BelongsToReservation || r.IsSessionDisposition))
        {
            return "A returned issue realizes a reservation or is an unconfirmed session disposition";
        }

        if (returned.Any(r => r.SourceReceiptId == null))
        {
            return "A returned issue has no source receipt";
        }

        if (returned.Any(r => r.Date != first.Date))
        {
            return "The returned issues have different dates";
        }

        foreach (var issue in returned)
        {
            var back = returns.Where(p => p.ReturnOfIssueId == issue.Id).Sum(p => p.Quantity);
            if (back != issue.Quantity)
            {
                return $"Issue {issue.Id} is not returned in full ({back} of {issue.Quantity})";
            }
        }

        if (returns.Count == 0 || returns.Any(p => p.ReturnId == null) || returns.Select(p => p.ReturnId).Distinct().Count() != 1)
        {
            return "The returns do not belong to one Zwrot";
        }

        if (returns.Any(p => p.Date != returns[0].Date))
        {
            return "The return receipts have different dates";
        }

        if (reissue.Count == 0 || reissue.Any(r => r.WydanieId == null))
        {
            return "The reissue is not part of a warehouse issue";
        }

        var reissueFirst = reissue[0];
        if (reissue.Any(r => r.WydanieId != reissueFirst.WydanieId))
        {
            return "The reissue rows are not one position";
        }

        if (reissueFirst.WydanieId == first.WydanieId)
        {
            return "The reissue is the returned position itself";
        }

        if (reissue.Any(r => r.ProductId != first.ProductId || r.WarehouseId != first.WarehouseId))
        {
            return "The reissue is another product or warehouse";
        }

        if (reissue.Any(r => r.BelongsToReservation || r.IsSessionDisposition))
        {
            return "The reissue realizes a reservation or is an unconfirmed session disposition";
        }

        if (reissueWasReturned)
        {
            return "The reissue was returned itself";
        }

        if (reissue.Any(r => r.SourceReceiptId == null || r.SourceReceiptDate == null))
        {
            return "The reissue has no source receipt";
        }

        if (reissue.Any(r => r.Date != reissueFirst.Date))
        {
            return "The reissue rows have different dates";
        }

        // The return is withdrawn and added again, so only the reissue may hold its receipts: it gives them back first.
        foreach (var back in returns)
        {
            var heldByReissue = reissue.Where(r => r.SourceReceiptId == back.Id).Sum(r => r.Quantity);
            if (back.Taken != heldByReissue)
            {
                return heldByReissue == 0
                    ? "Something already took from the return receipts; move that first"
                    : $"Return receipt {back.Id}: {back.Taken} taken, the reissue holds {heldByReissue}; move the rest first";
            }
        }

        var returnReceiptIds = returns.Select(p => p.Id).ToHashSet();
        var onDeliveries = reissue.Where(r => !returnReceiptIds.Contains(r.SourceReceiptId!.Value)).ToList();
        if (onDeliveries.Count == 0)
        {
            return "The reissue takes only from the return receipts; it has no delivery to hand over";
        }

        if (onDeliveries.Select(r => r.SourceReceiptId).Distinct().Count() != 1)
        {
            return "The reissue takes from more than one delivery; only one is handled";
        }

        var total = returned.Sum(r => r.Quantity);
        var reissueTotal = reissue.Sum(r => r.Quantity);
        if (reissueTotal != total)
        {
            return $"The reissue holds {reissueTotal}, the returned position {total}; only equal quantities are handled";
        }

        // The returned position takes its whole quantity from the shared delivery: the reissue's rows there and the
        // returned rows already there give it back first, and that must cover it.
        var shared = onDeliveries[0];
        var freedOnShared = onDeliveries.Sum(r => r.Quantity)
            + returned.Where(r => r.SourceReceiptId == shared.SourceReceiptId).Sum(r => r.Quantity);
        if (freedOnShared < total)
        {
            return $"The reissue's delivery {shared.SourceReceiptId} frees {freedOnShared}, the returned position needs {total}";
        }

        // Full time, not the day: Nexo refuses an issue dated before its source receipt.
        if (shared.SourceReceiptDate!.Value > first.Date)
        {
            return $"The reissue's receipt ({shared.SourceReceiptDate.Value:yyyy-MM-dd HH:mm:ss}) comes after the returned issue ({first.Date:yyyy-MM-dd HH:mm:ss})";
        }

        if (returns[0].Date > reissueFirst.Date)
        {
            return $"The return ({returns[0].Date:yyyy-MM-dd HH:mm:ss}) comes after the reissue ({reissueFirst.Date:yyyy-MM-dd HH:mm:ss}), so the reissue cannot take the return receipt";
        }

        return null;
    }
}

public class ReturnedReissueSwapRequest
{
    /// <summary>Rozchody.Id of any issue of the returned position (e.g. WZ 2026/09/32); all its issues move.</summary>
    public int ReturnedIssueId { get; set; }
    /// <summary>
    /// Rozchody.Id of any row of the reissue position (e.g. WZ 2026/09/34) whose delivery the returned position takes
    /// over. All rows of that position move: one delivery, and possibly rows on this return's receipts.
    /// </summary>
    public int ReissueIssueId { get; set; }
    /// <summary>False (default): only check and list the steps. True: run them.</summary>
    public bool Apply { get; set; }
}

public class ReturnedReissueSwapResultDto
{
    public List<int> ReturnedIssueIds { get; set; } = new();
    public List<int?> ReturnedFromReceiptIds { get; set; } = new();
    public List<int> ReturnReceiptIds { get; set; } = new();
    public int? ReturnId { get; set; }
    /// <summary>Document that made the return (e.g. the WZ correction), when Nexo loads it.</summary>
    public string? ReturnDocument { get; set; }
    public int ReissueIssueId { get; set; }
    /// <summary>Every row of the reissue position; all of them take the new return receipt after the swap.</summary>
    public List<int> ReissueIssueIds { get; set; } = new();
    /// <summary>Delivery the reissue takes today and the returned position takes after the swap.</summary>
    public int? SharedReceiptId { get; set; }
    public DateTime? SharedReceiptDate { get; set; }
    public decimal Quantity { get; set; }
    public DateTime? ReturnedIssueDate { get; set; }
    public DateTime? ReturnDate { get; set; }
    public DateTime ReissueDate { get; set; }
    public List<string> Steps { get; set; } = new();
    public int? NewReturnReceiptId { get; set; }
    public bool Applied { get; set; }
    public string? Message { get; set; }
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

    /// <summary>Full number of the corrected document (e.g. "WZ MG/2026/12/37"); null when Nexo has none.</summary>
    public string? DocumentNumber { get; set; }

    /// <summary>
    /// Correction of the document's warehouse cost in PLN, as Nexo computed it (<c>WartoscKosztu</c>, system currency).
    /// Null when Nexo gives no amount.
    /// </summary>
    public CostCorrectionAmountDto? Correction { get; set; }
}

/// <summary>The parts of Nexo's <c>WartoscKosztu</c>: positive raises the document's cost, negative lowers it.</summary>
public class CostCorrectionAmountDto
{
    public decimal GoodsIssued { get; set; }
    public decimal GoodsReceived { get; set; }
    public decimal PackagingIssued { get; set; }
    public decimal PackagingReceived { get; set; }
    public decimal Services { get; set; }
    public decimal Additional { get; set; }

    /// <summary>Nexo's <c>KosztDoUjecia</c>: the cost the correction books (materials and free items included).</summary>
    public decimal ToRecognize { get; set; }

    public static CostCorrectionAmountDto? From(InsERT.Moria.ModelDanych.WartoscKosztu? value) => value == null
        ? null
        : new CostCorrectionAmountDto
        {
            GoodsIssued = value.KosztTowarowWydanych,
            GoodsReceived = value.KosztTowarowPrzyjetych,
            PackagingIssued = value.KosztOpakowanWydanych,
            PackagingReceived = value.KosztOpakowanPrzyjetych,
            Services = value.KosztUslug,
            Additional = value.KosztDodatkowy,
            ToRecognize = value.KosztDoUjecia,
        };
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
    /// <summary>
    /// Needed on apply when cost corrections (KK) point at the issue: their KKs' correction of this document is taken
    /// out first. Run cost-correction for the issue day afterwards.
    /// </summary>
    public bool WithdrawCostCorrections { get; set; }
    /// <summary>
    /// Needed when the row is a reservation (e.g. of a ZK) rather than an issue: it moves to the target delivery and
    /// keeps its document position, quantity and date.
    /// </summary>
    public bool MoveReservation { get; set; }
    /// <summary>
    /// Needed when a return (e.g. a KWZ) gave the issue back in full and nothing took from its return receipts: the
    /// return comes off, the issue moves and the return is added again on its own day, for the moved part and the part
    /// that stays. Run cost-correction for the issue day and the return day afterwards.
    /// </summary>
    public bool MoveReturn { get; set; }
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
    /// <summary>The row is a reservation (e.g. of a ZK), not an issue.</summary>
    public bool IsReservation { get; set; }
    /// <summary>Cost corrections (KK rows) on the issue.</summary>
    public int CostCorrectionRows { get; set; }
    /// <summary>Sum of those corrections, in the document currency.</summary>
    public decimal CostCorrectionAmount { get; set; }
    /// <summary>The KKs holding them, with their whole correction of the issue's document.</summary>
    public List<LotSwapCostCorrectionDto> CostCorrections { get; set; } = new();
    /// <summary>True when apply took those KKs' correction of the document out.</summary>
    public bool WithdrawnCostCorrections { get; set; }
    /// <summary>Receipts made by the issue's return (Przychody.Id), its document and day.</summary>
    public List<int> ReturnReceiptIds { get; set; } = new();
    public string? ReturnDocument { get; set; }
    public DateTime? ReturnDate { get; set; }
    /// <summary>True when apply took the return off and added it again for the moved and the remaining part.</summary>
    public bool MovedReturn { get; set; }
    public bool Applied { get; set; }
    public string? Message { get; set; }
}

/// <summary>One KK's correction of the document whose issue a swap moves.</summary>
public class LotSwapCostCorrectionDto
{
    /// <summary>KorektaKosztow.Id of the KK document.</summary>
    public int CostCorrectionId { get; set; }
    public string? Number { get; set; }
    public DateTime EnteredOn { get; set; }
    public DateTime PeriodFrom { get; set; }
    public DateTime PeriodTo { get; set; }
    /// <summary>KorektaKosztowDokumentu.Id: the KK's correction of the document, taken out whole on apply.</summary>
    public int DocumentCorrectionId { get; set; }
    public int DocumentId { get; set; }
    /// <summary>That correction of the document's cost of goods issued, in PLN.</summary>
    public decimal DocumentGoodsIssuedCorrection { get; set; }
    /// <summary>Rows of it on the moved issue, and their sum.</summary>
    public int IssueRows { get; set; }
    public decimal IssueAmount { get; set; }
}

/// <summary>Groups issues under the receipt they took from; no database access, so it is unit-testable.</summary>
public static class LotTrace
{
    /// <summary>Between the documents of an aggregated list (ASCII record separator).</summary>
    public const char RecordSeparator = '\u001e';

    /// <summary>Between the number, type symbol, unit symbol and unit flag of one document (ASCII unit separator).</summary>
    public const char FieldSeparator = '\u001f';

    /// <summary>The fourth field of a document without a unit (<c>MiejsceWprowadzeniaId</c> null); "1" otherwise.</summary>
    public const string NoUnit = "0";

    /// <summary>
    /// The documents of a receipt, an issue or a reservation as a key granted <paramref name="grantedBranches"/> (empty:
    /// no limit) sees them: full numbers joined by ", ", as before. A document outside those branches keeps its place and
    /// type symbol but not its number: "WZ in a branch this API key was not granted"; so does an entry whose fields cannot
    /// be read, or whose unit has no symbol (fail closed). A document without a unit (<c>MiejsceWprowadzeniaId</c> null,
    /// the fourth field "0") belongs to no branch: every key reads it (<see cref="DocumentReadScope.Readable"/>). Null when
    /// the SQL gave none.
    /// </summary>
    public static string? Documents(string? aggregated, IReadOnlyCollection<string> grantedBranches)
    {
        if (aggregated == null)
        {
            return null;
        }

        return string.Join(", ", aggregated.Split(RecordSeparator).Select(entry =>
        {
            var fields = entry.Split(FieldSeparator);
            if (grantedBranches.Count == 0
                || (fields.Length > 3
                    && DocumentReadScope.Readable(grantedBranches, DocumentUnit.Of(fields[3] != NoUnit, fields[2]))))
            {
                return fields[0];
            }

            var symbol = fields.Length > 1 && !string.IsNullOrWhiteSpace(fields[1]) ? fields[1] : "a document";
            return $"{symbol} in a branch this API key was not granted";
        }));
    }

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
