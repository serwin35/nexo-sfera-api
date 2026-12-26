using System.Globalization;
using InsERT.Moria.Bank;
using InsERT.Moria.Kasa;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using InsERT.Mox.BusinessObjects;
using InsERT.Mox.Runtime;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Creates a transfer between a main bank account and its VAT account: two linked bank operations of Nexo's kind
/// "transfer", one on each account, in one <c>Zapisz()</c>. Every check runs before anything is saved; any refusal saves
/// nothing.
/// </summary>
/// <remarks>
/// <para>
/// Built the way Nexo builds the transfers of a split payment (<c>OperacjaBankowaBO</c>, IL of SDK 63.0.0.9652). The main
/// side: <c>UtworzPowiazanaOperacjeBankowaNaKwoteVAT</c> (kind, <c>TypCGFTransferu</c>, <c>TypTransferuVAT</c>,
/// <c>ElementTransferu.Centrum</c> = the VAT account, in that order: setting the kind clears the account and
/// <c>TypCGFTransferu</c>). The VAT side:
/// <c>StworzTransferNaRachunkuVAT</c>, which is <c>IOperacjaBankowa.WypelnijNaPodstawie(ElementTransferu)</c> on a second
/// operation: it copies amount, date and title, turns the direction round, sets the other <c>TypTransferuVAT</c> and links
/// the two. Nexo's own method cannot be called for a transfer alone: it takes the amount and the link from a split payment.
/// </para>
/// <para>
/// Both or neither: the second operation is created in the unit of work of the first (<see cref="CreateIn"/>), and
/// <c>Zapisz()</c> of the object that owns it is one <c>UnitOfWork.SaveChanges()</c> over everything in it.
/// </para>
/// <para>
/// The negative balance of the VAT account is a warning Nexo adds while saving
/// (<c>SaldoRachunkuBankowegoVATJestUjemneOstrzezenie</c> in <c>ChangesSaving</c>), so the messages are read again after the
/// save, and a dry run does not have it.
/// </para>
/// <para>Must run on the SDK thread.</para>
/// </remarks>
public static class VatTransferWriter
{
    /// <summary>Result of <see cref="Create"/>.</summary>
    public sealed class Outcome
    {
        public bool DryRun { get; init; }
        public string Message { get; init; } = string.Empty;

        /// <summary>A refusal's stable code, one of <see cref="VatTransferRules"/>.</summary>
        public string? Code { get; init; }
        public List<string> Errors { get; init; } = new();

        /// <summary>The saved operation on the main account.</summary>
        public int? OperationId { get; init; }

        /// <summary>The saved operation on the VAT account.</summary>
        public int? VatOperationId { get; init; }

        /// <summary>The operations that already carry the request's <c>externalReference</c> (nothing saved).</summary>
        public IReadOnlyList<int> ExistingOperationIds { get; init; } = Array.Empty<int>();

        /// <summary>Nexo's warnings and info on both operations.</summary>
        public List<string> NexoMessages { get; init; } = new();

        /// <summary>A dry run: both operations as Nexo held them before they were discarded (no ids).</summary>
        public VatTransferDto? Preview { get; init; }

        public bool Conflict => ExistingOperationIds.Count > 0;
    }

    /// <summary>
    /// Checks, creates both operations and saves them unless <see cref="CreateVatTransferRequest.DryRun"/>. The request has
    /// passed <see cref="VatTransferRules.CheckRequest"/>. The reference is looked up first, so a repeated request gets the
    /// existing pair whatever the company's parameter says by then.
    /// </summary>
    public static Outcome Create(Uchwyt sfera, CreateVatTransferRequest request, ILogger logger)
    {
        // A failed search throws: it is never read as "no operation", or the transfer would be saved twice.
        var reference = request.ExternalReference!;
        var existing = BankSettlementWriter.FindByReference(sfera, reference);
        if (existing.Count > 0)
        {
            return new Outcome
            {
                ExistingOperationIds = existing,
                Message = $"externalReference '{reference}' is already on bank operation {string.Join(", ", existing)}; nothing saved",
            };
        }

        if (VatTransferRules.CheckParameter(VatAccountReader.ReadParameter(sfera)) is { } createdByNexo) return Refused(createdByNexo);

        var accountId = request.BankAccountId!.Value;
        if (VatTransferRules.CheckAccount(accountId, VatAccountReader.FindAccount(sfera, accountId), toWrite: true) is { } unusable)
        {
            return Refused(unusable);
        }

        // Read outside the catch below: a failed read is a technical error (500), not a refusal.
        var account = BankAccountReader.Own(sfera).First(r => r.Id == accountId);
        if (TransferKind(sfera) is not { } kind)
        {
            return RefusedByNexo(new List<string> { "Nexo has no active kind of bank operation of the type transfer." });
        }

        using IOperacjaBankowa main = sfera.OperacjeBankowe().Utworz();
        IOperacjaBankowa vat;
        try
        {
            FillMainSide(main.Dane, account, kind, request);
            vat = CreateIn(main);
            vat.Dane.ProgramZrodlowy = main.Dane.ProgramZrodlowy;
            vat.Dane.Status = main.Dane.Status;
            vat.WypelnijNaPodstawie(main.Dane.ElementTransferu);
            vat.Dane.DataEfektywna = main.Dane.DataEfektywna;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            // What the setters and WypelnijNaPodstawie refuse with; a technical error of the same type gives the client only
            // the id it is logged with.
            logger.LogWarning(ex, "Nexo refused to build a VAT transfer from bank account {AccountId}", accountId);
            return RefusedByNexo(new List<string> { SdkRejection.Text(ex, logger, "Building a VAT transfer") });
        }

        var messages = SdkErrors.Notes(main);
        if (request.DryRun)
        {
            // What Nexo already holds against the two; the checks it runs only in Zapisz() do not run here.
            var pending = Errors(main, vat);
            if (pending.Count > 0) return RefusedByNexo(pending);

            return new Outcome
            {
                DryRun = true,
                Message = "Dry run: the VAT transfer passes every check; nothing was saved",
                NexoMessages = messages,
                Preview = new VatTransferDto { Operation = Preview(main.Dane), VatOperation = Preview(vat.Dane), NexoMessages = messages },
            };
        }

        if (!main.Zapisz())
        {
            var errors = Errors(main, vat);
            return RefusedByNexo(errors.Count > 0 ? errors : new List<string> { "Nexo refused the save without naming a reason" });
        }

        logger.LogInformation("Created VAT transfer {Direction} of {Amount}: bank operations {Id} and {VatId}",
            request.Direction, request.Amount!.Value.ToString("0.00", CultureInfo.InvariantCulture), main.Dane.Id, vat.Dane.Id);
        return new Outcome
        {
            OperationId = main.Dane.Id,
            VatOperationId = vat.Dane.Id,
            Message = "VAT transfer created successfully",
            NexoMessages = messages.Union(SdkErrors.Notes(main)).ToList(),
        };
    }

