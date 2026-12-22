using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using NexoSferaApi.Configuration;
using Xunit;

namespace NexoSferaApi.PortableTests;

/// <summary>
/// The configuration layers (appsettings.json from the repository, the host's appsettings.Secrets.json, environment
/// variables, command line), the startup refusal without the secrets file, the summary without secrets, and the
/// configuration files of the repository.
/// </summary>
public sealed class HostSettingsTests : IDisposable
{
    private const string SecretValue = "S3cret-Value-Never-Shown";

    private readonly string _folder = Directory.CreateTempSubdirectory("nexo-host-settings-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // ---- Layers, with the real host builder of Program.cs ----

    [Fact]
    public void TheSecretsFileOverridesAppSettingsAndEnvironmentVariablesAndTheCommandLineOverrideIt()
    {
        // A section of its own: environment variables are process-wide and other tests run in parallel.
        var section = $"HostSettingsTest{Guid.NewGuid():N}";
        WriteJson("appsettings.json", Layer(section, "appsettings", "File", "Secrets", "Environment", "CommandLine"));
        WriteJson(HostSettings.SecretsFileName, Layer(section, "secrets", "Secrets", "Environment", "CommandLine"));
        var variable = $"{section}__Environment";
        Environment.SetEnvironmentVariable(variable, "environment");
        try
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ContentRootPath = _folder,
                EnvironmentName = "Production",
                Args = new[] { $"--{section}:CommandLine=command-line" },
            });
            HostSettings.AddSecretsFile(builder.Configuration);
            using var configuration = (IDisposable)builder.Configuration;

            Assert.Equal("appsettings", builder.Configuration[$"{section}:File"]);
            Assert.Equal("secrets", builder.Configuration[$"{section}:Secrets"]);
            Assert.Equal("environment", builder.Configuration[$"{section}:Environment"]);
            Assert.Equal("command-line", builder.Configuration[$"{section}:CommandLine"]);

            var summary = HostSettings.Describe(builder.Configuration, builder.Environment);
            Assert.Equal(new[] { "appsettings.json", HostSettings.SecretsFileName }, summary.Files);
            Assert.True(summary.SecretsFileFound);
            Assert.Equal("Production", summary.Environment);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [Fact]
    public void TheSecretsFileIsAddedOnce()
    {
        var builder = new ConfigurationBuilder().SetBasePath(_folder).AddJsonFile("appsettings.json", optional: true);

        HostSettings.AddSecretsFile(builder, reloadOnChange: false);
        HostSettings.AddSecretsFile(builder, reloadOnChange: false);

        Assert.Equal(2, builder.Sources.Count);
    }

    // ---- Startup refusal: file name, path and key names, never a value ----

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void AHostWithoutTheSecretsFileDoesNotStart(string environmentName)
    {
        var configuration = Configuration(new()
        {
            ["Sfera:UseWindowsAuth"] = "false",
            ["Sfera:SqlPassword"] = SecretValue,
        });

        var refusal = HostSettings.StartupRefusal(configuration, HostEnvironment(environmentName));

        Assert.NotNull(refusal);
        Assert.Contains(environmentName, refusal);
        Assert.Contains($"{Path.Combine(_folder, HostSettings.SecretsFileName)} does not exist", refusal);
        Assert.Contains("Sfera:Server, Sfera:Database, Sfera:SqlLogin, ApiKeys:Keys", refusal);
        Assert.Contains(HostSettings.SecretsTemplateFileName, refusal);
        Assert.DoesNotContain(SecretValue, refusal);
    }

    [Fact]
    public void AFileWithoutTheRequiredKeysNamesOnlyTheMissingOnes()
    {
        WriteJson(HostSettings.SecretsFileName, new JsonObject());
        var configuration = Configuration(new()
        {
            ["Sfera:Server"] = SecretValue,
            ["Sfera:Database"] = SecretValue,
            ["Sfera:UseWindowsAuth"] = "false",
            ["Sfera:SqlLogin"] = SecretValue,
            ["ApiKeys:Keys:0:Key"] = SecretValue,
            ["ApiKeys:Keys:0:IsActive"] = "false",
        });

        var refusal = HostSettings.StartupRefusal(configuration, HostEnvironment("Production"));

        Assert.NotNull(refusal);
        Assert.DoesNotContain("does not exist", refusal);
        Assert.Contains("the configuration lacks Sfera:SqlPassword, ApiKeys:Keys (an active entry with a Key)", refusal);
        Assert.DoesNotContain(SecretValue, refusal);
    }

