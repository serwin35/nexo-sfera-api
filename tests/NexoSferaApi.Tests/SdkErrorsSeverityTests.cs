using InsERT.Mox.Validation;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// A check before <c>Zapisz()</c> refuses only on what stops the save. Nexo marks warnings and info with
/// <c>[DefaultSeverity]</c> on the entry's type; SDK 63 adds such warnings to settlements and bank operations
/// (KSeF collective identifier).
/// </summary>
public sealed class SdkErrorsSeverityTests
{
    [DefaultSeverity(DataErrorSeverity.Warning)]
    private sealed class Warning : DataErrorBase
    {
    }

    [DefaultSeverity(DataErrorSeverity.Info)]
    private sealed class Info : DataErrorBase
    {
    }

    [DefaultSeverity(DataErrorSeverity.Error)]
    private sealed class MarkedError : DataErrorBase
    {
    }

    private sealed class UnmarkedError : DataErrorBase
    {
    }

    [DefaultSeverity(DataErrorSeverity.Warning)]
    private abstract class WarningBase : DataErrorBase
    {
    }

    private sealed class InheritedWarning : WarningBase
    {
    }

    [Fact]
    public void WarningsAndInfoDoNotBlock()
    {
        Assert.False(SdkErrors.Blocks(new Warning()));
        Assert.False(SdkErrors.Blocks(new Info()));
        Assert.False(SdkErrors.Blocks(new InheritedWarning()));
    }

    [Fact]
    public void ErrorsAndUnmarkedEntriesBlock()
    {
        Assert.True(SdkErrors.Blocks(new MarkedError()));
        Assert.True(SdkErrors.Blocks(new UnmarkedError()));
        Assert.True(SdkErrors.Blocks(null));
    }
}
