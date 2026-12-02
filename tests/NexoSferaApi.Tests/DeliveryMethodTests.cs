using System.Text.Json;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// The delivery method of a customer order (COD-3974): <c>POST</c> never fails on an unknown id (the ZK is created
/// without a method), <c>PUT</c> refuses it before anything is written, and a request without the field changes nothing.
/// </summary>
public sealed class DeliveryMethodTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private sealed class Method
    {
        public int Id { get; init; }
    }

    /// <summary>The <c>Dokument.SposobDostawy</c> write of <c>DeliveryMethods.Apply</c>, as plain state.</summary>
    private sealed class FakeOrder
    {
        // The default Subiekt puts on a ZK when its recipient is set.
        public Method? Stored { get; private set; } = new() { Id = 99 };
        public int Writes { get; private set; }

        public string? Apply(int? requested, Method? found, bool refuseUnknown) =>
            DeliveryMethods.Apply(requested, found, method =>
            {
                Writes++;
                Stored = method;
            }, refuseUnknown);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SetsAnActiveMethod(bool refuseUnknown)
    {
        var order = new FakeOrder();
        var method = new Method { Id = 7 };

        Assert.Null(order.Apply(7, method, refuseUnknown));
        Assert.Same(method, order.Stored);
        Assert.Equal(1, order.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithoutTheFieldTheMethodIsNotTouched(bool refuseUnknown)
    {
        var order = new FakeOrder();

        Assert.Null(order.Apply(null, null, refuseUnknown));
        Assert.Equal(99, order.Stored?.Id);
        Assert.Equal(0, order.Writes);
    }

    [Fact]
    public void CreateLeavesTheOrderWithoutAMethodForAnUnknownId()
    {
        var order = new FakeOrder();

        var note = order.Apply(12, null, refuseUnknown: false);

        Assert.Equal(DeliveryMethods.UnknownMessage(12), note);
        Assert.Null(order.Stored);
        Assert.Equal(1, order.Writes);
    }

    [Fact]
    public void UpdateRefusesAnUnknownIdWithoutWriting()
    {
        var order = new FakeOrder();

        var error = order.Apply(12, null, refuseUnknown: true);

        Assert.Equal(DeliveryMethods.UnknownMessage(12), error);
        Assert.Equal(99, order.Stored?.Id);
        Assert.Equal(0, order.Writes);
    }

    [Fact]
    public void TheMessageNamesTheFieldAndTheId()
    {
        var message = DeliveryMethods.UnknownMessage(12);

        Assert.StartsWith("deliveryMethodId: ", message);
        Assert.Contains("12", message);
    }

    [Fact]
    public void BothRequestsReadTheOptionalField()
    {
        var create = JsonSerializer.Deserialize<CreateCustomerOrderRequest>("""{"deliveryMethodId":7,"items":[]}""", Web)!;
        var update = JsonSerializer.Deserialize<UpdateCustomerOrderRequest>("""{"deliveryMethodId":8}""", Web)!;
        var legacyCreate = JsonSerializer.Deserialize<CreateCustomerOrderRequest>("""{"items":[]}""", Web)!;
        var legacyUpdate = JsonSerializer.Deserialize<UpdateCustomerOrderRequest>("""{"notes":"x"}""", Web)!;

        Assert.Equal(7, create.DeliveryMethodId);
        Assert.Equal(8, update.DeliveryMethodId);
        Assert.Null(legacyCreate.DeliveryMethodId);
        Assert.Null(legacyUpdate.DeliveryMethodId);
    }

    [Fact]
    public void TheOrderResponseAlwaysCarriesTheDeliveryMethodKeys()
    {
        // A client tells a bridge without this field (key absent) from an order without a method (null).
        var json = JsonSerializer.Serialize(new CustomerOrderDto(), Web);

        using var document = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("deliveryMethodId").ValueKind);
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("deliveryMethodName").ValueKind);
    }

    [Fact]
    public void TheDictionaryItemHasIdNameAndIsActive()
    {
        var json = JsonSerializer.Serialize(new DeliveryMethodDto { Id = 3, Name = "Paczkomat", IsActive = true }, Web);

        Assert.Equal("""{"id":3,"name":"Paczkomat","isActive":true}""", json);
    }
}
