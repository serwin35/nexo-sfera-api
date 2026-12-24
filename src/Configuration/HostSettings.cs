using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration.Json;

namespace NexoSferaApi.Configuration;

/// <summary>
/// Where the bridge's configuration comes from. Each layer overrides the ones above it:
/// <list type="number">
/// <item><c>appsettings.json</c>: every setting that is not a secret, tracked in the repository and shipped with every
/// build. Its state is the production state.</item>
/// <item><c>appsettings.{Environment}.json</c>: <c>appsettings.Development.json</c> for local development only; never
/// published (csproj), so a release cannot carry it.</item>
/// <item><see cref="SecretsFileName"/>: host only, the <c>Sfera</c> connection and the <c>ApiKeys</c>. Git-ignored, never
/// published, never replaced by a deploy. Required to start, see <see cref="StartupRefusal"/>.</item>
/// <item>Environment variables (<c>SFERA_*</c>, <c>API_KEY</c>, <c>API_PORT</c> included) and the command line.</item>
/// </list>
/// </summary>
public static class HostSettings
{
    public const string SecretsFileName = "appsettings.Secrets.json";

    public const string SecretsTemplateFileName = "appsettings.Secrets.template.json";

    /// <summary>
    /// The switches that open endpoints or change what they do, as configuration keys. Every key of a
    /// <c>[ConfigurationFlag]</c> belongs here (ApiSecurityTests checks it), so the summary shows them all.
    /// </summary>
    public static readonly IReadOnlyList<string> FeatureFlags = new[]
    {
        "Diagnostics:Enabled",
        "Diagnostics:WriteEnabled",
        "Settings:ConnectionWriteEnabled",
        "Swagger:Enabled",
        "DocumentRemoval:Enabled",
        "Ksef:InboxLinkEnabled",
        "Inventory:LotSwapEnabled",
    };

    /// <summary>The lists that limit a switch, as configuration keys.</summary>
    public static readonly IReadOnlyList<string> FeatureLists = new[]
    {
        "Inventory:LotSwapDatabases",
    };

    /// <summary>
    /// Local opt-in: with <c>true</c> the bridge starts in Development without its secrets (every API key gets 401). Set
    /// it as an environment variable or on the command line, never in a tracked file; other environments ignore it.
    /// </summary>
    public const string AllowStartWithoutSecretsKey = "AllowStartWithoutSecrets";

    /// <summary>The short environment variables and the configuration keys they set. scripts/migrate-config.ps1 has the same list.</summary>
    public static readonly IReadOnlyDictionary<string, string> EnvironmentVariables = new Dictionary<string, string>
    {
        ["SFERA_SERVER"] = "Sfera:Server",
        ["SFERA_DATABASE"] = "Sfera:Database",
        ["SFERA_USE_WINDOWS_AUTH"] = "Sfera:UseWindowsAuth",
        ["SFERA_SQL_LOGIN"] = "Sfera:SqlLogin",
        ["SFERA_SQL_PASSWORD"] = "Sfera:SqlPassword",
        ["SFERA_NEXO_LOGIN"] = "Sfera:NexoLogin",
        ["SFERA_NEXO_PASSWORD"] = "Sfera:NexoPassword",
        ["SFERA_PRODUCT"] = "Sfera:Product",
        ["SFERA_NEXO_INSTALL_PATH"] = "Sfera:NexoInstallPath",
        ["SFERA_AUTO_SYNC_SDK"] = "Sfera:AutoSyncSdk",
        ["API_KEY"] = "ApiKeys:Keys:0:Key",
        ["API_PORT"] = "Kestrel:Endpoints:Http:Url",
    };

    /// <summary>The only sections the secrets file is for.</summary>
    private static readonly string[] SecretSections = { "Sfera", "ApiKeys" };

    /// <summary>The HTTP contract tests: no secrets file, no warnings.</summary>
    private const string TestingEnvironment = "Testing";

