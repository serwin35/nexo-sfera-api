using System.Reflection;
using InsERT.Moria.ModelDanych;
using InsERT.Mox.BusinessObjects;
using InsERT.Mox.DataAccess;
using InsERT.Mox.ObiektyBiznesowe;
using InsERT.Mox.Validation;
using InsERT.Mox.Work;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// <c>Bledy</c> lists only entities with an Error-severity entry, so once Nexo can save it is empty: the warnings and info
/// a client sees (<c>nexoMessages</c>) are read from the entities of the business object and of the other business
/// objects of its unit of work (<see cref="SdkErrors.Notes"/>). Real <c>DataErrorInfo</c>, <c>DataDomain</c> and
/// <c>UnitOfWork</c> from the SDK; the business objects are proxies.
/// </summary>
public sealed class SdkErrorsNotesTests
{
    [DefaultSeverity(DataErrorSeverity.Warning)]
    private sealed class CollectiveIdentifierWarning : DataErrorBase
    {
        public override string ToString() => "Rozliczenia spoza identyfikatora zbiorczego";
    }

    [DefaultSeverity(DataErrorSeverity.Info)]
    private sealed class RenumberedInfo : DataErrorBase
    {
        public override string ToString() => "Zaktualizowano rezerwację numeru";
    }

    private sealed class UnmarkedError : DataErrorBase
    {
        public override string ToString() => "not set";
    }

    [Fact]
    public void AWarningOnAnEntityWithoutErrorsIsANoteThoughBledyIsEmpty()
    {
        var entity = new Entity();
        entity.Add(new CollectiveIdentifierWarning(), "NumerKSeF");
        entity.Add(new RenumberedInfo());
        var businessObject = BusinessObject(entity);

        Assert.Empty(SdkErrors.Of(businessObject));
        Assert.Equal(
            new[] { "Zaktualizowano rezerwację numeru", "NumerKSeF: Rozliczenia spoza identyfikatora zbiorczego" },
            SdkErrors.Notes(businessObject));
    }

    [Fact]
    public void TheSdk63CollectiveIdentifierWarningsReachTheClient()
    {
        // The real SDK 63 types Nexo adds on settlements and bank operations: none blocks, each is a message.
        IDataError[] warnings =
        {
            new InsERT.Moria.Rozrachunki.RozliczeniaBezNumeruKSeFOstrzezenie(),
            new InsERT.Moria.Rozrachunki.RozliczeniaSpozaIdentyfikatoraZbiorczegoOstrzezenie(),
            new InsERT.Moria.Rozrachunki.BrakIdentyfikatoraZbiorczegoOstrzezenie(),
            new InsERT.Moria.Rozrachunki.BrakDanychIdentyfikatoraZbiorczegoOstrzezenie(),
            new InsERT.Moria.Finanse.BrakIdentyfikatoraZbiorczegoTytulOstrzezenie("IZ/2026/1"),
            new InsERT.Moria.Finanse.NiezgodnyIdentyfikatorZbiorczyTytulOstrzezenie("IZ/2026/1", "IZ/2026/2"),
        };
        var entity = new Entity();
        foreach (var warning in warnings)
        {
            entity.Add(warning, "NumerKSeF");
        }

        Assert.All(warnings, warning => Assert.False(SdkErrors.Blocks(warning)));
        Assert.Equal(
            warnings.Select(w => $"NumerKSeF: {w.ToString()!.Trim()}").Distinct(),
            SdkErrors.Notes(BusinessObject(entity)));
    }

    [Fact]
    public void AnEntryThatBlocksIsNoNote()
    {
        // A member Nexo fills only on save (a compensation's WalutaWartosci) is not a message for the client.
        var entity = new Entity();
        entity.Add(new UnmarkedError(), "WalutaWartosci");
        entity.Add(new CollectiveIdentifierWarning());

        Assert.Equal(new[] { "Rozliczenia spoza identyfikatora zbiorczego" }, SdkErrors.Notes(BusinessObject(entity)));
    }

