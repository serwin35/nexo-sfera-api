using System.Reflection;
using InsERT.Moria.Numeracja;
using Microsoft.Extensions.Logging.Abstractions;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// What a refused document does with its reserved number (<see cref="ReservedNumberRelease"/>): <c>ZwolnijNumer()</c>, and
/// a failure of it never replaces the refusal the client is to get. When it runs is in <see cref="NumberReservationTests"/>.
/// </summary>
public sealed class ReservedNumberReleaseTests
{
    [Fact]
    public void ARefusedDocumentGivesItsNumberBack()
    {
        var document = Document(out var calls);

        using (var reservation = new NumberReservation(() => ReservedNumberRelease.Release(document, "WZ", NullLogger.Instance)))
        {
            reservation.Reserved();
        }

        Assert.Equal(new[] { nameof(IObiektNumerowany.ZwolnijNumer) }, calls.Names);
    }

    [Fact]
    public void ASavedDocumentIsNotAskedForItsNumber()
    {
        var document = Document(out var calls);

        using (var reservation = new NumberReservation(() => ReservedNumberRelease.Release(document, "WZ", NullLogger.Instance)))
        {
            reservation.Reserved();
            reservation.SaveAttempted();
            reservation.Saved();
        }

        Assert.Empty(calls.Names);
    }

    [Fact]
    public void AFailedReleaseIsOnlyLogged()
    {
        var document = Document(out var calls);
        calls.Failure = new InvalidOperationException("numbering is locked");

        ReservedNumberRelease.Release(document, "WZ", NullLogger.Instance);

        Assert.Single(calls.Names);
    }

    [Fact]
    public void ADocumentWithoutANumberIsLeftAlone() =>
        ReservedNumberRelease.Release(new object(), "WZ", NullLogger.Instance);

    private static IObiektNumerowany Document(out RecordingProxy calls)
    {
        var document = DispatchProxy.Create<IObiektNumerowany, RecordingProxy>();
        calls = (RecordingProxy)(object)document;
        return document;
    }

    public class RecordingProxy : DispatchProxy
    {
        internal List<string> Names { get; } = new();

        internal Exception? Failure { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Names.Add(targetMethod!.Name);
            if (Failure != null) throw Failure;
            return null;
        }
    }
}
