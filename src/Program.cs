using System.Reflection;
using System.Runtime.Loader;
using Microsoft.OpenApi.Models;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using ModelContextProtocol.AspNetCore;
using NexoSferaApi.Configuration;
using NexoSferaApi.Services;
using NexoSferaApi.Middleware;
using NexoSferaApi.Authentication;
using NexoSferaApi.Helpers;

// Register assembly resolver to find Nexo SDK DLLs that .NET runtime can't locate automatically
AssemblyLoadContext.Default.Resolving += (context, assemblyName) =>
{
    var dllPath = Path.Combine(AppContext.BaseDirectory, $"{assemblyName.Name}.dll");
    if (File.Exists(dllPath))
        return context.LoadFromAssemblyPath(dllPath);
    return null;
};

// Synchronize SDK DLLs from nexo installation before loading any assemblies
try
{
    // The Sfera section (NexoInstallPath, AutoSyncSdk, SdkFallbackToken...) lives in the host's secrets file.
    var tempConfigBuilder = new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json", optional: true);
    HostSettings.AddSecretsFile(tempConfigBuilder, reloadOnChange: false);
    var tempConfig = tempConfigBuilder
        .AddEnvironmentVariables()
        .Build();

    var autoSync = tempConfig.GetValue("Sfera:AutoSyncSdk", true);
    if (autoSync)
    {
        using var loggerFactory = LoggerFactory.Create(b => b.AddConsole().SetMinimumLevel(LogLevel.Debug));
        var syncLogger = loggerFactory.CreateLogger("NexoSdkSync");

        var installPath = tempConfig["Sfera:NexoInstallPath"]
            ?? Environment.GetEnvironmentVariable("NEXO_INSTALL_PATH");
        var syncSource = tempConfig.GetValue("Sfera:SyncSdkSource", false);
        var preferDeployment = tempConfig.GetValue("Sfera:PreferDeploymentBinaries", true);
        var fallbackUrl = tempConfig["Sfera:SdkFallbackUrl"];
        var fallbackToken = tempConfig["Sfera:SdkFallbackToken"];

        string? sourceLibDir = null;
        if (syncSource)
        {
            // Resolve lib/nexo-sdk/ relative to project root (two levels up from bin output)
            var projectRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
            sourceLibDir = Path.Combine(projectRoot, "lib", "nexo-sdk");
        }

        NexoSdkSynchronizer.Synchronize(installPath, AppContext.BaseDirectory, syncLogger, syncSource, sourceLibDir,
            preferDeployment, fallbackUrl, fallbackToken);
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine($"[SDK Sync] Non-fatal error: {ex.Message}");
}

var builder = WebApplication.CreateBuilder(args);

builder.Logging.AddErrorIdsToConsole();

// Initialize Entity Framework 6 for .NET 8 compatibility before any Sfera operations.
// HTTP contract tests replace the Sfera service and do not load the vendor SDK.
if (!builder.Environment.IsEnvironment("Testing"))
{
    EF6Initializer.Initialize();
}

// Host-only secrets (the Sfera connection and the API keys) override appsettings.json; environment variables and the
// command line still override them (HostSettings).
HostSettings.AddSecretsFile(builder.Configuration);

// Add environment variables as configuration source with custom prefix mapping
builder.Configuration
    .AddEnvironmentVariables()
    .AddEnvironmentVariables("SFERA_"); // For SFERA_* variables

// Map environment variables to configuration (for backward compatibility)
MapEnvironmentToConfiguration(builder.Configuration);

// Add services to the container
// documentNumber only on the actions that apply it (AppliesDocumentNumber); everywhere else 400, never ignored.
builder.Services.AddControllers(options =>
{
    options.Filters.Add(new NexoSferaApi.Filters.DocumentNumberFieldFilter());
    // invoiceForm likewise: only sales-invoice and shop-sale apply it (AppliesInvoiceForm).
    options.Filters.Add(new NexoSferaApi.Filters.InvoiceFormFieldFilter());
    // documentNumberExtension likewise: only sales-invoice applies it (AppliesDocumentNumberExtension).
    options.Filters.Add(new NexoSferaApi.Filters.DocumentNumberExtensionFieldFilter());
    // branchSymbol likewise: only the endpoints in RequestBranch.SupportedEndpoints apply it (AppliesRequestBranch).
    options.Filters.Add(new NexoSferaApi.Filters.RequestBranchFieldFilter());
}).ConfigureApiBehaviorOptions(options =>
{
    // Actions that state "saved" (POST/PUT /api/customers) answer a request refused by model validation with their own
    // ApiResponse and saved: false; every other action keeps the framework's ValidationProblemDetails.
    var fallback = options.InvalidModelStateResponseFactory;
    options.InvalidModelStateResponseFactory = context =>
        NexoSferaApi.Filters.StatesSavedAttribute.InvalidModelResponse(context, fallback);
});
builder.Services.AddRouting(options => options.LowercaseUrls = true);
builder.Services.AddEndpointsApiExplorer();

// Configure enhanced Swagger with XML documentation and API Key auth
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Nexo Sfera REST API",
        Version = "v1.5.0",
        Description = @"# Nexo Sfera REST API by DMservice

REST API do integracji z systemem InsERT Nexo / Subiekt / Rachmistrz / Rewizor.

## 🚀 Funkcjonalności

### Kontrahenci (Customers)
- Pełny CRUD dla kontrahentów i grup kontrahentów
- Wyszukiwanie po NIP, ID, nazwie
- Zarządzanie adresami i danymi kontaktowymi

### Asortyment (Products)
- Zarządzanie produktami, usługami, kompletami
- Szablony produktów, grupy, cechy
- Kody EAN, jednostki miar, poziomy cen

### Dokumenty handlowe (Documents)
- Faktury sprzedaży (FS) i zakupu (FZ)
- Paragony (PA, PAi, PAf)
- Zamówienia od klientów (ZK) i do dostawców (ZD)
- Korekty dokumentów

### Dokumenty magazynowe (Warehouse)
- Wydania zewnętrzne (WZ) i przyjęcia (PZ)
- Rozchody wewnętrzne (RW) i przychody (PW)
- Przesunięcia międzymagazynowe (MM)
- Kompletacja i dekompletacja (ZM)

### Finanse (Payments)
- Operacje kasowe (KP, KW)
- Operacje bankowe (BP, BW)
- Rozrachunki i należności

### Magazyn (Inventory)
- Stany magazynowe i rezerwacje
- Partie i daty ważności
- Wycena FIFO/LIFO
- Inwentaryzacja

### Słowniki i konfiguracja
- Stawki VAT, jednostki miar, waluty
- Formy płatności, poziomy cen
- Grupy produktów i kontrahentów

## 🔐 Autentykacja

API używa tokenów Bearer (API Key). Dodaj nagłówek `Authorization` do każdego żądania:

```
Authorization: Bearer twoj-klucz-api
```

## 📞 Kontakt

**DMservice** - Integracje systemów ERP
📧 mateusz.serwinowski@dmservice.pl
",
        Contact = new OpenApiContact
        {
            Name = "DMservice - Mateusz Serwinowski",
            Email = "mateusz.serwinowski@dmservice.pl",
            Url = new Uri("https://dmservice.pl")
        },
        License = new OpenApiLicense
        {
            Name = "Licencja komercyjna DMservice"
        }
    });

    // Add Bearer token authentication to Swagger
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "API Key",
        In = ParameterLocation.Header,
        Name = "Authorization",
        Description = "Enter your API key (without 'Bearer ' prefix - it will be added automatically)"
    });

    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });

    // Include XML comments for documentation
    var xmlFilename = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFilename);
    if (File.Exists(xmlPath))
    {
        c.IncludeXmlComments(xmlPath);
    }

    // Group endpoints by controller tag
    c.TagActionsBy(api =>
    {
        if (api.GroupName != null)
        {
            return new[] { api.GroupName };
        }

        var controllerName = api.ActionDescriptor.RouteValues["controller"];
        return new[] { controllerName ?? "Other" };
    });

    c.DocInclusionPredicate((name, api) => true);
});

