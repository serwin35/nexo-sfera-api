using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NexoSferaApi.Filters;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using NexoSferaApi.Models.Responses;
using NexoSferaApi.Services;
using NexoSferaApi.Helpers;

namespace NexoSferaApi.Controllers;

/// <summary>
/// Payments (KP, KW, BP, BW) and Receivables (Rozrachunki) management endpoints
/// </summary>
[ApiController]
[Route("api/payments")]
[Authorize]
[Tags("Payments")]
public class PaymentsController : ControllerBase
{
    private readonly ISferaService _sferaService;
    private readonly ILogger<PaymentsController> _logger;

    public PaymentsController(ISferaService sferaService, ILogger<PaymentsController> logger)
    {
        _sferaService = sferaService;
        _logger = logger;
    }

    #region Cash Operations (KP, KW)

    /// <summary>
    /// Get cash operations (operacje kasowe)
    /// </summary>
    [HttpGet("cash")]
    public async Task<ActionResult<PagedResponse<PaymentDto>>> GetCashOperations(
        [FromQuery] PaymentType? type,
        [FromQuery] int? contractorId,
        [FromQuery] string? cashRegisterSymbol,
        [FromQuery] DateTime? dateFrom,
        [FromQuery] DateTime? dateTo,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50)
    {
        try
        {
            var response = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var operacjeManager = _sferaService.GetManager("OperacjeKasowe");
                if (operacjeManager == null) return (PagedResponse<PaymentDto>?)null;

                var allOperations = DynamicPropertyHelper.SafeGetAll((object)operacjeManager);

                // Apply filters
                if (contractorId.HasValue)
                {
                    allOperations = allOperations.Where(o =>
                    {
                        var podmiot = DynamicPropertyHelper.GetProperty(o, "Podmiot");
                        return podmiot != null && DynamicPropertyHelper.GetInt(podmiot, "Id") == contractorId.Value;
                    }).ToList();
                }

                if (!string.IsNullOrEmpty(cashRegisterSymbol))
                {
                    allOperations = allOperations.Where(o =>
                    {
                        var stanowisko = DynamicPropertyHelper.GetProperty(o, "Stanowisko");
                        return stanowisko != null && DynamicPropertyHelper.GetString(stanowisko, "Symbol") == cashRegisterSymbol;
                    }).ToList();
                }

                if (dateFrom.HasValue)
                {
                    allOperations = allOperations.Where(o =>
                    {
                        var data = DynamicPropertyHelper.GetDateTime(o, "DataUtworzenia");
                        return data.HasValue && data.Value >= dateFrom.Value;
                    }).ToList();
                }

                if (dateTo.HasValue)
                {
                    allOperations = allOperations.Where(o =>
                    {
                        var data = DynamicPropertyHelper.GetDateTime(o, "DataUtworzenia");
                        return data.HasValue && data.Value <= dateTo.Value;
                    }).ToList();
                }

                // Filter by type (KP = income, KW = expense) based on Rodzaj
                if (type.HasValue)
                {
                    if (type.Value == PaymentType.KP)
                    {
                        allOperations = allOperations.Where(o =>
                        {
                            var rodzaj = DynamicPropertyHelper.GetProperty(o, "Rodzaj");
                            return rodzaj != null && DynamicPropertyHelper.GetInt(rodzaj, "Typ") == (int)TypOperacjiKasowejEnum.Wplyw;
                        }).ToList();
                    }
                    else if (type.Value == PaymentType.KW)
                    {
                        allOperations = allOperations.Where(o =>
                        {
                            var rodzaj = DynamicPropertyHelper.GetProperty(o, "Rodzaj");
                            return rodzaj != null && DynamicPropertyHelper.GetInt(rodzaj, "Typ") == (int)TypOperacjiKasowejEnum.Wyplyw;
                        }).ToList();
                    }
                }

                var totalCount = allOperations.Count;

                // Sort and paginate
                var items = allOperations
                    .OrderByDescending(o => DynamicPropertyHelper.GetDateTime(o, "DataUtworzenia") ?? DateTime.MinValue)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .ToList();

                var mappedItems = new List<PaymentDto>();
                foreach (var o in items)
                {
                    mappedItems.Add(MapCashOperationToDto(o));
                }

                return new PagedResponse<PaymentDto>
                {
                    Data = mappedItems,
                    Page = page,
                    PageSize = pageSize,
                    TotalCount = totalCount
                };
            });

