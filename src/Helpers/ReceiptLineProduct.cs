using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using InsERT.Mox.ObiektyBiznesowe;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Moves one line of a saved external receipt (PZ) or purchase invoice (FZ) to another product card, with the same
/// quantity and net price.
/// </summary>
/// <remarks>
/// For a receipt booked on the wrong card: PZ MG/2024/08/31 (MBC, FVS/18/08/2024) took 4 pairs of KONG Original SDX2
/// size 10 in on KONG PRO SDX2P size 10 (MBCUDRH02960_10 instead of MBCUDRH02966_10, at the Original's price). Nexo has
/// no call that changes a line's product, so the line is removed and the new product added with the old quantity and
/// net price. All or nothing: every other line, the replaced line's quantity and values, and the receipt's net and gross
/// totals must come out unchanged, else nothing is saved. Nexo refuses the save itself when the old line's stock was
/// already issued. Dry run unless <c>apply</c>. A PZ linked to a purchase invoice cannot be edited (Nexo: "Nie można
/// edytować dokumentu magazynowego powiązanego z dokumentem handlowym"); that one is corrected on its FZ, which carries
/// the change to the PZ (PZ MG/2024/08/31 belongs to FZ 2024/08/28).
/// </remarks>
public static class ReceiptLineProduct
{
    private const string ReceiptSymbol = "PZ";
    private const string PurchaseInvoiceSymbol = "FZ";

    /// <summary>One receipt line as compared before and after the change.</summary>
    public sealed record LineState(int Id, string? Symbol, decimal Quantity, decimal PriceNet, decimal ValueNet, decimal ValueGross);

    /// <summary>A line of an external receipt (PZ).</summary>
    public static ReceiptLineProductDto Replace(Uchwyt sfera, int id, ReceiptLineProductRequest request, ILogger logger)
    {
        var result = NewResult(id, request);
        if (result.Refusals.Count > 0)
        {
            return result;
        }

        var receipts = sfera.PrzyjeciaZewnetrzne();
        var entity = receipts.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
        if (entity == null)
        {
            return NotFound(result, $"External receipt (PZ) {id} not found.");
        }

        IPrzyjecieZewnetrzne document;
        try
        {
            document = receipts.Znajdz(entity);
        }
        catch (Exception ex)
        {
            result.Refusals.Add($"Nexo will not open the receipt for editing: {SdkRejection.Text(ex, logger, $"Opening receipt {id} for editing")} " +
                "A PZ linked to a purchase invoice is corrected on that invoice (POST /api/documents/{id}/line-product).");
            return result;
        }

        using (document)
        {
            return Move(sfera, document, document.Dane, document.Pozycje, ReceiptSymbol, request, result);
        }
    }

    /// <summary>A line of a purchase invoice (FZ); Nexo carries the change to its linked PZ.</summary>
    public static ReceiptLineProductDto ReplaceOnPurchaseInvoice(
        Uchwyt sfera, int id, ReceiptLineProductRequest request, ILogger logger)
    {
        var result = NewResult(id, request);
        if (result.Refusals.Count > 0)
        {
            return result;
        }

        var invoices = sfera.DokumentyZakupu();
        var entity = invoices.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
        if (entity == null)
        {
            return NotFound(result, $"Purchase document {id} not found.");
        }

        IDokumentZakupu document;
        try
        {
            document = invoices.Znajdz(entity);
        }
        catch (Exception ex)
        {
            result.Refusals.Add($"Nexo will not open the purchase invoice for editing: " +
                SdkRejection.Text(ex, logger, $"Opening purchase invoice {id} for editing"));
            return result;
        }

        using (document)
        {
            return Move(sfera, document, document.Dane, document.Pozycje, PurchaseInvoiceSymbol, request, result);
        }
    }

    private static ReceiptLineProductDto NewResult(int id, ReceiptLineProductRequest request)
    {
        var result = new ReceiptLineProductDto
        {
            Id = id,
            LineId = request.LineId,
            ProductBefore = request.ExpectedProductSymbol,
            ProductAfter = request.NewProductSymbol,
        };
        result.Refusals.AddRange(RequestErrors(request));
        return result;
    }

