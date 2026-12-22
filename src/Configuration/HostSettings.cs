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
/// published, never replaced by a deploy. Required outside Development and Testing (<see cref="StartupRefusal"/>).</item>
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

    /// <summary>Environments that start without the secrets file: local development and the HTTP contract tests.</summary>
    private static readonly string[] EnvironmentsWithoutSecrets = { "Development", "Testing" };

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
    /// The configuration keys a host outside Development and Testing must have, missing ones only. Names, never values.
    /// </summary>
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
    /// Null when the host may start; otherwise why not: the file's path and the missing keys, never a value. Development
    /// and Testing start without the secrets file; every other environment needs the file and the keys.
    /// </summary>
    public static string? StartupRefusal(IConfiguration configuration, IHostEnvironment environment)
    {
        if (EnvironmentsWithoutSecrets.Any(environment.IsEnvironment))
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
            + "Local development runs with ASPNETCORE_ENVIRONMENT=Development.";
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
    /// What the startup log should warn about: outside Development and Testing, an <c>appsettings.{Environment}.json</c>
    /// on the host silently overrides the repository's <c>appsettings.json</c>.
    /// </summary>
    public static IReadOnlyList<string> StartupWarnings(ConfigurationSummary summary)
    {
        if (EnvironmentsWithoutSecrets.Contains(summary.Environment, StringComparer.OrdinalIgnoreCase))
        {
            return Array.Empty<string>();
        }

        var environmentFile = $"appsettings.{summary.Environment}.json";
        return summary.Files.Contains(environmentFile, StringComparer.OrdinalIgnoreCase)
            ? new[]
            {
                $"{environmentFile} on this host overrides the repository's appsettings.json. Move its settings to "
                + $"appsettings.json in the repository (secrets to {SecretsFileName}) and delete it.",
            }
            : Array.Empty<string>();
    }

    /// <summary>
    /// Sets <paramref name="values"/> in <paramref name="section"/> of the secrets file at <paramref name="path"/> (created
    /// when missing) and keeps every other key and section. A key the file already has in another case keeps its
    /// spelling: a second spelling is a duplicate key for the configuration reader and stops the bridge at startup.
    /// Comments in the file are dropped. False, and nothing written, when the file does not hold a JSON object.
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
    /// the existing file's permissions.
    /// </summary>
    private static void WriteReplacing(string path, string content)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, content);
        if (File.Exists(path))
        {
            File.Replace(temporary, path, destinationBackupFileName: null);
        }
        else
        {
            File.Move(temporary, path);
        }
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
