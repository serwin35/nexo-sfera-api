using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.PortableTests;

/// <summary>
/// Request fields an endpoint does not write (<see cref="UnappliedFields"/>): each one sent is refused by its name, and a
/// field left out, blank or false asks for nothing.
/// </summary>
public sealed class UnappliedFieldsTests
{
    private const string Endpoint = "POST /api/documents/purchase-invoice";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("PLN")]
    [InlineData("pln")]
    [InlineData(" PLN ")]
    public void NoCurrencyAndPlnPass(string? currency)
    {
        Assert.Empty(UnappliedFields.Check(Endpoint, currency));
    }

    [Theory]
    [InlineData("EUR")]
    [InlineData(" eur ")]
    [InlineData("PL")]
    public void AnyOtherCurrencyIsRefused(string currency)
    {
        Assert.Equal(
            new[] { $"currency: {currency.Trim()} is not applied by {Endpoint}, which issues in PLN only; leave it out or send PLN." },
            UnappliedFields.Check(Endpoint, currency));
    }

    [Fact]
    public void EveryFieldSentIsNamed()
    {
        var errors = UnappliedFields.Check(Endpoint, "EUR",
            ("paymentMethodId", 2),
            ("paymentMethod", "Przelew"),
            ("dueDate", new DateTime(2026, 12, 30)),
            ("isDeferredPayment", true),
            ("statusId", 0));

        Assert.Equal(
            new[] { "currency", "paymentMethodId", "paymentMethod", "dueDate", "isDeferredPayment", "statusId" },
            errors.Select(error => error[..error.IndexOf(':')]));
        Assert.Equal($"paymentMethod: not applied by {Endpoint}; leave it out.", errors[2]);
    }

    [Fact]
    public void AFieldLeftOutBlankOrFalseAsksForNothing()
    {
        Assert.Empty(UnappliedFields.Check(Endpoint, null,
            ("paymentMethodId", (int?)null),
            ("paymentMethod", " "),
            ("dueDate", (DateTime?)null),
            ("isDeferredPayment", false)));
    }
}
