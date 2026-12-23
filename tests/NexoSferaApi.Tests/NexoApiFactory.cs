using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NexoSferaApi.Configuration;
using NexoSferaApi.Services;

namespace NexoSferaApi.Tests;

public sealed class NexoApiFactory : WebApplicationFactory<Program>
{
    public const string ApiKey = "test-api-key-for-contract-tests";

    /// <summary>A key with <c>DefaultBranch</c> DMs that may also name IT (<c>AllowedBranches</c>).</summary>
    public const string BranchesApiKey = "test-api-key-with-branches";

    /// <summary>A bridge-admin key (<c>IsAdmin</c>): the only kind that may change the configuration.</summary>
    public const string AdminApiKey = "test-api-key-admin";

    private readonly bool _diagnosticsEnabled;
    private readonly bool _diagnosticWritesEnabled;
    private readonly bool _swaggerEnabled;
    private readonly bool _connectionWritesEnabled;
    private readonly bool _documentRemovalEnabled;
    private readonly string _environmentName;

    /// <summary>
    /// The class fixture: every flag off, environment Testing. xUnit 2 builds a fixture only through its single public
    /// constructor and cannot fill optional parameters, so the flags have their own constructor below.
    /// </summary>
    public NexoApiFactory()
        : this(diagnosticsEnabled: false)
    {
    }

    internal NexoApiFactory(
        bool diagnosticsEnabled = false,
        bool diagnosticWritesEnabled = false,
        bool swaggerEnabled = false,
        bool connectionWritesEnabled = false,
        string environmentName = "Testing",
        bool documentRemovalEnabled = false)
    {
        _diagnosticsEnabled = diagnosticsEnabled;
        _diagnosticWritesEnabled = diagnosticWritesEnabled;
        _swaggerEnabled = swaggerEnabled;
        _connectionWritesEnabled = connectionWritesEnabled;
        _documentRemovalEnabled = documentRemovalEnabled;
        _environmentName = environmentName;
    }

    static NexoApiFactory()
    {
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Testing");
        Environment.SetEnvironmentVariable("Sfera__AutoSyncSdk", "false");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var contentRoot = FindSourceRoot();
        builder.UseEnvironment(_environmentName);
        builder.UseContentRoot(contentRoot);
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ApiKeys:Keys:0:Key"] = ApiKey,
                ["ApiKeys:Keys:0:Name"] = "Contract test",
                ["ApiKeys:Keys:0:IsActive"] = "true",
                ["ApiKeys:Keys:1:Key"] = BranchesApiKey,
                ["ApiKeys:Keys:1:Name"] = "Contract test with branches",
                ["ApiKeys:Keys:1:IsActive"] = "true",
                ["ApiKeys:Keys:1:DefaultBranch"] = "DMs",
                ["ApiKeys:Keys:1:AllowedBranches:0"] = "DMs",
                ["ApiKeys:Keys:1:AllowedBranches:1"] = "IT",
                ["ApiKeys:Keys:2:Key"] = AdminApiKey,
                ["ApiKeys:Keys:2:Name"] = "Contract test admin",
                ["ApiKeys:Keys:2:IsActive"] = "true",
                ["ApiKeys:Keys:2:IsAdmin"] = "true",
                // The tests that run as Development have no Sfera connection.
                [HostSettings.AllowStartWithoutSecretsKey] = "true",
                ["Diagnostics:Enabled"] = _diagnosticsEnabled.ToString(),
                ["Diagnostics:WriteEnabled"] = _diagnosticWritesEnabled.ToString(),
                ["Settings:ConnectionWriteEnabled"] = _connectionWritesEnabled.ToString(),
                ["DocumentRemoval:Enabled"] = _documentRemovalEnabled.ToString(),
                ["Swagger:Enabled"] = _swaggerEnabled.ToString()
            });
        });
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ISferaService>();
            services.AddSingleton(_ => DispatchProxy.Create<ISferaService, SferaServiceProxy>());
        });
    }

    private static string FindSourceRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "src", "NexoSferaApi.csproj");
            if (File.Exists(candidate))
            {
                return Path.Combine(current.FullName, "src");
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not find the NexoSferaApi source directory.");
    }
}

public class SferaServiceProxy : DispatchProxy
{
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var returnType = targetMethod?.ReturnType ?? typeof(void);
        if (returnType == typeof(Task))
        {
            return Task.CompletedTask;
        }

        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            return CreateCompletedTaskMethod.MakeGenericMethod(returnType.GenericTypeArguments[0]).Invoke(null, null);
        }

        return returnType.IsValueType ? Activator.CreateInstance(returnType) : null;
    }

    private static readonly MethodInfo CreateCompletedTaskMethod = typeof(SferaServiceProxy)
        .GetMethod(nameof(CreateCompletedTask), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static Task<T?> CreateCompletedTask<T>()
    {
        return Task.FromResult(default(T));
    }
}
