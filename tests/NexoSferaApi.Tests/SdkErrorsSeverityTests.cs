using System.Reflection;
using InsERT.Mox.ObiektyBiznesowe;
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

    private sealed class NotSet : DataErrorBase
    {
        public override string ToString() => "not set";
    }

    private sealed class AmountError : DataErrorBase
    {
        public override string ToString() => "wrong amount";
    }

    [DefaultSeverity(DataErrorSeverity.Warning)]
    private sealed class SettlementWarning : DataErrorBase
    {
        public override string ToString() => "a warning";
    }

    [DefaultSeverity(DataErrorSeverity.Warning)]
    private sealed class SharedTextWarning : DataErrorBase
    {
        public override string ToString() => "same text";
    }

    private sealed class SharedTextError : DataErrorBase
    {
        public override string ToString() => "same text";
    }

    private static IObiektBiznesowy BusinessObject(params DataErrorInfo[] entities)
    {
        var proxy = DispatchProxy.Create<IObiektBiznesowy, BusinessObjectStub>();
        ((BusinessObjectStub)(object)proxy).Entities.AddRange(entities);
        return proxy;
    }

    [Fact]
    public void AWarningLeftBesideAnIgnoredMemberIsANote()
    {
        // The compensation dry run: WalutaWartosci is filled only on save, so its "not set" is ignored.
        var compensation = new DataErrorInfo();
        compensation.AddError(new NotSet(), "WalutaWartosci");
        compensation.AddError(new SettlementWarning());

        var (blocking, notes) = SdkErrors.BySeverity(BusinessObject(compensation), new[] { "WalutaWartosci" });

        Assert.Empty(blocking);
        Assert.Equal(new[] { "a warning" }, notes);
    }

    [Fact]
    public void AnotherErrorBesideAnIgnoredMemberBlocks()
    {
        var compensation = new DataErrorInfo();
        compensation.AddError(new NotSet(), "WalutaWartosci");
        compensation.AddError(new AmountError(), "Kwota");

        var (blocking, _) = SdkErrors.BySeverity(BusinessObject(compensation), new[] { "WalutaWartosci" });

        Assert.Equal(new[] { "Kwota: wrong amount" }, blocking);
    }

    [Fact]
    public void AnErrorWithAWarningsTextStillBlocks()
    {
        var first = new DataErrorInfo();
        first.AddError(new SharedTextWarning());
        var second = new DataErrorInfo();
        second.AddError(new SharedTextError());

        var (blocking, notes) = SdkErrors.BySeverity(BusinessObject(first, second), Array.Empty<string>());

        Assert.Equal(new[] { "same text" }, blocking);
        Assert.Empty(notes);
    }

    [Fact]
    public void AWarningBaseDoesNotMakeItsUnmarkedSubtypeAWarning()
    {
        // As in SDK 63: InsERT.Moria.Deklaracje.*Blad types derive from a Warning-marked base and are errors for Nexo.
        Assert.True(SdkErrors.Blocks(new InheritedWarning()));
    }
}

/// <summary>An <c>IObiektBiznesowy</c> that only answers <c>Bledy</c>, with real <c>DataErrorInfo</c> entities.</summary>
public class BusinessObjectStub : DispatchProxy
{
    public List<ITypedDataErrorInfo> Entities { get; } = new();

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        => targetMethod?.Name == "get_Bledy" ? Entities : throw new NotSupportedException(targetMethod?.Name);
}
