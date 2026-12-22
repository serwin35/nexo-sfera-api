using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using NexoSferaApi.Models.Responses;

namespace NexoSferaApi.Filters;

/// <summary>
/// Marks a write action whose every answer states <c>saved</c> (<see cref="ApiResponse{T}.Saved"/>): <c>POST</c> and
/// <c>PUT /api/customers</c>, <c>PUT /api/documents/{id}/party</c>, <c>POST /api/documents/{id}/cancel</c>,
/// <c>DELETE /api/documents/{id}</c>, <c>POST /api/warehouse-documents/mm</c> and <c>POST /api/ksef/inbox/{id}/link</c>. A request ASP.NET refuses before the action runs (a DataAnnotations limit, a JSON value of
/// the wrong type, an unreadable body) is answered by <see cref="InvalidModelResponse"/> as the action's own 400:
/// <see cref="ApiResponse{T}"/> with <c>saved: false</c> and one message per problem, not the framework's
/// <c>ValidationProblemDetails</c> without <c>saved</c>.
/// </summary>
/// <remarks>
/// Every other action keeps the framework's answer: callers that read <c>title</c> or the <c>errors</c> object of a
/// <c>ValidationProblemDetails</c> elsewhere see no change.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class StatesSavedAttribute : Attribute
{
    /// <summary>The <c>message</c> of a request refused by model validation.</summary>
    public const string InvalidRequestMessage = "Invalid request; nothing was saved";

    /// <summary>
    /// The 400 of an invalid model: for an action with this attribute an <see cref="ApiResponse{T}"/> with
    /// <c>saved: false</c>, else <paramref name="fallback"/> (the framework's default factory).
    /// </summary>
    public static IActionResult InvalidModelResponse(ActionContext context, Func<ActionContext, IActionResult> fallback)
    {
        if (!context.ActionDescriptor.EndpointMetadata.OfType<StatesSavedAttribute>().Any())
        {
            return fallback(context);
        }

        return new BadRequestObjectResult(new ApiResponse<object>
        {
            Success = false,
            Message = InvalidRequestMessage,
            Errors = Messages(context.ModelState),
            Saved = false,
        });
    }

    /// <summary>
    /// One message per model error, "field: message", the field as the JSON names it: <c>$.address.city</c> →
    /// <c>address.city</c>, <c>ShortName</c> → <c>shortName</c>, <c>NIP</c> → <c>nip</c>. An error without a message
    /// gives its exception's message.
    /// </summary>
    public static List<string> Messages(ModelStateDictionary modelState) =>
        modelState
            .Where(entry => entry.Value is { Errors.Count: > 0 })
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .SelectMany(entry => entry.Value!.Errors.Select(error =>
            {
                var text = string.IsNullOrWhiteSpace(error.ErrorMessage)
                    ? error.Exception?.Message ?? "invalid value"
                    : error.ErrorMessage;
                var field = FieldName(entry.Key);
                return field.Length == 0 ? text : $"{field}: {text}";
            }))
            .ToList();

    /// <summary>A model state key as the JSON field: no <c>$.</c> prefix, each segment camelCase (<c>NIP</c> → <c>nip</c>).</summary>
    public static string FieldName(string key)
    {
        var path = key.StartsWith("$.", StringComparison.Ordinal) ? key[2..] : key == "$" ? string.Empty : key;
        return string.Join(".", path.Split('.').Select(JsonNamingPolicy.CamelCase.ConvertName));
    }
}