    private static ReceiptLineProductDto NotFound(ReceiptLineProductDto result, string message)
    {
        result.NotFound = true;
        result.Refusals.Add(message);
        return result;
    }

    private static ReceiptLineProductDto Move(Uchwyt sfera, IObiektBiznesowy document, Dokument header,
        IPozycjeDokumentu positions, string symbol, ReceiptLineProductRequest request, ReceiptLineProductDto result)
    {
        result.FullNumber = SdkMember.Text(() => header.NumerWewnetrzny.PelnaSygnatura) ?? header.Symbol;
        if (header.Symbol != symbol)
        {
            result.Refusals.Add($"Only {symbol} is handled here, this is {header.Symbol}.");
            return result;
        }

        var line = header.Pozycje.FirstOrDefault(p => p.Id == request.LineId);
        if (line == null)
        {
            result.Refusals.Add($"{result.FullNumber} has no line {request.LineId}.");
            return result;
        }

        var lineSymbol = SdkMember.Text(() => line.AsortymentAktualny.Symbol);
        if (lineSymbol != request.ExpectedProductSymbol)
        {
            result.Refusals.Add($"Line {request.LineId} holds {lineSymbol ?? "no product"}, not {request.ExpectedProductSymbol}; nothing changed.");
            return result;
        }

        var product = sfera.Asortymenty().Dane.Wszystkie().FirstOrDefault(a => a.Symbol == request.NewProductSymbol);
        if (product == null)
        {
            result.Refusals.Add($"Product {request.NewProductSymbol} not found.");
            return result;
        }

        var lineUnit = SdkMember.Text(() => line.JednostkaMiaryAs.JednostkaMiary.Symbol);
        var productUnit = SdkMember.Text(() => product.PodstawowaJednostkaMiaryAsortymentu.JednostkaMiary.Symbol);
        if (lineUnit == null || lineUnit != productUnit)
        {
            result.Refusals.Add($"The line is in {lineUnit ?? "an unknown unit"}, {request.NewProductSymbol} is kept in {productUnit ?? "an unknown unit"}.");
            return result;
        }

        var discount = SdkMember.Read(() => line.Cena.RabatProcent, 0m);
        if (discount != 0m)
        {
            result.Refusals.Add($"Line {request.LineId} has a {discount}% discount; only an undiscounted line is moved.");
            return result;
        }

        var before = States(header);
        result.TotalNetBefore = SdkMember.Read(() => header.Wartosc.NettoPoRabacie, 0m);
        result.TotalGrossBefore = SdkMember.Read(() => header.Wartosc.BruttoPoRabacie, 0m);
        result.Quantity = line.Ilosc;
        result.PriceNet = line.Cena.NettoPrzedRabatem;

        header.Pozycje.Remove(line);
        var added = positions.Dodaj(product.Id, result.Quantity);
        added.Cena.NettoPrzedRabatem = result.PriceNet;
        (document as IPrzelicz)?.Przelicz();

        var after = States(header);
        result.TotalNetAfter = SdkMember.Read(() => header.Wartosc.NettoPoRabacie, 0m);
        result.TotalGrossAfter = SdkMember.Read(() => header.Wartosc.BruttoPoRabacie, 0m);
        result.LinesBefore = before.Select(Describe).ToList();
        result.LinesAfter = after.Select(Describe).ToList();
        result.Refusals.AddRange(ChangeErrors(before, after, request.LineId, request.NewProductSymbol));
        if (result.TotalNetAfter != result.TotalNetBefore || result.TotalGrossAfter != result.TotalGrossBefore)
        {
            result.Refusals.Add($"Totals would change: net {result.TotalNetBefore} -> {result.TotalNetAfter}, " +
                $"gross {result.TotalGrossBefore} -> {result.TotalGrossAfter}.");
        }

        if (result.Refusals.Count > 0)
        {
            return result;  // disposed unsaved: nothing changes
        }

        result.CanSave = SdkMember.Read<bool?>(() => document.MoznaZapisac, null);
        if (!request.Apply)
        {
            if (result.CanSave == false)
            {
                result.Errors.AddRange(SdkErrors.Of(document));
            }

            return result;
        }

        result.Saved = document.Zapisz();
        if (!result.Saved)
        {
            result.Errors.AddRange(SdkErrors.Of(document));
            return result;
        }

        result.NewLineId = SdkMember.Read<int?>(() => added.Id, null);
        result.StockDates = ReceiptDate.StockDates(sfera, header);
        return result;
    }