    /// <summary>The operation on the main account. The order matters: the kind clears <c>Centrum</c> and <c>TypCGFTransferu</c>.</summary>
    private static void FillMainSide(
        OperacjaBankowa main, RachunekBankowy account, RodzajOperacjiBankowej kind, CreateVatTransferRequest request)
    {
        var date = request.PaymentDate!.Value.Date;
        main.Wplyw = request.Direction == VatTransferRules.FromVat;
        main.Rachunek = account;
        main.RodzajOperacji = kind;
        main.Kwota = request.Amount!.Value;
        main.Data = date;
        main.DataEfektywna = date;
        main.TypCGFTransferu = (byte)TypCGFTransferu.Rachunek;
        main.TypTransferuVAT = (byte)TypTransferuVAT.TransferZRRNaVAT;
        main.ElementTransferu ??= new ElementTransferu();
        main.ElementTransferu.Centrum = main.Rachunek.RachunekBankowyVAT;
        if (request.Title != null) main.Tytul = request.Title;
        main.TNR = request.ExternalReference;
    }

    /// <summary>
    /// The kind Nexo gives its own VAT transfers: the one set in the bank parameters
    /// (<c>DomyslnyRodzajOperacjiBankowejDlaTransferuPP</c>), else the active kind of type "transfer"; null
    /// when there is none.
    /// </summary>
    private static RodzajOperacjiBankowej? TransferKind(Uchwyt sfera)
    {
        const byte transfer = (byte)TypOperacjiBankowejEnum.Transfer;
        return sfera.ParametryBankowosci().DomyslnyRodzajOperacjiBankowejDlaTransferuPP
               ?? sfera.RodzajeOperacjiBankowych().Dane.Wszystkie()
                   .Where(r => r.Aktywny && r.TypOperacjiBankowej == transfer)
                   .OrderBy(r => r.Id)
                   .FirstOrDefault();
    }

    /// <summary>
    /// A new bank operation in the unit of work of <paramref name="owner"/>, which stays its only owner: the call Nexo's
    /// coordinator makes (<c>KoordynatorObiektu.Stworz</c>: the injection container of the unit of work, then
    /// <c>CreateNew</c>). <c>OperacjeBankowe().Utworz()</c> would open a unit of work of its own, saved apart. The unit of
    /// work disposes it.
    /// </summary>
    private static IOperacjaBankowa CreateIn(IOperacjaBankowa owner)
    {
        IInjectionScope scope = ((IGetUnitOfWork)owner).UnitOfWork;
        var operation = scope.ScopedContainer.GetObject<IOperacjaBankowa>();
        ((IBusinessObject)operation).CreateNew();
        return operation;
    }

    private static List<string> Errors(IOperacjaBankowa main, IOperacjaBankowa vat) =>
        SdkErrors.Of(main).Union(SdkErrors.Of(vat)).ToList();

    private static PaymentDto Preview(OperacjaBankowa operation) => new()
    {
        Type = operation.Wplyw ? PaymentType.BP : PaymentType.BW,
        PaymentDate = operation.DataEfektywna ?? operation.Data,
        Amount = operation.Kwota,
        Currency = SdkMember.Read(() => operation.Waluta?.Symbol, null),
        BankAccountId = operation.Rachunek?.Id,
        BankAccountSymbol = operation.Rachunek?.Nazwa,
        BankAccountName = operation.Rachunek?.Nazwa,
        BankAccountNumber = operation.Rachunek?.Numer,
        Title = operation.Tytul,
        ExternalReference = string.IsNullOrEmpty(operation.TNR) ? null : operation.TNR,
        Source = BankOperationReader.SourceName(operation.ZrodloOperacji),
        Reconciled = operation.Status == (byte)StatusOperacjiBankowej.Uzgodniona,
        VatTransferType = VatTransferRules.TransferTypeName(operation.TypTransferuVAT),
    };

    private static Outcome RefusedByNexo(List<string> errors) => new()
    {
        Code = VatTransferRules.RefusedByNexo,
        Message = "Nexo refused the VAT transfer; nothing saved",
        Errors = errors,
    };

    private static Outcome Refused(VatTransferRules.Refusal refusal) => new()
    {
        Code = refusal.Code,
        Message = "VAT transfer refused; nothing saved",
        Errors = { refusal.Error },
    };
}
