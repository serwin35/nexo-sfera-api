using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using NexoSferaApi.Mcp.Tools;
using NexoSferaApi.Services;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// The items of the MCP document tools: one that cannot be written exactly as sent refuses the call before anything
/// reaches Nexo. An item without a product was skipped and an unknown field was left out, and the document was created.
/// The matching of the items to cards is in <c>NexoSferaApi.PortableTests/RefusedBeforeSaveTests</c>.
/// </summary>
public sealed class McpDocumentToolsTests
{
    [Theory]
    [InlineData("CreateSalesInvoice", "Sales invoice not created; nothing was saved")]
    [InlineData("CreateReceipt", "Receipt not created; nothing was saved")]
    [InlineData("CreateCustomerOrder", "Customer order not created; nothing was saved")]
    public async Task AnItemThatCannotBeWrittenRefusesTheDocument(string tool, string error)
    {
        var answer = await Call(tool,
            "[{\"productSymbol\":\"A\",\"quantity\":1},{\"quantity\":1},{\"productSymbol\":\"B\",\"quantity\":0,\"priceNet\":-1}]");

        Assert.Equal(error, answer.Error);
        Assert.Equal(
            $"items[1]: productId or productSymbol is required (productEan is not looked up by {tool}). " +
            "items[2].quantity: must be greater than 0. items[2]: a price must not be negative.",
            answer.Detail);
    }

    [Theory]
    [InlineData("CreateSalesInvoice", "unit", "\"opak\"")]
    [InlineData("CreateReceipt", "discountPercent", "10")]
    [InlineData("CreateCustomerOrder", "priceGross", "123")]
    public async Task AnItemFieldTheToolDoesNotWriteRefusesTheDocument(string tool, string field, string value)
    {
        var answer = await Call(tool, $"[{{\"productSymbol\":\"A\",\"quantity\":1,\"{field}\":{value}}}]");

        Assert.Equal("Invalid items JSON format", answer.Error);
        Assert.Contains(field, answer.Detail);
    }

    private static async Task<(string? Error, string? Detail)> Call(string tool, string items)
    {
        var tools = new DocumentTools(DispatchProxy.Create<ISferaService, SferaServiceProxy>(), NullLogger<DocumentTools>.Instance,
            new HttpContextAccessor());
        var json = tool switch
        {
            "CreateSalesInvoice" => await tools.CreateSalesInvoice(customerId: 7, items: items),
            "CreateReceipt" => await tools.CreateReceipt(items),
            "CreateCustomerOrder" => await tools.CreateCustomerOrder(customerId: 7, items: items),
            _ => throw new ArgumentOutOfRangeException(nameof(tool), tool, null),
        };

        using var answer = JsonDocument.Parse(json);
        Assert.False(answer.RootElement.GetProperty("success").GetBoolean());
        return (answer.RootElement.GetProperty("error").GetString(), answer.RootElement.GetProperty("detail").GetString());
    }
}
