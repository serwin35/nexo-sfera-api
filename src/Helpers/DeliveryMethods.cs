using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The <c>SposobyDostaw</c> dictionary and the delivery method (<c>Dokument.SposobDostawy</c>) of a customer order (ZK).
/// </summary>
/// <remarks>
/// <para>
/// Read from the IL of SDK 62.0.0.9537 (COD-3974): a ZK is one of the documents that carry a delivery method
/// (<c>DokumentExtensions.CzyDokumentOkreslaSposobDostawy</c>: DS, KDS, WZ, KWZ, ZK, OE). Setting the recipient makes Subiekt
/// put the recipient's (or the customer's) default method, or the configuration default, on the document
/// (<c>DokumentPart.UstawDomyslnySposobDostawy</c>), so a requested method is applied after the customer and the recipient.
/// A method with a required parcel number only warns on a ZK (<c>BrakNumeruPrzesylkiOstrzezenie</c>), which does not block
/// <c>Zapisz()</c>; no edit rule of an open ZK covers the field.
/// </para>
/// <para>
/// The entity has no "active" flag. Deleting a method used on documents deactivates it into the recycle bin
/// (<c>SposobDostawyBO.Deleting</c>), so active means not in the recycle bin. Must run on the SDK thread.
/// </para>
/// </remarks>
public static class DeliveryMethods
{
    /// <summary>The message for an id that is not an active delivery method of this database.</summary>
    public static string UnknownMessage(int id) => $"deliveryMethodId: delivery method {id} not found or inactive in Nexo.";

    /// <summary>
    /// Applies the requested delivery method through <paramref name="set"/>. Nothing requested: no write. An unknown or
    /// inactive id (<paramref name="found"/> is null): with <paramref name="refuseUnknown"/> nothing is written, otherwise the
    /// document is left without a method (the default Subiekt put there is cleared). Either way the message is returned:
    /// an error for the caller to refuse the request, or a note for a request that goes on.
    /// </summary>
    public static string? Apply<TMethod>(int? requestedId, TMethod? found, Action<TMethod?> set, bool refuseUnknown)
        where TMethod : class
    {
        if (requestedId is not int id) return null;

        if (found != null)
        {
            set(found);
            return null;
        }

        if (!refuseUnknown) set(null);
        return UnknownMessage(id);
    }

    /// <summary>The active (not in the recycle bin) delivery method with the id, or null.</summary>
    public static SposobDostawy? FindActive(Uchwyt sfera, int id)
    {
        var method = sfera.SposobyDostaw().Dane.Wszystkie().FirstOrDefault(s => s.Id == id);
        return method == null || method.IsInRecycleBin == true ? null : method;
    }

    /// <summary>The whole dictionary by name; a method in the recycle bin is listed with <c>isActive: false</c>.</summary>
    public static List<DeliveryMethodDto> List(Uchwyt sfera)
    {
        return sfera.SposobyDostaw().Dane.Wszystkie().ToList()
            .Select(s => new DeliveryMethodDto
            {
                Id = s.Id,
                Name = SdkMember.Text(() => s.Nazwa) ?? string.Empty,
                IsActive = !SdkMember.Read(() => s.IsInRecycleBin == true, false),
            })
            .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(d => d.Id)
            .ToList();
    }
}