    [Fact]
    public void AHostWithTheFileAndEveryKeyStarts()
    {
        WriteJson(HostSettings.SecretsFileName, new JsonObject());
        var configuration = Configuration(new()
        {
            ["Sfera:Server"] = ".\\NEXO",
            ["Sfera:Database"] = "Nexo_Test",
            ["Sfera:UseWindowsAuth"] = "false",
            ["Sfera:SqlLogin"] = "login",
            ["Sfera:SqlPassword"] = SecretValue,
            ["ApiKeys:Keys:0:Key"] = "inactive",
            ["ApiKeys:Keys:0:IsActive"] = "false",
            // IsActive left out is active (ApiKeyEntry).
            ["ApiKeys:Keys:1:Key"] = SecretValue,
        });

        Assert.Null(HostSettings.StartupRefusal(configuration, HostEnvironment("Production")));
    }

    [Fact]
    public void WindowsAuthenticationNeedsNoSqlLogin()
    {
        var configuration = Configuration(new()
        {
            ["Sfera:Server"] = ".\\NEXO",
            ["Sfera:Database"] = "Nexo_Test",
            ["ApiKeys:Keys:0:Key"] = SecretValue,
        });

        Assert.Empty(HostSettings.MissingSecrets(configuration));
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public void DevelopmentAndTestsStartWithoutTheSecretsFile(string environmentName)
    {
        Assert.Null(HostSettings.StartupRefusal(Configuration(new()), HostEnvironment(environmentName)));
    }

    // ---- Summary: booleans, lists, names; no secret ----

    [Fact]
    public void TheSummaryShowsTheSwitchesAndListsButNoSecret()
    {
        WriteJson("appsettings.json", JsonNode.Parse("""
            {
              "Logging": { "LogLevel": { "Default": "Information", "NexoSferaApi": "Debug" } },
              "Swagger": { "Enabled": true },
              "Inventory": { "LotSwapEnabled": true, "LotSwapDatabases": [ "Nexo_A", "Nexo_B" ] }
            }
            """)!);
        WriteJson(HostSettings.SecretsFileName, JsonNode.Parse($$"""
            {
              "Sfera": { "Server": "{{SecretValue}}-server", "Database": "{{SecretValue}}-db", "SqlLogin": "{{SecretValue}}-login",
                         "SqlPassword": "{{SecretValue}}", "NexoPassword": "{{SecretValue}}", "SdkFallbackToken": "{{SecretValue}}" },
              "ApiKeys": { "Keys": [ { "Key": "{{SecretValue}}", "Name": "{{SecretValue}}-name", "NexoPassword": "{{SecretValue}}" } ] }
            }
            """)!);
        var builder = new ConfigurationBuilder().SetBasePath(_folder).AddJsonFile("appsettings.json", optional: true);
        HostSettings.AddSecretsFile(builder, reloadOnChange: false);
        var configuration = builder.Build();

        var summary = HostSettings.Describe(configuration, HostEnvironment("Production"));

        Assert.Equal("Production", summary.Environment);
        Assert.Equal(new[] { "appsettings.json", HostSettings.SecretsFileName }, summary.Files);
        Assert.True(summary.SecretsFileFound);
        Assert.Equal(HostSettings.FeatureFlags, summary.Flags.Keys);
        Assert.True(summary.Flags["Swagger:Enabled"]);
        Assert.True(summary.Flags["Inventory:LotSwapEnabled"]);
        Assert.False(summary.Flags["DocumentRemoval:Enabled"]);
        Assert.Equal(new[] { "Nexo_A", "Nexo_B" }, summary.Lists["Inventory:LotSwapDatabases"]);
        Assert.Equal("Debug", summary.LogLevels["NexoSferaApi"]);
        Assert.DoesNotContain(SecretValue, JsonSerializer.Serialize(summary));
    }

    [Fact]
    public void AnEnvironmentFileOnAProductionHostIsWarnedAbout()
    {
        var production = new ConfigurationSummary
        {
            Environment = "Production",
            Files = new[] { "appsettings.json", "appsettings.Production.json", HostSettings.SecretsFileName },
        };
        var development = new ConfigurationSummary
        {
            Environment = "Development",
            Files = new[] { "appsettings.json", "appsettings.Development.json" },
        };

        Assert.Contains("appsettings.Production.json", Assert.Single(HostSettings.StartupWarnings(production)));
        Assert.Empty(HostSettings.StartupWarnings(development));
        Assert.Empty(HostSettings.StartupWarnings(new ConfigurationSummary
        {
            Environment = "Production",
            Files = new[] { "appsettings.json", HostSettings.SecretsFileName },
        }));
    }

    // ---- PUT /api/settings/connection writes the secrets file ----

    [Fact]
    public void TheConnectionIsWrittenToTheSecretsFileKeepingEverythingElse()
    {
        var path = Path.Combine(_folder, HostSettings.SecretsFileName);
        File.WriteAllText(path, """
            {
              // written by hand on the host
              "sfera": { "server": "old", "DefaultWarehouse": "MAG", "NexoLogin": "Szef" },
              "ApiKeys": { "Keys": [ { "Key": "kept", "Name": "WolfFire" } ] },
            }
            """);

        Assert.True(HostSettings.UpdateSecretsSection(path, "Sfera", new Dictionary<string, JsonNode?>
        {
            ["Server"] = "new",
            ["UseWindowsAuth"] = false,
            ["SqlPassword"] = null,
        }));

        var json = ReadJson(path);
        Assert.Equal(new[] { "sfera", "ApiKeys" }, json.Select(property => property.Key));
        var sfera = json["sfera"]!.AsObject();
        Assert.Equal(new[] { "server", "DefaultWarehouse", "NexoLogin", "UseWindowsAuth", "SqlPassword" }, sfera.Select(p => p.Key));
        Assert.Equal("new", sfera["server"]!.GetValue<string>());
        Assert.Equal("MAG", sfera["DefaultWarehouse"]!.GetValue<string>());
        Assert.False(sfera["UseWindowsAuth"]!.GetValue<bool>());
        Assert.Null(sfera["SqlPassword"]);
        Assert.Equal("kept", json["ApiKeys"]!["Keys"]![0]!["Key"]!.GetValue<string>());
        Assert.False(File.Exists(path + ".tmp"));

        // The configuration reader takes the file as written: one key per name, whatever the case.
        var configuration = new ConfigurationBuilder().AddJsonFile(path, optional: false).Build();
        Assert.Equal("new", configuration["Sfera:Server"]);
    }

    [Fact]
    public void AMissingSecretsFileIsCreatedWithTheSectionOnly()
    {
        var path = Path.Combine(_folder, HostSettings.SecretsFileName);

        Assert.True(HostSettings.UpdateSecretsSection(path, "Sfera", new Dictionary<string, JsonNode?> { ["Server"] = "s" }));

        Assert.Equal("""{"Sfera":{"Server":"s"}}""", ReadJson(path).ToJsonString());
    }

    [Fact]
    public void ASecretsFileThatIsNoObjectIsLeftAlone()
    {
        var path = Path.Combine(_folder, HostSettings.SecretsFileName);
        File.WriteAllText(path, "[]");

        Assert.False(HostSettings.UpdateSecretsSection(path, "Sfera", new Dictionary<string, JsonNode?> { ["Server"] = "s" }));

        Assert.Equal("[]", File.ReadAllText(path));
    }

    // ---- The configuration files of the repository ----

    /// <summary>
    /// The state the repository ships. A switch that opens endpoints changes here and in src/appsettings.json in the
    /// same pull request, so the change is visible in review. The switches that let any API key change the bridge
    /// (connection write, Swagger, document removal, diagnostics) ship off; the owner turns one on deliberately on the
    /// host (environment variable of the service), and GET /api/settings/info shows it.
    /// </summary>
    [Fact]
    public void TheTrackedAppSettingsHoldTheReviewedProductionState()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(SourceRoot(), "appsettings.json"), optional: false)
            .Build();