// Configure Sfera connection settings
builder.Services.Configure<SferaSettings>(builder.Configuration.GetSection("Sfera"));

// Configure API Key settings
builder.Services.Configure<ApiKeySettings>(builder.Configuration.GetSection("ApiKeys"));

// Add authentication
builder.Services.AddAuthentication(ApiKeyAuthenticationDefaults.AuthenticationScheme)
    .AddApiKeyAuthentication();

builder.Services.AddAuthorization(AdminKeyPolicy.Add);

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("reconnect", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 2,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
});

// Multi-company Sfera access:
// - SferaConnectionPool keeps one SDK connection (own STA thread) per Nexo database
// - SferaServiceRouter resolves the tenant (database/operator/context) from the API key
//   claims per request and routes every ISferaService call to the right connection
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<SferaConnectionPool>();
builder.Services.AddSingleton<ISferaService, SferaServiceRouter>();

// Register helpers
builder.Services.AddSingleton<StockValidationHelper>();
builder.Services.AddSingleton<ProductSymbolService>();

// Register MCP (Model Context Protocol) server for AI agent integration
builder.Services.AddMcpServer()
    .WithHttpTransport()
    .WithToolsFromAssembly();

// Add CORS if needed
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAll", policy =>
    {
        policy.AllowAnyOrigin()
              .AllowAnyMethod()
              .AllowAnyHeader();
    });
});