            if (response == null) return StatusCode(500, ApiResponse<object>.Error("OperacjeKasowe manager not available"));
            return Ok(response);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting cash operations");
            return StatusCode(500, ApiResponse<object>.Error("Error retrieving cash operations", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Get cash operation by ID
    /// </summary>
    [HttpGet("cash/{id}")]
    public async Task<ActionResult<ApiResponse<PaymentDto>>> GetCashOperation(int id)
    {
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var operacjeManager = _sferaService.GetManager("OperacjeKasowe");
                if (operacjeManager == null) return (Found: false, ManagerMissing: true, Dto: (PaymentDto?)null);

                var allOperations = DynamicPropertyHelper.SafeGetAll((object)operacjeManager);
                var operacja = allOperations.FirstOrDefault(o => DynamicPropertyHelper.GetId(o) == id);

                if (operacja == null) return (Found: false, ManagerMissing: false, Dto: (PaymentDto?)null);

                return (Found: true, ManagerMissing: false, Dto: (PaymentDto?)MapCashOperationToDto(operacja));
            });

            if (result.ManagerMissing) return StatusCode(500, ApiResponse<object>.Error("OperacjeKasowe manager not available"));
            if (!result.Found) return NotFound(ApiResponse<PaymentDto>.Error($"Cash operation with ID {id} not found"));
            return Ok(ApiResponse<PaymentDto>.Ok(result.Dto!));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting cash operation {Id}", id);
            return StatusCode(500, ApiResponse<PaymentDto>.Error("Error retrieving cash operation", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Create KP (cash receipt - wpłata gotówkowa): not supported, always 400
    /// </summary>
    /// <remarks>
    /// The bridge cannot write the amount of a cash operation, so every request is refused and nothing is created. Enter the
    /// KP in Subiekt.
    /// </remarks>
    [HttpPost("cash/kp")]
    [ProducesResponseType(typeof(ApiResponse<PaymentDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<PaymentDto>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ApiResponse<PaymentDto>>> CreateKP([FromBody] CreatePaymentRequest request)
    {
        return await CreateCashOperationAsync(request, TypOperacjiKasowejEnum.Wplyw);
    }

    /// <summary>
    /// Create KW (cash disbursement - wypłata gotówkowa): not supported, always 400
    /// </summary>
    /// <remarks>As <c>cash/kp</c>: every request is refused and nothing is created.</remarks>
    [HttpPost("cash/kw")]
    [ProducesResponseType(typeof(ApiResponse<PaymentDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<PaymentDto>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ApiResponse<PaymentDto>>> CreateKW([FromBody] CreatePaymentRequest request)
    {
        return await CreateCashOperationAsync(request, TypOperacjiKasowejEnum.Wyplyw);
    }

    /// <remarks>
    /// IMPORTANT: This method uses ExecuteWithLockAsync for thread safety with EF6.
    /// Not reached today: <see cref="BankSettlementRules.CheckCashRequest"/> refuses every request, because the code below
    /// never sets the amount and <c>OperacjaKasowa</c> has no <c>DataUtworzenia</c>.
    /// </remarks>
    private async Task<ActionResult<ApiResponse<PaymentDto>>> CreateCashOperationAsync(CreatePaymentRequest request, TypOperacjiKasowejEnum typ)
    {
        if (RejectSettlement(request) is { } rejected) return rejected;

        try
        {
            // Use thread-safe execution - EF6 is NOT thread-safe
            var result = await _sferaService.ExecuteWithLockAsync<(bool Success, PaymentDto? Data, string Message, List<string> Errors)>(() =>
            {
                var operacjeManager = _sferaService.GetManager("OperacjeKasowe");
                if (operacjeManager == null)
                {
                    return (false, null, "OperacjeKasowe manager not available", new List<string>());
                }

                using (var operacja = operacjeManager.Utworz())
                {
                    dynamic dane = operacja.Dane;

                    // Set cash register (stanowisko kasowe)
                    dynamic? stanowisko = null;
                    var stanowiskaManager = _sferaService.GetManager("StanowiskaKasowe");
                    if (stanowiskaManager != null)
                    {
                        var stanowiska = DynamicPropertyHelper.SafeGetAll((object)stanowiskaManager);

                        if (request.CashRegisterId.HasValue)
                        {
                            stanowisko = stanowiska.FirstOrDefault(s => DynamicPropertyHelper.GetId(s) == request.CashRegisterId.Value);
                        }
                        else if (!string.IsNullOrEmpty(request.CashRegisterSymbol))
                        {
                            stanowisko = stanowiska.FirstOrDefault(s => DynamicPropertyHelper.GetString(s, "Symbol") == request.CashRegisterSymbol);
                        }
                        else
                        {
                            stanowisko = stanowiska.FirstOrDefault();
                        }
                    }

                    if (stanowisko != null)
                    {
                        dane.Stanowisko = stanowisko;
                    }

                    // Set contractor
                    if (request.ContractorId.HasValue || !string.IsNullOrEmpty(request.ContractorNIP))
                    {
                        // By id, else by NIP compared normalised (CustomerReader.ContractorByIdOrNip: the only card, or the
                        // only active one of several). A missing id, a NIP with no card or several, or an id and a NIP
                        // of two different cards is refused; it used to save the operation without a contractor, or with
                        // the first card holding the raw NIP.
                        var contractorErrors = new List<string>();
                        var podmiot = CustomerReader.ContractorByIdOrNip(_sferaService.GetSfera(), request.ContractorId, request.ContractorNIP,
                            "contractorId", "contractorNIP", contractorErrors);
                        if (podmiot == null)
                        {
                            return (false, null, contractorErrors.FirstOrDefault() ?? "contractor: not found", contractorErrors);
                        }

                        try { operacja.UstawPodmiot(podmiot); } catch { /* Method may not exist */ }
                    }

                    // Set operation type (Rodzaj)
                    var rodzajeManager = _sferaService.GetManager("RodzajeOperacjiKasowych");
                    var rodzaje = rodzajeManager != null ? DynamicPropertyHelper.SafeGetAll((object)rodzajeManager) : new List<object>();
                    var rodzaj = rodzaje.FirstOrDefault(r => DynamicPropertyHelper.GetInt(r, "Typ") == (int)typ);

                    if (rodzaj != null)
                    {
                        dane.Rodzaj = rodzaj;
                    }

                    // Set description
                    if (!string.IsNullOrEmpty(request.Title))
                    {
                        dane.Opis = request.Title;
                    }

                    // Set payment date
                    if (request.PaymentDate.HasValue)
                    {
                        dane.DataUtworzenia = request.PaymentDate.Value;
                    }

                    if ((bool)operacja.Zapisz())
                    {
                        int newId = DynamicPropertyHelper.GetId(dane);
                        _logger.LogInformation("Created cash operation {Type} with ID {Id}",
                            typ == TypOperacjiKasowejEnum.Wplyw ? "KP" : "KW",
                            newId);

                        return (true, MapCashOperationToDto(dane),
                            $"Cash operation {(typ == TypOperacjiKasowejEnum.Wplyw ? "KP" : "KW")} created successfully",
                            new List<string>());
                    }
                    else
                    {
                        var errors = GetBusinessObjectErrors(operacja);
                        return (false, null, "Failed to create cash operation", errors);
                    }
                }
            });

            if (result.Success)
            {
                return CreatedAtAction(nameof(GetCashOperation), new { id = result.Data?.Id }, ApiResponse<PaymentDto>.Ok(result.Data!, result.Message));
            }
            else if (result.Errors.Any())
            {
                return BadRequest(ApiResponse<PaymentDto>.Error(result.Message, result.Errors));
            }
            else
            {
                return StatusCode(500, ApiResponse<PaymentDto>.Error(result.Message));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating cash operation");
            return StatusCode(500, ApiResponse<PaymentDto>.Error("Error creating cash operation", ServerError.Details(HttpContext)));
        }
    }

    #endregion

    /// <summary>
    /// The refusal of a KP or KW (<see cref="BankSettlementRules.CheckCashRequest"/>), before anything is created. The amount
    /// used to be accepted and left out of the cash operation, which was then answered with 201.
    /// </summary>
    private ActionResult<ApiResponse<PaymentDto>>? RejectSettlement(CreatePaymentRequest request)
    {
        var errors = BankSettlementRules.CheckCashRequest(request);
        if (errors.Count == 0) return null;

        return BadRequest(ApiResponse<PaymentDto>.Error("Invalid payment; nothing was created", errors));
    }

    #region Bank Operations (BP, BW)

    /// <summary>
    /// Get bank operations (operacje bankowe)
    /// </summary>
    /// <remarks>
    /// Typed SQL read (<see cref="BankOperationReader"/>). <c>type</c>: BP or BW (<c>OperacjaBankowa.Wplyw</c>).
    /// <c>bankAccountSymbol</c>: the account's name or number (a Nexo bank account has no symbol). <c>dateFrom</c> /
    /// <c>dateTo</c>: the payment date (<c>DataEfektywna</c>, else <c>Data</c>). <c>externalReference</c>: the operation
    /// that carries it (<c>TNR</c>). <c>amount</c>: the operation's amount, exactly. <c>unsettledOnly</c>: only operations
    /// with something left to settle (<c>unsettledAmount</c> &gt; 0). Each operation lists what it settled
    /// (<c>settledDocuments</c>) and what is left (<c>unsettledAmount</c>); one from a statement also the contractor's name
    /// and account number as the bank sent them; a side of a VAT transfer <c>vatTransferType</c> and
    /// <c>counterpartOperationId</c>, the operation on the other account.
    /// </remarks>
    [HttpGet("bank")]
    public async Task<ActionResult<PagedResponse<PaymentDto>>> GetBankOperations(
        [FromQuery] PaymentType? type,
        [FromQuery] int? contractorId,
        [FromQuery] string? bankAccountSymbol,
        [FromQuery] DateTime? dateFrom,
        [FromQuery] DateTime? dateTo,
        [FromQuery] string? externalReference,
        [FromQuery] decimal? amount,
        [FromQuery] bool unsettledOnly = false,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50)
    {
        var query = new BankOperationReader.Query
        {
            Amount = amount,
            UnsettledOnly = unsettledOnly,
            Type = type,
            ContractorId = contractorId,
            BankAccountSymbol = bankAccountSymbol,
            DateFrom = dateFrom,
            DateTo = dateTo,
            ExternalReference = externalReference,
            Page = page,
            PageSize = pageSize,
        };
        var invalid = BankOperationReader.Validate(query);
        if (invalid.Count > 0)
        {
            return BadRequest(ApiResponse<object>.Error("Invalid query", invalid));
        }

        try
        {
            var response = await _sferaService.ExecuteWithLockAsync(() =>
                BankOperationReader.List(_sferaService.GetSfera(), query));
            return Ok(response);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting bank operations");
            return StatusCode(500, ApiResponse<object>.Error("Error retrieving bank operations"));
        }
    }

    /// <summary>
    /// Get bank operation by ID, with what it settled
    /// </summary>
    [HttpGet("bank/{id}")]
    public async Task<ActionResult<ApiResponse<PaymentDto>>> GetBankOperation(int id)
    {
        try
        {
            var dto = await _sferaService.ExecuteWithLockAsync(() => BankOperationReader.Get(_sferaService.GetSfera(), id));
            if (dto == null) return NotFound(ApiResponse<PaymentDto>.Error($"Bank operation with ID {id} not found"));
            return Ok(ApiResponse<PaymentDto>.Ok(dto));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting bank operation {Id}", id);
            return StatusCode(500, ApiResponse<PaymentDto>.Error("Error retrieving bank operation"));
        }
    }

    /// <summary>
    /// Create BP (bank receipt - wpływ bankowy), optionally settling FS and KFS receivables
    /// </summary>
    /// <remarks>
    /// <c>settlements</c>: [{documentId, amount}], each an FS or KFS receivable of the contractor, at most its open
    /// balance, adding up to <c>amount</c>; <c>bankAccountId</c> or <c>bankAccountSymbol</c> and <c>contractorId</c> or
    /// <c>contractorNIP</c> are then required. <c>externalReference</c> is stored in <c>TNR</c>; <c>dryRun</c> checks and
    /// saves nothing. <c>vatAmount</c>: the VAT part of a split payment, required when Nexo makes the operation one (the
    /// contractor's default kind), refused otherwise; without it 400 has <c>code</c> <c>vat_amount_required</c>, in a dry
    /// run too. 201: created, read back from Nexo (<c>settledDocuments</c> with each document's open balance). 200: dry
    /// run. 400: refused, nothing saved. 409: <c>externalReference</c> is already on the bank operation in <c>data</c>.
    /// </remarks>
    [HttpPost("bank/bp")]
    [ProducesResponseType(typeof(ApiResponse<PaymentDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<PaymentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<PaymentDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<PaymentDto>), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<PaymentDto>>> CreateBP([FromBody] CreatePaymentRequest request)
    {
        return await CreateBankOperationAsync(request, true);
    }

    /// <summary>
    /// Create BW (bank disbursement - wypłata bankowa), optionally settling FZ and KFZ payables
    /// </summary>
    /// <remarks>As <c>bank/bp</c>, with FZ and KFZ payables in <c>settlements</c>.</remarks>
    [HttpPost("bank/bw")]
    [ProducesResponseType(typeof(ApiResponse<PaymentDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<PaymentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<PaymentDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<PaymentDto>), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<PaymentDto>>> CreateBW([FromBody] CreatePaymentRequest request)
    {
        return await CreateBankOperationAsync(request, false);
    }

    /// <remarks>
    /// Typed (<see cref="BankSettlementWriter"/>), in one <c>ExecuteWithLockAsync</c>: checks, the operation, its
    /// settlements and the one <c>Zapisz()</c>, then the read-back. A failed read-back after a save is not reported as a
    /// failure, so a client does not pay twice.
    /// </remarks>
    private async Task<ActionResult<ApiResponse<PaymentDto>>> CreateBankOperationAsync(CreatePaymentRequest request, bool income)
    {
        var tag = BankSettlementRules.Tag(income);
        var invalid = BankSettlementRules.CheckRequest(request, income);
        if (invalid.Count > 0)
        {
            return BadRequest(ApiResponse<PaymentDto>.Error($"Invalid {tag}; nothing was saved", invalid));
        }

        var grantedBranches = RequestBranch.Granted(User);
        try
        {
            var (outcome, dto) = await _sferaService.ExecuteWithLockAsync<(BankSettlementWriter.Outcome? Outcome, PaymentDto? Dto)>(() =>
            {
                var sfera = _sferaService.GetSfera();
                var created = BankSettlementWriter.Create(sfera, income, request, grantedBranches, _logger);
                var id = created.OperationId ?? (created.Conflict ? created.ExistingOperationIds[0] : (int?)null);
                if (id == null) return (created, null);

                try
                {
                    return (created, BankOperationReader.Get(sfera, id.Value));
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[{Tag}] Could not read back bank operation {Id}", tag, id);
                    return (created, null);
                }
            });

            if (outcome == null)
            {
                return StatusCode(500, ApiResponse<PaymentDto>.Error($"Error creating bank operation {tag}"));
            }

            if (outcome.Conflict) return ReferenceTaken(dto, outcome.Message, outcome.ExistingOperationIds);
            if (!outcome.Success) return Refused<PaymentDto>(outcome.Code, outcome.Message, outcome.Errors);

            if (outcome.DryRun)
            {
                return Ok(ApiResponse<PaymentDto>.Ok(outcome.Preview!, outcome.Message));
            }

            var operationId = outcome.OperationId!.Value;
            if (dto == null)
            {
                return CreatedAtAction(nameof(GetBankOperation), new { id = operationId },
                    ApiResponse<PaymentDto>.Ok(
                        new PaymentDto
                        {
                            Id = operationId,
                            Type = income ? PaymentType.BP : PaymentType.BW,
                            Amount = request.Amount,
                            VatAmount = request.VatAmount,
                            NexoMessages = outcome.NexoMessages,
                        },
                        $"{outcome.Message}; reading it back failed, see GET /api/payments/bank/{operationId}"));
            }

            dto.NexoMessages = outcome.NexoMessages;
            return CreatedAtAction(nameof(GetBankOperation), new { id = operationId }, ApiResponse<PaymentDto>.Ok(dto, outcome.Message));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating bank operation {Tag}", tag);
            return StatusCode(500, ApiResponse<PaymentDto>.Error($"Error creating bank operation {tag}"));
        }
    }

    /// <summary>
    /// Transfer money between a main bank account and its VAT account (both sides in one save)
    /// </summary>
    /// <remarks>
    /// <c>direction</c>: <c>to_vat</c> or <c>from_vat</c>; <c>amount</c>, <c>paymentDate</c>, <c>bankAccountId</c> (the main
    /// account; Nexo knows its VAT account) and <c>externalReference</c> are required, <c>title</c> and <c>dryRun</c>
    /// optional. Two linked bank operations are created, or none; the reference is on the one of the main account
    /// (<c>TNR</c>). 201: both ids, both operations read back from Nexo, and its warnings, for example that the VAT
    /// account's balance goes below zero. 200: dry run. 400: refused with a <c>code</c>, nothing saved:
    /// <c>invalid_request</c>, <c>bank_account_not_found</c>, <c>bank_account_unusable</c>, <c>vat_account_missing</c>,
    /// <c>vat_transfers_created_by_nexo</c> (the company's parameter makes Nexo add these transfers itself; also in a dry
    /// run) or <c>refused_by_nexo</c>. 409: <c>externalReference</c> is already in Nexo, with the existing pair in
    /// <c>data</c>.
    /// </remarks>
    [HttpPost("bank/vat-transfers")]
    [CodesInvalidRequest(VatTransferRules.InvalidRequest)]
    [ProducesResponseType(typeof(ApiResponse<VatTransferDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<VatTransferDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<VatTransferDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<VatTransferDto>), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<VatTransferDto>>> CreateVatTransfer([FromBody] CreateVatTransferRequest request)
    {
        var invalid = VatTransferRules.CheckRequest(request);
        if (invalid.Count > 0)
        {
            return Refused<VatTransferDto>(VatTransferRules.InvalidRequest, "Invalid VAT transfer; nothing was saved", invalid);
        }

        try
        {
            var (outcome, dto) = await _sferaService.ExecuteWithLockAsync<(VatTransferWriter.Outcome? Outcome, VatTransferDto? Dto)>(() =>
            {
                var sfera = _sferaService.GetSfera();
                var created = VatTransferWriter.Create(sfera, request, _logger);
                return (created, ReadVatTransfer(sfera, created));
            });

            if (outcome == null) return StatusCode(500, ApiResponse<VatTransferDto>.Error("Error creating VAT transfer"));
            if (outcome.Conflict) return ReferenceTaken(dto, outcome.Message, outcome.ExistingOperationIds);
            if (outcome.Code != null) return Refused<VatTransferDto>(outcome.Code, outcome.Message, outcome.Errors);
            if (outcome.DryRun) return Ok(ApiResponse<VatTransferDto>.Ok(outcome.Preview!, outcome.Message));

            var message = dto!.Operation != null && dto.VatOperation != null
                ? outcome.Message
                : $"{outcome.Message}; reading it back failed, see GET /api/payments/bank/{outcome.OperationId} and " +
                  $"/api/payments/bank/{outcome.VatOperationId}";
            return CreatedAtAction(nameof(GetBankOperation), new { id = outcome.OperationId },
                ApiResponse<VatTransferDto>.Ok(dto, message));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating VAT transfer");
            return StatusCode(500, ApiResponse<VatTransferDto>.Error("Error creating VAT transfer"));
        }
    }

    /// <summary>
    /// Get the VAT account of a main bank account: balance, operations from a date on, Nexo's VAT transfer parameter
    /// </summary>
    /// <remarks>
    /// <c>bankAccountId</c>: the main account; <c>dateFrom</c>: the first day of the list; both required.
    /// <c>automaticVatTransfers</c> is the company's parameter, read from the database on every request: <c>off</c>,
    /// <c>on</c> or <c>ask</c>. <c>balanceBefore</c> is the balance before <c>dateFrom</c>, <c>balance</c> that of all
    /// operations; both count reconciled operations only, by <c>Data</c>, as Nexo does. <c>operations</c> are all of them
    /// from <c>dateFrom</c> on, not paged; <c>counterpartOperationId</c> is null when the other side is no longer in Nexo.
    /// 400 with a <c>code</c>: <c>invalid_request</c>, <c>bank_account_not_found</c>, <c>bank_account_unusable</c> (the
    /// account is a VAT account itself) or <c>vat_account_missing</c>.
    /// </remarks>
    [HttpGet("bank/vat-account")]
    [CodesInvalidRequest(VatTransferRules.InvalidRequest)]
    [ProducesResponseType(typeof(ApiResponse<VatAccountDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<VatAccountDto>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ApiResponse<VatAccountDto>>> GetVatAccount(
        [FromQuery] int? bankAccountId, [FromQuery] DateTime? dateFrom)
    {
        var invalid = VatTransferRules.CheckQuery(bankAccountId, dateFrom);
        if (invalid.Count > 0) return Refused<VatAccountDto>(VatTransferRules.InvalidRequest, "Invalid query", invalid);

        try
        {
            var (refusal, dto) = await _sferaService.ExecuteWithLockAsync<(VatTransferRules.Refusal? Refusal, VatAccountDto? Dto)>(() =>
            {
                var sfera = _sferaService.GetSfera();
                var account = VatAccountReader.FindAccount(sfera, bankAccountId!.Value);
                return VatTransferRules.CheckAccount(bankAccountId.Value, account, toWrite: false) is { } refused
                    ? (refused, null)
                    : (null, VatAccountReader.Read(sfera, account!, dateFrom!.Value));
            });

            if (refusal != null) return Refused<VatAccountDto>(refusal.Code, "The VAT account cannot be read", new List<string> { refusal.Error });
            if (dto == null) return StatusCode(500, ApiResponse<VatAccountDto>.Error("Error retrieving VAT account"));
            return Ok(ApiResponse<VatAccountDto>.Ok(dto));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting the VAT account of bank account {Id}", bankAccountId);
            return StatusCode(500, ApiResponse<VatAccountDto>.Error("Error retrieving VAT account"));
        }
    }

    /// <summary>
    /// The pair a VAT transfer saved, or the one that already carries the reference, read from Nexo; null for a dry run or a
    /// refusal. A failed read-back of a saved transfer leaves the operations out and is logged: reported as a failure, it
    /// would make a client move the money twice. A failed read of the existing pair throws (500): nothing was saved, and a
    /// pair without its other side would say that side was deleted.
    /// </summary>
    private VatTransferDto? ReadVatTransfer(InsERT.Moria.Sfera.Uchwyt sfera, VatTransferWriter.Outcome outcome)
    {
        var id = outcome.OperationId ?? (outcome.Conflict ? outcome.ExistingOperationIds[0] : (int?)null);
        if (id == null) return null;

        var pair = new VatTransferDto { OperationId = id, VatOperationId = outcome.VatOperationId, NexoMessages = outcome.NexoMessages };
        try
        {
            pair.Operation = BankOperationReader.Get(sfera, id.Value);
            pair.VatOperationId ??= pair.Operation?.CounterpartOperationId;
            if (pair.VatOperationId is int otherId) pair.VatOperation = BankOperationReader.Get(sfera, otherId);
        }
        catch (Exception ex) when (!outcome.Conflict)
        {
            _logger.LogError(ex, "Could not read back the VAT transfer of bank operation {Id}", id);
        }

        return pair;
    }

    /// <summary>409: the reference of the request is already on bank operations; <paramref name="existing"/> is what Nexo holds.</summary>
    private ConflictObjectResult ReferenceTaken<T>(T? existing, string message, IReadOnlyList<int> operationIds) =>
        Conflict(new ApiResponse<T>
        {
            Success = false,
            Data = existing,
            Message = message,
            Errors = new List<string> { $"externalReference: already on bank operation {string.Join(", ", operationIds)}." },
        });

    /// <summary>400 with the refusal's stable <paramref name="code"/>, absent when there is none.</summary>
    private BadRequestObjectResult Refused<T>(string? code, string message, List<string> errors)
    {
        var refused = ApiResponse<T>.Error(message, errors);
        refused.Code = code;
        return BadRequest(refused);
    }

    /// <summary>
    /// Settle an existing bank operation (for example one imported from a statement) with documents
    /// </summary>
    /// <remarks>
    /// <c>settlements</c>: [{documentId, amount}]. FS, KFS, FZ or KFZ whose settlement the operation's direction pays (a BP
    /// receivables, a BW payables), of its contractor, in its currency, each at most its open balance, together at most
    /// the operation's <c>unsettledAmount</c>; the rest stays unsettled, and another call may settle it. An operation
    /// without a contractor takes <c>contractorId</c> or <c>contractorNIP</c>, which must be every document's payer and is
    /// assigned to it. <c>externalReference</c> is stored in the settlement session's description, never in <c>TNR</c>
    /// (the bank's transaction id); the operation's title stays the statement's. <c>dryRun</c> checks and saves nothing.
    /// 200: settled, the operation read back from Nexo (every settlement, <c>unsettledAmount</c>); or a dry run. 400:
    /// refused, nothing saved. 403: the API key is limited to some branches: a bank operation belongs to no branch in Nexo
    /// (<c>PrzeplywFinansowy</c> has no <c>MiejsceWprowadzenia</c>), so only a key of the whole company settles one that
    /// exists: a key without branches, or one whose <c>DefaultBranch</c> and <c>AllowedBranches</c> cover every unit Nexo
    /// lists (<see cref="RequestBranch.CoversCompany"/>, read when the request comes; a branch added later and not granted
    /// makes the key limited again). Checked before the operation is read. 404: no such operation. 409:
    /// <c>externalReference</c> is already used.
    /// </remarks>
    [HttpPost("bank/{id:int}/settlements")]
    [ProducesResponseType(typeof(ApiResponse<PaymentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<PaymentDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<PaymentDto>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<PaymentDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<PaymentDto>), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<PaymentDto>>> SettleBankOperation(int id, [FromBody] SettleBankOperationRequest request)
    {
        var grantedBranches = RequestBranch.Granted(User);
        if (grantedBranches.Count > 0)
        {
            // Before the operation is read, so a limited key learns nothing about the company's operations from 404/400.
            List<string?>? units;
            try
            {
                units = await _sferaService.ExecuteWithLockAsync(() =>
                    OrganizationUnits.ReadAll(_sferaService.GetSfera()).Select(u => u.Symbol).ToList());
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reading the company's branches to settle bank operation {Id}", id);
                return StatusCode(500, ApiResponse<PaymentDto>.Error($"Error settling bank operation {id}"));
            }

            if (RequestBranch.CompanyWideRefusal(
                    "A bank operation belongs to no branch in Nexo, so only a key of the whole company settles an existing one",
                    grantedBranches, units) is { } refusal)
            {
                return StatusCode(StatusCodes.Status403Forbidden, ApiResponse<PaymentDto>.Error(refusal));
            }
        }

        var invalid = BankSettlementRules.CheckOperationRequest(request);
        if (invalid.Count > 0)
        {
            return BadRequest(ApiResponse<PaymentDto>.Error($"Invalid settlement of bank operation {id}; nothing was saved", invalid));
        }

        try
        {
            var (outcome, dto) = await _sferaService.ExecuteWithLockAsync<(BankSettlementWriter.Outcome Outcome, PaymentDto? Dto)>(() =>
            {
                var sfera = _sferaService.GetSfera();
                var settled = BankSettlementWriter.SettleExisting(sfera, id, request, grantedBranches, _logger);
                if (!settled.Success || settled.DryRun) return (settled, null);

                try
                {
                    return (settled, BankOperationReader.Get(sfera, id));
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Could not read back bank operation {Id} after settling it", id);
                    return (settled, null);
                }
            });

            if (outcome.NotFound) return NotFound(ApiResponse<PaymentDto>.Error(outcome.Message));
            if (outcome.Conflict)
            {
                return Conflict(ApiResponse<PaymentDto>.Error(
                    outcome.Message,
                    outcome.UsedReference.Select(u => $"externalReference: already used by {u}.").ToList()));
            }

            if (!outcome.Success) return BadRequest(ApiResponse<PaymentDto>.Error(outcome.Message, outcome.Errors));
            if (outcome.DryRun) return Ok(ApiResponse<PaymentDto>.Ok(outcome.Preview!, outcome.Message));
            if (dto == null)
            {
                return Ok(ApiResponse<PaymentDto>.Ok(
                    new PaymentDto { Id = id, NexoMessages = outcome.NexoMessages },
                    $"{outcome.Message}; reading it back failed, see GET /api/payments/bank/{id}"));
            }

            dto.NexoMessages = outcome.NexoMessages;
            return Ok(ApiResponse<PaymentDto>.Ok(dto, outcome.Message));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error settling bank operation {Id}", id);
            return StatusCode(500, ApiResponse<PaymentDto>.Error($"Error settling bank operation {id}"));
        }
    }

    /// <summary>
    /// Settle documents against each other: a compensation (FS/KFS with FZ/KFZ, a pair or several documents) or a correction
    /// (FS with KFS, FZ with KFZ)
    /// </summary>
    /// <remarks>
    /// <para>
    /// One pair (<c>documentId</c>, <c>againstDocumentId</c>, <c>amount</c>): both documents of one contractor, one a
    /// receivable and the other a payable, in one currency, each with <c>amount</c> open. A compensation is Nexo's own
    /// numbered document (<c>Kompensata</c>), issued and completed on <c>date</c> (required, not before either document's
    /// settlement arose). A correction's settlement takes its date from Nexo (the later of the two documents'), so it
    /// refuses <c>date</c>.
    /// </para>
    /// <para>
    /// One compensation of several documents (<c>receivables</c>, <c>payables</c>: each <c>{documentId, amount}</c>,
    /// instead of the pair's fields): one <c>Kompensata</c> on <c>date</c> with a position per document. All documents of
    /// one contractor and one currency, the system currency; each listed on the side of its settlement's type, with its
    /// amount open; sales documents (FS, KFS) against purchase documents (FZ, KFZ); both sides' sums equal; at most 100
    /// documents.
    /// </para>
    /// <para>
    /// <c>externalReference</c> goes to the compensation's or the settlement session's description; <c>dryRun</c> checks
    /// and saves nothing. 200: settled, every document with its open balance read back from Nexo after the save, and the
    /// compensation's id and number; or a dry run. 400: refused, nothing saved. 409: <c>externalReference</c> is already
    /// used.
    /// </para>
    /// </remarks>
    [HttpPost("settlements")]
    [ProducesResponseType(typeof(ApiResponse<DocumentPairSettlementDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<DocumentPairSettlementDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<DocumentPairSettlementDto>), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<DocumentPairSettlementDto>>> SettleDocuments([FromBody] SettleDocumentsRequest request)
    {
        var invalid = BankSettlementRules.CheckDocumentsRequest(request);
        if (invalid.Count > 0)
        {
            return BadRequest(ApiResponse<DocumentPairSettlementDto>.Error("Invalid settlement of documents; nothing was saved", invalid));
        }

        var grantedBranches = RequestBranch.Granted(User);
        try
        {
            var (outcome, readBack) = await _sferaService.ExecuteWithLockAsync<(DocumentSettlementWriter.Outcome Outcome, bool ReadBack)>(() =>
            {
                var sfera = _sferaService.GetSfera();
                var settled = DocumentSettlementWriter.Settle(sfera, request, grantedBranches, _logger);
                if (!settled.Success || settled.DryRun) return (settled, true);

                try
                {
                    var ids = settled.Result!.Documents.Select(d => d.DocumentId!.Value).ToList();
                    var facts = BankSettlementWriter.ReadFacts(sfera, ids);
                    foreach (var document in settled.Result.Documents)
                    {
                        document.RemainingAmount = facts.TryGetValue(document.DocumentId!.Value, out var f) ? f.Remaining : null;
                    }

                    return (settled, true);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Could not read back documents {Ids} after settling them",
                        string.Join(", ", settled.Result!.Documents.Select(d => d.DocumentId)));
                    foreach (var document in settled.Result.Documents) document.RemainingAmount = null;
                    return (settled, false);
                }
            });

            if (outcome.Conflict)
            {
                return Conflict(ApiResponse<DocumentPairSettlementDto>.Error(
                    outcome.Message,
                    outcome.UsedReference.Select(u => $"externalReference: already used by {u}.").ToList()));
            }

            if (!outcome.Success) return BadRequest(ApiResponse<DocumentPairSettlementDto>.Error(outcome.Message, outcome.Errors));
            var message = readBack
                ? outcome.Message
                : $"{outcome.Message}; reading the balances back failed, see GET /api/documents/settlements?ids=" +
                  string.Join(",", outcome.Result!.Documents.Select(d => d.DocumentId));
            return Ok(ApiResponse<DocumentPairSettlementDto>.Ok(outcome.Result!, message));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error settling documents {Ids}", string.Join(", ", RequestedDocumentIds(request)));
            return StatusCode(500, ApiResponse<DocumentPairSettlementDto>.Error("Error settling documents"));
        }
    }

    #endregion

    /// <summary>The documents a <see cref="SettleDocumentsRequest"/> names, in either shape, for the log.</summary>
    private static IEnumerable<int?> RequestedDocumentIds(SettleDocumentsRequest request) =>
        BankSettlementRules.IsCompensationOfLines(request)
            ? (request.Receivables ?? new List<CompensationLineRequest>())
                .Concat(request.Payables ?? new List<CompensationLineRequest>())
                .Select(l => l?.DocumentId)
            : new[] { request.DocumentId, request.AgainstDocumentId };

    #region Receivables (Rozrachunki)

    /// <summary>
    /// Get receivables/payables (rozrachunki)
    /// </summary>
    [HttpGet("receivables")]
    public async Task<ActionResult<PagedResponse<ReceivableDto>>> GetReceivables(
        [FromQuery] int? contractorId,
        [FromQuery] ReceivableType? type,
        [FromQuery] ReceivableStatus? status,
        [FromQuery] DateTime? dueDateFrom,
        [FromQuery] DateTime? dueDateTo,
        [FromQuery] bool? overdue,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50)
    {
        try
        {
            var response = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var rozrachunkiManager = _sferaService.GetManager("Rozrachunki");
                if (rozrachunkiManager == null) return (PagedResponse<ReceivableDto>?)null;

                var allRozrachunki = DynamicPropertyHelper.SafeGetAll((object)rozrachunkiManager);

                // Apply filters
                if (contractorId.HasValue)
                {
                    allRozrachunki = allRozrachunki.Where(r =>
                    {
                        var podmiot = DynamicPropertyHelper.GetProperty(r, "Podmiot");
                        return podmiot != null && DynamicPropertyHelper.GetInt(podmiot, "Id") == contractorId.Value;
                    }).ToList();
                }

                // Filter by type (receivable = Naleznosc, payable = Zobowiazanie)
                if (type.HasValue)
                {
                    if (type.Value == ReceivableType.Receivable)
                    {
                        allRozrachunki = allRozrachunki.Where(r =>
                            DynamicPropertyHelper.GetInt(r, "Typ") == (int)TypRozrachunku.Naleznosc).ToList();
                    }
                    else
                    {
                        allRozrachunki = allRozrachunki.Where(r =>
                            DynamicPropertyHelper.GetInt(r, "Typ") == (int)TypRozrachunku.Zobowiazanie).ToList();
                    }
                }

                // Filter by status
                if (status.HasValue)
                {
                    if (status.Value == ReceivableStatus.Settled)
                    {
                        allRozrachunki = allRozrachunki.Where(r =>
                            DynamicPropertyHelper.GetDecimal(r, "KwotaPozostala") == 0).ToList();
                    }
                    else if (status.Value == ReceivableStatus.Unsettled)
                    {
                        allRozrachunki = allRozrachunki.Where(r =>
                        {
                            var doRozl = DynamicPropertyHelper.GetDecimal(r, "KwotaPozostala");
                            var kwota = DynamicPropertyHelper.GetDecimal(r, "Kwota");
                            return doRozl == kwota;
                        }).ToList();
                    }
                    else // PartiallySettled
                    {
                        allRozrachunki = allRozrachunki.Where(r =>
                        {
                            var doRozl = DynamicPropertyHelper.GetDecimal(r, "KwotaPozostala");
                            var kwota = DynamicPropertyHelper.GetDecimal(r, "Kwota");
                            return doRozl > 0 && doRozl < kwota;
                        }).ToList();
                    }
                }

                if (dueDateFrom.HasValue)
                {
                    allRozrachunki = allRozrachunki.Where(r =>
                    {
                        var data = DynamicPropertyHelper.GetDateTime(r, "TerminPlatnosci");
                        return data.HasValue && data.Value >= dueDateFrom.Value;
                    }).ToList();
                }

                if (dueDateTo.HasValue)
                {
                    allRozrachunki = allRozrachunki.Where(r =>
                    {
                        var data = DynamicPropertyHelper.GetDateTime(r, "TerminPlatnosci");
                        return data.HasValue && data.Value <= dueDateTo.Value;
                    }).ToList();
                }

                if (overdue.HasValue && overdue.Value)
                {
                    var today = DateTime.Today;
                    allRozrachunki = allRozrachunki.Where(r =>
                    {
                        var data = DynamicPropertyHelper.GetDateTime(r, "TerminPlatnosci");
                        var doRozl = DynamicPropertyHelper.GetDecimal(r, "KwotaPozostala");
                        return data.HasValue && data.Value < today && doRozl > 0;
                    }).ToList();
                }

                var totalCount = allRozrachunki.Count;

                // Sort and paginate
                var items = allRozrachunki
                    .OrderByDescending(r => DynamicPropertyHelper.GetDateTime(r, "DataDokumentuZrodlowego") ?? DynamicPropertyHelper.GetDateTime(r, "DataPowstania") ?? DateTime.MinValue)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .ToList();

                var mappedItems = new List<ReceivableDto>();
                foreach (var item in items)
                {
                    mappedItems.Add(MapReceivableToDto(item));
                }

                return new PagedResponse<ReceivableDto>
                {
                    Data = mappedItems,
                    Page = page,
                    PageSize = pageSize,
                    TotalCount = totalCount
                };
            });

            if (response == null) return StatusCode(500, ApiResponse<object>.Error("Rozrachunki manager not available"));
            return Ok(response);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting receivables");
            return StatusCode(500, ApiResponse<object>.Error("Error retrieving receivables", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Get receivable by ID
    /// </summary>
    [HttpGet("receivables/{id}")]
    public async Task<ActionResult<ApiResponse<ReceivableDto>>> GetReceivable(int id)
    {
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var rozrachunkiManager = _sferaService.GetManager("Rozrachunki");
                if (rozrachunkiManager == null) return (Found: false, ManagerMissing: true, Dto: (ReceivableDto?)null);

                var allRozrachunki = DynamicPropertyHelper.SafeGetAll((object)rozrachunkiManager);
                var rozrachunek = allRozrachunki.FirstOrDefault(r => DynamicPropertyHelper.GetId(r) == id);

                if (rozrachunek == null) return (Found: false, ManagerMissing: false, Dto: (ReceivableDto?)null);

                return (Found: true, ManagerMissing: false, Dto: (ReceivableDto?)MapReceivableToDto(rozrachunek));
            });

            if (result.ManagerMissing) return StatusCode(500, ApiResponse<object>.Error("Rozrachunki manager not available"));
            if (!result.Found) return NotFound(ApiResponse<ReceivableDto>.Error($"Receivable with ID {id} not found"));
            return Ok(ApiResponse<ReceivableDto>.Ok(result.Dto!));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting receivable {Id}", id);
            return StatusCode(500, ApiResponse<ReceivableDto>.Error("Error retrieving receivable", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Get contractor balance summary
    /// </summary>
    /// <summary>
    /// Get the settlements (rozrachunki) linked to a Subiekt document - tells whether an invoice is paid,
    /// how much remains and when it is due. Returns an empty list for documents that do not create settlements
    /// (e.g. cash-paid receipts, warehouse documents).
    /// </summary>
    [HttpGet("receivables/by-document/{documentId}")]
    public async Task<ActionResult<ApiResponse<List<ReceivableDto>>>> GetReceivablesByDocument(int documentId)
    {
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var rozrachunkiManager = _sferaService.GetManager("Rozrachunki");
                if (rozrachunkiManager == null) return (List<ReceivableDto>?)null;

                var items = new List<ReceivableDto>();
                foreach (var r in DynamicPropertyHelper.SafeGetAll((object)rozrachunkiManager))
                {
                    var dokument = DynamicPropertyHelper.GetProperty(r, "Dokument");
                    if (dokument == null) continue;
                    if (DynamicPropertyHelper.GetNullableInt(dokument, "Id") != documentId) continue;
                    items.Add(MapReceivableToDto(r));
                }
                return items;
            });

            if (result == null) return StatusCode(500, ApiResponse<List<ReceivableDto>>.Error("Rozrachunki manager not available"));
            return Ok(ApiResponse<List<ReceivableDto>>.Ok(result));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting settlements for document {DocumentId}", documentId);
            return StatusCode(500, ApiResponse<List<ReceivableDto>>.Error("Error retrieving document settlements", ServerError.Details(HttpContext)));
        }
    }

    [HttpGet("balance/{contractorId}")]
    public async Task<ActionResult<ApiResponse<ContractorBalanceDto>>> GetContractorBalance(int contractorId)
    {
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var rozrachunkiManager = _sferaService.GetManager("Rozrachunki");
                var podmiotyManager = _sferaService.GetManager("Podmioty");
                if (rozrachunkiManager == null || podmiotyManager == null)
                    return (Found: false, ManagerMissing: true, Dto: (ContractorBalanceDto?)null);

                var podmioty = DynamicPropertyHelper.SafeGetAll((object)podmiotyManager);
                var kontrahent = podmioty.FirstOrDefault(p => DynamicPropertyHelper.GetId(p) == contractorId);

                if (kontrahent == null)
                    return (Found: false, ManagerMissing: false, Dto: (ContractorBalanceDto?)null);

                var allRozrachunki = DynamicPropertyHelper.SafeGetAll((object)rozrachunkiManager)
                    .Where(r =>
                    {
                        var podmiot = DynamicPropertyHelper.GetProperty(r, "Podmiot");
                        return podmiot != null && DynamicPropertyHelper.GetInt(podmiot, "Id") == contractorId;
                    })
                    .ToList();

                var today = DateTime.Today;
                var receivables = new List<object>();
                var payables = new List<object>();
                foreach (var r in allRozrachunki)
                {
                    var typ = DynamicPropertyHelper.GetInt(r, "Typ");
                    if (typ == (int)TypRozrachunku.Naleznosc)
                    {
                        receivables.Add(r);
                    }
                    else if (typ == (int)TypRozrachunku.Zobowiazanie)
                    {
                        payables.Add(r);
                    }
                }

                decimal totalReceivables = 0;
                decimal overdueReceivables = 0;
                int openReceivablesCount = 0;
                foreach (var r in receivables)
                {
                    var doRozl = DynamicPropertyHelper.GetDecimal(r, "KwotaPozostala");
                    totalReceivables += doRozl;
                    if (doRozl > 0)
                    {
                        openReceivablesCount++;
                        var data = DynamicPropertyHelper.GetDateTime(r, "TerminPlatnosci");
                        if (data.HasValue && data.Value < today)
                        {
                            overdueReceivables += doRozl;
                        }
                    }
                }

                decimal totalPayables = 0;
                decimal overduePayables = 0;
                int openPayablesCount = 0;
                foreach (var r in payables)
                {
                    var doRozl = DynamicPropertyHelper.GetDecimal(r, "KwotaPozostala");
                    totalPayables += doRozl;
                    if (doRozl > 0)
                    {
                        openPayablesCount++;
                        var data = DynamicPropertyHelper.GetDateTime(r, "TerminPlatnosci");
                        if (data.HasValue && data.Value < today)
                        {
                            overduePayables += doRozl;
                        }
                    }
                }

                var balance = new ContractorBalanceDto
                {
                    ContractorId = contractorId,
                    ContractorName = DynamicPropertyHelper.GetString(kontrahent, "NazwaSkrocona"),
                    ContractorNIP = DynamicPropertyHelper.GetString(kontrahent, "NIP"),
                    TotalReceivables = totalReceivables,
                    TotalPayables = totalPayables,
                    OverdueReceivables = overdueReceivables,
                    OverduePayables = overduePayables,
                    OpenReceivablesCount = openReceivablesCount,
                    OpenPayablesCount = openPayablesCount
                };
                balance.Balance = balance.TotalReceivables - balance.TotalPayables;

                return (Found: true, ManagerMissing: false, Dto: (ContractorBalanceDto?)balance);
            });

            if (result.ManagerMissing)
                return StatusCode(500, ApiResponse<ContractorBalanceDto>.Error("Required managers not available"));
            if (!result.Found)
                return NotFound(ApiResponse<ContractorBalanceDto>.Error($"Contractor with ID {contractorId} not found"));
            return Ok(ApiResponse<ContractorBalanceDto>.Ok(result.Dto!));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting contractor balance for {ContractorId}", contractorId);
            return StatusCode(500, ApiResponse<ContractorBalanceDto>.Error("Error retrieving contractor balance", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Get overdue receivables summary
    /// </summary>
    [HttpGet("receivables/overdue")]
    public async Task<ActionResult<PagedResponse<ReceivableDto>>> GetOverdueReceivables(
        [FromQuery] int? contractorId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50)
    {
        try
        {
            var response = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var rozrachunkiManager = _sferaService.GetManager("Rozrachunki");
                if (rozrachunkiManager == null) return (PagedResponse<ReceivableDto>?)null;

                var today = DateTime.Today;
                var allRozrachunki = DynamicPropertyHelper.SafeGetAll((object)rozrachunkiManager)
                    .Where(r =>
                    {
                        var data = DynamicPropertyHelper.GetDateTime(r, "TerminPlatnosci");
                        var doRozl = DynamicPropertyHelper.GetDecimal(r, "KwotaPozostala");
                        return data.HasValue && data.Value < today && doRozl > 0;
                    })
                    .ToList();

                if (contractorId.HasValue)
                {
                    allRozrachunki = allRozrachunki.Where(r =>
                    {
                        var podmiot = DynamicPropertyHelper.GetProperty(r, "Podmiot");
                        return podmiot != null && DynamicPropertyHelper.GetInt(podmiot, "Id") == contractorId.Value;
                    }).ToList();
                }

                var totalCount = allRozrachunki.Count;

                // Sort by oldest first and paginate
                var items = allRozrachunki
                    .OrderBy(r => DynamicPropertyHelper.GetDateTime(r, "TerminPlatnosci") ?? DateTime.MaxValue)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .ToList();

                var mappedItems = new List<ReceivableDto>();
                foreach (var item in items)
                {
                    mappedItems.Add(MapReceivableToDto(item));
                }

                return new PagedResponse<ReceivableDto>
                {
                    Data = mappedItems,
                    Page = page,
                    PageSize = pageSize,
                    TotalCount = totalCount
                };
            });

            if (response == null) return StatusCode(500, ApiResponse<object>.Error("Rozrachunki manager not available"));
            return Ok(response);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting overdue receivables");
            return StatusCode(500, ApiResponse<object>.Error("Error retrieving overdue receivables", ServerError.Details(HttpContext)));
        }
    }

    #endregion

    #region Helpers

    private static PaymentDto MapCashOperationToDto(dynamic operacja)
    {
        try
        {
            var rodzaj = DynamicPropertyHelper.GetProperty(operacja, "Rodzaj");
            var isIncome = rodzaj != null && DynamicPropertyHelper.GetInt(rodzaj, "Typ") == (int)TypOperacjiKasowejEnum.Wplyw;

            return new PaymentDto
            {
                Id = DynamicPropertyHelper.GetId(operacja),
                Number = DynamicPropertyHelper.GetString(operacja, "Numer"),
                FullNumber = DynamicPropertyHelper.GetNestedString(operacja, "DokumentKasowy", "NumerWewnetrzny", "PelnaSygnatura"),
                Type = isIncome ? PaymentType.KP : PaymentType.KW,
                PaymentDate = DynamicPropertyHelper.GetDateTime(operacja, "DataUtworzenia"),
                ContractorId = DynamicPropertyHelper.GetNullableInt(operacja, "Podmiot", "Id"),
                ContractorName = DynamicPropertyHelper.GetString(operacja, "Podmiot", "NazwaSkrocona"),
                ContractorNIP = DynamicPropertyHelper.GetString(operacja, "Podmiot", "NIP"),
                Amount = Math.Abs(DynamicPropertyHelper.GetDecimal(operacja, "Kwota")),
                Currency = DynamicPropertyHelper.GetString(operacja, "Waluta", "Symbol") ?? "PLN",
                CashRegisterSymbol = DynamicPropertyHelper.GetString(operacja, "Stanowisko", "Symbol"),
                CashRegisterName = DynamicPropertyHelper.GetString(operacja, "Stanowisko", "Nazwa"),
                Title = DynamicPropertyHelper.GetString(operacja, "Opis"),
                CreatedAt = DynamicPropertyHelper.GetDateTime(operacja, "DataUtworzenia")
            };
        }
        catch
        {
            return new PaymentDto { Id = DynamicPropertyHelper.GetId(operacja) };
        }
    }

    private static ReceivableDto MapReceivableToDto(dynamic rozrachunek)
    {
        try
        {
            var today = DateTime.Today;
            var dataPlatnosci = DynamicPropertyHelper.GetDateTime(rozrachunek, "TerminPlatnosci");
            var kwotaDoRozliczenia = DynamicPropertyHelper.GetDecimal(rozrachunek, "KwotaPozostala");
            var kwota = DynamicPropertyHelper.GetDecimal(rozrachunek, "Kwota");

            var daysOverdue = 0;
            if (dataPlatnosci.HasValue && dataPlatnosci.Value < today && kwotaDoRozliczenia > 0)
            {
                daysOverdue = (int)(today - dataPlatnosci.Value).TotalDays;
            }

            var status = ReceivableStatus.Unsettled;
            if (kwotaDoRozliczenia == 0)
            {
                status = ReceivableStatus.Settled;
            }
            else if (kwotaDoRozliczenia < kwota)
            {
                status = ReceivableStatus.PartiallySettled;
            }

            var typ = DynamicPropertyHelper.GetInt(rozrachunek, "Typ");
            // Rozrachunek.Dokument = linked Subiekt document (entity); DokumentZrodlowy = source document number (string)
            var dokument = DynamicPropertyHelper.GetProperty(rozrachunek, "Dokument");
            return new ReceivableDto
            {
                Id = DynamicPropertyHelper.GetId(rozrachunek),
                Type = typ == (int)TypRozrachunku.Naleznosc ? ReceivableType.Receivable : ReceivableType.Payable,
                Status = status,
                DocumentId = dokument != null ? DynamicPropertyHelper.GetNullableInt(dokument, "Id") : null,
                DocumentNumber = DynamicPropertyHelper.GetString(rozrachunek, "DokumentZrodlowy")
                              ?? (dokument != null ? DynamicPropertyHelper.GetString(dokument, "NumerWewnetrzny", "PelnaSygnatura") : null),
                DocumentType = dokument != null ? DynamicPropertyHelper.GetString(dokument, "Symbol") : null,
                DocumentDate = DynamicPropertyHelper.GetDateTime(rozrachunek, "DataDokumentuZrodlowego"),
                ContractorId = DynamicPropertyHelper.GetNullableInt(rozrachunek, "Podmiot", "Id")
                            ?? DynamicPropertyHelper.GetNullableInt(rozrachunek, "Podmiot_Id"),
                ContractorName = DynamicPropertyHelper.GetString(rozrachunek, "Podmiot", "NazwaSkrocona"),
                ContractorNIP = DynamicPropertyHelper.GetString(rozrachunek, "Podmiot", "NIP"),
                OriginalAmount = kwota,
                SettledAmount = kwota - kwotaDoRozliczenia,
                RemainingAmount = kwotaDoRozliczenia,
                UnsettledAmount = DynamicPropertyHelper.GetDecimal(rozrachunek, "KwotaNierozliczona"),
                VatAmount = DynamicPropertyHelper.GetNullableDecimal(rozrachunek, "KwotaVAT"),
                Currency = DynamicPropertyHelper.GetString(rozrachunek, "Waluta", "Symbol") ?? "PLN",
                IssueDate = DynamicPropertyHelper.GetDateTime(rozrachunek, "DataPowstania")
                         ?? DynamicPropertyHelper.GetDateTime(rozrachunek, "DataDokumentuZrodlowego"),
                DueDate = dataPlatnosci,
                LastSettlementDate = DynamicPropertyHelper.GetDateTime(rozrachunek, "DataOstatniegoRozliczenia"),
                DaysOverdue = daysOverdue,
                IsOverdue = daysOverdue > 0,
                IsSettled = status == ReceivableStatus.Settled,
                Title = DynamicPropertyHelper.GetString(rozrachunek, "Tytul"),
                Subtype = DynamicPropertyHelper.GetString(rozrachunek, "Podtyp", "Nazwa"),
                IsCollectible = DynamicPropertyHelper.GetNullableBool(rozrachunek, "Sciagalny"),
                SplitPayment = DynamicPropertyHelper.GetNullableBool(rozrachunek, "PodzielonaPlatnosc"),
                KsefNumber = (object)rozrachunek is InsERT.Moria.ModelDanych.Rozrachunek typedRozrachunek
                    ? SdkMember.Text(() => typedRozrachunek.NumerKSeF)
                    : null
            };
        }
        catch
        {
            return new ReceivableDto { Id = DynamicPropertyHelper.GetId(rozrachunek) };
        }
    }

    private static List<string> GetBusinessObjectErrors(dynamic obiekt)
    {
        // Typed first: the entity errors are explicit interface members (ITypedDataErrorInfo), which the late-bound read
        // below cannot see, so it returned no errors for a refused save.
        if ((object?)obiekt is InsERT.Mox.ObiektyBiznesowe.IObiektBiznesowy businessObject)
        {
            var typed = SdkErrors.Of(businessObject);
            if (typed.Count > 0) return typed;
        }

        var errors = new List<string>();
        try
        {
            var invalidData = DynamicPropertyHelper.GetProperty(obiekt, "InvalidData");
            if (invalidData == null) return errors;

            foreach (var encjaZBledami in invalidData)
            {
                var entityErrors = DynamicPropertyHelper.GetProperty(encjaZBledami, "Errors");
                if (entityErrors != null)
                {
                    foreach (var blad in entityErrors)
                    {
                        errors.Add(blad?.ToString() ?? "Unknown error");
                    }
                }

                var memberErrors = DynamicPropertyHelper.GetProperty(encjaZBledami, "MemberErrors");
                if (memberErrors != null)
                {
                    foreach (var bladNaPolach in memberErrors)
                    {
                        try
                        {
                            var key = DynamicPropertyHelper.GetProperty(bladNaPolach, "Key");
                            errors.Add($"{key}: {bladNaPolach}");
                        }
                        catch
                        {
                            errors.Add(bladNaPolach?.ToString() ?? "Unknown error");
                        }
                    }
                }
            }
        }
        catch
        {
            errors.Add("Could not retrieve error details");
        }
        return errors;
    }

    #endregion
}

/// <summary>
/// Cash operation type enum
/// </summary>
public enum TypOperacjiKasowejEnum
{
    Wplyw = 1,
    Wyplyw = 2
}

/// <summary>
/// Receivable type enum
/// </summary>
public enum TypRozrachunku
{
    Naleznosc = 1,
    Zobowiazanie = 2
}