    /// <summary>Refusals of the request itself, before the receipt is opened.</summary>
    public static List<string> RequestErrors(ReceiptLineProductRequest request)
    {
        var errors = new List<string>();
        if (request.LineId <= 0)
        {
            errors.Add("lineId is required.");
        }

        if (string.IsNullOrWhiteSpace(request.ExpectedProductSymbol))
        {
            errors.Add("expectedProductSymbol is required: the product the line holds now.");
        }

        if (string.IsNullOrWhiteSpace(request.NewProductSymbol))
        {
            errors.Add("newProductSymbol is required.");
        }

        if (errors.Count == 0 && request.ExpectedProductSymbol == request.NewProductSymbol)
        {
            errors.Add("The line already holds that product.");
        }

        return errors;
    }

    /// <summary>
    /// What else changed besides the named line moving to <paramref name="newSymbol"/> with its quantity, price and values.
    /// </summary>
    public static List<string> ChangeErrors(IReadOnlyList<LineState> before, IReadOnlyList<LineState> after, int lineId, string newSymbol)
    {
        var errors = new List<string>();
        var replaced = before.FirstOrDefault(l => l.Id == lineId);
        if (replaced == null)
        {
            errors.Add($"Line {lineId} was not on the receipt.");
            return errors;
        }

        var beforeIds = before.Select(l => l.Id).ToHashSet();
        var added = after.Where(l => !beforeIds.Contains(l.Id)).ToList();
        if (added.Count != 1)
        {
            errors.Add($"Expected one new line, got {added.Count}.");
        }
        else
        {
            var line = added[0];
            if (line.Symbol != newSymbol)
            {
                errors.Add($"The new line holds {line.Symbol ?? "no product"}, not {newSymbol}.");
            }

            if (line.Quantity != replaced.Quantity || line.PriceNet != replaced.PriceNet
                || line.ValueNet != replaced.ValueNet || line.ValueGross != replaced.ValueGross)
            {
                errors.Add($"The new line differs: {Describe(replaced)} -> {Describe(line)}.");
            }
        }

        if (after.Any(l => l.Id == lineId))
        {
            errors.Add($"Line {lineId} is still on the receipt.");
        }

        foreach (var kept in before.Where(l => l.Id != lineId))
        {
            var now = after.FirstOrDefault(l => l.Id == kept.Id);
            if (now == null)
            {
                errors.Add($"Line {kept.Id} ({kept.Symbol}) would disappear.");
            }
            else if (now != kept)
            {
                errors.Add($"Line {kept.Id} would change: {Describe(kept)} -> {Describe(now)}.");
            }
        }

        return errors;
    }

    private static List<LineState> States(Dokument header) => header.Pozycje
        .Select(p => new LineState(
            p.Id,
            SdkMember.Text(() => p.AsortymentAktualny.Symbol),
            p.Ilosc,
            SdkMember.Read(() => p.Cena.NettoPrzedRabatem, 0m),
            SdkMember.Read(() => p.Wartosc.NettoPoRabacie, 0m),
            SdkMember.Read(() => p.Wartosc.BruttoPoRabacie, 0m)))
        .ToList();

    private static string Describe(LineState line) =>
        $"{line.Id} {line.Symbol} {line.Quantity} x {line.PriceNet} = {line.ValueNet} net / {line.ValueGross} gross";
}