    [Fact]
    public void TheOtherBusinessObjectsOfTheUnitOfWorkAreRead()
    {
        // Rozlicz settles a copy of the invoice's settlement loaded into the correction's unit of work; SDK 63 puts its
        // collective-identifier warning on that copy.
        var own = new Entity();
        own.Add(new RenumberedInfo());
        var invoiceSettlement = new Entity();
        invoiceSettlement.Add(new CollectiveIdentifierWarning(), "NumerKSeF");
        using var unitOfWork = new UnitOfWork();
        var correction = BusinessObject(own, unitOfWork);
        var copy = BusinessObject(invoiceSettlement, unitOfWork);
        Enlist(unitOfWork, correction);
        Enlist(unitOfWork, copy);

        Assert.Equal(
            new[] { "Zaktualizowano rezerwację numeru", "NumerKSeF: Rozliczenia spoza identyfikatora zbiorczego" },
            SdkErrors.Notes(correction));
    }

    [Fact]
    public void AnEntityTwoBusinessObjectsReachIsReadOnce()
    {
        var shared = new Entity();
        shared.Add(new CollectiveIdentifierWarning());
        using var unitOfWork = new UnitOfWork();
        var first = BusinessObject(shared, unitOfWork);
        Enlist(unitOfWork, first);
        Enlist(unitOfWork, BusinessObject(shared, unitOfWork));

        Assert.Equal(new[] { "Rozliczenia spoza identyfikatora zbiorczego" }, SdkErrors.Notes(first));
    }

    [Fact]
    public void ASettlementsMessageNamesItsSourceDocument()
    {
        // A BP that settles two invoices: each warning says which invoice's settlement it is on.
        var first = new SettlementEntity("FS 12/2026");
        first.Add(new CollectiveIdentifierWarning(), "NumerKSeF");
        var second = new SettlementEntity("FS 13/2026");
        second.Add(new CollectiveIdentifierWarning(), "NumerKSeF");
        using var unitOfWork = new UnitOfWork();
        var payment = BusinessObject(new Entity(), unitOfWork);
        Enlist(unitOfWork, payment);
        Enlist(unitOfWork, BusinessObject(first, unitOfWork));
        Enlist(unitOfWork, BusinessObject(second, unitOfWork));

        Assert.Equal(
            new[]
            {
                "FS 12/2026: NumerKSeF: Rozliczenia spoza identyfikatora zbiorczego",
                "FS 13/2026: NumerKSeF: Rozliczenia spoza identyfikatora zbiorczego",
            },
            SdkErrors.Notes(payment));
    }

    [Fact]
    public void AnUnreadableBusinessObjectDoesNotHideTheOthers()
    {
        var copy = new Entity();
        copy.Add(new CollectiveIdentifierWarning());
        using var unitOfWork = new UnitOfWork();
        var broken = BusinessObject(new Entity(), unitOfWork);
        ((WalkableBusinessObjectStub)(object)broken).Broken = true;
        Enlist(unitOfWork, broken);
        Enlist(unitOfWork, BusinessObject(copy, unitOfWork));

        Assert.Equal(new[] { "Rozliczenia spoza identyfikatora zbiorczego" }, SdkErrors.Notes(broken));
    }

    [Fact]
    public void ABusinessObjectWithoutItsDataGivesNoNotes()
    {
        var bare = DispatchProxy.Create<IObiektBiznesowy, BusinessObjectStub>();

        Assert.Empty(SdkErrors.Notes(bare));
    }

    private static IObiektBiznesowy BusinessObject(IIdentifiable data, UnitOfWork? unitOfWork = null)
    {
        var proxy = DispatchProxy.Create<IWalkableBusinessObject, WalkableBusinessObjectStub>();
        var stub = (WalkableBusinessObjectStub)(object)proxy;
        stub.Data = data;
        stub.UnitOfWork = unitOfWork;
        return proxy;
    }