    /// <summary>
    /// Adds <see cref="SecretsFileName"/> (optional, from the builder's base path or the host's content root) right after
    /// the last <c>appsettings*.json</c>, so it overrides them and environment variables and the command line still
    /// override it. Without an <c>appsettings*.json</c> source it goes last.
    /// </summary>
    public static void AddSecretsFile(IConfigurationBuilder configuration, bool reloadOnChange = true)
    {
        var sources = configuration.Sources;
        if (sources.Any(source => IsAppSettingsFile(source, SecretsFileName)))
        {
            return;
        }

        var secrets = new JsonConfigurationSource
        {
            Path = SecretsFileName,
            Optional = true,
            ReloadOnChange = reloadOnChange,
        };

        var last = -1;
        for (var index = 0; index < sources.Count; index++)
        {
            if (IsAppSettingsFile(sources[index], null))
            {
                last = index;
            }
        }

        if (last < 0)
        {
            sources.Add(secrets);
        }
        else
        {
            sources.Insert(last + 1, secrets);
        }
    }

    /// <summary>
    /// Applies <see cref="EnvironmentVariables"/>, read with <paramref name="read"/>, over every other source. The key of
    /// <c>API_KEY</c> takes the place of the first entry and is never an admin, whatever that entry says: a key that comes
    /// from the environment must not gain rights granted to the one it replaces.
    /// </summary>
    public static void MapEnvironmentVariables(IConfiguration configuration, Func<string, string?> read)
    {
        foreach (var (name, key) in EnvironmentVariables)
        {
            var value = read(name);
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            configuration[key] = name == "API_PORT" ? $"http://0.0.0.0:{value}" : value;
            if (name == "API_KEY")
            {
                configuration["ApiKeys:Keys:0:IsAdmin"] = "false";
            }
        }
    }

    /// <summary>The configuration keys a host must have, missing ones only. Names, never values.</summary>
    public static IReadOnlyList<string> MissingSecrets(IConfiguration configuration)
    {
        var missing = new List<string>();
        var required = new List<string> { "Sfera:Server", "Sfera:Database" };
        if (!configuration.GetValue("Sfera:UseWindowsAuth", true))
        {
            required.Add("Sfera:SqlLogin");
            required.Add("Sfera:SqlPassword");
        }

        missing.AddRange(required.Where(key => string.IsNullOrWhiteSpace(configuration[key])));

        var anyActiveKey = configuration.GetSection("ApiKeys:Keys").GetChildren()
            .Any(entry => !string.IsNullOrWhiteSpace(entry["Key"]) && entry.GetValue("IsActive", true));
        if (!anyActiveKey)
        {
            missing.Add("ApiKeys:Keys (an active entry with a Key)");
        }

        return missing;
    }

    /// <summary>
    /// The switches whose value is neither true nor false (<c>1</c>, <c>yes</c>, empty). Reading one throws, so the host
    /// stops with their names instead of a stack trace. Names, never values.
    /// </summary>
    private static IReadOnlyList<string> MalformedSwitches(IConfiguration configuration) =>
        FeatureFlags
            .Concat(new[]
            {
                AllowStartWithoutSecretsKey, "Sfera:UseWindowsAuth", "Sfera:AutoSyncSdk", "Sfera:PreferDeploymentBinaries",
                "Sfera:SyncSdkSource",
            })
            .Concat(configuration.GetSection("ApiKeys:Keys").GetChildren()
                .SelectMany(entry => new[] { $"{entry.Path}:IsActive", $"{entry.Path}:IsAdmin" }))
            .Where(key => configuration[key] is { } value && !bool.TryParse(value, out _))
            .ToArray();

