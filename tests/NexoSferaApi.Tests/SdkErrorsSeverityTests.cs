using InsERT.Mox.Validation;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// An entry is an error for Nexo when the <c>[DefaultSeverity]</c> on its exact type is Error or missing
/// (<c>ValidationMetadataStore.CreateEntryForType</c> reads it with <c>inherit: false</c>). Used where a check drops
/// some entries and must judge what is left (compensation dry run).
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
    }

    [Fact]
    public void ErrorsAndUnmarkedEntriesBlock()
    {
        Assert.True(SdkErrors.Blocks(new MarkedError()));
        Assert.True(SdkErrors.Blocks(new UnmarkedError()));
        Assert.True(SdkErrors.Blocks(null));
    }

    [Fact]
    public void AWarningBaseDoesNotMakeItsUnmarkedSubtypeAWarning()
    {
        // As in SDK 63: InsERT.Moria.Deklaracje.*Blad types derive from a Warning-marked base and are errors for Nexo.
        Assert.True(SdkErrors.Blocks(new InheritedWarning()));
    }
}
