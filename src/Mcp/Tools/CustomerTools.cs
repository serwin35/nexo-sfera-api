using System.ComponentModel;
using InsERT.Moria.Sfera;
using ModelContextProtocol.Server;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using NexoSferaApi.Services;

namespace NexoSferaApi.Mcp.Tools;

[McpServerToolType]
public class CustomerTools(ISferaService sferaService, ILogger<CustomerTools> logger)
{
    [McpServerTool, Description("Search customers (kontrahenci) by name, NIP, or symbol. Returns a list of matching customers with basic info.")]
    public async Task<string> SearchCustomers(
        [Description("Search query - matches against name, NIP, symbol")] string query,
        [Description("Maximum number of results to return")] int limit = 10)
    {
        try
        {
            return await sferaService.ExecuteWithLockAsync(() =>
            {
                var manager = sferaService.GetManager("Podmioty");
                if (manager == null) return McpToolHelper.Error("Podmioty manager unavailable");

                var queryLower = query.ToLowerInvariant();
                var results = DynamicPropertyHelper.SafeGetAll((object)manager)
                    .Where(p =>
                    {
                        var symbol = (DynamicPropertyHelper.GetString(p, "Symbol") ?? "").ToLowerInvariant();
                        var nazwa = (DynamicPropertyHelper.GetString(p, "NazwaSkrocona") ?? "").ToLowerInvariant();
                        var nip = (DynamicPropertyHelper.GetString(p, "NIP") ?? "").ToLowerInvariant();
                        var pelnaNazwa = (DynamicPropertyHelper.GetString(p, "NazwaPelna") ?? "").ToLowerInvariant();
                        return symbol.Contains(queryLower) || nazwa.Contains(queryLower) ||
                               nip.Contains(queryLower) || pelnaNazwa.Contains(queryLower);
                    })
                    .Take(limit)
                    .Select(p => new
                    {
                        id = DynamicPropertyHelper.GetId(p),
                        symbol = DynamicPropertyHelper.GetString(p, "Symbol"),
                        shortName = DynamicPropertyHelper.GetString(p, "NazwaSkrocona"),
                        nip = DynamicPropertyHelper.GetString(p, "NIP"),
                        email = DynamicPropertyHelper.GetString(p, "Email"),
                        phone = DynamicPropertyHelper.GetString(p, "Telefon"),
                        city = DynamicPropertyHelper.GetString(p, "AdresPodstawowy", "Miasto") ??
                               DynamicPropertyHelper.GetNestedString(p, "AdresPodstawowy", "Szczegoly", "Miejscowosc"),
                    })
                    .ToList();

                return McpToolHelper.Success(results, $"Found {results.Count} customers matching '{query}'");
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "MCP SearchCustomers error");
            return McpToolHelper.Error("Search failed", ex.Message);
        }
    }

    [McpServerTool, Description("Get full details of a customer by ID or NIP. The NIP is compared without separators and without a PL prefix, as the REST endpoints compare it. Returns all customer data including addresses, contacts, and financial info.")]
    public async Task<string> GetCustomerDetails(
        [Description("Customer ID in the system")] int? customerId = null,
        [Description("Customer NIP (tax number); 526-123-45-67, PL5261234567 and 5261234567 are the same NIP")] string? nip = null)
    {
        if (customerId == null && string.IsNullOrWhiteSpace(nip))
            return McpToolHelper.Error("Provide either customerId or nip");

        try
        {
            return await sferaService.ExecuteWithLockAsync(() =>
            {
                var manager = sferaService.GetManager("Podmioty");
                if (manager == null) return McpToolHelper.Error("Podmioty manager unavailable");

                dynamic? podmiot = null;
                if (customerId.HasValue)
                {
                    podmiot = DynamicPropertyHelper.FindById((object)manager, customerId.Value);
                }
                else if (!string.IsNullOrWhiteSpace(nip))
                {
                    // Normalised on both sides; several cards with the NIP: the active one, else refused with their ids.
                    var lookupErrors = new List<string>();
                    podmiot = CustomerReader.ContractorByNip(sferaService.GetSfera(), nip, "nip", "customerId", lookupErrors);
                    if (podmiot == null) return McpToolHelper.Error("Customer not found", string.Join("; ", lookupErrors));
                }

                if (podmiot == null)
                    return McpToolHelper.Error("Customer not found");

                var adres = DynamicPropertyHelper.GetProperty(podmiot, "AdresPodstawowy");
                var szczegoly = adres != null ? DynamicPropertyHelper.GetProperty(adres, "Szczegoly") : null;

                var dto = new
                {
                    id = DynamicPropertyHelper.GetId(podmiot),
                    symbol = DynamicPropertyHelper.GetString(podmiot, "Symbol"),
                    shortName = DynamicPropertyHelper.GetString(podmiot, "NazwaSkrocona"),
                    fullName = DynamicPropertyHelper.GetString(podmiot, "NazwaPelna"),
                    nip = DynamicPropertyHelper.GetString(podmiot, "NIP"),
                    regon = DynamicPropertyHelper.GetString(podmiot, "REGON"),
                    email = DynamicPropertyHelper.GetString(podmiot, "Email"),
                    phone = DynamicPropertyHelper.GetString(podmiot, "Telefon"),
                    isSupplier = DynamicPropertyHelper.GetBool(podmiot, "JestDostawca"),
                    isCustomer = DynamicPropertyHelper.GetBool(podmiot, "JestOdbiorca"),
                    address = szczegoly != null ? new
                    {
                        city = DynamicPropertyHelper.GetString(szczegoly, "Miejscowosc"),
                        street = DynamicPropertyHelper.GetString(szczegoly, "Ulica"),
                        houseNumber = DynamicPropertyHelper.GetString(szczegoly, "NumerDomu"),
                        postalCode = DynamicPropertyHelper.GetString(szczegoly, "KodPocztowy"),
                        country = DynamicPropertyHelper.GetString(szczegoly, "Kraj"),
                    } : null,
                    paymentDeadlineDays = DynamicPropertyHelper.GetNullableInt(podmiot, "TerminPlatnosciSprzedaz"),
                    creditLimit = DynamicPropertyHelper.GetNullableDecimal(podmiot, "LimitKredytuKupieckiego"),
                };

                return McpToolHelper.Success(dto);
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "MCP GetCustomerDetails error");
            return McpToolHelper.Error("Failed to get customer details", ex.Message);
        }
    }

    [McpServerTool, Description("Create a new customer (kontrahent) in Nexo, with the rules of POST /api/customers: the NIP is normalised and checked, a NIP or symbol another card has is refused with that card's id, nothing is saved on any error. Returns the created customer's details.")]
    public async Task<string> CreateCustomer(
        [Description("Short name (NazwaSkrocona) - required")] string shortName,
        [Description("NIP (tax identification number); separators and a PL prefix are removed")] string? nip = null,
        [Description("Customer type: Firma (default) or Osoba")] string? type = null,
        [Description("Email address")] string? email = null,
        [Description("Phone number")] string? phone = null,
        [Description("City (with postalCode when an address is sent)")] string? city = null,
        [Description("Street with house number")] string? street = null,
        [Description("Postal code (with city when an address is sent)")] string? postalCode = null,
        [Description("First name - required for type Osoba")] string? firstName = null,
        [Description("Last name - required for type Osoba")] string? lastName = null)
    {
        CustomerType customerType;
        if (string.IsNullOrWhiteSpace(type) || type.Trim().Equals("Firma", StringComparison.OrdinalIgnoreCase))
            customerType = CustomerType.Company;
        else if (type.Trim().Equals("Osoba", StringComparison.OrdinalIgnoreCase))
            customerType = CustomerType.Person;
        else
            return McpToolHelper.Error("Invalid customer; nothing was saved", $"type: Firma or Osoba, not '{type}'.");

        var request = new CreateCustomerRequest
        {
            ShortName = shortName,
            Type = customerType,
            NIP = Given(nip),
            Email = Given(email),
            Phone = Given(phone),
            FirstName = Given(firstName),
            LastName = Given(lastName),
        };
        if (Given(city) != null || Given(street) != null || Given(postalCode) != null)
        {
            request.Address = new CreateAddressRequest
            {
                City = city ?? string.Empty,
                Street = Given(street),
                PostalCode = postalCode ?? string.Empty,
            };
        }

        var errors = CustomerCreator.Validate(request);
        if (errors.Count > 0) return McpToolHelper.Error("Invalid customer; nothing was saved", string.Join("; ", errors));

        try
        {
            return await sferaService.ExecuteWithLockAsync(() =>
            {
                var sfera = sferaService.GetSfera();
                var outcome = CustomerCreator.Create(sfera, request);
                if (outcome.ExistingCustomerId is { } existing)
                {
                    return McpToolHelper.Error($"Customer {existing} already has this symbol or NIP; nothing was saved",
                        string.Join("; ", outcome.Errors));
                }

                if (outcome.CustomerId is not { } id)
                {
                    return McpToolHelper.Error("Failed to create customer; nothing was saved", string.Join("; ", outcome.Errors));
                }

                return McpToolHelper.Success(Created(sfera, id), "Customer created successfully");
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "MCP CreateCustomer error");
            return McpToolHelper.Error("Failed to create customer", ex.Message);
        }
    }

    /// <summary>The saved card, read in SQL.</summary>
    private static object Created(Uchwyt sfera, int id) =>
        sfera.Podmioty().Dane.Wszystkie()
            .Where(p => p.Id == id)
            .Select(p => new { id = p.Id, symbol = p.Sygnatura.PelnaSygnatura, shortName = p.NazwaSkrocona, nip = p.NIP })
            .FirstOrDefault() ?? (object)new { id };

    /// <summary>An optional MCP parameter: a blank value counts as not sent, as before.</summary>
    private static string? Given(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