    /// <summary>
    /// Null when the host may start; otherwise why not: the file's path and the missing or malformed keys, never a value.
    /// Every environment needs the file and the keys, except Testing and a Development that opted in with
    /// <see cref="AllowStartWithoutSecretsKey"/>. Development alone is not enough: a host left on it after a deploy would
    /// run with no API key and with the switches of its old appsettings.Development.json.
    /// </summary>
    public static string? StartupRefusal(IConfiguration configuration, IHostEnvironment environment)
    {
        var malformed = MalformedSwitches(configuration);
        if (malformed.Count > 0)
        {
            return $"The bridge does not start in the {environment.EnvironmentName} environment: "
                + $"{string.Join(", ", malformed)} must be true or false. Check the environment variables of the service "
                + $"(Swagger__Enabled=true sets Swagger:Enabled) and {SecretsFileName}.";
        }

        if (environment.IsEnvironment(TestingEnvironment)
            || (environment.IsDevelopment() && configuration.GetValue<bool>(AllowStartWithoutSecretsKey)))
        {
            return null;
        }

        var fileExists = environment.ContentRootFileProvider.GetFileInfo(SecretsFileName).Exists;
        var missing = MissingSecrets(configuration);
        if (fileExists && missing.Count == 0)
        {
            return null;
        }

        var problems = new List<string>();
        if (!fileExists)
        {
            problems.Add($"{Path.Combine(environment.ContentRootPath, SecretsFileName)} does not exist");
        }

        if (missing.Count > 0)
        {
            problems.Add($"the configuration lacks {string.Join(", ", missing)}");
        }

        return $"The bridge does not start in the {environment.EnvironmentName} environment: {string.Join("; ", problems)}. "
            + $"{SecretsFileName} next to appsettings.json holds the Sfera section (Server, Database, UseWindowsAuth, "
            + "SqlLogin and SqlPassword without Windows authentication, NexoLogin, NexoPassword and the rest of Sfera) and "
            + $"ApiKeys:Keys (Key, Name, IsActive); {SecretsTemplateFileName} shows the shape. "
            + (environment.IsDevelopment()
                ? "A host runs with ASPNETCORE_ENVIRONMENT=Production; only local development may start without secrets, "
                    + $"with {AllowStartWithoutSecretsKey}=true."
                : "On a host moved from the old appsettings.json run migrate-config.ps1.");
    }

    /// <summary>
    /// The effective switches and lists, the environment, the configuration files in use and the log levels. Booleans,
    /// names and lists only: no secret, no connection string, no path. Logged at startup and returned by
    /// <c>GET /api/settings/info</c>.
    /// </summary>
    public static ConfigurationSummary Describe(IConfiguration configuration, IHostEnvironment environment)
    {
        var files = FilesInUse(configuration);
        return new ConfigurationSummary
        {
            Environment = environment.EnvironmentName,
            Files = files,
            SecretsFileFound = files.Contains(SecretsFileName, StringComparer.OrdinalIgnoreCase),
            Flags = FeatureFlags.ToDictionary(key => key, key => configuration.GetValue<bool>(key)),
            Lists = FeatureLists.ToDictionary(
                key => key,
                key => (IReadOnlyList<string>)configuration.GetSection(key).GetChildren()
                    .Select(item => item.Value)
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Select(value => value!)
                    .ToArray()),
            LogLevels = configuration.GetSection("Logging:LogLevel").GetChildren()
                .Where(level => level.Value != null)
                .ToDictionary(level => level.Key, level => level.Value!),
        };
    }

