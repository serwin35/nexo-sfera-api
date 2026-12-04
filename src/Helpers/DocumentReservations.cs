using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using InsERT.Mox.ObiektyBiznesowe;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Reservations of a saved reserving document (e.g. a customer order ZK) through <c>IDokumentRezerwujacy</c>: release the
/// reservation of chosen lines (<c>ZwolnijRezerwacje</c>) or reserve them again up to the line quantity
/// (<c>ZwiekszRezerwacjeDoMaksimum</c>, which takes what is free now).
/// </summary>
/// <remarks>
/// Used when a back-dated document needs a delivery that a later order holds: release, write the document, restore.
/// </remarks>
public static class DocumentReservations
{
    public static ReservationChangeDto Change(Uchwyt sfera, int id, string action, IReadOnlyCollection<string>? symbols, bool apply)
    {
        var result = new ReservationChangeDto { Id = id, Action = action };
        var release = string.Equals(action, "release", StringComparison.OrdinalIgnoreCase);
        var restore = string.Equals(action, "restore", StringComparison.OrdinalIgnoreCase);
        if (!release && !restore)
        {
            result.Refusals.Add("action must be 'release' or 'restore'.");
            return result;
        }

        var documents = sfera.PodajObiektTypu<IDokumenty>();
        var entity = documents.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
        if (entity == null)
        {
            result.NotFound = true;
            result.Refusals.Add($"Document {id} not found.");
            return result;
        }

        var businessObject = documents.Znajdz(entity);
        using var disposable = businessObject as IDisposable;
        if (businessObject is not IDokumentRezerwujacy reserving)
        {
            result.Refusals.Add($"{entity.Symbol} {id} does not reserve stock (no IDokumentRezerwujacy).");
            return result;
        }

        Dokument header = ((dynamic)businessObject).Dane;
        result.FullNumber = SdkMember.Text(() => header.NumerWewnetrzny.PelnaSygnatura) ?? header.Symbol;
        var wanted = symbols?.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var positions = header.Pozycje.OrderBy(p => p.LP).ToList();
        foreach (var position in positions)
        {
            var symbol = SdkMember.Text(() => position.AsortymentAktualny.Symbol);
            if (wanted != null && wanted.Count > 0 && (symbol == null || !wanted.Contains(symbol)))
            {
                continue;
            }

            try
            {
                if (release)
                {
                    reserving.ZwolnijRezerwacje(position);
                }
                else
                {
                    reserving.ZwiekszRezerwacjeDoMaksimum(position);
                }

                result.Lines.Add($"LP {position.LP} {symbol} x{position.Ilosc}");
            }
            catch (Exception ex)
            {
                result.Refusals.Add($"LP {position.LP} {symbol}: {ex.Message}");
            }
        }

        if (wanted != null && wanted.Count > 0)
        {
            var found = positions.Select(p => SdkMember.Text(() => p.AsortymentAktualny.Symbol)).Where(s => s != null).ToHashSet(StringComparer.OrdinalIgnoreCase);
            result.Refusals.AddRange(wanted.Where(s => !found.Contains(s)).Select(s => $"{s}: no such line on the document."));
        }

        if (result.Lines.Count == 0 && result.Refusals.Count == 0)
        {
            result.Refusals.Add("No line to change.");
        }

        result.CanSave = SdkMember.Read<bool?>(() => businessObject.MoznaZapisac, null);
        if (result.Refusals.Count > 0 || !apply)
        {
            if (result.CanSave == false)
            {
                result.Errors.AddRange(SdkErrors.Of(businessObject));
            }

            return result;  // disposed unsaved: nothing changes
        }

        result.Saved = businessObject.Zapisz();
        if (!result.Saved)
        {
            result.Errors.AddRange(SdkErrors.Of(businessObject));
        }

        return result;
    }
}