        var summary = HostSettings.Describe(configuration, HostEnvironment("Production"));

        Assert.Equal(new Dictionary<string, bool>
        {
            ["Diagnostics:Enabled"] = false,
            ["Diagnostics:WriteEnabled"] = false,
            ["Settings:ConnectionWriteEnabled"] = false,
            ["Swagger:Enabled"] = false,
            ["DocumentRemoval:Enabled"] = false,
            ["Ksef:InboxLinkEnabled"] = true,
            ["Inventory:LotSwapEnabled"] = true,
        }, summary.Flags);
        Assert.Equal(new[] { "Nexo_DMservice" }, summary.Lists["Inventory:LotSwapDatabases"]);
        Assert.Equal(new Dictionary<string, string>
        {
            ["Default"] = "Information",
            ["Microsoft.AspNetCore"] = "Warning",
            ["NexoSferaApi"] = "Information",
        }, summary.LogLevels);
        Assert.Equal("http://0.0.0.0:5000", configuration["Kestrel:Endpoints:Http:Url"]);
    }

    [Theory]
    [InlineData("appsettings.json")]
    [InlineData("appsettings.Development.json")]
    public void TrackedSettingsHoldNoSecrets(string file)
    {
        var json = ReadJson(Path.Combine(SourceRoot(), file));

        foreach (var section in new[] { "Sfera", "ApiKeys", "ConnectionStrings", "Jwt" })
        {
            Assert.False(json.ContainsKey(section), $"{file} holds {section}: secrets go to {HostSettings.SecretsFileName}");
        }
    }

    [Fact]
    public void LocalDevelopmentKeepsEveryEndpointSwitchOff()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(SourceRoot(), "appsettings.Development.json"), optional: false)
            .Build();

        foreach (var flag in new[]
        {
            "Diagnostics:Enabled", "Diagnostics:WriteEnabled", "Settings:ConnectionWriteEnabled", "Swagger:Enabled",
            "DocumentRemoval:Enabled", "Ksef:InboxLinkEnabled",
        })
        {
            Assert.Equal("False", configuration[flag], StringComparer.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void TheSecretsTemplateHoldsOnlySferaAndApiKeysWithPlaceholders()
    {
        var json = ReadJson(Path.Combine(SourceRoot(), HostSettings.SecretsTemplateFileName));

        Assert.Equal(new[] { "ApiKeys", "Sfera" }, json.Select(property => property.Key).Order());
        var sfera = json["Sfera"]!.AsObject();
        foreach (var secret in new[] { "SqlLogin", "SqlPassword", "NexoLogin", "NexoPassword", "SdkFallbackToken" })
        {
            Assert.True(string.IsNullOrEmpty(sfera[secret]?.GetValue<string>()), $"Sfera:{secret} is a placeholder");
        }

        var keys = json["ApiKeys"]!["Keys"]!.AsArray();
        Assert.NotEmpty(keys);
        foreach (var key in keys)
        {
            Assert.Equal(string.Empty, key!["Key"]!.GetValue<string>());
            Assert.False(key["IsActive"]!.GetValue<bool>());
            Assert.False(key["IsAdmin"]!.GetValue<bool>());
            Assert.True(string.IsNullOrEmpty(key["NexoPassword"]?.GetValue<string>()));
        }
    }

    [Fact]
    public void NoPublishOutputCarriesTheSecretsOrTheDevelopmentFile()
    {
        var project = XDocument.Load(Path.Combine(SourceRoot(), "NexoSferaApi.csproj"));

        foreach (var file in new[] { HostSettings.SecretsFileName, "appsettings.Development.json" })
        {
            Assert.Contains(project.Descendants("Content"), content =>
                (string?)content.Attribute("Update") == file && (string?)content.Attribute("CopyToPublishDirectory") == "Never");
        }
    }

    [Fact]
    public void GitTracksAppSettingsAndIgnoresTheSecretsFile()
    {
        var lines = File.ReadAllLines(Path.Combine(SourceRoot(), "..", ".gitignore")).Select(line => line.Trim()).ToArray();

        Assert.Contains(HostSettings.SecretsFileName, lines);
        Assert.DoesNotContain(lines, line => line.TrimStart('/').EndsWith("appsettings.json", StringComparison.OrdinalIgnoreCase)
            && !line.Contains("Secrets", StringComparison.Ordinal));
    }

    // ---- Helpers ----

    private static JsonObject Layer(string section, string value, params string[] keys)
    {
        var layer = new JsonObject();
        foreach (var key in keys)
        {
            layer[key] = value;
        }

        return new JsonObject { [section] = layer };
    }

    private void WriteJson(string file, JsonNode json) => File.WriteAllText(Path.Combine(_folder, file), json.ToJsonString());

    private static JsonObject ReadJson(string path) =>
        JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!
            .AsObject();

    private static IConfiguration Configuration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private TestEnvironment HostEnvironment(string name) => new(name, _folder);

    /// <summary><c>src</c> of this repository; <c>NEXO_SOURCE_ROOT</c> points the tests at another one.</summary>
    private static string SourceRoot()
    {
        if (Environment.GetEnvironmentVariable("NEXO_SOURCE_ROOT") is { Length: > 0 } configured) return configured;

        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "src", "NexoSferaApi.csproj"))) return Path.Combine(current.FullName, "src");
        }

        throw new DirectoryNotFoundException("Could not find the NexoSferaApi source directory.");
    }

    private sealed class TestEnvironment(string name, string contentRoot) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "NexoSferaApi";

        public string ContentRootPath { get; set; } = contentRoot;

        public IFileProvider ContentRootFileProvider { get; set; } = new PhysicalFileProvider(contentRoot);
    }
}
