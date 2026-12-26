using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using NexoSferaApi.Models.Responses;

namespace NexoSferaApi.Filters;

/// <summary>
/// Marks an action whose every 400 has a <c>code</c> (<see cref="ApiResponse{T}.Code"/>). A request refused before the action
/// runs gets <see cref="Code"/> too: one ASP.NET cannot bind (a JSON value of the wrong type, an unreadable body) becomes an
/// <see cref="ApiResponse{T}"/> with one message per problem instead of the framework's <c>ValidationProblemDetails</c>, and
/// a field refused by a filter of the whole API (<see cref="RequestBranchFieldFilter"/> and the like) keeps its message.
/// </summary>
/// <remarks>A 400 of the action itself has its own code and is left as it is.</remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class CodesInvalidRequestAttribute(string code) : Attribute, IAlwaysRunResultFilter
{
    /// <summary>The code of a request refused before the action runs.</summary>
    public string Code { get; } = code;

    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Result is not BadRequestObjectResult refused) return;

        if (refused.Value is ValidationProblemDetails)
        {
            var response = ApiResponse<object>.Error("Invalid request", StatesSavedAttribute.Messages(context.ModelState));
            response.Code = Code;
            context.Result = new BadRequestObjectResult(response);
        }
        else if (refused.Value is ApiResponse<object> { Code: null } fromFilter)
        {
            fromFilter.Code = Code;
        }
    }

    public void OnResultExecuted(ResultExecutedContext context)
    {
    }
}
