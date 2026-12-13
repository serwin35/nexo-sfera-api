using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Numeracja;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using Rules = NexoSferaApi.Helpers.PurchaseInvoiceFromReceiptsRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Creates a purchase invoice (FZ) that realizes saved external receipts (PZ), as Subiekt's "Faktura zakupu do PZ": the
/// invoice takes the PZ lines and prices, realizes them, and moves no stock. Typed SDK calls; must run on the SDK thread.
/// </summary>
/// <remarks>
/// <para>
/// SDK 62.0.0.9537: the invoice is created with the default FZ configuration
/// (<c>Konfiguracje().DaneDomyslne.FakturaZakupuVAT</c>, as <c>UtworzFaktureZakupu()</c>) in the PZ's branch and warehouse
/// (<c>Utworz(Konfiguracja, ParametryTworzeniaDokumentu)</c>, <see cref="TenantBranch.Parameters"/>), then filled with
/// <c>IDokumentZakupu.WypelnijNaPodstawiePZ(IEnumerable&lt;DokumentPZ&gt;, DokumentPZ, ParametryGrupowaniaDZ)</c>: no
/// grouping of lines, no immediate payments or prepayments carried over, PZ remarks not carried over. The other grouping
/// parameters are copied from Nexo's own <c>ParametryGrupowaniaDZ.BezKonsolidacji</c>.
/// </para>
/// <para>
/// After the fill: the requested dates, external number and remarks; the additional non-stock lines
/// (<c>Pozycje.Dodaj(id, quantity)</c>, then <c>StawkaVat</c> and <c>Cena.NettoPrzedRabatem</c>); <c>Przelicz()</c>; then
/// the one deferred payment through the typed <c>IPlatnosciNaDokumencie</c> (<c>Usun</c> whatever the fill put there,
/// <c>CzyMoznaDodacPlatnosc</c>, <c>DodajPlatnoscOdroczona(form)</c> with <c>Termin</c> or <c>TerminDni</c>). Every check of
/// <see cref="PurchaseInvoiceFromReceiptsRules"/> runs before <c>Zapisz()</c>; any refusal saves nothing. After the save
/// the documents it realizes and its lines with their realization records are read back in SQL: the FZ↔PZ document link
/// must name exactly the requested PZ (<see cref="PurchaseInvoiceFromReceiptsRules.CheckSavedRealization"/>) and each
/// requested PZ line must be fully realized (<see cref="PurchaseInvoiceFromReceiptsRules.NotKeptRealization"/>), else the
/// answer is <see cref="Status.NotKept"/> (500, saved, the id); a read-back that fails is not kept either.
/// No number is reserved: Nexo gives it in <c>Zapisz()</c>, so a dry run (<c>validateOnly</c>) takes none. The number shown before
/// the save is <c>ZrodloNumerowRezerwujace.PodajPrzewidywanyNumer</c>, which reserves nothing (as
/// <see cref="NextNumberPreview"/>); this class never calls the reserving members (a unit test reads this file for them).
/// </para>
/// <para>
/// Not handled: a PZ without <c>TerminFakturowania</c> (Nexo refuses to invoice it, <c>DokumentNiePodlegaFakturowaniu</c>),
/// a corrected PZ (the fill would realize the correction's lines) and a PZ in another currency. Each is refused before
/// anything is created.
/// </para>
/// </remarks>
public static class PurchaseInvoiceFromReceipts
{
    /// <summary>How a request ended; the controller maps it to the HTTP status.</summary>
    public enum Status
    {
        /// <summary>Saved (201), or checked without saving (200).</summary>
        Ok,

        /// <summary>A requested PZ is missing or outside the API key's branches (404).</summary>
        NotFound,

        /// <summary>Refused, nothing saved (400).</summary>
        Refused,

        /// <summary><c>Zapisz()</c> threw: the outcome is unknown to the bridge (500).</summary>
        SaveFailed,

        /// <summary>
        /// Saved, but the read-back does not show every requested PZ line fully realized by it, or could not be read (500,
        /// <c>notKept</c>; the result carries the id).
        /// </summary>
        NotKept,
    }

    /// <summary>Result of <see cref="Create"/>.</summary>
    public sealed class Outcome
    {
        public Status Status { get; init; }
        public string Message { get; init; } = string.Empty;
        public List<string> Errors { get; } = new();
        public PurchaseInvoiceFromReceiptsDto? Result { get; init; }
    }

    /// <summary>
    /// The branch of the requested PZ, read before the invoice is created so the request can switch the Sfera context to it
    /// (<see cref="RequestBranch.Apply"/>). Null when the PZ cannot be read, are outside the key's branches, or have no
    /// single branch; <see cref="Create"/> answers those.
    /// </summary>
    public static string? ReceiptsBranch(Uchwyt sfera, IReadOnlyList<int> ids, IReadOnlyCollection<string> grantedBranches)
    {
        var receipts = ReadReceipts(sfera, ids);
        var (notAccessible, _) = Rules.CheckReceipts(ids, receipts, grantedBranches);
        if (notAccessible != null)
        {
            return null;
        }

        var branches = receipts.Select(r => r.Branch).Distinct(StringComparer.Ordinal).ToList();
        return branches.Count == 1 ? branches[0] : null;
    }

