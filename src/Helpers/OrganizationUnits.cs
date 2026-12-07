using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The organisational units of my company (Nexo "model organizacyjny"): the head office (<c>Centrala</c>, exactly one)
/// and its branches (<c>Oddzial</c>). Both are a <c>JednostkaOrganizacyjna</c>, and <c>Dokument.MiejsceWprowadzenia</c>
/// points at either. Must run on the SDK thread.
/// </summary>
/// <remarks>
/// <para>
/// SDK 62 / database: <c>JednostkiOrganizacyjne</c> (Id, Symbol, Opis, ...) with <c>JednostkiOrganizacyjne_Centrala</c>
/// (MojaFirma_Id) and <c>JednostkiOrganizacyjne_Oddzial</c> (Nazwa, Centrala_Id, Naglowek_Id, ...). The managers are
/// <c>Centrale()</c> and <c>Oddzialy()</c>; <c>Oddzialy()</c> alone never lists the head office.
/// </para>
/// <para>
/// No table and no SDK member holds an active flag (there is no <c>Aktywny</c>). <see cref="BranchDto.IsActive"/> is
/// therefore true, except a branch whose entity header (<c>NaglowekEncji.Usunieto</c>) says it was deleted.
/// </para>
/// </remarks>
public static class OrganizationUnits
{
    /// <summary>
    /// Symbol of every unit by id, for resolving documents' <c>MiejsceWprowadzeniaId</c>: two small SQL projections (id,
    /// symbol) of the head office and the branches. Meant to be read once per request.
    /// </summary>
    public static Dictionary<int, string> Symbols(Uchwyt sfera)
    {
        var rows = new List<(int Id, string? Symbol)>();
        rows.AddRange(sfera.Centrale().Dane.Wszystkie()
            .Select(c => new { c.Id, c.Symbol })
            .AsEnumerable()
            .Select(c => (c.Id, (string?)c.Symbol)));
        rows.AddRange(sfera.Oddzialy().Dane.Wszystkie()
            .Select(o => new { o.Id, o.Symbol })
            .AsEnumerable()
            .Select(o => (o.Id, (string?)o.Symbol)));
        return SymbolMap(rows);
    }

    /// <summary>Id → symbol; units without a symbol are left out, the first of a repeated id wins.</summary>
    public static Dictionary<int, string> SymbolMap(IEnumerable<(int Id, string? Symbol)> units)
    {
        var map = new Dictionary<int, string>();
        foreach (var (id, symbol) in units)
        {
            if (Symbol(symbol) is { } known)
            {
                map.TryAdd(id, known);
            }
        }

        return map;
    }

    /// <summary>The head office and every branch, head office first (see <see cref="Order"/>).</summary>
    public static List<BranchDto> ReadAll(Uchwyt sfera)
    {
        var units = new List<BranchDto>();
        foreach (var headOffice in sfera.Centrale().Dane.Wszystkie().AsEnumerable())
        {
            units.Add(MapHeadOffice(headOffice));
        }

        foreach (var branch in sfera.Oddzialy().Dane.Wszystkie().AsEnumerable())
        {
            units.Add(MapBranch(branch));
        }

        return Order(units);
    }

    /// <summary>The head office: name and address of my company (<c>Centrala.MojaFirma</c>), no parent, always active.</summary>
    public static BranchDto MapHeadOffice(Centrala headOffice)
    {
        MojaFirma? company = SdkMember.Read(() => headOffice.MojaFirma, null);
        Podmiot? subject = company == null ? null : SdkMember.Read(() => company.Podmiot, null);

        return new BranchDto
        {
            Id = headOffice.Id,
            Symbol = Symbol(SdkMember.Read(() => headOffice.Symbol, null)),
            Name = (subject == null ? null : SdkMember.Text(() => subject.NazwaSkrocona))
                   ?? (company == null ? null : SdkMember.Text(() => company.Nazwa)),
            Address = FormatAddress(subject == null ? null : SdkMember.Read<Adres?>(() => subject.AdresPodstawowy, null)),
            IsActive = true,
            IsHeadOffice = true,
            ParentId = null
        };
    }

