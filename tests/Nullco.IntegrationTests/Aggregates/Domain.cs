using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Nullco.Abstractions;

namespace Nullco.IntegrationTests.Aggregates;

public enum OrderStatus
{
    Draft,
    Placed,
    Shipped,
}

/// <summary>mutable な class の集約。 全種類の関連と監査、 version を 1 つにまとめる。</summary>
[NullcoTable("purchase_orders")]
public class PurchaseOrder : IHasDomainEvents
{
    private readonly List<object> _events = new();

    public long Id { get; set; }

    public string Customer { get; set; } = "";

    public OrderStatus Status { get; set; }

    public decimal Total { get; set; }

    public DateOnly? DueOn { get; set; }

    public Guid TrackingCode { get; set; }

    public byte[]? Attachment { get; set; }

    [NullcoEmbedded(Prefix = "ship_")]
    public Address ShipTo { get; set; } = new("", "");

    [NullcoEmbedded(Prefix = "bill_")]
    public Address? BillTo { get; set; }

    public AggregateReference<Member, int>? ApprovedBy { get; set; }

    [NullcoVersion]
    public int? Version { get; set; }

    [NullcoCreatedDate]
    public DateTimeOffset CreatedAt { get; set; }

    [NullcoLastModifiedDate]
    public DateTimeOffset UpdatedAt { get; set; }

    [NullcoCreatedBy]
    public string? CreatedBy { get; set; }

    [NullcoLastModifiedBy]
    public string? UpdatedBy { get; set; }

    [NullcoInsertOnly]
    public string Channel { get; set; } = "web";

    [NullcoReadOnly]
    public string? Region { get; set; }

    [NullcoTransient]
    public string? Memo { get; set; }

    public string Summary => Customer + ":" + Status;

    public List<OrderLine> Lines { get; } = new();

    public HashSet<OrderTag> Tags { get; set; } = new();

    [NullcoMappedCollection(IdColumn = "order_id", KeyColumn = "lang")]
    public Dictionary<string, OrderNote> Notes { get; set; } = new();

    public Receipt? Receipt { get; set; }

    [NullcoTransient]
    public IReadOnlyCollection<object> DomainEvents => _events;

    public void ClearDomainEvents() => _events.Clear();

    public void Ship()
    {
        Status = OrderStatus.Shipped;
        _events.Add("shipped:" + Customer);
    }
}

public sealed record Address(string Street, string City);

[NullcoTable("order_lines")]
public class OrderLine
{
    public string Sku { get; set; } = "";

    public int Quantity { get; set; }

    /// <summary>ID の無い行の子。 親の識別列 (注文 ID と行番号) を引き継ぐ。</summary>
    public List<LineDiscount> Discounts { get; set; } = new();
}

[NullcoTable("line_discounts")]
public sealed record LineDiscount(string Code, decimal Amount);

[NullcoTable("order_tags")]
public sealed record OrderTag(string Label);

[NullcoTable("order_notes")]
public sealed record OrderNote(string Body);

/// <summary>自前の ID を持つ 1-1 の子と、 その子。</summary>
[NullcoTable("receipts")]
public class Receipt
{
    public int Id { get; set; }

    public string Number { get; set; } = "";

    public List<ReceiptItem> Items { get; set; } = new();
}

[NullcoTable("receipt_items")]
public sealed record ReceiptItem(string Label);

/// <summary>immutable な record の集約。</summary>
[NullcoTable("members")]
public sealed record Member([property: NullcoId] int Id, string Name, string? Email, int Age, bool IsActive);

public sealed record MemberName(string Name, int Age);

/// <summary>複合キーの集約。 採番されないため、 新規かどうかは version で判定する。</summary>
[NullcoTable("stocks")]
public sealed record Stock([NullcoId, NullcoEmbedded] StockKey Key, int Quantity, [NullcoVersion] long Version, IReadOnlyList<StockMove> Moves);

public sealed record StockKey(string Warehouse, string Sku);

[NullcoTable("stock_moves")]
public sealed record StockMove(int Delta);

/// <summary>呼び出し側が ID を決める集約。</summary>
[NullcoTable("documents")]
public sealed class Document : IPersistable
{
    public Guid Id { get; init; }

    public string Title { get; set; } = "";

    public bool IsNew { get; set; }
}