    /// <summary>
    /// What the startup log should warn about: the bridge runs as Development, an <c>appsettings.{Environment}.json</c>
    /// silently overrides the repository's <c>appsettings.json</c>, the secrets file holds other sections than its own.
    /// File and section names, never a value.
    /// </summary>
    public static IReadOnlyList<string> StartupWarnings(IConfiguration configuration, IHostEnvironment environment)
    {
        if (environment.IsEnvironment(TestingEnvironment))
        {
            return Array.Empty<string>();
        }

        var warnings = new List<string>();
        var environmentFile = $"appsettings.{environment.EnvironmentName}.json";
        if (environment.IsDevelopment())
        {
            warnings.Add($"The bridge runs as Development, so {environmentFile} overrides the repository's "
                + "appsettings.json. That is for local work only; a host runs with ASPNETCORE_ENVIRONMENT=Production.");
        }
        else if (FilesInUse(configuration).Contains(environmentFile, StringComparer.OrdinalIgnoreCase))
        {
            warnings.Add($"{environmentFile} on this host overrides the repository's appsettings.json. Move its settings to "
                + $"appsettings.json in the repository (secrets to {SecretsFileName}) and delete it.");
        }

        var otherSections = (configuration as IConfigurationRoot)?.Providers
            .OfType<FileConfigurationProvider>()
            .Where(provider => IsAppSettingsFile(provider.Source, SecretsFileName))
            .SelectMany(provider => provider.GetChildKeys(Array.Empty<string>(), null))
            .Except(SecretSections, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (otherSections is { Length: > 0 })
        {
            warnings.Add($"{SecretsFileName} also holds {string.Join(", ", otherSections)}, which overrides the repository's "
                + "appsettings.json. It is for Sfera and ApiKeys only: move the rest to appsettings.json in the repository "
                + "or to environment variables of the service.");
        }

        return warnings;
    }

    /// <summary>
    /// Sets <paramref name="values"/> in <paramref name="section"/> of the secrets file at <paramref name="path"/> (created
    /// when missing) and keeps every other key and section. A key the file already has in another case keeps its
    /// spelling: a second spelling is a duplicate key for the configuration reader and stops the bridge at startup.
    /// Comments in the file are dropped. When the file is missing and an earlier write left its temporary file as the only
    /// copy, that one is put back first. False, and nothing written, when the file, or that copy, does not hold a JSON object.
    /// </summary>
    public static bool UpdateSecretsSection(string path, string section, IReadOnlyDictionary<string, JsonNode?> values)
    {
        // Two writes at once would lose one of them (read, change, replace).
        lock (SecretsFileWrite)
        {
            return UpdateSection(path, section, values);
        }
    }

    private static readonly object SecretsFileWrite = new();

    private static bool UpdateSection(string path, string section, IReadOnlyDictionary<string, JsonNode?> values)
    {
        if (!RestoreOnlyCopy(path))
        {
            return false;
        }

        var root = File.Exists(path)
            ? JsonNode.Parse(File.ReadAllText(path), documentOptions: SecretsFileReadOptions) as JsonObject
            : new JsonObject();
        if (root == null)
        {
            return false;
        }

        if (PropertyOf(root, section) is not JsonObject target)
        {
            target = new JsonObject();
            SetProperty(root, section, target);
        }

        foreach (var (key, value) in values)
        {
            SetProperty(target, key, value?.DeepClone());
        }

        WriteReplacing(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return true;
    }

    private static string TemporaryOf(string path) => path + ".tmp";

    /// <summary>
    /// Puts back the temporary file <see cref="WriteReplacing"/> keeps when the swap removed the secrets file and failed.
    /// False when the secrets file is missing and the temporary one is not whole: a person decides what it is worth.
    /// </summary>
    private static bool RestoreOnlyCopy(string path)
    {
        var temporary = TemporaryOf(path);
        if (File.Exists(path) || !File.Exists(temporary))
        {
            return true;
        }

        try
        {
            if (JsonNode.Parse(File.ReadAllText(temporary), documentOptions: SecretsFileReadOptions) is not JsonObject)
            {
                return false;
            }
        }
        catch (JsonException)
        {
            return false;
        }

        File.Move(temporary, path);
        return true;
    }

    /// <summary>Configuration files may hold comments and trailing commas.</summary>
    private static readonly JsonDocumentOptions SecretsFileReadOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>The property whatever the case of its name: configuration keys ignore case.</summary>
    private static JsonNode? PropertyOf(JsonObject json, string name) =>
        json.FirstOrDefault(property => string.Equals(property.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    private static void SetProperty(JsonObject json, string name, JsonNode? value)
    {
        var existing = json.FirstOrDefault(property => string.Equals(property.Key, name, StringComparison.OrdinalIgnoreCase));
        json[existing.Key ?? name] = value;
    }

    /// <summary>
    /// Writes a sibling file, then swaps it in: a failed write never leaves half a secrets file, and File.Replace keeps
    /// the existing file's permissions. The sibling holds the secrets too, so it is created anew with the permissions of
    /// the file it replaces (<see cref="CreateRestricted"/>) and never stays behind.
    /// </summary>
    private static void WriteReplacing(string path, string content)
    {
        var temporary = TemporaryOf(path);
        var replaces = File.Exists(path);

        // One left by an interrupted write, with whatever permissions it has; never the only copy (RestoreOnlyCopy).
        File.Delete(temporary);
        try
        {
            using (var stream = CreateRestricted(temporary, replaces ? path : null))
            {
                stream.Write(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content));
            }

            if (!replaces)
            {
                File.Move(temporary, path);
                return;
            }

            try
            {
                File.Replace(temporary, path, destinationBackupFileName: null);
            }
            catch (IOException) when (!File.Exists(path) && File.Exists(temporary))
            {
                // Windows may remove the old file and then fail to rename the new one, which is now the only copy.
                File.Move(temporary, path);
            }
        }
        finally
        {
            // Not when it is the only copy left of the secrets.
            if (!replaces || File.Exists(path))
            {
                File.Delete(temporary);
            }
        }
    }

    /// <summary>
    /// Creates <paramref name="path"/>, which must not exist, readable from its first byte only by who may read
    /// <paramref name="existing"/>; without one, by SYSTEM, Administrators and the account the bridge runs as.
    /// </summary>
    private static FileStream CreateRestricted(string path, string? existing)
    {
        if (OperatingSystem.IsWindows())
        {
            return new FileInfo(path).Create(
                FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096, FileOptions.None, RestrictedSecurity(existing));
        }

        // Development and tests only: the bridge runs on Windows.
        return new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            UnixCreateMode = existing == null ? UnixFileMode.UserRead | UnixFileMode.UserWrite : File.GetUnixFileMode(existing),
        });
    }

    /// <summary>
    /// Permissions that take nothing from the folder: those of <paramref name="existing"/> (its inherited ones kept as its
    /// own), or full control for SYSTEM and Administrators and modify for the bridge's account, as migrate-config.ps1 sets.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static FileSecurity RestrictedSecurity(string? existing)
    {
        if (existing != null)
        {
            var copied = new FileInfo(existing).GetAccessControl(AccessControlSections.Access);
            copied.SetAccessRuleProtection(isProtected: true, preserveInheritance: true);
            return copied;
        }

        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var account in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
        {
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(account, null), FileSystemRights.FullControl, AccessControlType.Allow));
        }

