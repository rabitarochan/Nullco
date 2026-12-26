using Nullco;
using Nullco.Abstractions;

namespace NullcoGeneratorSandbox;

[NullcoTable("orders")]
public class Order
{
    public long Id { get; set; }

    public string Customer { get; set; } = "";

    [NullcoVersion]
    public int? Version { get; set; }

    [NullcoEmbedded(Prefix = "ship_")]
    public Address ShipTo { get; set; } = new("", "");

    public List<OrderLine> Lines { get; set; } = new();
}

public sealed record Address(string Street, string City);

[NullcoTable("order_lines")]
public sealed record OrderLine(string Sku, int Quantity);

public interface IOrderRepository : IAsyncPagingAndSortingRepository<Order, long>
{
    Task<IReadOnlyList<Order>> FindByShipToCityOrderByIdDescAsync(string city, CancellationToken cancellationToken = default);
}