/// <summary>集約の一部だけを見せる interface。 実装は生成される。</summary>
public interface IOrderHeadline
{
    long Id { get; }

    string Customer { get; }

    string? CreatedBy { get; }

    string Label => Id > 0 ? Customer + "/" + CreatedBy : "";
}

public interface IOrderView : IOrderHeadline
{
    OrderStatus Status { get; }

    DateOnly? DueOn { get; }

    AggregateReference<Member, int>? ApprovedBy { get; }

    ICityView ShipTo { get; }

    ICityView? BillTo { get; }

    string Describe(string prefix) => prefix + ShipTo.City + (BillTo is null ? "" : "/" + BillTo.City);

    public interface ICityView
    {
        string City { get; }
    }
}

public sealed record OrderDestination(long Id, Address ShipTo, Address? BillTo);

public interface IOrderRepository : IAsyncPagingAndSortingRepository<PurchaseOrder, long>, IPagingAndSortingRepository<PurchaseOrder, long>
{
    Task<IReadOnlyList<PurchaseOrder>> FindByCustomerOrderByIdDescAsync(string customer, CancellationToken cancellationToken = default);

    Task<List<PurchaseOrder>> FindByShipToCityAsync(string city);

    Task<int> CountByStatusAsync(OrderStatus status);

    Task<PurchaseOrder?> FindByTrackingCodeAsync(Guid trackingCode);

    Task<List<PurchaseOrder>> FindByApprovedByAsync(int approvedBy);

    Task<List<PurchaseOrder>> FindByDueOnBeforeAsync(DateOnly dueOn);

    Task<int> DeleteByCustomerAsync(string customer);

    Task<List<PurchaseOrder>> FindRawAsync(string customer, CancellationToken cancellationToken = default);

    PurchaseOrder? FindRaw(long id);

    IOrderHeadline? FindHeadline(long id);

    Task<List<IOrderView>> FindViewsByCustomerOrderByIdAsync(string customer);

    Task<List<OrderDestination>> FindDestinationsByCustomerAsync(string customer);

    Page<IOrderHeadline> FindHeadlinesByStatus(OrderStatus status, PageRequest page);

    IAsyncEnumerable<IOrderHeadline> StreamHeadlinesByCustomer(string customer, CancellationToken cancellationToken = default);

    Task<bool> RenameAsync(long id, string customer);

    PurchaseOrder? FindLocked(long id);
}

public interface IMemberRepository : IAsyncPagingAndSortingRepository<Member, int>, IPagingAndSortingRepository<Member, int>,
    IQueryByExampleRepository<Member>, IAsyncQueryByExampleRepository<Member>
{
    IReadOnlyList<Member> FindByNameContainingIgnoreCase(string name);

    IReadOnlyList<Member> FindByNameStartingWith(string name);

    IReadOnlyList<Member> FindByAgeBetweenAndIsActiveTrue(int low, int high);

    IReadOnlyList<Member> FindByAgeLessThanOrEmailIsNullOrderByAgeDescNameAsc(int age);

    IReadOnlyList<Member> FindByEmail(string? email);

    IReadOnlyList<Member> FindByEmailNot(string? email);

    IReadOnlyList<Member> FindByAgeIn(IEnumerable<int> ages);

    IReadOnlyList<Member> FindByAgeNotIn(params int[] ages);

    IReadOnlyList<Member> FindTop2ByOrderByAgeDesc();

    Member? FindFirstByOrderByAge();

    Member GetByName(string name);

    bool ExistsByName(string name);

    long CountByAgeGreaterThanEqual(int age);

    IReadOnlyList<MemberName> FindNamesByAgeGreaterThan(int age, Sort sort);

    Page<Member> FindByIsActive(bool isActive, PageRequest page);

    Slice<Member> FindSliceByAgeGreaterThan(int age, PageRequest page);

    IReadOnlyList<Member> FindByAgeGreaterThan(int age, Limit limit);

    IAsyncEnumerable<Member> StreamByAgeGreaterThanOrderByAge(int age, CancellationToken cancellationToken = default);

    Task DeleteByNameAsync(string name);
}

public interface IStockRepository : ICrudRepository<Stock, StockKey>
{
    IReadOnlyList<Stock> FindByKeyWarehouse(string warehouse);
}

public interface IDocumentRepository : IAsyncCrudRepository<Document, Guid>
{
}
