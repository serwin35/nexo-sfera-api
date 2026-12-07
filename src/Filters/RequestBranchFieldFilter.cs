using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Responses;

namespace NexoSferaApi.Filters;

/// <summary>
/// Refuses a JSON body with a top-level <c>branchSymbol</c> on every action without
/// <see cref="AppliesRequestBranchAttribute"/>: the request models of several endpoints share the property, and an endpoint
/// that ignored it would create the document in the API key's branch. Same rules as <see cref="DocumentNumberFieldFilter"/>,
/// an explicit null included.
/// </summary>
public sealed class RequestBranchFieldFilter : IAsyncResourceFilter, IOrderedFilter
{
    public int Order => 1003;

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var request = context.HttpContext.Request;
        if (DocumentNumberFieldFilter.IsWrite(request.Method) && DocumentNumberFieldFilter.IsJson(request.ContentType)
            && !context.ActionDescriptor.EndpointMetadata.OfType<AppliesRequestBranchAttribute>().Any())
        {
            request.EnableBuffering();
            string body;
            using (var reader = new StreamReader(request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: true,
                       bufferSize: 4096, leaveOpen: true))
            {
                body = await reader.ReadToEndAsync(context.HttpContext.RequestAborted);
            }

            request.Body.Position = 0;
            if (DocumentNumberFieldFilter.HasTopLevelField(body, RequestBranch.Field))
            {
                context.Result = new BadRequestObjectResult(ApiResponse<object>.Error(
                    RequestBranch.Unsupported, new List<string> { RequestBranch.Unsupported }));
                return;
            }
        }

        await next();
    }
}
