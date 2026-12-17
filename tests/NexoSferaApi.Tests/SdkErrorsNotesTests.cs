using System.Reflection;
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
    public void ABusinessObjectWithoutItsDataGivesNoNotes()
    {
        var bare = DispatchProxy.Create<IObiektBiznesowy, BusinessObjectStub>();

        Assert.Empty(SdkErrors.Notes(bare));
    }

    private static IObiektBiznesowy BusinessObject(Entity data, UnitOfWork? unitOfWork = null)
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

    public UnitOfWork? UnitOfWork { get; set; }

    public void OnGetAllData(object? sender, GetAllDataEventArgs e)
    {
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
    {
        "get_Bledy" or "get_InvalidData" => Array.Empty<ITypedDataErrorInfo>(),
        "get_Data" => Data,
        "get_DataDomain" => new DataDomain(),
        "get_UnitOfWork" => UnitOfWork,
        _ => throw new NotSupportedException(targetMethod?.Name),
    };
}