    /// <summary>
    /// Reads and checks the PZ, fills the invoice, checks it and saves it unless <c>validateOnly</c>. The request has passed
    /// <see cref="Rules.CheckRequest"/>. <paramref name="grantedBranches"/>: the API key's branches
    /// (<see cref="RequestBranch.Granted"/>); empty: no limit.
    /// </summary>
    public static Outcome Create(
        Uchwyt sfera,
        PurchaseInvoiceFromReceiptsRequest request,
        IReadOnlyCollection<string> grantedBranches,
        DateTime today,
        ILogger logger)
    {
        var ids = request.ReceiptIds!;
        var receipts = ReadReceipts(sfera, ids);
        var (notAccessible, receiptErrors) = Rules.CheckReceipts(ids, receipts, grantedBranches);
        if (notAccessible != null)
        {
            return new Outcome { Status = Status.NotFound, Message = notAccessible };
        }

        var ordered = ids.Select(id => receipts.First(r => r.Id == id)).ToList();
        var main = ordered.First(r => r.Id == (request.MainReceiptId ?? ids[0]));
        var result = Preview(request, ordered, main);
        if (receiptErrors.Count > 0)
        {
            return Refused("The receipts cannot be invoiced; nothing was saved", receiptErrors, result);
        }

        var errors = new List<string>();
        var forms = sfera.FormyPlatnosci().Dane.Wszystkie()
            .Select(f => new FormRow
            {
                Id = f.Id,
                Name = f.Nazwa,
                Active = f.Aktywna,
                HasType = f.TypPlatnosci != null,
                Deferred = f.TypPlatnosci != null && f.TypPlatnosci.Odroczony,
                Purchase = f.TypPlatnosci != null && f.TypPlatnosci.Zakupu,
                Currency = f.Waluta == null ? null : f.Waluta.Symbol,
            })
            .ToList()
            .Select(f => new Rules.PurchaseForm(f.Id, f.Name, f.Active, f.HasType ? f.Deferred : null, f.HasType ? f.Purchase : null, f.Currency))
            .ToList();
        var (formFacts, formRefusal) = Rules.ResolveForm(forms, request.PaymentMethodId, request.PaymentMethod);
        if (formFacts == null)
        {
            errors.Add(formRefusal!);
        }
        else
        {
            errors.AddRange(Rules.CheckForm(formFacts));
        }

        TransakcjaHandlowa? transaction = null;
        if (request.TradeTransactionSymbol is { } transactionSymbol)
        {
            var wanted = transactionSymbol.Trim();
            var all = sfera.TransakcjeHandlowe().Dane.Wszystkie().ToList();
            var matches = all.Where(t => string.Equals(t.Symbol, wanted, StringComparison.Ordinal)).ToList();
            if (matches.Count == 1)
            {
                transaction = matches[0];
            }
            else
            {
                errors.Add(matches.Count == 0
                    ? $"tradeTransactionSymbol: no trade transaction \"{wanted}\" in Nexo; it has " +
                      $"{string.Join(", ", all.Select(t => $"{t.Symbol} ({t.Nazwa})").OrderBy(s => s, StringComparer.Ordinal))}."
                    : $"tradeTransactionSymbol: {matches.Count} trade transactions have the symbol \"{wanted}\".");
            }
        }

        var items = request.AdditionalItems ?? new List<PurchaseInvoiceAdditionalItem>();
        var resolvedItems = new List<(PurchaseInvoiceAdditionalItem Item, int ProductId, StawkaVat Rate)>();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var product = FindProduct(sfera, item);
            var rate = LineVat.Find(sfera, item.VatRate);
            var itemErrors = Rules.CheckAdditionalItem(i, item, product, rate != null);
            errors.AddRange(itemErrors);
            if (itemErrors.Count == 0)
            {
                resolvedItems.Add((item, product!.Id, rate!));
            }
        }

        if (errors.Count > 0)
        {
            return Refused("The invoice was not filled; nothing was saved", errors, result);
        }

        var formId = formFacts!.Id;
        var form = sfera.FormyPlatnosci().Dane.Wszystkie().FirstOrDefault(f => f.Id == formId);
        var receiptEntities = sfera.PrzyjeciaZewnetrzne().Dane.Wszystkie().Where(d => ids.Contains(d.Id)).ToList();
        if (form == null || receiptEntities.Count != ids.Count)
        {
            return Refused("The invoice was not filled; nothing was saved",
                new List<string> { "Nexo did not load the payment form or the receipts; read them again." }, result);
        }

        var receiptList = ids.Select(id => receiptEntities.First(d => d.Id == id)).ToList();
        var mainEntity = receiptList.First(d => d.Id == main.Id);

