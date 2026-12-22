using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using NexoSferaApi.Models.Responses;
using NexoSferaApi.Services;
using NexoSferaApi.Helpers;

namespace NexoSferaApi.Controllers;

/// <summary>
/// Orders (ZD, ZK, Oferty) management endpoints
/// </summary>
[ApiController]
[Route("api/orders")]
[Authorize]
[Tags("Orders")]
public class OrdersController : ControllerBase
{
    private readonly ISferaService _sferaService;
    private readonly ILogger<OrdersController> _logger;

    public OrdersController(ISferaService sferaService, ILogger<OrdersController> logger)
    {
        _sferaService = sferaService;
        _logger = logger;
    }

    /// <summary>
    /// Get supplier orders (ZD - Zamówienia do dostawców)
    /// </summary>
    [HttpGet("supplier")]
    public async Task<ActionResult<PagedResponse<SupplierOrderDto>>> GetSupplierOrders(
        [FromQuery] int? supplierId,
        [FromQuery] DateTime? dateFrom,
        [FromQuery] DateTime? dateTo,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50)
    {
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var zamowienia = _sferaService.GetManager("ZamowieniaDoDostawcow");
                if (zamowienia == null)
                {
                    return null;
                }

                var allZamowienia = DynamicPropertyHelper.SafeGetAll((object)zamowienia);

                var filteredList = new List<object>();
                foreach (var z in allZamowienia)
                {
                    if (supplierId.HasValue)
                    {
                        var podmiot = DynamicPropertyHelper.GetProperty(z, "Podmiot");
                        if (podmiot == null || DynamicPropertyHelper.GetId(podmiot) != supplierId.Value)
                            continue;
                    }

                    if (dateFrom.HasValue)
                    {
                        var date = DynamicPropertyHelper.GetDateTime(z, "DataWystawienia");
                        if (date == null || date < dateFrom.Value) continue;
                    }

                    if (dateTo.HasValue)
                    {
                        var date = DynamicPropertyHelper.GetDateTime(z, "DataWystawienia");
                        if (date == null || date > dateTo.Value) continue;
                    }

                    filteredList.Add(z);
                }
                var totalCount = filteredList.Count;
                var items = filteredList
                    .OrderByDescending(z => DynamicPropertyHelper.GetDateTime(z, "DataWystawienia"))
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .ToList();

                var mappedItems = new List<SupplierOrderDto>();
                foreach (var item in items)
                {
                    mappedItems.Add(MapSupplierOrderToDto(item));
                }

                return new PagedResponse<SupplierOrderDto>
                {
                    Data = mappedItems,
                    Page = page,
                    PageSize = pageSize,
                    TotalCount = totalCount
                };
            });

            if (result == null)
            {
                return StatusCode(500, ApiResponse<object>.Error("Failed to get ZamowieniaDoDostawcow manager"));
            }

            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting supplier orders");
            return StatusCode(500, ApiResponse<object>.Error("Error retrieving supplier orders", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Get supplier order by ID
    /// </summary>
    [HttpGet("supplier/{id}")]
    public async Task<ActionResult<ApiResponse<SupplierOrderDto>>> GetSupplierOrder(int id)
    {
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var zamowienia = _sferaService.GetManager("ZamowieniaDoDostawcow");
                if (zamowienia == null)
                {
                    return (found: false, managerMissing: true, dto: (SupplierOrderDto?)null);
                }

                dynamic? zamowienie = DynamicPropertyHelper.FindById(zamowienia, id);
                if (zamowienie == null)
                {
                    return (found: false, managerMissing: false, dto: (SupplierOrderDto?)null);
                }

                return (found: true, managerMissing: false, dto: (SupplierOrderDto?)MapSupplierOrderToDto(zamowienie));
            });

            if (result.managerMissing)
            {
                return StatusCode(500, ApiResponse<object>.Error("Failed to get ZamowieniaDoDostawcow manager"));
            }

            if (!result.found)
            {
                return NotFound(ApiResponse<SupplierOrderDto>.Error($"Supplier order with ID {id} not found"));
            }

            return Ok(ApiResponse<SupplierOrderDto>.Ok(result.dto));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting supplier order {Id}", id);
            return StatusCode(500, ApiResponse<SupplierOrderDto>.Error("Error retrieving supplier order", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Create a supplier order (ZD - Zamówienie do dostawcy)
    /// </summary>
    [HttpPost("supplier")]
    public async Task<ActionResult<ApiResponse<SupplierOrderDto>>> CreateSupplierOrder([FromBody] CreateSupplierOrderRequest request)
    {
        try
        {
            var (success, dto, errors, id, managerMissing) = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var zamowienia = _sferaService.GetManager("ZamowieniaDoDostawcow");
                if (zamowienia == null)
                {
                    return (success: false, dto: (SupplierOrderDto?)null, errors: (List<string>?)null, id: 0, managerMissing: true);
                }

                var konfiguracje = _sferaService.GetManager("Konfiguracje");
                var konfiguracja = konfiguracje?.DaneDomyslne?.ZamowienieDoDostawcy;

                using (var zamowienie = konfiguracja != null ? zamowienia.Utworz(konfiguracja) : zamowienia.Utworz())
                {
                    var podmioty = _sferaService.GetManager("Podmioty");

                    // supplierId and supplierNIP of two different cards: refused (the id used to win silently).
                    if (CustomerReader.IdNipMismatch(_sferaService.GetSfera(), request.SupplierId, request.SupplierNIP, "supplierNIP") is { } supplierMismatch)
                    {
                        return (success: false, dto: (SupplierOrderDto?)null, errors: (List<string>?)new List<string> { supplierMismatch }, id: 0, managerMissing: false);
                    }

                    // Set supplier
                    if (request.SupplierId.HasValue && podmioty != null)
                    {
                        dynamic? podmiot = DynamicPropertyHelper.FindById(podmioty, request.SupplierId.Value);
                        if (podmiot != null)
                        {
                            zamowienie.Dane.Podmiot = podmiot;
                        }
                    }
                    else if (!string.IsNullOrEmpty(request.SupplierNIP))
                    {
                        // Compared normalised; the only card, or the only active one of several (CustomerReader.ContractorByNip).
                        // No card or several: refused (it used to save the order without a supplier, or with the first card).
                        var supplierErrors = new List<string>();
                        var supplier = CustomerReader.ContractorByNip(_sferaService.GetSfera(), request.SupplierNIP, "supplierNIP", "supplierId", supplierErrors);
                        if (supplier == null)
                        {
                            return (success: false, dto: (SupplierOrderDto?)null, errors: (List<string>?)supplierErrors, id: 0, managerMissing: false);
                        }

                        zamowienie.Dane.Podmiot = supplier;
                    }

                    // Set warehouse
                    if (!string.IsNullOrEmpty(request.WarehouseSymbol))
                    {
                        var magazyny = _sferaService.GetManager("Magazyny");
                        if (magazyny != null)
                        {
                            dynamic? magazyn = null;
                            foreach (var m in DynamicPropertyHelper.SafeGetAll((object)magazyny))
                            {
                                if (DynamicPropertyHelper.GetString(m, "Symbol") == request.WarehouseSymbol)
                                {
                                    magazyn = m;
                                    break;
                                }
                            }
                            if (magazyn != null)
                            {
                                zamowienie.Dane.Magazyn = magazyn;
                            }
                        }
                    }

                    if (request.OrderDate.HasValue)
                    {
                        zamowienie.Dane.DataWystawienia = request.OrderDate.Value;
                    }

                    if (!string.IsNullOrEmpty(request.Notes))
                    {
                        zamowienie.Dane.Uwagi = request.Notes;
                    }

                    // Add items
                    var asortymenty = _sferaService.GetManager("Asortymenty");
                    foreach (var item in request.Items)
                    {
                        dynamic? asortyment = null;

                        if (asortymenty != null)
                        {
                            if (item.ProductId.HasValue)
                            {
                                foreach (var a in DynamicPropertyHelper.SafeGetAll((object)asortymenty))
                                {
                                    if (DynamicPropertyHelper.GetId(a) == item.ProductId.Value)
                                    {
                                        asortyment = a;
                                        break;
                                    }
                                }
                            }
                            else if (!string.IsNullOrEmpty(item.ProductSymbol))
                            {
                                foreach (var a in DynamicPropertyHelper.SafeGetAll((object)asortymenty))
                                {
                                    if (DynamicPropertyHelper.GetString(a, "Symbol") == item.ProductSymbol)
                                    {
                                        asortyment = a;
                                        break;
                                    }
                                }
                            }
                        }

                        if (asortyment != null)
                        {
                            var jednostkaZakupu = DynamicPropertyHelper.GetProperty(asortyment, "JednostkaZakupu");
                            var jednostkaSprzedazy = DynamicPropertyHelper.GetProperty(asortyment, "JednostkaSprzedazy");
                            var pozycja = zamowienie.Pozycje.Dodaj(asortyment, item.Quantity,
                                jednostkaZakupu ?? jednostkaSprzedazy);

                            if (item.PriceNet.HasValue && pozycja != null)
                            {
                                pozycja.Dane.CenaNetto = item.PriceNet.Value;
                            }
                        }
                    }

                    if ((bool)zamowienie.Zapisz())
                    {
                        var numerWewnetrzny = DynamicPropertyHelper.GetProperty(zamowienie.Dane, "NumerWewnetrzny");
                        string orderNumber = numerWewnetrzny != null ? DynamicPropertyHelper.GetString(numerWewnetrzny, "PelnaSygnatura") : "";
                        _logger.LogInformation("Created supplier order {Number}", orderNumber);

                        return (success: true,
                                dto: (SupplierOrderDto?)MapSupplierOrderToDto(zamowienie.Dane),
                                errors: (List<string>?)null,
                                id: DynamicPropertyHelper.GetId(zamowienie.Dane),
                                managerMissing: false);
                    }
                    else
                    {
                        var errs = GetBusinessObjectErrors(zamowienie);
                        return (success: false, dto: (SupplierOrderDto?)null, errors: (List<string>?)errs, id: 0, managerMissing: false);
                    }
                }
            });

            if (managerMissing)
            {
                return StatusCode(500, ApiResponse<object>.Error("Failed to get ZamowieniaDoDostawcow manager"));
            }

            if (success)
            {
                return CreatedAtAction(
                    nameof(GetSupplierOrder),
                    new { id },
                    ApiResponse<SupplierOrderDto>.Ok(dto, "Supplier order created successfully"));
            }
            else
            {
                return BadRequest(ApiResponse<SupplierOrderDto>.Error("Failed to create supplier order", errors));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating supplier order");
            return StatusCode(500, ApiResponse<SupplierOrderDto>.Error("Error creating supplier order", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Get commercial offers (Oferty handlowe)
    /// </summary>
    [HttpGet("offers")]
    public async Task<ActionResult<PagedResponse<CommercialOfferDto>>> GetCommercialOffers(
        [FromQuery] int? customerId,
        [FromQuery] DateTime? dateFrom,
        [FromQuery] DateTime? dateTo,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50)
    {
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var oferty = _sferaService.GetManager("OfertyDlaKlientow");
                if (oferty == null)
                {
                    return null;
                }

                var allOferty = DynamicPropertyHelper.SafeGetAll((object)oferty);

                var filteredList = new List<object>();
                foreach (var o in allOferty)
                {
                    if (customerId.HasValue)
                    {
                        var podmiot = DynamicPropertyHelper.GetProperty(o, "Podmiot");
                        if (podmiot == null || DynamicPropertyHelper.GetId(podmiot) != customerId.Value)
                            continue;
                    }

                    if (dateFrom.HasValue)
                    {
                        var date = DynamicPropertyHelper.GetDateTime(o, "DataWystawienia");
                        if (date == null || date < dateFrom.Value) continue;
                    }

                    if (dateTo.HasValue)
                    {
                        var date = DynamicPropertyHelper.GetDateTime(o, "DataWystawienia");
                        if (date == null || date > dateTo.Value) continue;
                    }

                    filteredList.Add(o);
                }
                var totalCount = filteredList.Count;
                var items = filteredList
                    .OrderByDescending(o => DynamicPropertyHelper.GetDateTime(o, "DataWystawienia"))
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .ToList();

                var mappedItems = new List<CommercialOfferDto>();
                foreach (var item in items)
                {
                    mappedItems.Add(MapOfferToDto(item));
                }

                return new PagedResponse<CommercialOfferDto>
                {
                    Data = mappedItems,
                    Page = page,
                    PageSize = pageSize,
                    TotalCount = totalCount
                };
            });

            if (result == null)
            {
                return StatusCode(500, ApiResponse<object>.Error("Failed to get OfertyDlaKlientow manager"));
            }

            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting commercial offers");
            return StatusCode(500, ApiResponse<object>.Error("Error retrieving commercial offers", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Create a commercial offer (Oferta dla klienta)
    /// </summary>
    [HttpPost("offers")]
    public async Task<ActionResult<ApiResponse<CommercialOfferDto>>> CreateCommercialOffer([FromBody] CreateCommercialOfferRequest request)
    {
        try
        {
            var (success, dto, errors, managerMissing) = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var oferty = _sferaService.GetManager("OfertyDlaKlientow");
                if (oferty == null)
                {
                    return (success: false, dto: (CommercialOfferDto?)null, errors: (List<string>?)null, managerMissing: true);
                }

                var konfiguracje = _sferaService.GetManager("Konfiguracje");
                var konfiguracja = konfiguracje?.DaneDomyslne?.OfertaDlaKlienta;

                using (var oferta = konfiguracja != null ? oferty.Utworz(konfiguracja) : oferty.Utworz())
                {
                    var podmioty = _sferaService.GetManager("Podmioty");

                    // customerId and customerNIP of two different cards: refused (the id used to win silently).
                    if (CustomerReader.IdNipMismatch(_sferaService.GetSfera(), request.CustomerId, request.CustomerNIP, "customerNIP") is { } customerMismatch)
                    {
                        return (success: false, dto: (CommercialOfferDto?)null, errors: (List<string>?)new List<string> { customerMismatch }, managerMissing: false);
                    }

                    // Set customer
                    if (request.CustomerId.HasValue && podmioty != null)
                    {
                        dynamic? podmiot = DynamicPropertyHelper.FindById(podmioty, request.CustomerId.Value);
                        if (podmiot != null)
                        {
                            oferta.Dane.Podmiot = podmiot;
                        }
                    }
                    else if (!string.IsNullOrEmpty(request.CustomerNIP))
                    {
                        // Compared normalised; the only card, or the only active one of several (CustomerReader.ContractorByNip).
                        // No card or several: refused (it used to save the offer without a customer, or with the first card).
                        var customerErrors = new List<string>();
                        var customer = CustomerReader.ContractorByNip(_sferaService.GetSfera(), request.CustomerNIP, "customerNIP", "customerId", customerErrors);
                        if (customer == null)
                        {
                            return (success: false, dto: (CommercialOfferDto?)null, errors: (List<string>?)customerErrors, managerMissing: false);
                        }

                        oferta.Dane.Podmiot = customer;
                    }

                    if (request.IssueDate.HasValue)
                    {
                        oferta.Dane.DataWystawienia = request.IssueDate.Value;
                    }

                    if (request.ValidUntil.HasValue)
                    {
                        oferta.Dane.DataWaznosci = request.ValidUntil.Value;
                    }

                    if (!string.IsNullOrEmpty(request.Notes))
                    {
                        oferta.Dane.Uwagi = request.Notes;
                    }

                    // Add items
                    var asortymenty = _sferaService.GetManager("Asortymenty");
                    foreach (var item in request.Items)
                    {
                        dynamic? asortyment = null;

                        if (asortymenty != null)
                        {
                            if (item.ProductId.HasValue)
                            {
                                foreach (var a in DynamicPropertyHelper.SafeGetAll((object)asortymenty))
                                {
                                    if (DynamicPropertyHelper.GetId(a) == item.ProductId.Value)
                                    {
                                        asortyment = a;
                                        break;
                                    }
                                }
                            }
                            else if (!string.IsNullOrEmpty(item.ProductSymbol))
                            {
                                foreach (var a in DynamicPropertyHelper.SafeGetAll((object)asortymenty))
                                {
                                    if (DynamicPropertyHelper.GetString(a, "Symbol") == item.ProductSymbol)
                                    {
                                        asortyment = a;
                                        break;
                                    }
                                }
                            }
                        }

                        if (asortyment != null)
                        {
                            var jednostka = DynamicPropertyHelper.GetProperty(asortyment, "JednostkaSprzedazy");
                            var pozycja = oferta.Pozycje.Dodaj(asortyment, item.Quantity, jednostka);

                            if (item.PriceNet.HasValue && pozycja != null)
                            {
                                pozycja.Dane.CenaNetto = item.PriceNet.Value;
                            }

                            if (item.DiscountPercent.HasValue && pozycja != null)
                            {
                                pozycja.Dane.RabatProcent = item.DiscountPercent.Value;
                            }
                        }
                    }

                    if ((bool)oferta.Zapisz())
                    {
                        var numerWewnetrzny = DynamicPropertyHelper.GetProperty(oferta.Dane, "NumerWewnetrzny");
                        string offerNumber = numerWewnetrzny != null ? DynamicPropertyHelper.GetString(numerWewnetrzny, "PelnaSygnatura") : "";
                        _logger.LogInformation("Created commercial offer {Number}", offerNumber);

                        return (success: true,
                                dto: (CommercialOfferDto?)MapOfferToDto(oferta.Dane),
                                errors: (List<string>?)null,
                                managerMissing: false);
                    }
                    else
                    {
                        var errs = GetBusinessObjectErrors(oferta);
                        return (success: false, dto: (CommercialOfferDto?)null, errors: (List<string>?)errs, managerMissing: false);
                    }
                }
            });

            if (managerMissing)
            {
                return StatusCode(500, ApiResponse<object>.Error("Failed to get OfertyDlaKlientow manager"));
            }

            if (success)
            {
                return CreatedAtAction(
                    nameof(GetCommercialOffers),
                    ApiResponse<CommercialOfferDto>.Ok(dto, "Commercial offer created successfully"));
            }
            else
            {
                return BadRequest(ApiResponse<CommercialOfferDto>.Error("Failed to create commercial offer", errors));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating commercial offer");
            return StatusCode(500, ApiResponse<CommercialOfferDto>.Error("Error creating commercial offer", ServerError.Details(HttpContext)));
        }
    }

    private static SupplierOrderDto MapSupplierOrderToDto(dynamic dokument)
    {
        var numerWewnetrzny = DynamicPropertyHelper.GetProperty(dokument, "NumerWewnetrzny");
        var podmiot = DynamicPropertyHelper.GetProperty(dokument, "Podmiot");
        var magazyn = DynamicPropertyHelper.GetProperty(dokument, "Magazyn");

        var dto = new SupplierOrderDto
        {
            Id = DynamicPropertyHelper.GetId(dokument),
            Number = numerWewnetrzny != null ? DynamicPropertyHelper.GetInt(numerWewnetrzny, "Numer").ToString() : "",
            FullNumber = numerWewnetrzny != null ? DynamicPropertyHelper.GetString(numerWewnetrzny, "PelnaSygnatura") : null,
            OrderDate = DynamicPropertyHelper.GetDateTime(dokument, "DataWystawienia"),
            SupplierId = podmiot != null ? DynamicPropertyHelper.GetId(podmiot) : null,
            SupplierName = podmiot != null ? DynamicPropertyHelper.GetString(podmiot, "NazwaSkrocona") : null,
            SupplierNIP = podmiot != null ? DynamicPropertyHelper.GetString(podmiot, "NIP") : null,
            WarehouseSymbol = magazyn != null ? DynamicPropertyHelper.GetString(magazyn, "Symbol") : null,
            TotalNet = DynamicPropertyHelper.GetDecimal(dokument, "WartoscNetto"),
            TotalVat = DynamicPropertyHelper.GetDecimal(dokument, "WartoscVat"),
            TotalGross = DynamicPropertyHelper.GetDecimal(dokument, "WartoscBrutto"),
            Notes = DynamicPropertyHelper.GetString(dokument, "Uwagi"),
            CreatedAt = DynamicPropertyHelper.GetDateTime(dokument, "DataUtworzenia"),
            Items = new List<DocumentItemDto>()
        };

        var pozycje = DynamicPropertyHelper.GetCollection((object)dokument, "Pozycje");
        int lineNum = 1;
        foreach (var poz in pozycje)
        {
            var dane = DynamicPropertyHelper.GetDane(poz);
            var asortyment = DynamicPropertyHelper.GetProperty(dane, "Asortyment")
                          ?? DynamicPropertyHelper.GetProperty(poz, "Asortyment");
            var jednostka = DynamicPropertyHelper.GetProperty(dane, "Jednostka")
                         ?? DynamicPropertyHelper.GetProperty(poz, "Jednostka");

            var priceNet = DynamicPropertyHelper.GetDecimalFirstOf(dane, "CenaNetto", "CenaJednostkowaNetto", "CenaJednostkowa", "Cena");
            var priceGross = DynamicPropertyHelper.GetDecimalFirstOf(dane, "CenaBrutto", "CenaJednostkowaBrutto");
            var valueNet = DynamicPropertyHelper.GetDecimalFirstOf(dane, "WartoscNetto", "Wartosc");
            var valueGross = DynamicPropertyHelper.GetDecimalFirstOf(dane, "WartoscBrutto");
            var quantity = DynamicPropertyHelper.GetDecimalFirstOf(dane, "Ilosc", "IloscJednostek");

            dto.Items.Add(new DocumentItemDto
            {
                Id = DynamicPropertyHelper.GetId(poz),
                LineNumber = lineNum++,
                ProductId = asortyment != null ? DynamicPropertyHelper.GetId(asortyment) : null,
                ProductSymbol = asortyment != null ? DynamicPropertyHelper.GetString(asortyment, "Symbol") : null,
                Name = DynamicPropertyHelper.GetString(dane, "Nazwa") ?? DynamicPropertyHelper.GetString(poz, "Nazwa"),
                Quantity = quantity,
                Unit = (jednostka != null ? DynamicPropertyHelper.GetString(jednostka, "Symbol") : null) ?? "szt.",
                PriceNet = priceNet != 0 ? priceNet : (valueNet != 0 && quantity != 0 ? valueNet / quantity : 0),
                PriceGross = priceGross != 0 ? priceGross : (valueGross != 0 && quantity != 0 ? valueGross / quantity : 0),
                ValueNet = valueNet,
                ValueVat = DynamicPropertyHelper.GetDecimalFirstOf(dane, "WartoscVat"),
                ValueGross = valueGross
            });
        }

        return dto;
    }

    private static CommercialOfferDto MapOfferToDto(dynamic dokument)
    {
        var numerWewnetrzny = DynamicPropertyHelper.GetProperty(dokument, "NumerWewnetrzny");
        var podmiot = DynamicPropertyHelper.GetProperty(dokument, "Podmiot");

        var dto = new CommercialOfferDto
        {
            Id = DynamicPropertyHelper.GetId(dokument),
            Number = numerWewnetrzny != null ? DynamicPropertyHelper.GetInt(numerWewnetrzny, "Numer").ToString() : "",
            FullNumber = numerWewnetrzny != null ? DynamicPropertyHelper.GetString(numerWewnetrzny, "PelnaSygnatura") : null,
            IssueDate = DynamicPropertyHelper.GetDateTime(dokument, "DataWystawienia"),
            ValidUntil = DynamicPropertyHelper.GetDateTime(dokument, "DataWaznosci"),
            CustomerId = podmiot != null ? DynamicPropertyHelper.GetId(podmiot) : null,
            CustomerName = podmiot != null ? DynamicPropertyHelper.GetString(podmiot, "NazwaSkrocona") : null,
            CustomerNIP = podmiot != null ? DynamicPropertyHelper.GetString(podmiot, "NIP") : null,
            TotalNet = DynamicPropertyHelper.GetDecimal(dokument, "WartoscNetto"),
            TotalVat = DynamicPropertyHelper.GetDecimal(dokument, "WartoscVat"),
            TotalGross = DynamicPropertyHelper.GetDecimal(dokument, "WartoscBrutto"),
            Notes = DynamicPropertyHelper.GetString(dokument, "Uwagi"),
            CreatedAt = DynamicPropertyHelper.GetDateTime(dokument, "DataUtworzenia"),
            Items = new List<DocumentItemDto>()
        };

        var pozycje = DynamicPropertyHelper.GetCollection((object)dokument, "Pozycje");
        int lineNum = 1;
        foreach (var poz in pozycje)
        {
            var dane = DynamicPropertyHelper.GetDane(poz);
            var asortyment = DynamicPropertyHelper.GetProperty(dane, "Asortyment")
                          ?? DynamicPropertyHelper.GetProperty(poz, "Asortyment");
            var jednostka = DynamicPropertyHelper.GetProperty(dane, "Jednostka")
                         ?? DynamicPropertyHelper.GetProperty(poz, "Jednostka");

            var priceNet = DynamicPropertyHelper.GetDecimalFirstOf(dane, "CenaNetto", "CenaJednostkowaNetto", "CenaJednostkowa", "Cena");
            var priceGross = DynamicPropertyHelper.GetDecimalFirstOf(dane, "CenaBrutto", "CenaJednostkowaBrutto");
            var valueNet = DynamicPropertyHelper.GetDecimalFirstOf(dane, "WartoscNetto", "Wartosc");
            var valueGross = DynamicPropertyHelper.GetDecimalFirstOf(dane, "WartoscBrutto");
            var quantity = DynamicPropertyHelper.GetDecimalFirstOf(dane, "Ilosc", "IloscJednostek");

            dto.Items.Add(new DocumentItemDto
            {
                Id = DynamicPropertyHelper.GetId(poz),
                LineNumber = lineNum++,
                ProductId = asortyment != null ? DynamicPropertyHelper.GetId(asortyment) : null,
                ProductSymbol = asortyment != null ? DynamicPropertyHelper.GetString(asortyment, "Symbol") : null,
                Name = DynamicPropertyHelper.GetString(dane, "Nazwa") ?? DynamicPropertyHelper.GetString(poz, "Nazwa"),
                Quantity = quantity,
                Unit = (jednostka != null ? DynamicPropertyHelper.GetString(jednostka, "Symbol") : null) ?? "szt.",
                PriceNet = priceNet != 0 ? priceNet : (valueNet != 0 && quantity != 0 ? valueNet / quantity : 0),
                PriceGross = priceGross != 0 ? priceGross : (valueGross != 0 && quantity != 0 ? valueGross / quantity : 0),
                ValueNet = valueNet,
                ValueVat = DynamicPropertyHelper.GetDecimalFirstOf(dane, "WartoscVat"),
                ValueGross = valueGross
            });
        }

        return dto;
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
}
