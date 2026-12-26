using System.Text.Json.Serialization;

namespace NexoSferaApi.Models.Responses;

public class ApiResponse<T>
{
    public bool Success { get; set; }
    public T? Data { get; set; }
    public string? Message { get; set; }
    public List<string>? Errors { get; set; }

    /// <summary>
    /// A stable code of the refusal, for clients that act on it instead of the message. Only the endpoints that say so set
    /// it (<c>POST /api/payments/bank/bp|bw</c>: <c>vat_amount_required</c>; every 400 of
    /// <see cref="Helpers.VatTransferRules"/>); absent everywhere else.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Code { get; set; }

    /// <summary>
    /// Whether Nexo saved what the request writes, on the endpoints that say so (<c>POST /api/customers</c>,
    /// <c>PUT /api/customers/{id}</c>, <c>PUT /api/documents/{id}/party</c>, <c>POST /api/documents/{id}/cancel</c>,
    /// <c>DELETE /api/documents/{id}</c>, <c>POST /api/warehouse-documents/mm</c>, <c>POST /api/ksef/inbox/{id}/link</c>): true = saved (with 500: saved, but not as requested; fix the card in Subiekt),
    /// false = nothing was saved (also every 400, 404, 409 and <c>validateOnly</c>). Absent: not stated; after an
    /// unexpected 500 it is unknown, so check the record with a GET.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Saved { get; set; }

    public static ApiResponse<T> Ok(T data, string? message = null)
    {
        return new ApiResponse<T>
        {
            Success = true,
            Data = data,
            Message = message
        };
    }

    public static ApiResponse<T> Error(string message, List<string>? errors = null)
    {
        return new ApiResponse<T>
        {
            Success = false,
            Message = message,
            Errors = errors
        };
    }
}

public class PagedResponse<T>
{
    public bool Success { get; set; } = true;
    public List<T> Data { get; set; } = new();
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalCount { get; set; }
    public int TotalPages => (int)Math.Ceiling((double)TotalCount / PageSize);
    public bool HasNextPage => Page < TotalPages;
    public bool HasPreviousPage => Page > 1;
}
