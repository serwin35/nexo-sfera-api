using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using Microsoft.AspNetCore.Mvc;
using NexoSferaApi.Models.Responses;

namespace NexoSferaApi.Helpers;

/// <summary>
/// <c>GET by-number/{number}</c> of documents, offers and customer orders: the document whose full number
/// (<c>NumerWewnetrzny.PelnaSygnatura</c>) is the number asked for, never one whose number merely contains it.
/// </summary>
/// <remarks>
/// <para>
/// The lookups used to take the first document whose number contained the text (documents, offers) or the first exact
/// one (customer orders), from a scan of the whole table, so <c>FS 2024/07/7</c> could return <c>FS 2024/07/77</c>, and a
/// failed scan read as "not found". Now one typed SQL query per request, and a failed query is an error (500), not a 404.
/// </para>
/// <para>
/// Nexo writes numbers in upper case (the configuration's symbol; a manual extension is upper-cased, see
/// <see cref="DocumentNumberExtension"/>) and the database compares text ignoring case, so the comparison ignores letter
/// case and surrounding blanks, nothing else. More than one match is a conflict (409 with the ids), never a pick. A
/// document outside the API key's branches is not a candidate (<see cref="RequestBranch.Grants"/>): it is answered as one
/// Nexo does not hold.
/// </para>
/// <para>
/// A number holds '/', which a path segment carries as <c>%2F</c>; ASP.NET Core leaves exactly that escape undecoded in a
/// route value, so <see cref="Normalize"/> reads it as '/'. Send <c>FS%202024%2F07%2F7</c> for <c>FS 2024/07/7</c>.
/// </para>
/// </remarks>
public static class DocumentByNumber
{
    /// <summary>The lookups that compare the full number exactly; <c>GET /api/documents/capabilities</c> → <c>numberLookup</c>.</summary>
    public static readonly IReadOnlyList<string> SupportedEndpoints = new[]
    {
        "/api/documents/by-number/{number}",
        "/api/offers/by-number/{number}",
        "/api/customer-orders/by-number/{number}",
    };

    /// <summary>The refusal of a blank number (400).</summary>
    public const string Blank = "number: must not be blank; send the full document number, e.g. FS%202024%2F07%2F7.";

    /// <summary>What a lookup kind is called in messages and which documents it takes.</summary>
    public enum Kind
    {
        /// <summary>Any document (<c>/api/documents</c>).</summary>
        Document,

        /// <summary>Offers (<c>DokumentOE</c>, <c>/api/offers</c>).</summary>
        Offer,

        /// <summary>Customer orders (<c>DokumentZK</c>, <c>/api/customer-orders</c>).</summary>
        CustomerOrder,
    }

    /// <summary>A document carrying the number in some letter case: its id, number and branch symbol.</summary>
    public sealed record Candidate(int Id, string? Number, string? Branch);

    public enum Status
    {
        Found,
        NotFound,
        Ambiguous,
    }

    /// <summary>The result: the one id when found, the matches when several.</summary>
    public sealed record Lookup(Status Status, int? Id, IReadOnlyList<Candidate> Matches);

    /// <summary>
    /// The number from the route: <c>%2F</c> read as '/', blanks around it removed. Null when nothing is left.
    /// </summary>
    public static string? Normalize(string? routeValue)
    {
        if (routeValue == null)
        {
            return null;
        }

        var number = routeValue.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase).Trim();
        return number.Length == 0 ? null : number;
    }

    /// <summary>
    /// The decision on the documents the query returned: those whose full number equals <paramref name="number"/> (letter
    /// case and surrounding blanks ignored) in a branch the key was granted (<paramref name="grantedBranches"/>; empty: no
    /// limit). One: found. None: not found. Several: ambiguous, listed by id.
    /// </summary>
    public static Lookup Decide(string number, IEnumerable<Candidate> candidates, IReadOnlyCollection<string> grantedBranches)
    {
        var matches = candidates
            .Where(c => c.Number != null && string.Equals(c.Number.Trim(), number, StringComparison.OrdinalIgnoreCase))
            .Where(c => RequestBranch.Grants(grantedBranches, c.Branch))
            .GroupBy(c => c.Id)
            .Select(g => g.First())
            .OrderBy(c => c.Id)
            .ToList();

        return matches.Count switch
        {
            0 => new Lookup(Status.NotFound, null, matches),
            1 => new Lookup(Status.Found, matches[0].Id, matches),
            _ => new Lookup(Status.Ambiguous, null, matches),
        };
    }

    /// <summary>The answer for a number no document of the key's branches carries (404), the same for a key with or without branches.</summary>
    public static string NotFound(Kind kind, string number) =>
        $"{Name(kind)} {number}: not found (the full number is compared exactly, ignoring letter case), " +
        "or not in a branch this API key was granted.";

    /// <summary>The answer for a number several documents carry (409).</summary>
    public static string Ambiguous(Kind kind, string number, int count) =>
        $"{Name(kind)} number {number} is carried by {count} documents; nothing was picked. Read the one you mean by id.";

    /// <summary>One line per match of an ambiguous number.</summary>
    public static List<string> Describe(IEnumerable<Candidate> matches) =>
        matches.Select(m => $"id {m.Id}: {m.Number}" + (m.Branch == null ? string.Empty : $" (branch {m.Branch})")).ToList();

    /// <summary>
    /// The documents of <paramref name="kind"/> with <paramref name="number"/> (database comparison: any letter case), by
    /// id, all of them: the branch filter comes after (<see cref="Decide"/>), so no cap may drop a granted document behind
    /// others the key cannot see. An exact full number is carried by a handful of documents at most. Throws when the query
    /// fails: a failure is never read as "not found". Must run on the SDK thread.
    /// </summary>
    public static List<Dokument> Find(Uchwyt sfera, Kind kind, string number) => kind switch
    {
        Kind.Offer => sfera.Oferty().Dane.Wszystkie()
            .Where(d => d.NumerWewnetrzny.PelnaSygnatura == number)
            .OrderBy(d => d.Id).ToList<Dokument>(),
        Kind.CustomerOrder => sfera.ZamowieniaOdKlientow().Dane.Wszystkie()
            .Where(d => d.NumerWewnetrzny.PelnaSygnatura == number)
            .OrderBy(d => d.Id).ToList<Dokument>(),
        _ => sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.NumerWewnetrzny.PelnaSygnatura == number)
            .OrderBy(d => d.Id).ToList(),
    };

    /// <summary>
    /// The HTTP answer of a lookup: 200 with <paramref name="data"/> (the found document mapped), 409 listing the matches,
    /// or 404.
    /// </summary>
    public static ObjectResult Answer<T>(Lookup lookup, Kind kind, string number, T? data) where T : class =>
        lookup.Status switch
        {
            Status.Found when data != null => new OkObjectResult(ApiResponse<T>.Ok(data)),
            Status.Ambiguous => new ConflictObjectResult(ApiResponse<T>.Error(
                Ambiguous(kind, number, lookup.Matches.Count), Describe(lookup.Matches))),
            _ => new NotFoundObjectResult(ApiResponse<T>.Error(NotFound(kind, number))),
        };

    /// <summary>The candidate of a loaded document: id, full number and branch symbol (<see cref="DocumentBranch.Read"/>).</summary>
    public static Candidate CandidateOf(Dokument document) =>
        new(document.Id, SdkMember.Text(() => document.NumerWewnetrzny.PelnaSygnatura), DocumentBranch.Read(document).Symbol);

    private static string Name(Kind kind) => kind switch
    {
        Kind.Offer => "Offer",
        Kind.CustomerOrder => "Customer order",
        _ => "Document",
    };
}
