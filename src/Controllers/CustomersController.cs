using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NexoSferaApi.Filters;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using NexoSferaApi.Models.Responses;
using NexoSferaApi.Services;
using NexoSferaApi.Helpers;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using System.Diagnostics;

namespace NexoSferaApi.Controllers;

/// <summary>
/// Customers (Kontrahenci) management endpoints
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize]
[Tags("Customers")]
public class CustomersController : ControllerBase
{
    private readonly ISferaService _sferaService;
    private readonly ILogger<CustomersController> _logger;

    public CustomersController(ISferaService sferaService, ILogger<CustomersController> logger)
    {
        _sferaService = sferaService;
        _logger = logger;
    }

    /// <summary>
    /// Diagnostic endpoint to inspect Sfera Uchwyt available members
    /// </summary>
    [HttpGet("debug/sfera-info")]
    [DevelopmentOnly]
    public async Task<ActionResult<object>> GetSferaInfo()
    {
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                object sferaObj = _sferaService.GetSfera();
                Type type = sferaObj.GetType();

                var methodNames = new List<string>();
                foreach (var m in type.GetMethods())
                {
                    if (!methodNames.Contains(m.Name))
                        methodNames.Add(m.Name);
                }
                methodNames.Sort();

                var propertyNames = new List<string>();
                foreach (var p in type.GetProperties())
                {
                    if (!propertyNames.Contains(p.Name))
                        propertyNames.Add(p.Name);
                }
                propertyNames.Sort();

                return (object)new
                {
                    TypeName = type.FullName,
                    Methods = methodNames,
                    Properties = propertyNames
                };
            });

            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError("Customer diagnostic endpoint failed with exception type {ExceptionType}", ex.GetType().Name);
            return StatusCode(500, new { Error = "Diagnostic operation failed." });
        }
    }

    /// <summary>
    /// Test accessing Podmioty (customers) manager
    /// </summary>
    [HttpGet("debug/test-podmioty")]
    [DevelopmentOnly]
    public async Task<ActionResult<object>> TestPodmioty()
    {
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                dynamic sfera = _sferaService.GetSfera();
                var results = new Dictionary<string, object>();

                // Find Podmioty type from loaded assemblies
                Type? podmiotyType = null;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try
                    {
                        if (asm.FullName != null && asm.FullName.Contains("InsERT.Moria.Klienci"))
                        {
                            podmiotyType = asm.GetType("InsERT.Moria.Klienci.Podmioty");
                            if (podmiotyType != null) break;
                        }
                    }
                    catch { }
                }

                if (podmiotyType == null)
                {
                    return (object)new { Error = "Podmioty type not found in loaded assemblies" };
                }

                results["PodmiotyTypeFound"] = podmiotyType.FullName ?? "unknown";

                // Check PodajObiektTypu method signatures
                object sferaObj = _sferaService.GetSfera();
                Type sferaType = sferaObj.GetType();
                var podajMethods = new List<object>();
                foreach (var m in sferaType.GetMethods())
                {
                    if (m.Name == "PodajObiektTypu")
                    {
                        var paramList = new List<string>();
                        foreach (var p in m.GetParameters())
                        {
                            paramList.Add($"{p.ParameterType.Name} {p.Name}");
                        }
                        var paramInfo = string.Join(", ", paramList);
                        podajMethods.Add(new {
                            Signature = $"{m.Name}({paramInfo}) -> {m.ReturnType.Name}",
                            IsGeneric = m.IsGenericMethod,
                            GenericArgCount = m.IsGenericMethod ? m.GetGenericArguments().Length : 0,
                            ParamCount = m.GetParameters().Length
                        });
                    }
                }
                results["PodajObiektTypuSignatures"] = podajMethods;

                // Try to get Podmioty manager using generic method
                dynamic? podmioty = null;
                try
                {
                    // First try: find generic method with 0 parameters
                    System.Reflection.MethodInfo? genericMethod = null;
                    foreach (var m in sferaType.GetMethods())
                    {
                        if (m.Name == "PodajObiektTypu" && m.IsGenericMethod && m.GetParameters().Length == 0)
                        {
                            genericMethod = m;
                            break;
                        }
                    }

                    if (genericMethod != null)
                    {
                        var concreteMethod = genericMethod.MakeGenericMethod(podmiotyType);
                        podmioty = concreteMethod.Invoke(sferaObj, null);
                        results["MethodUsed"] = "Generic<T>() with 0 params";
                    }
                    else
                    {
                        // Second try: find method that takes Type parameter
                        System.Reflection.MethodInfo? typeParamMethod = null;
                        foreach (var m in sferaType.GetMethods())
                        {
                            if (m.Name == "PodajObiektTypu" && !m.IsGenericMethod && m.GetParameters().Length == 1)
                            {
                                var paramType = m.GetParameters()[0].ParameterType;
                                if (paramType == typeof(Type) || paramType.Name == "Type")
                                {
                                    typeParamMethod = m;
                                    break;
                                }
                            }
                        }

                        if (typeParamMethod != null)
                        {
                            podmioty = typeParamMethod.Invoke(sferaObj, new object[] { podmiotyType });
                            results["MethodUsed"] = "PodajObiektTypu(Type)";
                        }
                        else
                        {
                            results["MethodUsed"] = "No suitable method found";
                        }
                    }

                    if (podmioty != null)
                    {
                        Type mgrType = podmioty.GetType();
                        var mgrMethods = new List<string>();
                        foreach (var m in mgrType.GetMethods())
                        {
                            if (!mgrMethods.Contains(m.Name))
                                mgrMethods.Add(m.Name);
                        }
                        mgrMethods.Sort();

                        var mgrProps = new List<string>();
                        foreach (var p in mgrType.GetProperties())
                        {
                            if (!mgrProps.Contains(p.Name))
                                mgrProps.Add(p.Name);
                        }
                        mgrProps.Sort();

                        results["PodmiotyManager"] = new {
                            Found = true,
                            Type = mgrType.FullName,
                            Methods = mgrMethods,
                            Properties = mgrProps
                        };

                        // Try to access Dane property (common pattern)
                        try
                        {
                            var dane = podmioty.Dane;
                            if (dane != null)
                            {
                                Type daneType = dane.GetType();
                                var daneMethods = new List<string>();
                                foreach (var m in daneType.GetMethods())
                                {
                                    if (!daneMethods.Contains(m.Name))
                                        daneMethods.Add(m.Name);
                                }
                                daneMethods.Sort();

                                results["PodmiotyDane"] = new {
                                    Found = true,
                                    Type = daneType.FullName,
                                    Methods = daneMethods
                                };
                            }
                        }
                        catch (Exception ex)
                        {
                            results["PodmiotyDane"] = new { Found = false, Error = "Diagnostic operation failed." };
                        }
                    }
                    else
                    {
                        results["PodmiotyManager"] = new { Found = false, Error = "podmioty object is null" };
                    }
                }
                catch (Exception ex)
                {
                    results["PodmiotyManager"] = new { Found = false, Error = "Diagnostic operation failed." };
                }

                return (object)results;
            });

            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError("Customer diagnostic endpoint failed with exception type {ExceptionType}", ex.GetType().Name);
            return StatusCode(500, new { Error = "Diagnostic operation failed." });
        }
    }

    /// <summary>
    /// Explore Szczegoly (detailed address) properties
    /// </summary>
    [HttpGet("debug/address-details/{id}")]
    [DevelopmentOnly]
    public async Task<ActionResult<object>> GetAddressSzczegoly(int id)
    {
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var podmioty = _sferaService.GetManager("Podmioty");
                if (podmioty == null)
                {
                    return (Status: 500, Data: (object)new { Error = "Failed to get Podmioty manager" });
                }

                dynamic? podmiot = DynamicPropertyHelper.FindById(podmioty, id);

                if (podmiot == null)
                {
                    return (Status: 404, Data: (object)new { Error = $"Customer {id} not found" });
                }

                var adresPodmiotu = DynamicPropertyHelper.GetProperty(podmiot, "AdresPodstawowy");
                if (adresPodmiotu == null)
                {
                    return (Status: 200, Data: (object)new { CustomerId = id, AdresPodstawowy = "null" });
                }

                var szczegoly = DynamicPropertyHelper.GetProperty(adresPodmiotu, "Szczegoly");
                if (szczegoly == null)
                {
                    return (Status: 200, Data: (object)new {
                        CustomerId = id,
                        Szczegoly = "null",
                        Linia1 = DynamicPropertyHelper.GetString(adresPodmiotu, "Linia1"),
                        Linia2 = DynamicPropertyHelper.GetString(adresPodmiotu, "Linia2"),
                        LiniaCalosc = DynamicPropertyHelper.GetString(adresPodmiotu, "LiniaCalosc")
                    });
                }

                Type szczegolyType = szczegoly.GetType();
                var props = new Dictionary<string, string>();
                foreach (var prop in szczegolyType.GetProperties())
                {
                    try
                    {
                        var value = prop.GetValue(szczegoly);
                        props[prop.Name] = value?.ToString() ?? "null";
                    }
                    catch (Exception ex)
                    {
                        props[prop.Name] = "Diagnostic operation failed.";
                    }
                }

                return (Status: 200, Data: (object)new
                {
                    CustomerId = id,
                    SzczegolyType = szczegolyType.FullName,
                    Properties = props.OrderBy(x => x.Key).ToDictionary(x => x.Key, x => x.Value)
                });
            });

            return result.Status switch
            {
                404 => NotFound(result.Data),
                500 => StatusCode(500, result.Data),
                _ => Ok(result.Data)
            };
        }
        catch (Exception ex)
        {
            _logger.LogError("Customer diagnostic endpoint failed with exception type {ExceptionType}", ex.GetType().Name);
            return StatusCode(500, new { Error = "Diagnostic operation failed." });
        }
    }

    /// <summary>
    /// Explore AdresPodstawowy properties for a customer
    /// </summary>
    [HttpGet("debug/address/{id}")]
    [DevelopmentOnly]
    public async Task<ActionResult<object>> GetAddressDetails(int id)
    {
        try
        {
            var lockResult = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var podmioty = _sferaService.GetManager("Podmioty");
                if (podmioty == null)
                {
                    return (Status: 500, Data: (object)new { Error = "Failed to get Podmioty manager" });
                }

                dynamic? podmiot = DynamicPropertyHelper.FindById(podmioty, id);

                if (podmiot == null)
                {
                    return (Status: 404, Data: (object)new { Error = $"Customer {id} not found" });
                }

                var result = new Dictionary<string, object>();
                result["CustomerId"] = id;
                result["CustomerName"] = DynamicPropertyHelper.GetString(podmiot, "NazwaSkrocona") ?? "";

                // Check AdresPodstawowy
                var adresPodstawowy = DynamicPropertyHelper.GetProperty(podmiot, "AdresPodstawowy");
                if (adresPodstawowy != null)
                {
                    Type adresType = adresPodstawowy.GetType();
                    var adresProps = new Dictionary<string, string>();
                    foreach (var prop in adresType.GetProperties())
                    {
                        try
                        {
                            var value = prop.GetValue(adresPodstawowy);
                            adresProps[prop.Name] = value?.ToString() ?? "null";
                        }
                        catch (Exception ex)
                        {
                            adresProps[prop.Name] = "Diagnostic operation failed.";
                        }
                    }
                    result["AdresPodstawowy"] = new
                    {
                        Type = adresType.FullName,
                        Properties = adresProps.OrderBy(x => x.Key).ToDictionary(x => x.Key, x => x.Value)
                    };
                }
                else
                {
                    result["AdresPodstawowy"] = "null";
                }

                // Check Adresy collection
                var adresy = DynamicPropertyHelper.GetCollection((object)podmiot, "Adresy");
                var adresyList = new List<object>();
                foreach (var adr in adresy)
                {
                    Type adrType = adr.GetType();
                    var adrProps = new Dictionary<string, string>();
                    foreach (var prop in adrType.GetProperties())
                    {
                        try
                        {
                            var value = prop.GetValue(adr);
                            if (value != null && !prop.PropertyType.IsPrimitive && prop.PropertyType != typeof(string))
                            {
                                adrProps[prop.Name] = $"[{value.GetType().Name}]";
                            }
                            else
                            {
                                adrProps[prop.Name] = value?.ToString() ?? "null";
                            }
                        }
                        catch
                        {
                            adrProps[prop.Name] = "Error reading";
                        }
                    }
                    adresyList.Add(new
                    {
                        Type = adrType.FullName,
                        Properties = adrProps.OrderBy(x => x.Key).ToDictionary(x => x.Key, x => x.Value)
                    });
                }
                result["Adresy"] = adresyList;
                result["AdresyCount"] = adresyList.Count;

                return (Status: 200, Data: (object)result);
            });

            return lockResult.Status switch
            {
                404 => NotFound(lockResult.Data),
                500 => StatusCode(500, lockResult.Data),
                _ => Ok(lockResult.Data)
            };
        }
        catch (Exception ex)
        {
            _logger.LogError("Customer diagnostic endpoint failed with exception type {ExceptionType}", ex.GetType().Name);
            return StatusCode(500, new { Error = "Diagnostic operation failed." });
        }
    }

    /// <summary>
    /// Test loading customer with Znajdz (gets full entity with relations)
    /// </summary>
    [HttpGet("debug/znajdz/{id}")]
    [DevelopmentOnly]
    public async Task<ActionResult<object>> TestZnajdz(int id)
    {
        try
        {
            var lockResult = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var podmioty = _sferaService.GetManager("Podmioty");
                if (podmioty == null)
                {
                    return (Status: 500, Data: (object)new { Error = "Failed to get Podmioty manager" });
                }

                // First find the entity
                dynamic? podmiotDane = DynamicPropertyHelper.FindById(podmioty, id);

                if (podmiotDane == null)
                {
                    return (Status: 404, Data: (object)new { Error = $"Customer {id} not found" });
                }

                // Use Znajdz to get full business object
                using (var podmiotBO = podmioty.Znajdz(podmiotDane))
                {
                    if (podmiotBO == null)
                    {
                        return (Status: 404, Data: (object)new { Error = $"Znajdz returned null for customer {id}" });
                    }

                    var result = new Dictionary<string, object>();

                    // Get Dane property
                    dynamic dane = podmiotBO.Dane;
                    Type daneType = dane.GetType();

                    result["BusinessObjectType"] = podmiotBO.GetType().FullName ?? "unknown";
                    result["DaneType"] = daneType.FullName ?? "unknown";

                    // List all properties on Dane
                    var daneProps = new Dictionary<string, object>();
                    foreach (var prop in daneType.GetProperties())
                    {
                        try
                        {
                            var value = prop.GetValue(dane);
                            if (value == null)
                            {
                                daneProps[prop.Name] = "null";
                            }
                            else if (prop.PropertyType.IsPrimitive || prop.PropertyType == typeof(string) || prop.PropertyType == typeof(DateTime) || prop.PropertyType == typeof(decimal))
                            {
                                daneProps[prop.Name] = value.ToString() ?? "null";
                            }
                            else
                            {
                                daneProps[prop.Name] = $"[{value.GetType().Name}]";
                            }
                        }
                        catch (Exception ex)
                        {
                            daneProps[prop.Name] = "Diagnostic operation failed.";
                        }
                    }
                    result["DaneProperties"] = daneProps.OrderBy(x => x.Key).ToDictionary(x => x.Key, x => x.Value);

                    // Try to get address
                    try
                    {
                        var adresGlowny = DynamicPropertyHelper.GetProperty(dane, "AdresGlowny");
                        if (adresGlowny != null)
                        {
                            result["AdresGlowny"] = new
                            {
                                Ulica = DynamicPropertyHelper.GetString(adresGlowny, "Ulica"),
                                NumerDomu = DynamicPropertyHelper.GetString(adresGlowny, "NumerDomu"),
                                Miejscowosc = DynamicPropertyHelper.GetString(adresGlowny, "Miejscowosc"),
                                KodPocztowy = DynamicPropertyHelper.GetString(adresGlowny, "KodPocztowy")
                            };
                        }
                        else
                        {
                            result["AdresGlowny"] = "null";
                        }
                    }
                    catch (Exception ex)
                    {
                        result["AdresGlowny"] = "Diagnostic operation failed.";
                    }

                    // Try Adresy collection on business object
                    try
                    {
                        var adresy = DynamicPropertyHelper.GetProperty(podmiotBO, "Adresy");
                        if (adresy != null)
                        {
                            var adresyList = new List<object>();
                            foreach (var adr in (dynamic)adresy)
                            {
                                adresyList.Add(new
                                {
                                    Id = DynamicPropertyHelper.GetId(adr),
                                    Ulica = DynamicPropertyHelper.GetString(adr, "Ulica"),
                                    Miejscowosc = DynamicPropertyHelper.GetString(adr, "Miejscowosc")
                                });
                            }
                            result["AdresyFromBO"] = adresyList;
                        }
                        else
                        {
                            result["AdresyFromBO"] = "null";
                        }
                    }
                    catch (Exception ex)
                    {
                        result["AdresyFromBO"] = "Diagnostic operation failed.";
                    }

                    // Try Kontakty
                    try
                    {
                        var kontakty = DynamicPropertyHelper.GetProperty(podmiotBO, "Kontakty");
                        if (kontakty != null)
                        {
                            result["KontaktyType"] = kontakty.GetType().FullName;
                        }
                        else
                        {
                            result["Kontakty"] = "null";
                        }
                    }
                    catch (Exception ex)
                    {
                        result["Kontakty"] = "Diagnostic operation failed.";
                    }

                    return (Status: 200, Data: (object)result);
                }
            });

            return lockResult.Status switch
            {
                404 => NotFound(lockResult.Data),
                500 => StatusCode(500, lockResult.Data),
                _ => Ok(lockResult.Data)
            };
        }
        catch (Exception ex)
        {
            _logger.LogError("Customer diagnostic endpoint failed with exception type {ExceptionType}", ex.GetType().Name);
            return StatusCode(500, new { Error = "Diagnostic operation failed." });
        }
    }

    /// <summary>
    /// Explore properties of a single Podmiot entity
    /// </summary>
    [HttpGet("debug/podmiot-properties/{id}")]
    [DevelopmentOnly]
    public async Task<ActionResult<object>> GetPodmiotProperties(int id)
    {
        try
        {
            var lockResult = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var podmioty = _sferaService.GetManager("Podmioty");
                if (podmioty == null)
                {
                    return (Status: 500, Data: (object)new { Error = "Failed to get Podmioty manager" });
                }

                dynamic? podmiot = DynamicPropertyHelper.FindById(podmioty, id);

                if (podmiot == null)
                {
                    return (Status: 404, Data: (object)new { Error = $"Customer {id} not found" });
                }

                Type podmiotType = podmiot.GetType();
                var properties = new Dictionary<string, object>();

                foreach (var prop in podmiotType.GetProperties())
                {
                    try
                    {
                        var value = prop.GetValue(podmiot);
                        var valueType = value?.GetType().Name ?? "null";

                        // For collections, get count
                        if (value != null && value.GetType().Name.Contains("Collection"))
                        {
                            try
                            {
                                int count = 0;
                                foreach (var _ in (dynamic)value) count++;
                                properties[prop.Name] = new { Type = valueType, Count = count };
                            }
                            catch
                            {
                                properties[prop.Name] = new { Type = valueType, Value = "Collection (error reading)" };
                            }
                        }
                        else if (value != null && !prop.PropertyType.IsPrimitive && prop.PropertyType != typeof(string) && prop.PropertyType != typeof(DateTime) && prop.PropertyType != typeof(decimal))
                        {
                            properties[prop.Name] = new { Type = valueType, Value = "Complex object" };
                        }
                        else
                        {
                            properties[prop.Name] = new { Type = valueType, Value = value?.ToString() ?? "null" };
                        }
                    }
                    catch (Exception ex)
                    {
                        properties[prop.Name] = new { Error = "Diagnostic operation failed." };
                    }
                }

                return (Status: 200, Data: (object)new
                {
                    Id = id,
                    EntityType = podmiotType.FullName,
                    PropertyCount = properties.Count,
                    Properties = properties.OrderBy(x => x.Key).ToDictionary(x => x.Key, x => x.Value)
                });
            });

            return lockResult.Status switch
            {
                404 => NotFound(lockResult.Data),
                500 => StatusCode(500, lockResult.Data),
                _ => Ok(lockResult.Data)
            };
        }
        catch (Exception ex)
        {
            _logger.LogError("Customer diagnostic endpoint failed with exception type {ExceptionType}", ex.GetType().Name);
            return StatusCode(500, new { Error = "Diagnostic operation failed." });
        }
    }

    /// <summary>
    /// Test GetManager method directly
    /// </summary>
    [HttpGet("debug/test-getmanager")]
    [DevelopmentOnly]
    public async Task<ActionResult<object>> TestGetManager()
    {
        try
        {
            var results = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var data = new Dictionary<string, object>();

                // Test each manager
                var managersToTest = new[] { "Podmioty", "Asortymenty", "Dokumenty", "Magazyny" };

                foreach (var managerName in managersToTest)
                {
                    try
                    {
                        var manager = _sferaService.GetManager(managerName);
                        if (manager != null)
                        {
                            Type mgrType = manager.GetType();
                            data[managerName] = new
                            {
                                Success = true,
                                Type = mgrType.FullName,
                                HasDane = mgrType.GetProperty("Dane") != null
                            };
                        }
                        else
                        {
                            data[managerName] = new { Success = false, Error = "Returned null" };
                        }
                    }
                    catch (Exception ex)
                    {
                        data[managerName] = new { Success = false, Error = "Diagnostic operation failed." };
                    }
                }

                return (object)data;
            });

            return Ok(results);
        }
        catch (Exception ex)
        {
            _logger.LogError("Customer diagnostic endpoint failed with exception type {ExceptionType}", ex.GetType().Name);
            return StatusCode(500, new { Error = "Diagnostic operation failed." });
        }
    }

    /// <summary>
    /// Debug endpoint to explore all properties of a customer entity
    /// </summary>
    [HttpGet("debug/properties/{id}")]
    [DevelopmentOnly]
    public async Task<ActionResult<object>> GetCustomerProperties(int id)
    {
        try
        {
            var lockResult = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var podmioty = _sferaService.GetManager("Podmioty");
                if (podmioty == null)
                {
                    return (Status: 500, Data: (object)new { Error = "Failed to get Podmioty manager" });
                }

                dynamic? podmiot = DynamicPropertyHelper.FindById(podmioty, id);

                if (podmiot == null)
                {
                    return (Status: 404, Data: (object)new { Error = $"Customer {id} not found" });
                }

                Type podmiotType = podmiot.GetType();
                var properties = new SortedDictionary<string, object?>();

                foreach (var prop in podmiotType.GetProperties())
                {
                    try
                    {
                        var value = prop.GetValue(podmiot);
                        if (value == null)
                        {
                            properties[prop.Name] = null;
                        }
                        else if (prop.PropertyType.IsPrimitive || prop.PropertyType == typeof(string) ||
                                 prop.PropertyType == typeof(DateTime) || prop.PropertyType == typeof(decimal) ||
                                 Nullable.GetUnderlyingType(prop.PropertyType) != null)
                        {
                            properties[prop.Name] = value;
                        }
                        else if (value.GetType().Name.Contains("Collection"))
                        {
                            int count = 0;
                            try { foreach (var _ in (dynamic)value) count++; } catch { }
                            properties[prop.Name] = $"[Collection: {count} items]";
                        }
                        else
                        {
                            properties[prop.Name] = $"[{value.GetType().Name}]";
                        }
                    }
                    catch (Exception ex)
                    {
                        properties[prop.Name] = "Diagnostic operation failed.";
                    }
                }

                return (Status: 200, Data: (object)new
                {
                    Id = id,
                    EntityType = podmiotType.FullName,
                    PropertyCount = properties.Count,
                    Properties = properties
                });
            });

            return lockResult.Status switch
            {
                404 => NotFound(lockResult.Data),
                500 => StatusCode(500, lockResult.Data),
                _ => Ok(lockResult.Data)
            };
        }
        catch (Exception ex)
        {
            _logger.LogError("Customer diagnostic endpoint failed with exception type {ExceptionType}", ex.GetType().Name);
            return StatusCode(500, new { Error = "Diagnostic operation failed." });
        }
    }

    /// <summary>
    /// Get all customers with optional filtering
    /// </summary>
    /// <remarks>
    /// full=false (default): light items (id, name, taxId, phone, isActive, contractorType), unchanged.
    ///
    /// full=true: the full contractor card per item (CustomerFullListItemDto = CustomerDto + name): symbol, shortName,
    /// fullName, email/emails, phone, website, nip/taxId, regon, address, deliveryAddress, credit limits, payment terms,
    /// bank account, consents, documentBlock/messageText, ... Filters, sorting (by id) and paging run in SQL; pageSize
    /// must be 1..200 (each card costs several lazy loads on the single SDK thread).
    /// </remarks>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResponse<CustomerFullListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResponse<CustomerListItemDto>>> GetCustomers([FromQuery] CustomerQueryRequest query)
    {
        if (query.Full)
        {
            return await GetCustomersFullAsync(query);
        }

        try
        {
            var response = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var podmioty = _sferaService.GetManager("Podmioty");
                if (podmioty == null)
                {
                    return (PagedResponse<CustomerListItemDto>?)null;
                }

                var allPodmioty = new List<object>();
                foreach (var p in DynamicPropertyHelper.SafeGetAll((object)podmioty))
                {
                    allPodmioty.Add(p);
                }

                // Apply filters using foreach to avoid LINQ issues with dynamic types
                var filteredList = new List<object>();

                foreach (var p in allPodmioty)
                {
                    // Filter by active status
                    if (query.ActiveOnly)
                    {
                        var isActive = DynamicPropertyHelper.GetNullableBool(p, "Aktywny") ?? true;
                        if (!isActive) continue;
                    }

                    // Filter by contractors only
                    if (query.ContractorsOnly)
                    {
                        var isContractor = DynamicPropertyHelper.GetNullableBool(p, "Kontrahent") ?? false;
                        if (!isContractor) continue;
                    }

                    // Search filter
                    if (!string.IsNullOrEmpty(query.Search))
                    {
                        var nazwaSkrocona = (DynamicPropertyHelper.GetString(p, "NazwaSkrocona") ?? "").ToLower();
                        var nip = (DynamicPropertyHelper.GetString(p, "NIP") ?? "").ToLower();
                        var symbol = (DynamicPropertyHelper.GetString(p, "Symbol") ?? "").ToLower();
                        var searchLower = query.Search.ToLower();

                        if (!nazwaSkrocona.Contains(searchLower) &&
                            !nip.Contains(searchLower) &&
                            !symbol.Contains(searchLower))
                        {
                            continue;
                        }
                    }

                    // Type filter
                    if (query.Type.HasValue)
                    {
                        var podType = DynamicPropertyHelper.GetNullableInt(p, "Typ");
                        // Podmiot.Typ holds TypObiektu: Firma = 2, Osoba = 1 (comparing with 0 never matched a company).
                        var expectedType = query.Type.Value == CustomerType.Company ? 2 : 1;
                        if (podType != expectedType) continue;
                    }

                    // Contractor type filter
                    if (query.ContractorType.HasValue)
                    {
                        var rodzaj = DynamicPropertyHelper.GetNullableInt(p, "RodzajKontrahenta") ?? 0;
                        if (rodzaj != (int)query.ContractorType.Value) continue;
                    }

                    // Document block filter
                    if (query.HasDocumentBlock.HasValue)
                    {
                        var hasBlock = DynamicPropertyHelper.GetNullableBool(p, "BlokadaWystawianiaDokumentow") ?? false;
                        if (hasBlock != query.HasDocumentBlock.Value) continue;
                    }

                    // EU taxpayer filter
                    if (query.IsEuTaxpayer.HasValue)
                    {
                        var isEu = DynamicPropertyHelper.GetNullableBool(p, "PodatnikUE") ?? false;
                        if (isEu != query.IsEuTaxpayer.Value) continue;
                    }

                    filteredList.Add(p);
                }

                var totalCount = filteredList.Count;
                var pagedPodmioty = filteredList
                    .Skip((query.Page - 1) * query.PageSize)
                    .Take(query.PageSize)
                    .ToList();

                var items = new List<CustomerListItemDto>();
                foreach (var p in pagedPodmioty)
                {
                    items.Add(MapToListItemDto(p));
                }

                return new PagedResponse<CustomerListItemDto>
                {
                    Data = items,
                    Page = query.Page,
                    PageSize = query.PageSize,
                    TotalCount = totalCount
                };
            });

            if (response == null)
            {
                return StatusCode(500, ApiResponse<object>.Error("Failed to get Podmioty manager"));
            }

            return Ok(response);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting customers");
            return StatusCode(500, ApiResponse<object>.Error("Error retrieving customers", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// GET /api/customers?full=true: filters, count, order and page in SQL, then the full card of the page rows only.
    /// </summary>
    private async Task<ActionResult> GetCustomersFullAsync(CustomerQueryRequest query)
    {
        if (query.Page < 1)
        {
            return BadRequest(ApiResponse<object>.Error("page must be >= 1"));
        }

        if (query.PageSize < 1 || query.PageSize > CustomerReader.MaxFullPageSize)
        {
            return BadRequest(ApiResponse<object>.Error($"pageSize must be between 1 and {CustomerReader.MaxFullPageSize} when full=true"));
        }

        try
        {
            var stopwatch = Stopwatch.StartNew();
            var response = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var sfera = _sferaService.GetSfera();
                var filtered = CustomerReader.Query(sfera, query);
                var totalCount = filtered.Count();
                var pageRows = filtered
                    .OrderBy(p => p.Id)
                    .Skip((query.Page - 1) * query.PageSize)
                    .Take(query.PageSize)
                    .ToList();

                // object: a card that cannot be mapped is returned in the light shape, without the full-card keys, so a
                // client keeps its stored e-mail, REGON, KRS... instead of reading them as cleared (null).
                var items = new List<object>(pageRows.Count);
                foreach (var podmiot in pageRows)
                {
                    try
                    {
                        var item = MapToDtoAs<CustomerFullListItemDto>(podmiot);
                        item.Name = item.ShortName;
                        items.Add(item);
                    }
                    catch (Exception ex)
                    {
                        // Never drop a contractor from a sync page: fall back to the light fields.
                        _logger.LogWarning(ex, "Full card of customer {Id} could not be mapped; returning the light fields", podmiot.Id);
                        items.Add(new CustomerListItemDto
                        {
                            Id = podmiot.Id,
                            Name = podmiot.NazwaSkrocona ?? string.Empty,
                            TaxId = podmiot.NIP,
                            Phone = podmiot.Telefon,
                            IsActive = podmiot.Aktywny,
                            ContractorType = (ContractorType)podmiot.RodzajKontrahenta,
                        });
                    }
                }

                return new PagedResponse<object>
                {
                    Data = items,
                    Page = query.Page,
                    PageSize = query.PageSize,
                    TotalCount = totalCount,
                };
            });

            _logger.LogInformation("GET customers full=true page {Page} size {PageSize}: {Count}/{Total} cards in {ElapsedMs} ms",
                query.Page, query.PageSize, response.Data.Count, response.TotalCount, stopwatch.ElapsedMilliseconds);

            return Ok(response);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting customers (full)");
            return StatusCode(500, ApiResponse<object>.Error("Error retrieving customers", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Get customer by ID
    /// </summary>
    [HttpGet("{id}")]
    public async Task<ActionResult<ApiResponse<CustomerDto>>> GetCustomer(int id)
    {
        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var podmioty = _sferaService.GetManager("Podmioty");
                if (podmioty == null)
                {
                    return (Found: false, ManagerMissing: true, Dto: (CustomerDto?)null);
                }

                dynamic? podmiot = DynamicPropertyHelper.FindById(podmioty, id);

                if (podmiot == null)
                {
                    return (Found: false, ManagerMissing: false, Dto: (CustomerDto?)null);
                }

                return (Found: true, ManagerMissing: false, Dto: (CustomerDto?)MapToDto(podmiot));
            });

            if (result.ManagerMissing)
            {
                return StatusCode(500, ApiResponse<CustomerDto>.Error("Failed to get Podmioty manager"));
            }

            if (!result.Found)
            {
                return NotFound(ApiResponse<CustomerDto>.Error($"Customer with ID {id} not found"));
            }

            return Ok(ApiResponse<CustomerDto>.Ok(result.Dto!));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting customer {Id}", id);
            return StatusCode(500, ApiResponse<CustomerDto>.Error("Error retrieving customer", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Get customer by NIP
    /// </summary>
    /// <remarks>
    /// The requested and the stored NIP are compared by <see cref="CustomerNipRules.Normalize"/> (letters and digits only;
    /// case and a "PL" prefix before ten digits ignored), in one SQL query (<see cref="CustomerReader.NipOwners"/>).
    /// <para>
    /// 200: the only card with the NIP, or, of several, the only active one; <c>message</c> then names the inactive cards
    /// passed over. 409: several cards hold the NIP and not exactly one of them is active; nothing is chosen and
    /// <c>data</c> lists every card (id, symbol, short name, stored NIP, active). 404: no card. 400: a blank NIP.
    /// </para>
    /// </remarks>
    [HttpGet("by-nip/{nip}")]
    [ProducesResponseType(typeof(ApiResponse<CustomerDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<CustomerDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<List<CustomerNipOwnerDto>>), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<CustomerDto>>> GetCustomerByNip(string nip)
    {
        var key = CustomerNipRules.Normalize(nip);
        if (key == null)
        {
            return BadRequest(ApiResponse<CustomerDto>.Error("nip: must not be blank"));
        }

        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var sfera = _sferaService.GetSfera();
                var resolution = CustomerNipRules.Resolve(CustomerReader.NipOwners(sfera, key));

                CustomerDto? dto = null;
                if (resolution.Customer is { } owner)
                {
                    var entity = sfera.Podmioty().Dane.Wszystkie().FirstOrDefault(p => p.Id == owner.Id);
                    if (entity != null) dto = MapToDto(entity);
                }

                return (Resolution: resolution, Dto: dto);
            });

            if (result.Resolution.Ambiguous)
            {
                return Conflict(new ApiResponse<List<CustomerNipOwnerDto>>
                {
                    Success = false,
                    Data = result.Resolution.Owners.ToList(),
                    Message = $"Several customers have NIP {nip.Trim()}; none was chosen (they may be different buyers sharing a NIP)",
                    Errors = new List<string> { CustomerNipRules.AmbiguousMessage("nip", nip, result.Resolution.Owners) },
                });
            }

            if (result.Dto == null)
            {
                return NotFound(ApiResponse<CustomerDto>.Error($"Customer with NIP {nip} not found"));
            }

            return Ok(ApiResponse<CustomerDto>.Ok(result.Dto, CustomerNipRules.IgnoredInactiveMessage(result.Resolution)));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting customer by NIP {Nip}", nip);
            return StatusCode(500, ApiResponse<CustomerDto>.Error("Error retrieving customer", ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Create a new customer
    /// </summary>
    /// <remarks>
    /// Typed (<see cref="CustomerCreator"/>): a company (<c>UtworzFirme</c>) or a person (<c>UtworzOsobe</c>, with
    /// firstName and lastName), symbol (or the next automatic one), NIP, EU VAT number, REGON, primary address, e-mail /
    /// phone / website contacts, notes and contractor groups, saved with one <c>Zapisz()</c>.
    /// <c>allowTradeCredit: true</c> sets <c>Podmiot.ZezwalajNaKredytKupiecki</c> (merchant credit, <see cref="CustomerTradeCreditRules"/>),
    /// checked before the save and read back in SQL after it; <c>false</c> or no field writes nothing, as before.
    /// <para>
    /// 400: invalid fields or a refused save, with one message per problem; nothing is saved. 409: the symbol or NIP
    /// already belongs to a contractor (NIPs compared by <see cref="CustomerNipRules.Normalize"/>, active cards or not; the
    /// card gets the normalised NIP); nothing is saved, <c>data</c> is that contractor (of several: the only active one,
    /// else the lowest id) and <c>errors</c> names every card with the NIP. bankAccount, paymentTermSales,
    /// paymentTermPurchase, tradeCreditLimit, maxCreditPaymentTerm, alwaysUseEuVat (true), vatDeductible (false),
    /// agriculturalProducer, displayMessage, messageText and loyaltyProgramParticipant (true) are written as by
    /// <c>PUT</c> (<see cref="CustomerCardFieldWriter"/>) and read back; sun, contractorType other than Customer, bankName
    /// and documentBlock true (unused in Nexo) are refused with 400. A JSON property the request model does not have (also
    /// inside <c>address</c>) is refused with 400 by name, as on <c>PUT</c>, instead of being dropped. 500 with
    /// <c>data</c>: the card was saved but Nexo did not keep <c>allowTradeCredit</c> or one of those fields.
    /// </para>
    /// <para>
    /// Every answer states <c>saved</c>, also a 400 of the framework's model validation (a value over a length limit, a
    /// JSON value of the wrong type): <c>ApiResponse</c> with <c>saved: false</c> (<see cref="StatesSavedAttribute"/>).
    /// </para>
    /// </remarks>
    [HttpPost]
    [StatesSaved]
    [ProducesResponseType(typeof(ApiResponse<CustomerDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<CustomerDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<CustomerDto>), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<CustomerDto>>> CreateCustomer([FromBody] CreateCustomerRequest request)
    {
        var validationErrors = CustomerCreator.Validate(request);
        if (validationErrors.Count > 0)
        {
            return BadRequest(WithSaved(ApiResponse<CustomerDto>.Error("Invalid customer; nothing was saved", validationErrors), false));
        }

        try
        {
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var sfera = _sferaService.GetSfera();
                var outcome = CustomerCreator.Create(sfera, request);
                var id = outcome.CustomerId ?? outcome.ExistingCustomerId;

                CustomerDto? dto = null;
                if (id.HasValue)
                {
                    try
                    {
                        var entity = sfera.Podmioty().Dane.Wszystkie().FirstOrDefault(p => p.Id == id.Value);
                        if (entity != null) dto = MapToDto(entity);
                    }
                    catch (Exception mapEx)
                    {
                        // The card is saved (or exists); a mapping failure must not turn that into an error the client retries.
                        _logger.LogWarning(mapEx, "Customer {Id} could not be mapped after create", id);
                    }

                    dto ??= new CustomerDto { Id = id.Value, ShortName = request.ShortName.Trim() };
                }

                // Merchant credit as saved, read in SQL: the response says what Nexo keeps, not what was sent.
                var notKept = new List<string>();
                if (outcome.CustomerId is { } savedId && CustomerTradeCreditRules.ValueToCreate(request) is { } requestedCredit)
                {
                    try
                    {
                        var saved = CustomerCreator.SavedTradeCredit(sfera, savedId);
                        if (CustomerTradeCreditRules.NotKeptAfterSave(savedId, requestedCredit, saved) is { } creditNotKept)
                        {
                            notKept.Add(creditNotKept);
                        }

                        if (dto != null && saved.HasValue) dto.AllowTradeCredit = saved.Value;
                    }
                    catch (Exception readEx) when (readEx is not OutOfMemoryException)
                    {
                        _logger.LogWarning(readEx, "Customer {Id}: reading ZezwalajNaKredytKupiecki back failed", savedId);
                        notKept.Add(CustomerTradeCreditRules.ReadBackFailed(savedId, readEx.Message));
                    }
                }

                // Bank account, terms, credit limit, VAT settings, message and flags as saved, read in SQL.
                if (outcome.CustomerId is { } createdId && outcome.CardFields.Writes)
                {
                    try
                    {
                        var saved = CustomerCardFieldWriter.Saved(sfera, createdId);
                        notKept.AddRange(CustomerCardFieldRules.Mismatches(outcome.CardFields, saved)
                            .Select(mismatch => CustomerUpdateRules.NotKeptAfterSave(createdId, mismatch)));
                    }
                    catch (Exception readEx) when (readEx is not OutOfMemoryException)
                    {
                        _logger.LogWarning(readEx, "Customer {Id}: reading the card fields back failed", createdId);
                        notKept.Add(CustomerUpdateRules.ReadBackFailed(createdId, readEx.Message));
                    }
                }

                return (outcome, dto, notKept);
            });

            var (created, card, problems) = result;
            if (created.CustomerId.HasValue && problems.Count > 0)
            {
                _logger.LogWarning("Created customer {Id}, but {Problems}", created.CustomerId, string.Join(" | ", problems));
                return StatusCode(500, new ApiResponse<CustomerDto>
                {
                    Success = false,
                    Data = card,
                    Message = "Customer saved, but not as requested",
                    Errors = problems,
                    Saved = true,
                });
            }

            if (created.CustomerId.HasValue)
            {
                _logger.LogInformation("Created customer {Id} ({Symbol})", created.CustomerId, card?.Symbol);
                return CreatedAtAction(nameof(GetCustomer), new { id = created.CustomerId.Value },
                    WithSaved(ApiResponse<CustomerDto>.Ok(card!, "Customer created successfully"), true));
            }

            if (created.ExistingCustomerId.HasValue)
            {
                return Conflict(new ApiResponse<CustomerDto>
                {
                    Success = false,
                    Data = card,
                    Message = "Customer already exists; nothing was saved",
                    Errors = created.Errors,
                    Saved = false,
                });
            }

            return BadRequest(WithSaved(ApiResponse<CustomerDto>.Error("Failed to create customer; nothing was saved", created.Errors), false));
        }
        catch (Exception ex)
        {
            // Unexpected: whether the card was saved is not known here, so "saved" stays absent.
            _logger.LogError(ex, "Error creating customer");
            return StatusCode(500, ApiResponse<CustomerDto>.Error(
                "Error creating customer; whether it was saved is unknown: look it up (by-nip or search) before sending it again",
                ServerError.Details(HttpContext)));
        }
    }

    /// <summary>
    /// Update an existing customer
    /// </summary>
    /// <remarks>
    /// Typed (<see cref="CustomerUpdater"/>), partial: a field that is not sent is not touched. Writable
    /// (<see cref="CustomerUpdateRules.WritableFields"/>): shortName, fullName (companies: Firma.Nazwa), nip, regon
    /// (companies: Firma.REGON), allowTradeCredit (<c>Podmiot.ZezwalajNaKredytKupiecki</c>, <see cref="CustomerTradeCreditRules"/>),
    /// email, phone, website (the card's primary contact of the kind; a different previous primary contact stays as a
    /// secondary one; a phone held only in <c>Podmiot.Telefon</c> is kept as a secondary contact), address (the main
    /// address, only the fields sent; a card without one gets a new main address and then needs city and postalCode; an
    /// address held as lines is replaced only whole), isActive (<c>Podmiot.Aktywny</c>), and through
    /// <see cref="CustomerCardFieldWriter"/>: bankAccount (becomes the main account; an existing account with the number or
    /// a new one; nothing is deleted or deactivated, but when the card reaches two accounts Nexo reactivates an inactive
    /// main account, <c>RachunekBankowyPart.RachunekOfWlascicielAdded</c>), paymentTermSales, paymentTermPurchase, tradeCreditLimit, maxCreditPaymentTerm,
    /// euTaxId, isEuTaxpayer, alwaysUseEuVat, vatDeductible, agriculturalProducer, displayMessage, messageText, notes,
    /// isOneTime, loyaltyProgramParticipant (<see cref="CustomerCardFieldRules"/>). sun, contractorType, bankName and
    /// documentBlock are rejected with 400, with the reason, and nothing is saved.
    /// <para>
    /// <c>validateOnly: true</c> applies and checks everything as for a save, asks Nexo whether it would save
    /// (<c>MoznaZapisac</c>; false gives 400 with Nexo's messages, no verdict gives 500) and saves nothing: 200 with the
    /// card as it would be saved in <c>data</c>. A JSON property the request model does not have is refused with 400, so
    /// a misspelt <c>validateOnly</c> never saves (capabilities: <c>customerUpdateValidateOnly</c>).
    /// </para>
    /// <para>
    /// <c>saved</c> in the response: false = nothing was saved (every 400, 404, 409, <c>validateOnly</c>); true = saved
    /// (200, or 500 "saved, but not as requested"); absent after an unexpected 500 = unknown, check with GET. A 400 of the
    /// framework's model validation is an <c>ApiResponse</c> with <c>saved: false</c> too (<see cref="StatesSavedAttribute"/>).
    /// </para>
    /// <para>
    /// The NIP is stored normalised (<see cref="CustomerNipRules.Normalize"/>) and written only when it changes; a NIP that
    /// other cards already hold is refused with 409 and <c>data</c> listing them. Every written field is checked on the card
    /// right before <c>Zapisz()</c> (400, nothing saved) and read back in SQL after it: 500 with the card in <c>data</c>
    /// when Nexo did not keep a value. fullName/regon on a person, blank values and a refused save give 400.
    /// </para>
    /// </remarks>
    [HttpPut("{id}")]
    [StatesSaved]
    [ProducesResponseType(typeof(ApiResponse<CustomerDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<CustomerDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<CustomerDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<List<CustomerNipOwnerDto>>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<CustomerDto>), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiResponse<CustomerDto>>> UpdateCustomer(int id, [FromBody] UpdateCustomerRequest request)
    {
        var invalid = CustomerUpdateRules.Validate(request);
        if (invalid.Count > 0)
        {
            return BadRequest(WithSaved(ApiResponse<CustomerDto>.Error("Invalid customer update; nothing was saved", invalid), false));
        }

        try
        {
            // Execute all SDK operations on the dedicated STA thread for EF6 thread-safety
            var result = await _sferaService.ExecuteWithLockAsync(() =>
            {
                var sfera = _sferaService.GetSfera();
                var outcome = CustomerUpdater.Update(sfera, id, request, card => MapToDtoAs<CustomerDto>(card));
                var notKept = new List<string>();
                if (!outcome.Saved) return (Outcome: outcome, NotKept: notKept);

                _logger.LogInformation("Updated customer {Id}", id);
                if (outcome.MapError != null)
                {
                    _logger.LogWarning("Customer {Id} could not be mapped after update: {Error}", id, outcome.MapError);
                }

                // Merchant credit as saved, read in SQL: the response says what Nexo keeps, not what was sent.
                if (request.AllowTradeCredit is { } requestedCredit)
                {
                    try
                    {
                        var saved = CustomerCreator.SavedTradeCredit(sfera, id);
                        if (CustomerTradeCreditRules.NotKeptAfterSave(id, requestedCredit, saved) is { } creditNotKept)
                        {
                            notKept.Add(creditNotKept);
                        }

                        if (outcome.Card != null && saved.HasValue) outcome.Card.AllowTradeCredit = saved.Value;
                    }
                    catch (Exception readEx) when (readEx is not OutOfMemoryException)
                    {
                        _logger.LogWarning(readEx, "Customer {Id}: reading ZezwalajNaKredytKupiecki back failed", id);
                        notKept.Add(CustomerTradeCreditRules.ReadBackFailed(id, readEx.Message));
                    }
                }

                // Every other written field as saved, read in SQL.
                if (outcome.Expected.Writes)
                {
                    try
                    {
                        var saved = CustomerUpdater.SavedValues(sfera, id, outcome.Kinds);
                        notKept.AddRange(CustomerUpdateRules.Mismatches(outcome.Expected, saved)
                            .Select(mismatch => CustomerUpdateRules.NotKeptAfterSave(id, mismatch)));
                    }
                    catch (Exception readEx) when (readEx is not OutOfMemoryException)
                    {
                        _logger.LogWarning(readEx, "Customer {Id}: reading the updated fields back failed", id);
                        notKept.Add(CustomerUpdateRules.ReadBackFailed(id, readEx.Message));
                    }
                }

                // Bank account, terms, credit limit, VAT settings, message, notes and flags as saved, read in SQL.
                if (outcome.CardFields.Writes)
                {
                    try
                    {
                        var saved = CustomerCardFieldWriter.Saved(sfera, id);
                        notKept.AddRange(CustomerCardFieldRules.Mismatches(outcome.CardFields, saved)
                            .Select(mismatch => CustomerUpdateRules.NotKeptAfterSave(id, mismatch)));
                    }
                    catch (Exception readEx) when (readEx is not OutOfMemoryException)
                    {
                        _logger.LogWarning(readEx, "Customer {Id}: reading the card fields back failed", id);
                        notKept.Add(CustomerUpdateRules.ReadBackFailed(id, readEx.Message));
                    }
                }

                return (Outcome: outcome, NotKept: notKept);
            });

            var (updated, problems) = result;
            switch (updated.StatusCode)
            {
                case StatusCodes.Status404NotFound:
                    return NotFound(WithSaved(ApiResponse<CustomerDto>.Error(updated.Message), false));
                case StatusCodes.Status409Conflict:
                    return Conflict(new ApiResponse<List<CustomerNipOwnerDto>>
                    {
                        Success = false,
                        Data = updated.NipOwners,
                        Message = updated.Message,
                        Errors = updated.Errors,
                        Saved = false,
                    });
                case StatusCodes.Status400BadRequest:
                    return BadRequest(WithSaved(ApiResponse<CustomerDto>.Error(updated.Message, updated.Errors), false));
                case StatusCodes.Status500InternalServerError:
                    // validateOnly without Nexo's verdict: nothing was saved, and it is not a yes.
                    return StatusCode(500, WithSaved(ApiResponse<CustomerDto>.Error(updated.Message, updated.Errors), false));
            }

            var card = updated.Card ?? new CustomerDto { Id = id };
            if (updated.ValidatedOnly)
            {
                var message = updated.NexoMessages.Count == 0
                    ? updated.Message
                    : $"{updated.Message}. Nexo: {string.Join(" | ", updated.NexoMessages)}";
                return Ok(WithSaved(ApiResponse<CustomerDto>.Ok(card, message), false));
            }

            if (problems.Count > 0)
            {
                _logger.LogWarning("Updated customer {Id}, but {Problems}", id, string.Join(" | ", problems));
                return StatusCode(500, new ApiResponse<CustomerDto>
                {
                    Success = false,
                    Data = card,
                    Message = "Customer saved, but not as requested",
                    Errors = problems,
                    Saved = true,
                });
            }

            return Ok(WithSaved(ApiResponse<CustomerDto>.Ok(card, updated.Message), true));
        }
        catch (Exception ex)
        {
            // Unexpected: whether the card was saved is not known here, so "saved" stays absent.
            _logger.LogError(ex, "Error updating customer {Id}", id);
            return StatusCode(500, ApiResponse<CustomerDto>.Error(
                $"Error updating customer; whether it was saved is unknown: check with GET /api/customers/{id}",
                ServerError.Details(HttpContext)));
        }
    }

    /// <summary>States in the response whether Nexo saved what the request writes (<see cref="ApiResponse{T}.Saved"/>).</summary>
    private static ApiResponse<T> WithSaved<T>(ApiResponse<T> response, bool saved)
    {
        response.Saved = saved;
        return response;
    }

    /// <summary>
    /// Delete a customer
    /// </summary>
    [HttpDelete("{id}")]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteCustomer(int id)
    {
        try
        {
            // Execute all SDK operations on the dedicated STA thread for EF6 thread-safety
            var result = await _sferaService.ExecuteWithLockAsync<(bool Success, string Message, List<string> Errors, int StatusCode)>(() =>
            {
                var podmioty = _sferaService.GetManager("Podmioty");
                if (podmioty == null)
                {
                    return (false, "Failed to get Podmioty manager", new List<string>(), 500);
                }

                dynamic? podmiot = DynamicPropertyHelper.FindById(podmioty, id);

                if (podmiot == null)
                {
                    return (false, $"Customer with ID {id} not found", new List<string>(), 404);
                }

                using (var usuwanyPodmiot = podmioty.Znajdz(podmiot))
                {
                    if (usuwanyPodmiot == null)
                    {
                        return (false, $"Customer with ID {id} not found", new List<string>(), 404);
                    }

                    if ((bool)usuwanyPodmiot.Usun())
                    {
                        _logger.LogInformation("Deleted customer {Id}", id);
                        return (true, "Customer deleted successfully", new List<string>(), 200);
                    }
                    else
                    {
                        var errors = GetBusinessObjectErrors(usuwanyPodmiot);
                        return (false, "Failed to delete customer", errors, 400);
                    }
                }
            });

            if (result.Success)
            {
                return Ok(ApiResponse<bool>.Ok(true, result.Message));
            }
            else if (result.StatusCode == 404)
            {
                return NotFound(ApiResponse<bool>.Error(result.Message));
            }
            else if (result.StatusCode == 500)
            {
                return StatusCode(500, ApiResponse<bool>.Error(result.Message));
            }
            else
            {
                return BadRequest(ApiResponse<bool>.Error(result.Message, result.Errors));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting customer {Id}", id);
            return StatusCode(500, ApiResponse<bool>.Error("Error deleting customer", ServerError.Details(HttpContext)));
        }
    }

    private static CustomerListItemDto MapToListItemDto(dynamic podmiot)
    {
        return new CustomerListItemDto
        {
            Id = DynamicPropertyHelper.GetId(podmiot),
            Name = DynamicPropertyHelper.GetString(podmiot, "NazwaSkrocona") ?? "",
            TaxId = DynamicPropertyHelper.GetString(podmiot, "NIP"),
            Phone = DynamicPropertyHelper.GetString(podmiot, "Telefon"),
            IsActive = DynamicPropertyHelper.GetNullableBool(podmiot, "Aktywny") ?? true,
            ContractorType = (ContractorType)(DynamicPropertyHelper.GetNullableInt(podmiot, "RodzajKontrahenta") ?? 0)
        };
    }

    private CustomerDto MapToDto(dynamic podmiot) => MapToDtoAs<CustomerDto>((object)podmiot);

    /// <summary>Maps a Podmiot to the full card. Must run on the SDK thread.</summary>
    private T MapToDtoAs<T>(object entity) where T : CustomerDto, new()
    {
        dynamic podmiot = entity;
        var dto = new T
        {
            // Basic info
            Id = DynamicPropertyHelper.GetId(podmiot),
            Symbol = DynamicPropertyHelper.GetString(podmiot, "Symbol") ?? "",
            ShortName = DynamicPropertyHelper.GetString(podmiot, "NazwaSkrocona") ?? "",
            FullName = DynamicPropertyHelper.GetString(podmiot, "NazwaPelna"),
            NIP = DynamicPropertyHelper.GetString(podmiot, "NIP"),
            TaxIdFormatted = DynamicPropertyHelper.GetString(podmiot, "NIPSformatowany"),
            EuTaxId = DynamicPropertyHelper.GetString(podmiot, "NIPUE"),
            SUN = DynamicPropertyHelper.GetString(podmiot, "SUN"),
            REGON = DynamicPropertyHelper.GetString(podmiot, "REGON"),

            // Personal/Company info
            Greeting = DynamicPropertyHelper.GetString(podmiot, "Powitanie"),
            AcademicTitle = DynamicPropertyHelper.GetString(podmiot, "TytulNaukowy"),

            // Contact (direct on entity)
            Phone = DynamicPropertyHelper.GetString(podmiot, "Telefon"),
            Website = DynamicPropertyHelper.GetString(podmiot, "Domena"),

            // Type & Status
            Type = DynamicPropertyHelper.GetNullableInt(podmiot, "Typ") == 0 ? CustomerType.Company : CustomerType.Person,
            Subtype = DynamicPropertyHelper.GetNullableInt(podmiot, "Podtyp"),
            IsContractor = DynamicPropertyHelper.GetNullableBool(podmiot, "Kontrahent") ?? false,
            ContractorType = (ContractorType)(DynamicPropertyHelper.GetNullableInt(podmiot, "RodzajKontrahenta") ?? 0),
            IsActive = DynamicPropertyHelper.GetNullableBool(podmiot, "Aktywny") ?? true,
            IsOneTime = DynamicPropertyHelper.GetNullableBool(podmiot, "Jednorazowy") ?? false,
            CustomerStatus = DynamicPropertyHelper.GetNullableInt(podmiot, "StatusKlienta"),

            // Credit & Limits
            TradeCreditLimit = DynamicPropertyHelper.GetDecimal(podmiot, "LimitKredytuKupieckiego"),
            AllowTradeCredit = DynamicPropertyHelper.GetNullableBool(podmiot, "ZezwalajNaKredytKupiecki") ?? false,
            SalesCreditLimitActive = DynamicPropertyHelper.GetNullableBool(podmiot, "LimitKredytuNaSprzedazyAktywny") ?? false,
            DeliveryCreditLimitActive = DynamicPropertyHelper.GetNullableBool(podmiot, "LimitKredytuNaWydaniuAktywny") ?? false,
            OrderCreditLimitActive = DynamicPropertyHelper.GetNullableBool(podmiot, "LimitKredytuNaZamowieniuAktywny") ?? false,
            MaxCreditPaymentTerm = DynamicPropertyHelper.GetNullableInt(podmiot, "MaksymalnyTerminPlatnosciKredytu"),
            MaxUnpaidDocuments = DynamicPropertyHelper.GetNullableInt(podmiot, "MaksymalnaLiczbaNiesplaconychDok"),
            MaxDelayDays = DynamicPropertyHelper.GetNullableInt(podmiot, "MaksymalnyLiczbaDniSpoznien"),

            // Pricing & Negotiation
            PriceNegotiationAllowed = DynamicPropertyHelper.GetNullableBool(podmiot, "MozliwoscNegocjacjiCeny") ?? false,
            PriceCalculationFunction = DynamicPropertyHelper.GetGuid(podmiot, "FunkcjaWyliczaniaCeny")?.ToString(),

            // Payment
            PaymentTermSales = DynamicPropertyHelper.GetNullableInt(podmiot, "TerminPlatnosciSprzedaz"),
            PaymentTermPurchase = DynamicPropertyHelper.GetNullableInt(podmiot, "TerminPlatnosciZakup"),
            PaymentDaySales = DynamicPropertyHelper.GetNullableInt(podmiot, "DzienTerminuPlatnosciSprzedaz"),
            PaymentDayPurchase = DynamicPropertyHelper.GetNullableInt(podmiot, "DzienTerminuPlatnosciZakup"),
            DefaultReceivablesSettlement = DynamicPropertyHelper.GetNullableInt(podmiot, "DomyslnySposobRozliczaniaNaleznosci"),
            DefaultLiabilitiesSettlement = DynamicPropertyHelper.GetNullableInt(podmiot, "DomyslnySposobRozliczaniaZobowiazan"),
            CashMethod = DynamicPropertyHelper.GetNullableBool(podmiot, "MetodaKasowa") ?? false,

            // Interest
            AppliedInterest = DynamicPropertyHelper.GetGuid(podmiot, "StosowaneOdsetek")?.ToString(),
            InterestCalculationParam = DynamicPropertyHelper.GetDecimal(podmiot, "ParametrWyliczaniaOdsetek"),

            // Programs & Features
            LoyaltyProgramParticipant = DynamicPropertyHelper.GetNullableBool(podmiot, "UczestnikProgramuLojalnosciowego") ?? false,

            // Data protection (GDPR)
            PersonalDataProcessing = DynamicPropertyHelper.GetNullableBool(podmiot, "PrzetwarzanieDanychOsobowych"),
            MarketingPurposes = DynamicPropertyHelper.GetNullableBool(podmiot, "PrzetwarzanieWCelachMarketingowych"),
            ElectronicProcessing = DynamicPropertyHelper.GetNullableBool(podmiot, "PrzetwarzanieDrogaElektroniczna"),
            AcquisitionDate = DynamicPropertyHelper.GetDateTime(podmiot, "DataPozyskania"),
            LossDate = DynamicPropertyHelper.GetDateTime(podmiot, "DataUtracenia"),

            // Blocking & Messages
            DocumentBlock = DynamicPropertyHelper.GetNullableBool(podmiot, "BlokadaWystawianiaDokumentow") ?? false,
            DisplayMessage = DynamicPropertyHelper.GetNullableBool(podmiot, "WyswietlajKomunikat") ?? false,
            MessageText = DynamicPropertyHelper.GetString(podmiot, "TekstKomunikatu"),
            MessageDisplayType = DynamicPropertyHelper.GetNullableInt(podmiot, "WyswietlajKomunikatJako"),

            // VAT & Tax
            IsEuTaxpayer = DynamicPropertyHelper.GetNullableBool(podmiot, "PodatnikUE") ?? false,
            AlwaysUseEuVat = DynamicPropertyHelper.GetNullableBool(podmiot, "ZawszeStosujNIPUE") ?? false,
            VatDeductible = DynamicPropertyHelper.GetNullableBool(podmiot, "VatPodlegaOdliczeniu") ?? true,
            JpkSalesProcedure = DynamicPropertyHelper.GetNullableInt(podmiot, "ProceduraJPKSprzedazy"),
            JpkPurchaseProcedure = DynamicPropertyHelper.GetNullableInt(podmiot, "ProceduraJPKZakupu"),
            AgriculturalProducer = DynamicPropertyHelper.GetNullableBool(podmiot, "ProducentRolny") ?? false,
            SugarTaxHandling = DynamicPropertyHelper.GetNullableInt(podmiot, "ObslugaOplatyCukrowej"),

            // Accounting
            UseAccountingParams = DynamicPropertyHelper.GetNullableBool(podmiot, "KorzystajZParametrowKsiegowosci") ?? false,
            UseAutoPostingParams = DynamicPropertyHelper.GetNullableBool(podmiot, "KorzystajZParametrowAutomatycznejDekretacji") ?? false,

            // E-commerce / Vendero
            VenderoCustomerId = DynamicPropertyHelper.GetNullableInt(podmiot, "VenderoIdKlienta"),
            EcommerceCustomer = DynamicPropertyHelper.GetNullableBool(podmiot, "KlientSklepuInternetowego") ?? false,
            UseDefaultEcommerceDiscount = DynamicPropertyHelper.GetNullableBool(podmiot, "StosujDomyslnyRabatWSklepieInternetowym") ?? false,
            UseIndividualEcommercePricing = DynamicPropertyHelper.GetNullableBool(podmiot, "StosujIndywidualnyCennikWSklepieInternetowym") ?? false,
            VenderoNewsletterConsent = DynamicPropertyHelper.GetNullableBool(podmiot, "ZgodaNaOtrzymywanieNewsletteraVendero") ?? false,

            // Delivery preferences
            PreferredTimeFrom = DynamicPropertyHelper.GetTime(podmiot, "PreferowanaGodzinaOd")?.ToString(@"hh\:mm"),
            PreferredTimeTo = DynamicPropertyHelper.GetTime(podmiot, "PreferowanaGodzinaDo")?.ToString(@"hh\:mm"),
            DefaultAdditionalAddressType = DynamicPropertyHelper.GetNullableInt(podmiot, "DomyslnyTypAdresuDodatkowego"),

            // Mobile
            MobileRemoteSourceId = DynamicPropertyHelper.GetNullableInt(podmiot, "Mobilny_ZdalneIdObiektuZrodlowego"),
            MobileCreatorId = DynamicPropertyHelper.GetGuid(podmiot, "Mobilny_TworcaId")?.ToString(),
            SendToMobile = DynamicPropertyHelper.GetNullableBool(podmiot, "WysylajDoMobile") ?? true,

            // Notes
            Notes = DynamicPropertyHelper.GetString(podmiot, "Uwagi"),
            TransactionTypeCodeId = DynamicPropertyHelper.GetNullableInt(podmiot, "KodRodzajuTransakcjiId"),
            CountedDocument = DynamicPropertyHelper.GetGuid(podmiot, "DokumentLiczony")?.ToString()
        };

        // Symbol, full name, REGON, e-mail/website contacts, bank account, credit limits and addresses from the real
        // SDK members (Symbol/NazwaPelna/REGON/Kontakt.Typ/Rachunki.NumerRachunku do not exist on Podmiot).
        var contactKinds = _sferaService.GetTenantState("customers.contact-kinds",
            () => CustomerReader.LoadContactKinds(_sferaService.GetSfera()));
        CustomerReader.Enrich(dto, entity, contactKinds);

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