        using var service = WindowsIdentity.GetCurrent();
        security.AddAccessRule(new FileSystemAccessRule(
            service.User ?? throw new InvalidOperationException("The account the bridge runs as has no SID."),
            FileSystemRights.Modify, AccessControlType.Allow));
        return security;
    }

    /// <summary>The <c>appsettings*.json</c> files that exist and are loaded, in load order, by file name.</summary>
    private static IReadOnlyList<string> FilesInUse(IConfiguration configuration)
    {
        if (configuration is not IConfigurationRoot root)
        {
            return Array.Empty<string>();
        }

        return root.Providers
            .OfType<FileConfigurationProvider>()
            .Where(provider => IsAppSettingsFile(provider.Source, null)
                && provider.Source.FileProvider?.GetFileInfo(provider.Source.Path!).Exists == true)
            .Select(provider => Path.GetFileName(provider.Source.Path!))
            .ToArray();
    }

    /// <summary>A JSON file source named <c>appsettings*.json</c>, or exactly <paramref name="fileName"/> when given.</summary>
    private static bool IsAppSettingsFile(IConfigurationSource source, string? fileName)
    {
        if (source is not FileConfigurationSource { Path: { Length: > 0 } path })
        {
            return false;
        }

        var name = Path.GetFileName(path);
        return fileName is null
            ? name.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            : string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>The effective configuration without secrets (<see cref="HostSettings.Describe"/>).</summary>
public sealed class ConfigurationSummary
{
    /// <summary>ASPNETCORE_ENVIRONMENT of the running bridge; production runs as Production.</summary>
    public string Environment { get; init; } = string.Empty;

    /// <summary>The configuration files in use, in load order (later ones override earlier ones).</summary>
    public IReadOnlyList<string> Files { get; init; } = Array.Empty<string>();

    /// <summary>Whether appsettings.Secrets.json is among them.</summary>
    public bool SecretsFileFound { get; init; }

    /// <summary>Every switch by its configuration key (e.g. <c>Swagger:Enabled</c>).</summary>
    public IReadOnlyDictionary<string, bool> Flags { get; init; } = new Dictionary<string, bool>();

    /// <summary>Every list by its configuration key (e.g. <c>Inventory:LotSwapDatabases</c>).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Lists { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>Logging:LogLevel by category.</summary>
    public IReadOnlyDictionary<string, string> LogLevels { get; init; } = new Dictionary<string, string>();
}
