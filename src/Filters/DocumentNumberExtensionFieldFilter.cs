using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Responses;

namespace NexoSferaApi.Filters;

/// <summary>
/// Refuses a JSON body with a top-level <c>documentNumberExtension</c> on every action without
/// <see cref="AppliesDocumentNumberExtensionAttribute"/>: the request models of several endpoints share the property,
/// and a receipt would otherwise take its stated number without the extension, in another counter. Same rules as
/// <see cref="DocumentNumberFieldFilter"/>, an explicit null included.
/// </summary>
public sealed class DocumentNumberExtensionFieldFilter : IAsyncResourceFilter, IOrderedFilter
{
    public int Order => 1002;

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var request = context.HttpContext.Request;
        if (DocumentNumberFieldFilter.IsWrite(request.Method) && DocumentNumberFieldFilter.IsJson(request.ContentType)
            && !context.ActionDescriptor.EndpointMetadata.OfType<AppliesDocumentNumberExtensionAttribute>().Any())
        {
            request.EnableBuffering();
            string body;
            using (var reader = new StreamReader(request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: true,
                       bufferSize: 4096, leaveOpen: true))
            {
                body = await reader.ReadToEndAsync(context.HttpContext.RequestAborted);
            }

            request.Body.Position = 0;
            if (DocumentNumberFieldFilter.HasTopLevelField(body, DocumentNumberExtension.Field))
            {
                context.Result = new BadRequestObjectResult(ApiResponse<object>.Error(
                    DocumentNumberExtension.Unsupported, new List<string> { DocumentNumberExtension.Unsupported }));
                return;
            }
        }

        await next();
    }
}
