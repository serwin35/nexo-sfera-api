using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using NexoSferaApi.Authentication;
using NexoSferaApi.Models.Responses;

namespace NexoSferaApi.Filters;

/// <summary>
/// Requires <see cref="AdminKeyPolicy"/> (403 otherwise). A resource filter ordered after
/// <see cref="ConfigurationFlagAttribute"/>, not <c>[Authorize(Policy = ...)]</c>: authorization filters run before
/// resource filters, so a disabled endpoint would answer 403 instead of the 404 that hides it.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class AdminKeyAttribute : Attribute, IAsyncResourceFilter, IOrderedFilter
{
    /// <summary>After <see cref="ConfigurationFlagAttribute"/> (order 0).</summary>
    public int Order => 1;

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var authorization = context.HttpContext.RequestServices.GetRequiredService<IAuthorizationService>();
        var result = await authorization.AuthorizeAsync(context.HttpContext.User, AdminKeyPolicy.Name);
        if (!result.Succeeded)
        {
            context.Result = new ObjectResult(ApiResponse<object>.Error(
                "This endpoint needs a bridge-admin API key (ApiKeys:Keys entry with IsAdmin: true)."))
            {
                StatusCode = StatusCodes.Status403Forbidden,
            };
            return;
        }

        await next();
    }
}