    /// <summary>What Nexo does when a business object joins a unit of work: it subscribes to its events.</summary>
    private static void Enlist(UnitOfWork unitOfWork, IObiektBiznesowy businessObject)
    {
        var stub = (WalkableBusinessObjectStub)(object)businessObject;
        ((IUnitOfWorkEvents)unitOfWork).GetAllDataQuery += stub.OnGetAllData;
    }

    /// <summary>A real <c>Rozrachunek</c> whose validation entries are kept in a real <c>DataErrorInfo</c>.</summary>
    public sealed class SettlementEntity : Rozrachunek, ITypedDataErrorInfo
    {
        private readonly Entity _entries = new();

        public SettlementEntity(string sourceDocument) => DokumentZrodlowy = sourceDocument;

        public void Add(IDataError error, params string[] members) => _entries.Add(error, members);

        IEnumerable<IDataError> ITypedDataErrorInfo.Errors => _entries.Errors;
        bool ITypedDataErrorInfo.HasErrors => _entries.HasErrors;
        IEnumerable<IDataError> ITypedDataErrorInfo.this[string member] => _entries[member];
        ILookup<IDataError, string> ITypedDataErrorInfo.MemberErrors => _entries.MemberErrors;

        event EventHandler<TypedDataErrorInfoChangedEventArgs>? ITypedDataErrorInfo.Changed
        {
            add => ((ITypedDataErrorInfo)_entries).Changed += value;
            remove => ((ITypedDataErrorInfo)_entries).Changed -= value;
        }
    }

    /// <summary>An SDK entity: identifiable, its validation entries in a real <c>DataErrorInfo</c>.</summary>
    public sealed class Entity : IIdentifiable, ITypedDataErrorInfo
    {
        private readonly DataErrorInfo _info = new();

        private ITypedDataErrorInfo Info => _info;

        /// <summary>An entry of the entity, or of its members; the overload without members is the entity's own.</summary>
        public void Add(IDataError error, params string[] members)
        {
            if (members.Length == 0) _info.AddError(error);
            else _info.AddError(error, members);
        }

        public bool HasPersistentId => true;
        public object Id => 1;
        public Type IdType => typeof(int);

        public IEnumerable<IDataError> Errors => Info.Errors;
        public bool HasErrors => Info.HasErrors;
        public IEnumerable<IDataError> this[string member] => Info[member];
        public ILookup<IDataError, string> MemberErrors => Info.MemberErrors;

        public event EventHandler<TypedDataErrorInfoChangedEventArgs>? Changed
        {
            add => Info.Changed += value;
            remove => Info.Changed -= value;
        }
    }
}

/// <summary>The SDK business object as the bridge sees it: Nexo's <c>BusinessObject&lt;,,&gt;</c> implements all of these.</summary>
public interface IWalkableBusinessObject : IObiektBiznesowy, IBusinessObject, IGetDataDomain, IGetUnitOfWork
{
}

/// <summary>Answers <c>Bledy</c> (empty: nothing blocks), <c>Data</c>, <c>DataDomain</c> and <c>UnitOfWork</c>.</summary>
public class WalkableBusinessObjectStub : DispatchProxy
{
    public IIdentifiable? Data { get; set; }

    /// <summary>Reading <c>Data</c> throws, as an unreadable business object would.</summary>
    public bool Broken { get; set; }

    public UnitOfWork? UnitOfWork { get; set; }

    public void OnGetAllData(object? sender, GetAllDataEventArgs e)
    {
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
    {
        "get_Bledy" or "get_InvalidData" => Array.Empty<ITypedDataErrorInfo>(),
        "get_Data" => Broken ? throw new InvalidOperationException("unreadable") : Data,
        "get_DataDomain" => new DataDomain(),
        "get_UnitOfWork" => UnitOfWork,
        _ => throw new NotSupportedException(targetMethod?.Name),
    };
}
