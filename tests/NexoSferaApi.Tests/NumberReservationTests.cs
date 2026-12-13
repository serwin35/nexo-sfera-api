using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// A number reserved for a new document (<c>ZarezerwujNumer</c>) is given back only when the document is surely not
/// saved: on a refusal before <c>Zapisz()</c> or when <c>Zapisz()</c> returns false. When <c>Zapisz()</c> throws, the
/// commit may have happened, so the number stays: given back under a saved document, it could be taken twice.
/// </summary>
public sealed class NumberReservationTests
{
    [Fact]
    public void ANumberReservedForADocumentThatNeverReachedTheSaveIsGivenBack()
    {
        var released = 0;
        using (var reservation = new NumberReservation(() => released++))
        {
            reservation.Reserved();
        }

        Assert.Equal(1, released);
    }

    [Fact]
    public void NothingIsGivenBackWithoutAReservation()
    {
        var released = 0;
        using (var reservation = new NumberReservation(() => released++))
        {
            reservation.SaveAttempted();
            reservation.NotSaved();
        }

        Assert.Equal(0, released);
    }

    [Fact]
    public void ASavedDocumentKeepsItsNumber()
    {
        var released = 0;
        using (var reservation = new NumberReservation(() => released++))
        {
            reservation.Reserved();
            reservation.SaveAttempted();
            reservation.Saved();
        }

        Assert.Equal(0, released);
    }

    [Fact]
    public void ASaveNexoRefusedGivesTheNumberBack()
    {
        var released = 0;
        using (var reservation = new NumberReservation(() => released++))
        {
            reservation.Reserved();
            reservation.SaveAttempted();
            reservation.NotSaved();
        }

        Assert.Equal(1, released);
    }

    [Fact]
    public void ASaveThatThrewKeepsTheNumber()
    {
        var released = 0;
        void SaveThatThrows()
        {
            using var reservation = new NumberReservation(() => released++);
            reservation.Reserved();
            reservation.SaveAttempted();
            throw new InvalidOperationException("Zapisz() threw after the commit");
        }

        Assert.Throws<InvalidOperationException>(SaveThatThrows);
        Assert.Equal(0, released);
    }

    [Fact]
    public void TheNumberIsGivenBackOnce()
    {
        var released = 0;
        var reservation = new NumberReservation(() => released++);
        reservation.Reserved();

        reservation.Dispose();
        reservation.Dispose();

        Assert.Equal(1, released);
    }

    [Fact]
    public void AnUnknownOutcomeNamesTheKeptNumberAndWhereToLookItUp()
    {
        var failure = new SaveOutcomeUnknownException("the sales invoice", "FS 2024/06/24", new[] { "Nexo: a message" },
            new TimeoutException("SQL timeout"));

        Assert.Equal(
            "Saving the sales invoice threw: the outcome is unknown, it may be saved as FS 2024/06/24. Check GET " +
            "/api/documents/by-number/FS%202024%2F06%2F24 before retrying; the number is kept, not given back.",
            failure.Message);
        Assert.Equal("FS 2024/06/24", failure.Number);
        Assert.Equal(new[] { "number: FS 2024/06/24 (kept)", "Zapisz() threw; the details are in the bridge log.", "Nexo: a message" },
            failure.Errors);
        Assert.IsType<TimeoutException>(failure.InnerException);
    }

    [Fact]
    public void AnUnknownOutcomeWithoutAReservedNumberPointsToTheDocumentList()
    {
        var failure = new SaveOutcomeUnknownException("the customer order", null, Array.Empty<string>(), new TimeoutException());

        Assert.Equal(
            "Saving the customer order threw: the outcome is unknown, it may be saved. Check GET /api/documents before retrying.",
            failure.Message);
        Assert.Null(failure.Number);
        Assert.Equal(new[] { "Zapisz() threw; the details are in the bridge log." }, failure.Errors);
    }
}
