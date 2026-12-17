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
        var values = BuildInfo.Read(new[] { Meta(BuildInfo.SdkVersionKey, " 63.0.0.9652\n") });

        Assert.Equal("63.0.0.9652", values.SdkVersion);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void ASdkReleaseTheBuildCouldNotReadIsUnknown(string? value)
    {
        Assert.Equal(BuildInfo.Unknown, BuildInfo.Read(new[] { Meta(BuildInfo.SdkVersionKey, value) }).SdkVersion);
    }

    [Fact]
    public void AnOlderBuildWithoutTheSdkReleaseIsUnknown()
    {
        Assert.Equal(BuildInfo.Unknown, BuildInfo.Read(new[] { Meta(BuildInfo.CommitKey, Commit) }).SdkVersion);
    }

    [Fact]
    public void TheBuildBakesTheProductVersionOfTheSferaItReferences()
    {
        // The Sfera DLL next to the tests is the one the bridge was built against (copied from NexoSdkPath).
        var sfera = Path.Combine(AppContext.BaseDirectory, "InsERT.Moria.Sfera.dll");
        var product = System.Diagnostics.FileVersionInfo.GetVersionInfo(sfera).ProductVersion;

        Assert.False(string.IsNullOrWhiteSpace(product));
        Assert.Equal(product!.Split('+')[0], BuildInfo.Read(typeof(BuildInfo).Assembly).SdkVersion);
    }

    [Fact]
    public void TheVersionOfAnAssemblyPrefersItsInformationalVersion()
    {
        var assembly = typeof(BuildInfoTests).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        Assert.Equal(informational ?? assembly.GetName().Version?.ToString(), BuildInfo.VersionOf(assembly));
    }
}
