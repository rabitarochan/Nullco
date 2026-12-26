using System.Data.Common;
using Nullco;
using Nullco.Abstractions;

namespace NullcoGeneratorSandbox;

[NullcoDialect("Sqlite")]
public partial class OrderRepository(DbConnection connection) : IOrderRepository
{
    private readonly DbConnection _connection = connection;

    [NullcoQuery("SELECT * FROM orders WHERE customer = @customer")]
    public partial Task<List<Order>> FindRawAsync(string customer);

    public Task<List<Order>> SearchAsync(string? customer, string city)
    {
        var criteria = Criteria.Where("ShipTo.City").Is(city);
        if (customer is not null) criteria = criteria.And(Criteria.Where("Customer").StartsWith(customer));
        return Aggregates.FindListAsync(AggregateQuery.Where(criteria).OrderBy(Sort.By("Id")).Take(50));
    }
}