var app = builder.Build();

// Outside Development and Testing the host's secrets file is required: stop with its path and the missing keys.
var startupRefusal = HostSettings.StartupRefusal(app.Configuration, app.Environment);
if (startupRefusal != null)
{
    app.Logger.LogCritical("{StartupRefusal}", startupRefusal);
    await app.DisposeAsync();
    Environment.ExitCode = 1;
    return;
}

// The same summary as GET /api/settings/info: environment, files in use, switches, lists and log levels; no secrets.
var configurationSummary = HostSettings.Describe(app.Configuration, app.Environment);
app.Logger.LogInformation("Configuration: {ConfigurationSummary}",
    System.Text.Json.JsonSerializer.Serialize(configurationSummary));
foreach (var warning in HostSettings.StartupWarnings(configurationSummary))
{
    app.Logger.LogWarning("{ConfigurationWarning}", warning);
}

// The SDK sync ran before the host and logged to the console only; its release check goes to the host's log too.
NexoSdkSynchronizer.LogBuildCheck(app.Logger);

// Configure the HTTP request pipeline

// Add error handling middleware first
app.UseErrorHandling();

app.UseHttpsRedirection();

app.UseRouting();
app.UseCors("AllowAll");
app.UseAuthentication();

// Keep the API map and root redirect hidden unless explicitly enabled and authenticated.
app.Use(async (context, next) =>
{
    var requestPath = context.Request.Path;
    var isSwaggerRequest = requestPath == "/" || requestPath.StartsWithSegments("/swagger");

    if (isSwaggerRequest)
    {
        if (!app.Configuration.GetValue<bool>("Swagger:Enabled"))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (context.User.Identity?.IsAuthenticated != true)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
    }

    await next();
});

app.UseAuthorization();
app.UseRateLimiter();

// Swagger is gated above because it is served by middleware rather than an authorized endpoint.
app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "Nexo Sfera API v1");
    c.RoutePrefix = "swagger";
    c.DocumentTitle = "Nexo Sfera API Documentation";
    c.DefaultModelsExpandDepth(-1); // Hide schemas by default
    c.EnableDeepLinking();
    c.EnableFilter();
    c.ShowExtensions();
});

// Redirect root to Swagger; the access gate above applies to this route as well.
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();

app.MapControllers();

// MCP server endpoints at /mcp for AI agent integration.
// RequireAuthorization is essential: MCP tools include write operations (creating invoices,
// receipts, customers) and must be protected by the same API key auth as the REST endpoints.
app.MapMcp("/mcp").RequireAuthorization();

// Initialize Sfera connection on startup
try
{
    using (var scope = app.Services.CreateScope())
    {
        var sferaService = scope.ServiceProvider.GetRequiredService<ISferaService>();
        await sferaService.InitializeAsync();
    }
}
catch (Exception ex)
{
    var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Program");
    logger.LogError(ex, "Failed to initialize Sfera connection on startup. The API will start but Sfera endpoints may not work until reconnected.");
}

app.Run();

// Helper function to map environment variables to configuration
static void MapEnvironmentToConfiguration(ConfigurationManager config)
{
    // Map SFERA_* environment variables to Sfera:* configuration
    var envMappings = new Dictionary<string, string>
    {
        { "SFERA_SERVER", "Sfera:Server" },
        { "SFERA_DATABASE", "Sfera:Database" },
        { "SFERA_USE_WINDOWS_AUTH", "Sfera:UseWindowsAuth" },
        { "SFERA_SQL_LOGIN", "Sfera:SqlLogin" },
        { "SFERA_SQL_PASSWORD", "Sfera:SqlPassword" },
        { "SFERA_NEXO_LOGIN", "Sfera:NexoLogin" },
        { "SFERA_NEXO_PASSWORD", "Sfera:NexoPassword" },
        { "SFERA_PRODUCT", "Sfera:Product" },
        { "SFERA_NEXO_INSTALL_PATH", "Sfera:NexoInstallPath" },
        { "SFERA_AUTO_SYNC_SDK", "Sfera:AutoSyncSdk" },
        { "API_KEY", "ApiKeys:Keys:0:Key" },
        { "API_PORT", "Kestrel:Endpoints:Http:Url" }
    };

    foreach (var mapping in envMappings)
    {
        var envValue = Environment.GetEnvironmentVariable(mapping.Key);
        if (!string.IsNullOrEmpty(envValue))
        {
            if (mapping.Key == "API_PORT")
            {
                config[mapping.Value] = $"http://0.0.0.0:{envValue}";
            }
            else
            {
                config[mapping.Value] = envValue;
            }
        }
    }
}

public partial class Program
{
}