    /// <summary>A branch: its name and main address, the head office as parent, active unless deleted.</summary>
    public static BranchDto MapBranch(Oddzial branch)
    {
        Centrala? headOffice = SdkMember.Read(() => branch.Centrala, null);
        NaglowekEncji? header = SdkMember.Read(() => branch.Naglowek, null);

        return new BranchDto
        {
            Id = branch.Id,
            Symbol = Symbol(SdkMember.Read(() => branch.Symbol, null)),
            Name = SdkMember.Text(() => branch.Nazwa),
            Address = FormatAddress(SdkMember.Read<Adres?>(() => branch.Adres, null)),
            IsActive = IsActive(header == null ? null : SdkMember.Read<DateTimeOffset?>(() => header.Usunieto, null)),
            IsHeadOffice = false,
            ParentId = headOffice == null ? null : SdkMember.Read<int?>(() => headOffice.Id, null)
        };
    }

    /// <summary>Head office first, then the branches by symbol (ordinal), then by id.</summary>
    public static List<BranchDto> Order(IEnumerable<BranchDto> units) =>
        units
            .OrderByDescending(u => u.IsHeadOffice)
            .ThenBy(u => u.Symbol ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(u => u.Id)
            .ToList();

    /// <summary>A unit is active unless its entity header has a deletion time.</summary>
    public static bool IsActive(DateTimeOffset? deletedAt) => deletedAt == null;

    /// <summary>The symbol as Nexo stores it; null when empty.</summary>
    public static string? Symbol(string? symbol) => string.IsNullOrEmpty(symbol) ? null : symbol;

    /// <summary>One line for an address entity; null without one. See <see cref="FormatAddress(AddressParts)"/>.</summary>
    public static string? FormatAddress(Adres? address)
    {
        if (address == null)
        {
            return null;
        }

        AdresSzczegoly? details = SdkMember.Read(() => address.Szczegoly, null);
        return FormatAddress(new AddressParts(
            FullLine: SdkMember.Read(() => address.LiniaCalosc, null),
            LinearCurrent: SdkMember.Read(() => address.LiniowyAktualny, false),
            Street: details == null ? null : SdkMember.Read(() => details.Ulica, null),
            BuildingNumber: details == null ? null : SdkMember.Read(() => details.NrDomu, null),
            ApartmentNumber: details == null ? null : SdkMember.Read(() => details.NrLokalu, null),
            PostalCode: details == null ? null : SdkMember.Read(() => details.KodPocztowy, null),
            City: details == null ? null : SdkMember.Read(() => details.Miejscowosc, null),
            PostOffice: details == null ? null : SdkMember.Read(() => details.Poczta, null),
            Line1: SdkMember.Read(() => address.Linia1, null),
            Line2: SdkMember.Read(() => address.Linia2, null),
            Line3: SdkMember.Read(() => address.Linia3, null)));
    }

    /// <summary>The fields of a Nexo address (<c>Adres</c> and its <c>AdresSzczegoly</c>) that make its one-line form.</summary>
    public sealed record AddressParts(
        string? FullLine = null,
        bool LinearCurrent = false,
        string? Street = null,
        string? BuildingNumber = null,
        string? ApartmentNumber = null,
        string? PostalCode = null,
        string? City = null,
        string? PostOffice = null,
        string? Line1 = null,
        string? Line2 = null,
        string? Line3 = null);

    /// <summary>
    /// Nexo's own one-line form (<c>LiniaCalosc</c>, filled when the address is saved) when it has one. Otherwise the
    /// view Nexo marks current (<c>LiniowyAktualny</c>), falling back to the other one: the lines joined with ", ", or
    /// the details as a Polish address, "street building/apartment, postcode city", and without a street "city
    /// building, postcode post office". Null when every part is empty.
    /// </summary>
    public static string? FormatAddress(AddressParts parts)
    {
        if (Clean(parts.FullLine) is { } fullLine)
        {
            return fullLine;
        }

        string? lines = Join(", ", parts.Line1, parts.Line2, parts.Line3);
        string? numbers = Clean(parts.BuildingNumber) is { } building
            ? Clean(parts.ApartmentNumber) is { } apartment ? $"{building}/{apartment}" : building
            : null;
        string? details;
        if (Clean(parts.Street) is { } street)
        {
            details = Join(", ", Join(" ", street, numbers), Join(" ", parts.PostalCode, parts.City));
        }
        else if (numbers != null)
        {
            details = Join(", ", Join(" ", parts.City, numbers), Join(" ", parts.PostalCode, Clean(parts.PostOffice) ?? parts.City));
        }
        else
        {
            details = Join(" ", parts.PostalCode, parts.City);
        }

        return parts.LinearCurrent ? lines ?? details : details ?? lines;
    }

    private static string? Join(string separator, params string?[] parts)
    {
        var present = parts.Select(Clean).Where(p => p != null).ToList();
        return present.Count == 0 ? null : string.Join(separator, present);
    }

    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
