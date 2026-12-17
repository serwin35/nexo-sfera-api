using System.Reflection;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>GET /api/health/version names the running build from the metadata the build baked in.</summary>
public sealed class BuildInfoTests
{
    private const string Commit = "fec2a9f0123456789abcdef0123456789abcdef0";

    private static AssemblyMetadataAttribute Meta(string key, string? value) => new(key, value);

    [Fact]
    public void ReadsTheCommitTheDirtyFlagAndTheBuildTime()
    {
        var values = BuildInfo.Read(new[]
        {
            Meta(BuildInfo.CommitKey, Commit.ToUpperInvariant() + "\n"),
            Meta(BuildInfo.DirtyKey, "false"),
            Meta(BuildInfo.BuiltAtKey, "2026-11-19T02:40:00Z"),
        });

        Assert.Equal(new BuildInfo.Values(Commit, false, "2026-11-19T02:40:00Z"), values);
    }

    [Fact]
    public void WhatTheBuildCouldNotRecordIsUnknown()
    {
        var values = BuildInfo.Read(new[] { Meta(BuildInfo.CommitKey, ""), Meta(BuildInfo.DirtyKey, "") });

        Assert.Equal(new BuildInfo.Values(BuildInfo.Unknown, null, BuildInfo.Unknown), values);
    }

    [Theory]
    [InlineData("fatal: not a git repository (or any of the parent directories): .git")]
    [InlineData("fec2a9f")]
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    public void SomethingElseThanACommitIsNotReportedAsOne(string text)
    {
        Assert.Equal(BuildInfo.Unknown, BuildInfo.Read(new[] { Meta(BuildInfo.CommitKey, text) }).Commit);
    }

    [Fact]
    public void ReadsTheNexoSdkReleaseOfTheBuild()
    {
        Assert.Equal("63.0.0.9652", BuildInfo.SdkVersion(new[] { Meta(BuildInfo.SdkVersionKey, " 63.0.0.9652\n") }));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void ASdkReleaseTheBuildCouldNotReadIsUnknown(string? value)
    {
        Assert.Equal(BuildInfo.Unknown, BuildInfo.SdkVersion(new[] { Meta(BuildInfo.SdkVersionKey, value) }));
        Assert.Equal(BuildInfo.Unknown, BuildInfo.SdkVersion(Array.Empty<AssemblyMetadataAttribute>()));
    }

    [Fact]
    public void TheBuildBakesTheSdkReleaseUnderTheKeyBuildInfoReads()
    {
        var csproj = File.ReadAllText(Path.Combine(SourceRoot(), "NexoSferaApi.csproj"));

        Assert.Contains($"<_Parameter1>{BuildInfo.SdkVersionKey}</_Parameter1>", csproj);
        Assert.Contains("InsERT.Moria.Sfera.dll'))", csproj);
    }

    private static string SourceRoot()
    {
        var configured = Environment.GetEnvironmentVariable("NEXO_SOURCE_ROOT");
        if (!string.IsNullOrWhiteSpace(configured)) return configured;

        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
        {
            var candidate = Path.Combine(current.FullName, "src");
            if (File.Exists(Path.Combine(candidate, "NexoSferaApi.csproj"))) return candidate;
        }

        throw new DirectoryNotFoundException("src/NexoSferaApi.csproj not found above the test binaries; set NEXO_SOURCE_ROOT.");
    }

    [Fact]
    public void TheVersionOfAnAssemblyPrefersItsInformationalVersion()
    {
        var assembly = typeof(BuildInfoTests).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        Assert.Equal(informational ?? assembly.GetName().Version?.ToString(), BuildInfo.VersionOf(assembly));
    }
}
