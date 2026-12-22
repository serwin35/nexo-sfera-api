using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using NexoSferaApi.Filters;
using NexoSferaApi.Models.Responses;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// A request ASP.NET refuses before <c>POST</c> or <c>PUT /api/customers</c> runs is answered as the action's own 400,
/// with <c>saved: false</c> (<see cref="StatesSavedAttribute"/>); every other action keeps the framework's answer.
/// </summary>
public sealed class StatesSavedAttributeTests
{
    private static readonly IActionResult Fallback = new ObjectResult("framework") { StatusCode = 400 };

    private static ActionContext Context(ModelStateDictionary modelState, params object[] metadata) =>
        new(new DefaultHttpContext(), new RouteData(), new ActionDescriptor { EndpointMetadata = metadata.ToList() }, modelState);

    private static ModelStateDictionary Invalid()
    {
        var modelState = new ModelStateDictionary();
        modelState.AddModelError("ShortName", "The ShortName field is required.");
        modelState.AddModelError("$.address.city", "The JSON value could not be converted to System.String.");
        modelState.AddModelError("NIP", "The field NIP must be a string or array type with a maximum length of '13'.");
        return modelState;
    }

    [Fact]
    public void AMarkedActionAnswersApiResponseWithSavedFalse()
    {
        var result = StatesSavedAttribute.InvalidModelResponse(Context(Invalid(), new StatesSavedAttribute()), _ => Fallback);

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        var body = Assert.IsType<ApiResponse<object>>(badRequest.Value);
        Assert.False(body.Success);
        Assert.False(body.Saved);
        Assert.Equal(StatesSavedAttribute.InvalidRequestMessage, body.Message);
        Assert.Equal(new[]
        {
            "address.city: The JSON value could not be converted to System.String.",
            "nip: The field NIP must be a string or array type with a maximum length of '13'.",
            "shortName: The ShortName field is required.",
        }, body.Errors);
    }

    [Fact]
    public void AnyOtherActionKeepsTheFrameworksAnswer()
    {
        Assert.Same(Fallback, StatesSavedAttribute.InvalidModelResponse(Context(Invalid()), _ => Fallback));
    }

    /// <summary>Only the exception of a binder comes without a message; its text is technical (COD-3133).</summary>
    [Fact]
    public void AnErrorWithoutAMessageDoesNotGiveTheTextOfItsException()
    {
        var modelState = new ModelStateDictionary();
        modelState.AddModelError("$", new InvalidOperationException("unreadable body"), new EmptyModelMetadataProvider().GetMetadataForType(typeof(object)));

        Assert.Equal(new[] { "invalid value" }, StatesSavedAttribute.Messages(modelState));
    }

    [Theory]
    [InlineData("$.address.postalCode", "address.postalCode")]
    [InlineData("ShortName", "shortName")]
    [InlineData("Address.City", "address.city")]
    [InlineData("NIP", "nip")]
    [InlineData("$", "")]
    [InlineData("request", "request")]
    public void ModelStateKeysAreNamedAsTheJsonFields(string key, string field)
    {
        Assert.Equal(field, StatesSavedAttribute.FieldName(key));
    }
}
