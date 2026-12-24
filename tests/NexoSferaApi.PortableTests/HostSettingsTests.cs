using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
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
            HostSettings.AddSecretsFile(builder.Configuration, reloadOnChange: false);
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

    [Fact]
    public void TheHttpContractTestsStartWithoutTheSecretsFile()
    {
        Assert.Null(HostSettings.StartupRefusal(Configuration(new()), HostEnvironment("Testing")));
    }

    /// <summary>A host left on Development after the deploy must not start with no key and the old switches on.</summary>
    [Fact]
    public void ADevelopmentHostWithoutSecretsDoesNotStart()
    {
        var refusal = HostSettings.StartupRefusal(
            Configuration(new() { ["Swagger:Enabled"] = "true" }), HostEnvironment("Development"));

        Assert.NotNull(refusal);
        Assert.Contains($"{Path.Combine(_folder, HostSettings.SecretsFileName)} does not exist", refusal);
        Assert.Contains("ASPNETCORE_ENVIRONMENT=Production", refusal);
        Assert.Contains("AllowStartWithoutSecrets=true", refusal);
    }

    [Theory]
    [InlineData("Development", true)]
    [InlineData("Production", false)]
    public void OnlyDevelopmentMayOptInToStartingWithoutSecrets(string environmentName, bool starts)
    {
        var configuration = Configuration(new() { [HostSettings.AllowStartWithoutSecretsKey] = "true" });

        Assert.Equal(starts, HostSettings.StartupRefusal(configuration, HostEnvironment(environmentName)) == null);
    }

    [Theory]
    [InlineData("Swagger:Enabled", "1")]
    [InlineData("Inventory:LotSwapEnabled", "")]
    [InlineData("Sfera:UseWindowsAuth", "yes")]
    [InlineData("ApiKeys:Keys:0:IsActive", "1")]
    [InlineData("ApiKeys:Keys:0:IsAdmin", "tak")]
    [InlineData("AllowStartWithoutSecrets", "1")]
    public void ASwitchThatIsNeitherTrueNorFalseIsNamedInTheRefusal(string key, string value)
    {
        WriteJson(HostSettings.SecretsFileName, new JsonObject());
        var values = new Dictionary<string, string?>
        {
            ["Sfera:Server"] = ".\\NEXO",
            ["Sfera:Database"] = "Nexo_Test",
            ["ApiKeys:Keys:0:Key"] = SecretValue,
            [key] = value,
        };

        foreach (var environment in new[] { "Production", "Development" })
        {
            var refusal = HostSettings.StartupRefusal(Configuration(values), HostEnvironment(environment));

            Assert.NotNull(refusal);
            Assert.Contains($"{key} must be true or false", refusal);
            Assert.DoesNotContain(SecretValue, refusal);
        }
    }

    // ---- API_KEY and the other short environment variables ----

    [Fact]
    public void TheKeyOfTheEnvironmentVariableIsNeverAnAdmin()
    {
        WriteJson(HostSettings.SecretsFileName, JsonNode.Parse("""
            { "ApiKeys": { "Keys": [ { "Key": "file-admin", "IsAdmin": true }, { "Key": "second", "IsAdmin": true } ] } }
            """)!);
        using var configuration = new ConfigurationManager();
        configuration.SetBasePath(_folder);
        HostSettings.AddSecretsFile(configuration, reloadOnChange: false);

        HostSettings.MapEnvironmentVariables(configuration, name => name == "API_KEY" ? "from-environment" : null);

        Assert.Equal("from-environment", configuration["ApiKeys:Keys:0:Key"]);
        Assert.False(configuration.GetValue<bool>("ApiKeys:Keys:0:IsAdmin"));
        Assert.True(configuration.GetValue<bool>("ApiKeys:Keys:1:IsAdmin"));
    }

    [Fact]
    public void WithoutTheEnvironmentVariableAnAdminKeyOfTheFileStaysOne()
    {
        using var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ApiKeys:Keys:0:Key"] = "file-admin",
            ["ApiKeys:Keys:0:IsAdmin"] = "true",
        });

        HostSettings.MapEnvironmentVariables(configuration, name => name switch
        {
            "API_KEY" => "",
            "API_PORT" => "5050",
            "SFERA_SERVER" => "server",
            _ => null,
        });

        Assert.Equal("file-admin", configuration["ApiKeys:Keys:0:Key"]);
        Assert.True(configuration.GetValue<bool>("ApiKeys:Keys:0:IsAdmin"));
        Assert.Equal("http://0.0.0.0:5050", configuration["Kestrel:Endpoints:Http:Url"]);
        Assert.Equal("server", configuration["Sfera:Server"]);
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
        WriteJson("appsettings.json", new JsonObject());
        WriteJson(HostSettings.SecretsFileName, new JsonObject());
        Assert.Empty(Warnings("Production"));

        WriteJson("appsettings.Production.json", new JsonObject());

        Assert.Contains("appsettings.Production.json", Assert.Single(Warnings("Production")));
    }

    /// <summary>A host with its secrets file but still on Development keeps the switches of its old Development file.</summary>
    [Fact]
    public void RunningAsDevelopmentIsWarnedAbout()
    {
        WriteJson(HostSettings.SecretsFileName, new JsonObject());
        WriteJson("appsettings.Development.json", new JsonObject());

        var warning = Assert.Single(Warnings("Development"));

        Assert.Contains("appsettings.Development.json", warning);
        Assert.Contains("ASPNETCORE_ENVIRONMENT=Production", warning);
        Assert.Empty(Warnings("Testing"));
    }

    [Fact]
    public void OtherSectionsInTheSecretsFileAreWarnedAbout()
    {
        WriteJson("appsettings.json", new JsonObject { ["Logging"] = new JsonObject { ["X"] = "y" } });
        WriteJson(HostSettings.SecretsFileName, JsonNode.Parse($$"""
            {
              "sfera": { "Server": "s" }, "ApiKeys": { "Keys": [] },
              "Swagger": { "Enabled": true }, "Kestrel": { "Token": "{{SecretValue}}" }
            }
            """)!);

        var warning = Assert.Single(Warnings("Production"));

        Assert.Contains(HostSettings.SecretsFileName, warning);
        Assert.Contains("Kestrel, Swagger", warning);
        Assert.DoesNotContain("Logging", warning);
        Assert.DoesNotContain(SecretValue, warning);
    }

    private IReadOnlyList<string> Warnings(string environmentName)
    {
        var builder = new ConfigurationBuilder().SetBasePath(_folder)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile($"appsettings.{environmentName}.json", optional: true);
        HostSettings.AddSecretsFile(builder, reloadOnChange: false);
        return HostSettings.StartupWarnings(builder.Build(), HostEnvironment(environmentName));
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

    [Fact]
    public void AFailedSwapLeavesNoTemporaryFile()
    {
        // A folder in the file's place: the temporary file is written, then cannot be moved there.
        var path = Path.Combine(_folder, HostSettings.SecretsFileName);
        Directory.CreateDirectory(path);

        Assert.ThrowsAny<Exception>(() =>
            HostSettings.UpdateSecretsSection(path, "Sfera", new Dictionary<string, JsonNode?> { ["Server"] = SecretValue }));

        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void ATemporaryFileLeftBesideTheSecretsFileIsNotReused()
    {
        var path = Path.Combine(_folder, HostSettings.SecretsFileName);
        File.WriteAllText(path, "{}");
        File.WriteAllText(path + ".tmp", new string('x', 4096));

        Assert.True(HostSettings.UpdateSecretsSection(path, "Sfera", new Dictionary<string, JsonNode?> { ["Server"] = "s" }));

        Assert.Equal("""{"Sfera":{"Server":"s"}}""", ReadJson(path).ToJsonString());
        Assert.False(File.Exists(path + ".tmp"));
    }

    /// <summary>A swap that removed the file and then failed leaves the temporary one; the retry must build on it.</summary>
    [Fact]
    public void TheOnlyCopyLeftByAFailedSwapIsPutBackBeforeTheNextWrite()
    {
        var path = Path.Combine(_folder, HostSettings.SecretsFileName);
        File.WriteAllText(path + ".tmp", """{"Sfera":{"Server":"old","NexoLogin":"kept"},"ApiKeys":{"Keys":[{"Key":"kept"}]}}""");

        Assert.True(HostSettings.UpdateSecretsSection(path, "Sfera", new Dictionary<string, JsonNode?> { ["Server"] = "s" }));

        Assert.Equal("""{"Sfera":{"Server":"s","NexoLogin":"kept"},"ApiKeys":{"Keys":[{"Key":"kept"}]}}""", ReadJson(path).ToJsonString());
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Theory]
    [InlineData("{\"Sfera\":{\"Server\":")]
    [InlineData("[]")]
    [InlineData("")]
    public void ATemporaryFileThatIsNotWholeIsLeftForAPerson(string content)
    {
        var path = Path.Combine(_folder, HostSettings.SecretsFileName);
        File.WriteAllText(path + ".tmp", content);

        Assert.False(HostSettings.UpdateSecretsSection(path, "Sfera", new Dictionary<string, JsonNode?> { ["Server"] = "s" }));

        Assert.False(File.Exists(path));
        Assert.Equal(content, File.ReadAllText(path + ".tmp"));
    }

    [FactOn(windows: false)]
    [UnsupportedOSPlatform("windows")]
    public void OffWindowsTheFileIsTheOwnersOrKeepsItsMode()
    {
        var values = new Dictionary<string, JsonNode?> { ["Server"] = "s" };
        var path = Path.Combine(_folder, HostSettings.SecretsFileName);

        HostSettings.UpdateSecretsSection(path, "Sfera", values);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));

        var shared = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
        File.SetUnixFileMode(path, shared);
        File.WriteAllText(path + ".tmp", "left behind, readable by everyone");
        HostSettings.UpdateSecretsSection(path, "Sfera", values);
        Assert.Equal(shared, File.GetUnixFileMode(path));
    }

    [FactOn(windows: true)]
    [SupportedOSPlatform("windows")]
    public void OnWindowsTheFileTakesNothingFromTheFolder()
    {
        var path = Path.Combine(_folder, HostSettings.SecretsFileName);
        var values = new Dictionary<string, JsonNode?> { ["Server"] = "s" };
        LetUsersReadTheFolder();
        HostSettings.UpdateSecretsSection(path, "Sfera", values);

        using var current = WindowsIdentity.GetCurrent();
        var expected = new[] { "S-1-5-18", "S-1-5-32-544", current.User!.Value }.Distinct().Order().ToArray();
        var created = new FileInfo(path).GetAccessControl();
        Assert.True(created.AreAccessRulesProtected);
        Assert.Equal(expected, Accounts(created));

        // The temporary file of the next write gets the permissions of the file, and the swap keeps them.
        var copied = HostSettings.RestrictedSecurity(path);
        Assert.True(copied.AreAccessRulesProtected);
        Assert.Equal(expected, Accounts(copied));
        HostSettings.UpdateSecretsSection(path, "Sfera", values);
        Assert.Equal(expected, Accounts(new FileInfo(path).GetAccessControl()));
    }

    /// <summary>A secrets file made by hand has the folder's permissions: a write neither widens nor drops them.</summary>
    [FactOn(windows: true)]
    [SupportedOSPlatform("windows")]
    public void OnWindowsAFileWithInheritedPermissionsKeepsThem()
    {
        var path = Path.Combine(_folder, HostSettings.SecretsFileName);
        LetUsersReadTheFolder();
        File.WriteAllText(path, "{}");
        var before = new FileInfo(path).GetAccessControl();
        Assert.False(before.AreAccessRulesProtected);
        var expected = Accounts(before);
        Assert.Contains(Users, expected);

        // The temporary file holds them as its own, whatever its folder gives.
        var copied = HostSettings.RestrictedSecurity(path);
        Assert.True(copied.AreAccessRulesProtected);
        Assert.Equal(expected, Accounts(copied));

        Assert.True(HostSettings.UpdateSecretsSection(path, "Sfera", new Dictionary<string, JsonNode?> { ["Server"] = "s" }));

        Assert.Equal(expected, Accounts(new FileInfo(path).GetAccessControl()));
        Assert.Equal("""{"Sfera":{"Server":"s"}}""", ReadJson(path).ToJsonString());
        Assert.False(File.Exists(path + ".tmp"));
    }

    /// <summary>BUILTIN\Users.</summary>
    private const string Users = "S-1-5-32-545";

    /// <summary>Gives <see cref="Users"/> read access to the test's folder and, by inheritance, to new files in it.</summary>
    [SupportedOSPlatform("windows")]
    private void LetUsersReadTheFolder()
    {
        var folder = new DirectoryInfo(_folder);
        var security = folder.GetAccessControl(AccessControlSections.Access);
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(Users), FileSystemRights.Read,
            InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        folder.SetAccessControl(security);
    }

    [SupportedOSPlatform("windows")]
    private static string[] Accounts(FileSecurity security) => security
        .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
        .Cast<FileSystemAccessRule>().Select(rule => rule.IdentityReference.Value).Distinct().Order().ToArray();

    /// <summary>A test of one operating system; skipped, not passed, on the others.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    private sealed class FactOnAttribute : FactAttribute
    {
        public FactOnAttribute(bool windows)
        {
            if (OperatingSystem.IsWindows() != windows) Skip = windows ? "Windows only." : "Not on Windows.";
        }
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

        // The opt-in is typed by the developer; a tracked file would give it to every host.
        Assert.False(json.ContainsKey(HostSettings.AllowStartWithoutSecretsKey));
    }

    [Fact]
    public void LocalDevelopmentKeepsEveryEndpointSwitchOff()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(SourceRoot(), "appsettings.Development.json"), optional: false)
            .Build();

        // Every switch there is (ApiSecurityTests checks that FeatureFlags has them all), so a new one cannot be missed.
        Assert.All(HostSettings.FeatureFlags,
            flag => Assert.Equal("False", configuration[flag], StringComparer.OrdinalIgnoreCase));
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

    // ---- scripts/migrate-config.ps1 (Windows only, not run here) ----

    /// <summary>The script computes the configuration as the bridge does, so both know the same variables.</summary>
    [Fact]
    public void TheMigrationScriptMapsTheSameEnvironmentVariables()
    {
        var script = MigrationScript();

        Assert.All(HostSettings.EnvironmentVariables,
            mapping => Assert.Matches($"'{mapping.Key}'\\s+= '{mapping.Value}'", script));
    }

    /// <summary>As TheKeyOfTheEnvironmentVariableIsNeverAnAdmin: the script must not store that key as an admin key.</summary>
    [Fact]
    public void TheMigrationScriptNeverMakesTheKeyOfTheEnvironmentVariableAnAdmin() => Assert.Matches(
        @"if \(\$mapping\.Key -eq 'API_KEY'\) \{ \$Into\['ApiKeys:Keys:0:IsAdmin'\] = \$false \}", MigrationScript());

    /// <summary>Windows PowerShell 5.1 reads a script without a BOM in the ANSI code page.</summary>
    [Fact]
    public void TheMigrationScriptIsPlainAscii() => Assert.All(MigrationScript(), character => Assert.True(character < 128));

    private static string MigrationScript() => File.ReadAllText(Path.Combine(SourceRoot(), "..", "scripts", "migrate-config.ps1"));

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
