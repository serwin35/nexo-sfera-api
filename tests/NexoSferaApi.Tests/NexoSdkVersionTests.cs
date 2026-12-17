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
    [Fact]
    public void TheProductVersionTellsTheReleaseWhenTheFileVersionIsStuck()
    {
        var sdk62 = NexoSdkSynchronizer.SdkVersionOf("62.0.0.9537+94af020d8a8fb88644649b3a4eb0", "1.0.0.0");
        var sdk63 = NexoSdkSynchronizer.SdkVersionOf("63.0.0.9652+57189d37c84bb03b86b8904d93cc", "1.0.0.0");

        Assert.Equal(new Version(62, 0, 0, 9537), sdk62);
        Assert.Equal(new Version(63, 0, 0, 9652), sdk63);
        Assert.True(sdk63 > sdk62);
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
}
