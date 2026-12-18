using NexoSferaApi.Services;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// The newest Nexo deployment is picked by the SDK version of <c>InsERT.Moria.Sfera.dll</c>. Its file version is 1.0.0.0
/// in every release, so only the product version tells 62 from 63 (values read from the SDK 62.0.0.9537 and
/// 63.0.0.9652 packages).
/// </summary>
public sealed class NexoSdkVersionTests
{
    private static readonly DateTime Earlier = new(2026, 10, 22, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = new(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc);

    private static NexoSdkSynchronizer.DeploymentCandidate Folder(string dir, string version, int dlls, DateTime written)
        => new(dir, Version.Parse(version), dlls, written);

    [Fact]
    public void TheProductVersionTellsTheReleaseWhenTheFileVersionIsStuck()
    {
        var sdk62 = NexoSdkSynchronizer.SdkVersionOf("62.0.0.9537+94af020d8a8fb88644649b3a4eb0", "1.0.0.0");
        var sdk63 = NexoSdkSynchronizer.SdkVersionOf("63.0.0.9652+57189d37c84bb03b86b8904d93cc", "1.0.0.0");

        Assert.Equal(new Version(62, 0, 0, 9537), sdk62);
        Assert.Equal(new Version(63, 0, 0, 9652), sdk63);
        Assert.True(sdk63 > sdk62);
    }

    [Fact]
    public void AnOldBiggerDeploymentLosesToTheNewOne()
    {
        // The upgrade the old FileVersion read got wrong: 62 has 600 DLLs, 63 has 592.
        var chosen = NexoSdkSynchronizer.ChooseDeployment(new[]
        {
            Folder(@"Deployments\Nexo\62", "62.0.0.9537", 600, Later),
            Folder(@"Deployments\Nexo\63", "63.0.0.9652", 592, Earlier),
        });

        Assert.Equal(@"Deployments\Nexo\63", chosen.Dir);
    }

    [Fact]
    public void WithinOneVersionTheCompleteFolderWins()
    {
        var chosen = NexoSdkSynchronizer.ChooseDeployment(new[]
        {
            Folder("Binaries", "63.0.0.9652", 592, Earlier),
            Folder(@"Binaries\SelloConnector", "63.0.0.9652", 40, Later),
        });

        Assert.Equal("Binaries", chosen.Dir);
    }

    [Fact]
    public void APartialFolderNeverWinsOnVersionAlone()
    {
        var chosen = NexoSdkSynchronizer.ChooseDeployment(new[]
        {
            Folder(@"Deployments\Nexo\63", "63.0.0.9652", 592, Earlier),
            Folder(@"InsERT\Connector", "64.0.0.1", 40, Later),
        });

        Assert.Equal(@"Deployments\Nexo\63", chosen.Dir);
    }

    [Fact]
    public void AnUnreadableVersionLosesToAReadableOne()
    {
        var chosen = NexoSdkSynchronizer.ChooseDeployment(new[]
        {
            Folder("unreadable", "0.0.0.0", 600, Later),
            Folder("63", "63.0.0.9652", 592, Earlier),
        });

        Assert.Equal("63", chosen.Dir);
    }

    [Theory]
    [InlineData(null, "61.1.0.9431", "61.1.0.9431")]
    [InlineData("", "61.1.0.9431", "61.1.0.9431")]
    [InlineData("not a version", "61.1.0.9431", "61.1.0.9431")]
    [InlineData(" 63.0.0.9652 ", null, "63.0.0.9652")]
    [InlineData(null, null, "0.0.0.0")]
    public void TheFileVersionIsOnlyAFallback(string? productVersion, string? fileVersion, string expected)
    {
        Assert.Equal(Version.Parse(expected), NexoSdkSynchronizer.SdkVersionOf(productVersion, fileVersion));
    }

    [Fact]
    public void ADeploymentOfAnotherReleaseThanTheBuildIsAMismatch()
    {
        // Nexo 64 installed before the database conversion: the newest deployment wins, and the bridge built on 63 says so.
        Assert.True(NexoSdkSynchronizer.DiffersFromBuild("63.0.0.9652", "64.0.0.9700+0123456789abcdef"));
        Assert.True(NexoSdkSynchronizer.DiffersFromBuild("63.0.0.9652", "62.0.0.9537+94af020d8a8fb88644649b3a4eb0"));
    }

    [Fact]
    public void TheSameReleaseWithItsHashIsNoMismatch()
    {
        Assert.False(NexoSdkSynchronizer.DiffersFromBuild("63.0.0.9652", "63.0.0.9652+57189d37c84bb03b86b8904d93cc"));
    }

    [Fact]
    public void AnyKnownVersionThatDiffersIsAMismatch()
    {
        // Loaded 63 until the restart, deployment already 64.
        Assert.True(NexoSdkSynchronizer.DiffersFromBuild("63.0.0.9652", "63.0.0.9652+57189d37c84bb03b86b8904d93cc", "64.0.0.9700"));
        Assert.False(NexoSdkSynchronizer.DiffersFromBuild("63.0.0.9652", "63.0.0.9652", "unknown", null));
    }

    [Theory]
    [InlineData("unknown", "64.0.0.9700")]
    [InlineData(null, "64.0.0.9700")]
    [InlineData("63.0.0.9652", "unknown")]
    [InlineData("63.0.0.9652", null)]
    public void WithoutBothVersionsThereIsNoVerdict(string? built, string? other)
    {
        Assert.Null(NexoSdkSynchronizer.DiffersFromBuild(built, other));
    }
}