        IDokumentZakupu invoice;
        try
        {
            var created = CreateInvoice(sfera, main);
            if (created.Refusal != null)
            {
                return Refused("The invoice was not created; nothing was saved", new List<string> { created.Refusal }, result);
            }

            invoice = created.Invoice!;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "[FZ from PZ] Creating the invoice failed");
            return Refused("The invoice was not created; nothing was saved", new List<string> { $"Nexo did not create the invoice: {ex.Message}" }, result);
        }

        // Not a using: a Dispose() that throws after a successful Zapisz() must not hide the saved invoice's id.
        try
        {
            var additionalLines = new List<PozycjaDokumentu>();
            try
            {
                invoice.WypelnijNaPodstawiePZ(receiptList, mainEntity, Grouping(transaction));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogWarning(ex, "[FZ from PZ] WypelnijNaPodstawiePZ failed for {Ids}", string.Join(",", ids));
                return Refused("Nexo did not fill the invoice from the receipts; nothing was saved",
                    new List<string> { $"WypelnijNaPodstawiePZ: {ex.Message}" }, result);
            }

            var header = invoice.Dane;
            try
            {
                header.DataWydaniaWystawienia = request.IssueDate!.Value.Date;
                header.DataWprowadzenia = (request.EntryDate ?? request.IssueDate!.Value).Date;
                if (request.SaleDate is DateTime saleDate) header.DataSprzedazy = saleDate.Date;
                if (request.ExternalNumber != null) header.NumerZewnetrzny = request.ExternalNumber.Trim();
                if (request.Notes != null) header.Uwagi = request.Notes;

                foreach (var (item, productId, rate) in resolvedItems)
                {
                    var line = invoice.Pozycje.Dodaj(productId, item.Quantity);
                    line.StawkaVat = rate;
                    line.Cena.NettoPrzedRabatem = item.PriceNet!.Value;
                    additionalLines.Add(line);
                }

                invoice.Przelicz();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogWarning(ex, "[FZ from PZ] Setting the header or the additional lines failed");
                return Refused("Nexo refused the invoice's header or additional lines; nothing was saved",
                    new List<string> { ex.Message }, result);
            }

            var paymentRequest = Rules.PaymentRequest(request);
            var paymentForm = Rules.PaymentForm(formFacts!);
            var (added, paymentRefusal) = AddPayment(invoice, form, formFacts!, request, logger);
            if (paymentRefusal != null)
            {
                Fill(result, sfera, invoice, additionalLines, added);
                return Refused("The payment was not added; nothing was saved", new List<string> { paymentRefusal }, result);
            }

            Fill(result, sfera, invoice, additionalLines, added);
            var lines = Lines(header, additionalLines);

            var checks = new List<string>();
            checks.AddRange(Rules.CheckHeader(HeaderFacts(header), request, main, today));
            checks.AddRange(Rules.CheckRealization(ordered, lines, resolvedItems.Count));
            checks.AddRange(RequestedPaymentRules.CheckBeforeSave(PaymentsBeforeSave(header, added), paymentForm, paymentRequest, header.KwotaDoZaplaty));
            if (Rules.DuplicateInvoice(SupplierInvoices(sfera, main.SupplierId), header.NumerZewnetrzny) is { } duplicate)
            {
                checks.Add(duplicate);
            }

            if (header.DataWydaniaWystawienia is DateTime issued
                && Rules.SameDayAndGross(InvoicesOn(sfera, issued), SdkMember.Text(() => header.Podmiot?.NIP), issued, result.TotalGross) is { } sameDay)
            {
                result.Warnings.Add(sameDay);
            }

            var (grossDifference, grossRefusal) = Rules.CheckAmount("expectedTotalGross", "gross", request.ExpectedTotalGross, request.Tolerance, result.TotalGross);
            var (toPayDifference, toPayRefusal) = Rules.CheckAmount("expectedAmountToPay", "to pay", request.ExpectedAmountToPay, request.Tolerance, result.AmountToPay);
            result.TotalGrossDifference = grossDifference;
            result.AmountToPayDifference = toPayDifference;
            if (grossRefusal != null) checks.Add(grossRefusal);
            if (toPayRefusal != null) checks.Add(toPayRefusal);

            var linesFromReceipts = result.Lines.Where(l => !l.Additional).ToList();
            result.Warnings.AddRange(Rules.TotalWarnings(result.ReceiptsTotalNet, result.ReceiptsTotalGross,
                linesFromReceipts.Sum(l => l.Net), linesFromReceipts.Sum(l => l.Gross)));

            if (checks.Count > 0)
            {
                return Refused("The invoice does not match the request; nothing was saved", checks, result);
            }

            if (SdkMember.Read<bool?>(() => invoice.MoznaZapisac, null) == false)
            {
                var pending = SdkErrors.Of(invoice);
                if (pending.Count == 0) pending.Add("Nexo says the invoice cannot be saved without naming a reason.");
                return Refused("Nexo reports errors on the invoice; nothing was saved", pending, result);
            }

            if (request.ValidateOnly)
            {
                return new Outcome
                {
                    Status = Status.Ok,
                    Message = "Validate only: the invoice passes every check; nothing was saved and no number was taken",
                    Result = result,
                };
            }

            bool saved;
            try
            {
                saved = invoice.Zapisz();
            }
            catch (Exception ex)
            {
                // Not retried: a fiscal write. The client reads the receipts before trying again.
                logger.LogError(ex, "[FZ from PZ] Zapisz() threw for receipts {Ids}", string.Join(",", ids));
                var failed = new Outcome
                {
                    Status = Status.SaveFailed,
                    Message = $"Saving the invoice failed; read GET /api/documents/{main.Id} (relatedDocuments) before trying again",
                    Result = result,
                };
                failed.Errors.Add("Zapisz() threw; the details are in the bridge log.");
                return failed;
            }

            if (!saved)
            {
                var reasons = SdkErrors.Of(invoice);
                if (reasons.Count == 0) reasons.Add("Nexo refused the save without naming a reason.");
                return Refused("Nexo refused to save the invoice; nothing was saved", reasons, result);
            }

            result.Saved = true;
            result.DocumentId = header.Id;
            result.Number = SdkMember.Text(() => header.NumerWewnetrzny.PelnaSygnatura);
            result.NumberIsPreview = false;
        }
        finally
        {
            try
            {
                invoice.Dispose();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogWarning(ex, "[FZ from PZ] Disposing the invoice business object failed (saved: {Saved})", result.Saved);
                if (result.Saved)
                {
                    result.Warnings.Add("Saved; releasing the invoice object in the bridge failed afterwards (see the bridge log).");
                }
            }
        }

        // Saved: nothing below may turn the answer into an error without the id. A failed payment read-back is a warning; a
        // realization that is missing or cannot be read back is notKept (500 with the id).
        var documentId = result.DocumentId!.Value;
        try
        {
            var (payments, settlement) = RequestedPayment.ReadBack(sfera, documentId);
            result.Payments = payments;
            result.Settlement = settlement;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "[FZ from PZ] Reading back the payments of {Id} failed", documentId);
            result.Warnings.Add($"Saved; reading back its payments failed, see GET /api/documents/{documentId}.");
        }

        var savedAs = $"Saved {result.Number ?? "the invoice"} (id {documentId})";
        var notKept = new List<string>();
        try
        {
            var realized = sfera.Dokumenty().Dane.Wszystkie()
                .Where(d => d.Id == documentId)
                .SelectMany(d => d.DokumentyRealizowane.Select(r => new
                {
                    r.Id,
                    DocumentType = (int?)r.Konfiguracja.TypDokumentu,
                    r.Symbol,
                }))
                .ToList()
                .OrderBy(r => r.Id)
                .Select(r => new Rules.RealizedDocument(r.Id, r.DocumentType, r.Symbol))
                .ToList();
            result.RealizedReceiptIds = realized.Select(r => r.Id).ToList();
            var documentLinks = Rules.CheckSavedRealization(savedAs, ids, realized);
            notKept.AddRange(documentLinks.NotKept);
            result.Warnings.AddRange(documentLinks.Warnings);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "[FZ from PZ] Reading back what {Id} realizes failed", documentId);
            notKept.Add(Rules.DocumentLinksReadBackFailed(savedAs, documentId));
        }

        notKept.AddRange(CheckSavedLineRealization(sfera, documentId, savedAs, ordered, result, logger));
        if (notKept.Count > 0)
        {
            result.NotKept.AddRange(notKept);
            var outcome = new Outcome
            {
                Status = Status.NotKept,
                Message = $"Purchase invoice {result.Number} (id {documentId}) saved, but it does not realize its receipts in full as read back; " +
                          "check it in Subiekt before going on",
                Result = result,
            };
            outcome.Errors.AddRange(notKept);
            return outcome;
        }

        logger.LogInformation("[FZ from PZ] Saved {Number} (id {Id}) realizing {Ids}, gross {Gross}",
            result.Number, documentId, string.Join(",", ids), result.TotalGross);
        return new Outcome { Status = Status.Ok, Message = $"Purchase invoice {result.Number} saved", Result = result };
    }

    /// <summary>The PZ (and any other documents with those ids) as Nexo holds them, read in SQL.</summary>
    public static List<Rules.ReceiptFacts> ReadReceipts(Uchwyt sfera, IReadOnlyList<int> ids)
    {
        var wanted = ids.ToList();
        var rows = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => wanted.Contains(d.Id))
            .Select(d => new
            {
                d.Id,
                d.Symbol,
                Number = d.NumerWewnetrzny.PelnaSygnatura,
                d.DataWydaniaWystawienia,
                d.NumerZewnetrzny,
                d.PodmiotId,
                SupplierName = d.Podmiot == null ? null : d.Podmiot.NazwaSkrocona,
                d.MagazynId,
                WarehouseSymbol = d.Magazyn == null ? null : d.Magazyn.Symbol,
                Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
                Currency = d.Waluta == null ? null : d.Waluta.Symbol,
                Net = d.Wartosc.NettoPoRabacie,
                Gross = d.Wartosc.BruttoPoRabacie,
                Positions = d.Pozycje.Select(p => new { p.Id, p.AsortymentAktualnyId, p.Ilosc, p.IloscWJednostceBazowej }),
                RealizedBy = d.DokumentyRealizujace.Select(r => new { r.Id, r.Symbol, Number = r.NumerWewnetrzny.PelnaSygnatura }),
                Related = d.DokumentyPowiazane.Select(r => new { r.Id, r.Symbol, Number = r.NumerWewnetrzny.PelnaSygnatura }),
                LinkedId = d.Dokument_DokumentPowiazany_Id,
                LinkedSymbol = d.DokumentPowiazany.Symbol,
                LinkedNumber = d.DokumentPowiazany.NumerWewnetrzny.PelnaSygnatura,
                AssociatedAsMain = d.SkojarzeniaWKtorychGlowny
                    .Where(a => a.SkojarzonyDokument != null)
                    .Select(a => new { a.SkojarzonyDokument.Id, a.SkojarzonyDokument.Symbol, Number = a.SkojarzonyDokument.NumerWewnetrzny.PelnaSygnatura }),
                AssociatedAsOther = d.SkojarzeniaWKtorychSkojarzony
                    .Where(a => a.GlownyDokument != null)
                    .Select(a => new { a.GlownyDokument.Id, a.GlownyDokument.Symbol, Number = a.GlownyDokument.NumerWewnetrzny.PelnaSygnatura }),
            })
            .ToList();

        var corrections = sfera.Dokumenty().Dane.Wszystkie()
            .Where(k => k.DokumentKorygowanyId != null && wanted.Contains(k.DokumentKorygowanyId.Value))
            .Select(k => new { Corrected = k.DokumentKorygowanyId!.Value, k.Id, k.Symbol, Number = k.NumerWewnetrzny.PelnaSygnatura })
            .ToList()
            .ToLookup(k => k.Corrected);
        var deadlines = sfera.PrzyjeciaZewnetrzne().Dane.Wszystkie()
            .Where(p => wanted.Contains(p.Id))
            .Select(p => new { p.Id, p.TerminFakturowania })
            .ToList()
            .ToDictionary(p => p.Id, p => p.TerminFakturowania);

        return rows.Select(r => new Rules.ReceiptFacts(
                r.Id,
                r.Symbol,
                r.Number,
                r.DataWydaniaWystawienia,
                r.NumerZewnetrzny,
                r.PodmiotId,
                r.SupplierName,
                r.MagazynId,
                r.WarehouseSymbol,
                r.Branch,
                r.Currency,
                r.Net,
                r.Gross,
                r.Positions.Select(p => new Rules.ReceiptPosition(p.Id, p.AsortymentAktualnyId, p.Ilosc, p.IloscWJednostceBazowej)).OrderBy(p => p.Id).ToList(),
                r.RealizedBy.Select(x => new Rules.LinkedDocument(x.Id, x.Symbol, x.Number)).ToList(),
                r.Related.Select(x => new Rules.LinkedDocument(x.Id, x.Symbol, x.Number)).ToList(),
                r.LinkedId is int linkedId ? new Rules.LinkedDocument(linkedId, r.LinkedSymbol, r.LinkedNumber) : null,
                r.AssociatedAsMain.Concat(r.AssociatedAsOther).Select(x => new Rules.LinkedDocument(x.Id, x.Symbol, x.Number)).ToList(),
                corrections[r.Id].Select(x => new Rules.LinkedDocument(x.Id, x.Symbol, x.Number)).ToList(),
                deadlines.TryGetValue(r.Id, out var deadline) ? deadline : null))
            .ToList();
    }

    /// <summary>
    /// The new invoice in the PZ's branch and warehouse, with the default FZ configuration. A PZ without a branch: as
    /// <c>UtworzFaktureZakupu()</c>, and the branch check before the save compares the two.
    /// </summary>
    private static (IDokumentZakupu? Invoice, string? Refusal) CreateInvoice(Uchwyt sfera, Rules.ReceiptFacts main)
    {
        if (string.IsNullOrEmpty(main.Branch))
        {
            return (sfera.DokumentyZakupu().UtworzFaktureZakupu(), null);
        }

        var (parameters, refusal) = TenantBranch.Parameters(sfera, main.Branch, main.WarehouseSymbol);
        if (parameters == null)
        {
            return (null, refusal);
        }

        var configuration = sfera.Konfiguracje().DaneDomyslne.FakturaZakupuVAT;
        return configuration == null
            ? (null, "Nexo has no default purchase invoice configuration (FakturaZakupuVAT); nothing saved.")
            : (sfera.DokumentyZakupu().Utworz(configuration, parameters), null);
    }

    /// <summary>
    /// One invoice line per PZ line (no grouping), no immediate payments or prepayments carried over, no PZ remarks; the
    /// rest as Nexo's own <c>ParametryGrupowaniaDZ.BezKonsolidacji</c>. A copy, so Nexo's shared instance is never changed.
    /// </summary>
    private static ParametryGrupowaniaDZ Grouping(TransakcjaHandlowa? transaction)
    {
        var preset = ParametryGrupowaniaDZ.BezKonsolidacji;
        return new ParametryGrupowaniaDZ
        {
            MetodaGrupowaniaPozycji = MetodaGrupowaniaPozycji.BezKonsolidacji,
            MetodaWyliczeniaCen = preset.MetodaWyliczeniaCen,
            MetodaPrzenoszeniaUwag = MetodaPrzenoszeniaUwag.NiePrzenos,
            MetodaPrzenoszeniaKategorii = preset.MetodaPrzenoszeniaKategorii,
            MetodaPrzenoszeniaPolWlasnychDokumentu = preset.MetodaPrzenoszeniaPolWlasnychDokumentu,
            MetodaPrzenoszeniaPolWlasnychPozycjiDokumentu = preset.MetodaPrzenoszeniaPolWlasnychPozycjiDokumentu,
            MetodaPrzenoszeniaZalacznikow = preset.MetodaPrzenoszeniaZalacznikow,
            MiejsceDostawyTyp = preset.MiejsceDostawyTyp,
            MiejsceDostawy = preset.MiejsceDostawy,
            NabywcaSprzedawca = preset.NabywcaSprzedawca,
            OdbiorcaDostawca = preset.OdbiorcaDostawca,
            OperacjePrzeliczaniaDokumentu = preset.OperacjePrzeliczaniaDokumentu,
            TransakcjaHandlowa = transaction ?? preset.TransakcjaHandlowa,
            PrzeniesNatychmiastowe = PrzenoszeniePlatnosciNatychmiastowych.Brak,
            PrzeniesPrzedplaty = PrzenoszeniePrzedplat.Brak,
            DomyslnyTermin = preset.DomyslnyTermin,
        };
    }

    /// <summary>
    /// Replaces whatever payment the fill put on the invoice with the one deferred payment of the requested form, due as
    /// asked. A refusal means nothing is saved.
    /// </summary>
    private static (List<PlatnoscDokumentu> Added, string? Refusal) AddPayment(
        IDokumentZakupu invoice,
        FormaPlatnosci form,
        Rules.PurchaseForm facts,
        PurchaseInvoiceFromReceiptsRequest request,
        ILogger logger)
    {
        var added = new List<PlatnoscDokumentu>();
        var platnosci = invoice.Platnosci;
        try
        {
            foreach (var payment in invoice.Dane.PlatnosciDokumentow.ToList())
            {
                platnosci.Usun(payment);
            }

            invoice.Przelicz();
            if (!platnosci.CzyMoznaDodacPlatnosc(form))
            {
                return (added, $"paymentMethod: Nexo does not allow {Rules.Label(facts)} on this invoice (CzyMoznaDodacPlatnosc is false).");
            }

            added.AddRange(platnosci.DodajPlatnoscOdroczona(form));
            if (added.Count != 1)
            {
                return (added, RequestedPaymentRules.SplitByForm(Rules.PaymentForm(facts), added.Count));
            }

            if (request.DueDate is DateTime dueDate)
            {
                added[0].Termin = dueDate.Date;
            }
            else
            {
                added[0].TerminDni = request.DueDays;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "[FZ from PZ] Adding {Form} failed; nothing is saved", Rules.Label(facts));
            return (added, $"paymentMethod: Nexo did not add {Rules.Label(facts)}: {ex.Message}");
        }

        return (added, null);
    }

    private static List<RequestedPaymentRules.Added> PaymentsBeforeSave(DokumentDZ header, IEnumerable<PlatnoscDokumentu> added) =>
        header.PlatnosciDokumentow.Concat(added).Distinct()
            .Select(p => new RequestedPaymentRules.Added(
                SdkMember.Read(() => p.FormaPlatnosci == null ? (int?)null : p.FormaPlatnosci.Id, null),
                p.RodzajPlatnosci,
                p.KwotaDokumentu,
                p.Termin,
                p.TerminDni))
            .ToList();

    private static Rules.HeaderFacts HeaderFacts(DokumentDZ header) => new(
        TenantBranch.Read(header),
        SdkMember.Read(() => header.Podmiot == null ? header.PodmiotId : header.Podmiot.Id, null),
        SdkMember.Read(() => header.Magazyn == null ? header.MagazynId : header.Magazyn.Id, null),
        SdkMember.Text(() => header.Waluta?.Symbol),
        SdkMember.Text(() => header.TransakcjaHandlowa?.Symbol),
        SdkMember.Text(() => header.NumerZewnetrzny),
        header.DataWydaniaWystawienia,
        header.DataWprowadzenia,
        header.DataSprzedazy);

    private static List<Rules.LineFacts> Lines(DokumentDZ header, IReadOnlyCollection<PozycjaDokumentu> additional) =>
        header.Pozycje
            .OrderBy(p => p.LP)
            .Select((p, index) => new Rules.LineFacts(
                index + 1,
                SdkMember.Read(() => p.AsortymentAktualny == null ? p.AsortymentAktualnyId : p.AsortymentAktualny.Id, null),
                SdkMember.Text(() => p.AsortymentAktualny?.Symbol),
                p.Ilosc,
                Realizations(p),
                additional.Contains(p),
                SdkMember.Read(() => (decimal?)p.IloscWJednostceBazowej, null)))
            .ToList();

    /// <summary>
    /// After the save, how the saved invoice's lines realize the requested PZ lines, read back in SQL:
    /// <c>savedRealization</c>, and the <c>notKept</c> statements of <see cref="Rules.NotKeptRealization"/>. A read-back
    /// that fails is itself not kept: the full realization cannot be shown. (The document-level link is
    /// <see cref="Rules.CheckSavedRealization"/>.)
    /// </summary>
    private static List<string> CheckSavedLineRealization(
        Uchwyt sfera,
        int documentId,
        string saved,
        IReadOnlyList<Rules.ReceiptFacts> receipts,
        PurchaseInvoiceFromReceiptsDto result,
        ILogger logger)
    {
        List<string> notKept;
        try
        {
            var lines = SavedLines(sfera, documentId);
            result.SavedRealization = Rules.SavedRealization(receipts, lines)
                .Select(row => new PurchaseInvoiceRealizationDto
                {
                    ReceiptId = row.ReceiptId,
                    ReceiptLineId = row.ReceiptLineId,
                    BaseQuantity = row.BaseQuantity,
                    InvoiceLines = row.InvoiceLines.ToList(),
                    InvoicedBaseQuantity = row.InvoicedBaseQuantity,
                    RecordQuantity = row.RecordQuantity,
                })
                .ToList();
            notKept = Rules.NotKeptRealization(saved, receipts, lines);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "[FZ from PZ] Reading back how {Id} realizes the receipts failed", documentId);
            notKept = new List<string> { Rules.RealizationReadBackFailed(saved, documentId) };
        }

        foreach (var problem in notKept)
        {
            logger.LogWarning("[FZ from PZ] {Problem}", problem);
        }

        return notKept;
    }

    /// <summary>
    /// The saved invoice's lines in order, with their base-unit quantity and the realization records Nexo stored
    /// (<c>RealizacjaPozycji</c> with <c>Istnieje</c>: the records that count), read in SQL as flat projections: entities
    /// the shared context loaded before the save keep the values they had then.
    /// </summary>
    private static List<Rules.LineFacts> SavedLines(Uchwyt sfera, int documentId)
    {
        var lines = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == documentId)
            .SelectMany(d => d.Pozycje.Select(p => new
            {
                p.Id,
                p.LP,
                p.AsortymentAktualnyId,
                ProductSymbol = p.AsortymentAktualny == null ? null : p.AsortymentAktualny.Symbol,
                p.Ilosc,
                p.IloscWJednostceBazowej,
            }))
            .ToList();
        var records = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == documentId)
            .SelectMany(d => d.Pozycje)
            .SelectMany(p => p.PozycjeRealizowane)
            .Where(r => r.Istnieje)
            .Select(r => new { r.PozycjaRealizujacaId, r.PozycjaRealizowanaId, r.Ilosc })
            .ToList()
            .ToLookup(r => r.PozycjaRealizujacaId);

        return lines
            .OrderBy(p => p.LP)
            .Select((p, index) =>
            {
                var realized = Rules.Realizations(records[p.Id].Select(r => new Rules.RealizationRef(null, r.PozycjaRealizowanaId, r.Ilosc)));
                return new Rules.LineFacts(index + 1, p.AsortymentAktualnyId, p.ProductSymbol, p.Ilosc, realized, realized.Count == 0, p.IloscWJednostceBazowej);
            })
            .ToList();
    }

    /// <summary>
    /// The receipt lines an invoice line realizes. <c>PozycjeRealizowane</c> holds the realization records
    /// (<c>RealizacjaPozycji</c>) in which this line is the realizing one; each names the realized line
    /// (<c>PozycjaRealizowana</c>, key <c>PozycjaRealizowanaId</c>). <c>WypelnijNaPodstawiePZ</c> creates them
    /// (<c>OznaczRealizacje</c>). An unreadable collection gives no ids, which the realization check refuses.
    /// </summary>
    public static List<int> RealizedLineIds(PozycjaDokumentu line) => Realizations(line).Select(r => r.LineId).ToList();

    /// <summary>
    /// <see cref="RealizedLineIds"/> with the quantity each realized line gets (<c>RealizacjaPozycji.Ilosc</c>, added up per
    /// line). An unreadable collection gives none.
    /// </summary>
    public static List<Rules.RealizedLine> Realizations(PozycjaDokumentu line) =>
        SdkMember.Read(() => Rules.Realizations(line.PozycjeRealizowane
            .Select(r => new Rules.RealizationRef(r.PozycjaRealizowana != null ? r.PozycjaRealizowana.Id : (int?)null, r.PozycjaRealizowanaId, r.Ilosc))),
            new List<Rules.RealizedLine>());

    /// <summary>Every FZ issued on <paramref name="day"/>, with its supplier's NIP and gross, read in SQL.</summary>
    private static List<Rules.InvoiceOnDate> InvoicesOn(Uchwyt sfera, DateTime day)
    {
        var from = day.Date;
        var to = from.AddDays(1);
        return sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Symbol.StartsWith("FZ") && d.DataWydaniaWystawienia >= from && d.DataWydaniaWystawienia < to)
            .Select(d => new { d.Id, Number = d.NumerWewnetrzny.PelnaSygnatura, Nip = d.Podmiot.NIP, Gross = d.Wartosc.BruttoPoRabacie })
            .ToList()
            .Select(d => new Rules.InvoiceOnDate(d.Id, d.Number, d.Nip, d.Gross))
            .ToList();
    }

    /// <summary>The supplier's FZ with an invoice number, read in SQL, for the duplicate check.</summary>
    private static List<Rules.SupplierInvoice> SupplierInvoices(Uchwyt sfera, int? supplierId)
    {
        if (supplierId is not int id)
        {
            return new List<Rules.SupplierInvoice>();
        }

        return sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.PodmiotId == id && d.Symbol.StartsWith("FZ") && d.NumerZewnetrzny != null)
            .Select(d => new { d.Id, Number = d.NumerWewnetrzny.PelnaSygnatura, d.NumerZewnetrzny })
            .ToList()
            .Select(d => new Rules.SupplierInvoice(d.Id, d.Number, d.NumerZewnetrzny))
            .ToList();
    }

    /// <summary>The request and PZ part of the result, before anything is filled.</summary>
    private static PurchaseInvoiceFromReceiptsDto Preview(
        PurchaseInvoiceFromReceiptsRequest request,
        IReadOnlyList<Rules.ReceiptFacts> receipts,
        Rules.ReceiptFacts main) => new()
    {
        ValidateOnly = request.ValidateOnly,
        SupplierId = main.SupplierId,
        SupplierName = main.SupplierName,
        BranchSymbol = main.Branch,
        WarehouseSymbol = main.WarehouseSymbol,
        Currency = main.Currency,
        IssueDate = request.IssueDate?.Date,
        EntryDate = (request.EntryDate ?? request.IssueDate)?.Date,
        SaleDate = request.SaleDate?.Date,
        ExternalNumber = request.ExternalNumber?.Trim(),
        Receipts = receipts.Select(r => new PurchaseInvoiceReceiptDto
        {
            Id = r.Id,
            Number = r.Number,
            IssueDate = r.IssueDate,
            ExternalNumber = r.ExternalNumber,
            TotalNet = r.TotalNet,
            TotalGross = r.TotalGross,
            Lines = r.Positions.Count,
            InvoicingDeadline = r.InvoicingDeadline,
        }).ToList(),
        ReceiptsTotalNet = receipts.Sum(r => r.TotalNet),
        ReceiptsTotalGross = receipts.Sum(r => r.TotalGross),
        ExpectedTotalGross = request.ExpectedTotalGross,
        ExpectedAmountToPay = request.ExpectedAmountToPay,
        Tolerance = request.ExpectedTotalGross.HasValue || request.ExpectedAmountToPay.HasValue ? request.Tolerance ?? 0m : null,
    };

    /// <summary>The filled invoice's header, lines, totals and payment, as Nexo holds them before the save.</summary>
    private static void Fill(
        PurchaseInvoiceFromReceiptsDto result,
        Uchwyt sfera,
        IDokumentZakupu invoice,
        IReadOnlyCollection<PozycjaDokumentu> additional,
        IEnumerable<PlatnoscDokumentu> added)
    {
        var header = invoice.Dane;
        result.Number = SdkMember.Text(() => invoice.ZrodloNumerowRezerwujace?.PodajPrzewidywanyNumer(header)?.ToString()?.Trim());
        result.NumberIsPreview = true;
        result.BranchSymbol = TenantBranch.Read(header) ?? result.BranchSymbol;
        result.WarehouseSymbol = SdkMember.Text(() => header.Magazyn?.Symbol) ?? result.WarehouseSymbol;
        result.Currency = SdkMember.Text(() => header.Waluta?.Symbol) ?? result.Currency;
        result.TradeTransactionSymbol = SdkMember.Text(() => header.TransakcjaHandlowa?.Symbol);
        result.TradeTransactionName = SdkMember.Text(() => header.TransakcjaHandlowa?.Nazwa);
        result.IssueDate = header.DataWydaniaWystawienia;
        result.EntryDate = header.DataWprowadzenia;
        result.SaleDate = header.DataSprzedazy;
        result.ExternalNumber = SdkMember.Text(() => header.NumerZewnetrzny);
        result.TotalNet = SdkMember.Read(() => header.Wartosc.NettoPoRabacie, 0m);
        result.TotalVat = SdkMember.Read(() => header.Wartosc.VatPoRabacie, 0m);
        result.TotalGross = SdkMember.Read(() => header.Wartosc.BruttoPoRabacie, 0m);
        result.AmountToPay = header.KwotaDoZaplaty;

        var positionReceipts = result.Receipts.Count == 0
            ? new Dictionary<int, int>()
            : ReceiptOfPositions(sfera, result.Receipts.Select(r => r.Id).ToList());
        result.Lines = header.Pozycje
            .OrderBy(p => p.LP)
            .Select((p, index) =>
            {
                var realized = RealizedLineIds(p);
                return new PurchaseInvoiceLineDto
                {
                    LineNumber = index + 1,
                    ProductId = SdkMember.Read(() => p.AsortymentAktualny == null ? p.AsortymentAktualnyId : p.AsortymentAktualny.Id, null),
                    ProductSymbol = SdkMember.Text(() => p.AsortymentAktualny?.Symbol),
                    ProductName = SdkMember.Text(() => p.AsortymentAktualny?.Nazwa),
                    Quantity = p.Ilosc,
                    BaseQuantity = SdkMember.Read(() => (decimal?)p.IloscWJednostceBazowej, null),
                    Unit = SdkMember.Text(() => p.JednostkaMiaryAs?.JednostkaMiary?.Symbol),
                    PriceNet = SdkMember.Read(() => p.Cena.NettoPoRabacie, 0m),
                    VatRate = SdkMember.Text(() => p.StawkaVat?.Symbol),
                    Net = SdkMember.Read(() => p.Wartosc.NettoPoRabacie, 0m),
                    Vat = SdkMember.Read(() => p.Wartosc.VatPoRabacie, 0m),
                    Gross = SdkMember.Read(() => p.Wartosc.BruttoPoRabacie, 0m),
                    Additional = additional.Contains(p),
                    RealizedReceiptLineIds = realized,
                    ReceiptId = realized.Select(id => positionReceipts.TryGetValue(id, out var receipt) ? receipt : (int?)null)
                        .FirstOrDefault(id => id.HasValue),
                };
            })
            .ToList();

        result.Payments = header.PlatnosciDokumentow.Concat(added).Distinct()
            .Select(p => new DocumentPaymentDto
            {
                Kind = RequestedPaymentRules.KindName(p.RodzajPlatnosci),
                PaymentMethodId = SdkMember.Read(() => p.FormaPlatnosci == null ? (int?)null : p.FormaPlatnosci.Id, null),
                PaymentMethod = SdkMember.Text(() => p.FormaPlatnosci?.Nazwa),
                Amount = p.KwotaDokumentu,
                DueDate = p.Termin,
                DueDays = p.TerminDni,
            })
            .ToList();
    }

    /// <summary>PZ line id → PZ id, read in SQL, to show which PZ each invoice line comes from.</summary>
    private static Dictionary<int, int> ReceiptOfPositions(Uchwyt sfera, List<int> receiptIds) =>
        sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => receiptIds.Contains(d.Id))
            .SelectMany(d => d.Pozycje.Select(p => new { PositionId = p.Id, ReceiptId = d.Id }))
            .ToList()
            .GroupBy(p => p.PositionId)
            .ToDictionary(g => g.Key, g => g.First().ReceiptId);

    private static Rules.ProductFacts? FindProduct(Uchwyt sfera, PurchaseInvoiceAdditionalItem item)
    {
        var products = sfera.Asortymenty().Dane.Wszystkie();
        var query = item.ProductId is int id
            ? products.Where(a => a.Id == id)
            : products.Where(a => a.Symbol == item.ProductSymbol);
        var rows = query
            .Select(a => new { a.Id, a.Symbol, a.Nazwa, KeepsStock = a.Rodzaj == null ? (bool?)null : a.Rodzaj.StanyMagazynowe })
            .Take(2)
            .ToList()
            .Where(a => item.ProductId.HasValue || string.Equals(a.Symbol, item.ProductSymbol, StringComparison.Ordinal))
            .ToList();
        return rows.Count == 1 ? new Rules.ProductFacts(rows[0].Id, rows[0].Symbol, rows[0].Nazwa, rows[0].KeepsStock) : null;
    }

    private static Outcome Refused(string message, IEnumerable<string> errors, PurchaseInvoiceFromReceiptsDto result)
    {
        var outcome = new Outcome { Status = Status.Refused, Message = message, Result = result };
        outcome.Errors.AddRange(errors);
        return outcome;
    }

    private sealed class FormRow
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public bool Active { get; set; }
        public bool HasType { get; set; }
        public bool Deferred { get; set; }
        public bool Purchase { get; set; }
        public string? Currency { get; set; }
    }
}
