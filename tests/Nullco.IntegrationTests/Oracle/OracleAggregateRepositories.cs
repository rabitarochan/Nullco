using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Nullco.Abstractions;
using Nullco.IntegrationTests.Aggregates;

namespace Nullco.IntegrationTests.Oracle;

[NullcoDialect("Oracle")]
public partial class OracleOrderRepository(DbConnection connection, AggregateContext context) : IOrderRepository
{
    private readonly DbConnection _connection = connection;
    private readonly AggregateContext _context = context;

    [NullcoQuery("SELECT * FROM \"purchase_orders\" WHERE \"customer\" = :customer")]
    public partial Task<List<PurchaseOrder>> FindRawAsync(string customer, CancellationToken cancellationToken = default);

    [NullcoQuery("SELECT * FROM \"purchase_orders\" WHERE \"id\" = :id")]
    public partial PurchaseOrder? FindRaw(long id);

    [NullcoQuery("SELECT \"id\", \"customer\", \"created_by\" FROM \"purchase_orders\" WHERE \"id\" = :id")]
    public partial IOrderHeadline? FindHeadline(long id);

    [NullcoQuery("UPDATE \"purchase_orders\" SET \"customer\" = :customer WHERE \"id\" = :id")]
    public partial Task<bool> RenameAsync(long id, string customer);

    public PurchaseOrder? FindLocked(long id) => Aggregates.FindById(id, LockMode.PessimisticWrite);
}

/// <summary>ID を DB が採番する (<c>DEFAULT SYS_GUID()</c>) 集約。</summary>
[NullcoTable("tokens")]
public class Token
{
    public Guid Id { get; set; }

    public string Name { get; set; } = "";
}

[NullcoDialect("Oracle")]
public partial class OracleTokenRepository(DbConnection connection) : ICrudRepository<Token, Guid>
{
    private readonly DbConnection _connection = connection;

    [NullcoQuery("SELECT * FROM \"tokens\" WHERE \"id\" = :id")]
    public partial Token? FindRaw(Guid id);

    [NullcoQuery("SELECT * FROM \"tokens\" WHERE \"id\" IN (:ids) ORDER BY \"name\"")]
    public partial List<Token> FindRawIn(IReadOnlyList<Guid> ids);
}

[NullcoDialect("Oracle")]
public partial class OracleMemberRepository(DbConnection connection) : IMemberRepository
{
    private readonly DbConnection _connection = connection;
}

[NullcoDialect("Oracle")]
public partial class OracleStockRepository(DbConnection connection) : IStockRepository
{
    private readonly DbConnection _connection = connection;
}

[NullcoDialect("Oracle")]
public partial class OracleDocumentRepository(DbConnection connection) : IDocumentRepository
{
    private readonly DbConnection _connection = connection;
}

[NullcoDialect("Oracle")]
public partial class OracleQueryRepository(DbConnection connection) : ICrudRepository<Member, int>, IDerivedQueries
{
    private readonly DbConnection _connection = connection;

    public AggregateOperations<Member, int> Operations => Aggregates;

    public partial Page<AgeOnly> FindDistinctByAgeGreaterThan(int age, PageRequest page);
}

[NullcoDialect("Oracle")]
public partial class OracleAwkwardRepository(DbConnection connection) : ICrudRepository<Awkward, int>
{
    private readonly DbConnection _connection = connection;

    public AggregateOperations<Awkward, int> Operations => Aggregates;
}

[NullcoDialect("Oracle")]
public partial class OracleBareRepository(DbConnection connection) : ICrudRepository<Bare, int>
{
    private readonly DbConnection _connection = connection;

    public AggregateOperations<Bare, int> Operations => Aggregates;
}

[NullcoDialect("Oracle")]
public partial class OraclePlainMemberRepository(DbConnection connection) : IPlainMemberQueries
{
    private readonly DbConnection _connection = connection;

    public partial List<Member> FindByAgeLessThan(int age);

    public partial List<Member> FindByAgeLessThanEqual(int age);

    public partial List<Member> FindByAgeGreaterThan(int age);

    public partial List<Member> FindByAgeGreaterThanEqual(int age);

    public partial List<Member> FindByAgeBefore(int age);

    public partial List<Member> FindByAgeAfter(int age);

    public partial List<Member> FindByIsActiveTrue();

    public partial List<Member> FindByIsActiveFalse();

    public partial List<Member> FindByNameStartingWith(string name);

    public partial List<Member> FindByNameEndingWith(string name);

    public partial List<Member> FindByNameContaining(string name);

    public partial List<Member> FindByEmailNull();

    public partial List<Member> FindByEmailNotNull();

    public partial List<Member> FindByAgeBetween(int low, int high);

    public partial List<Member> FindByAgeGreaterThanAndIsActiveTrueOrderByNameDesc(int age);

    public partial List<Member> FindByNameOrAge(string name, int age);

    public partial List<Member> Top2ByAgeGreaterThan(int age);

    public partial List<Member> Top2ByAgeGreaterThanOrderByAgeDesc(int age);

    public partial Member? FirstByIsActive(bool isActive);

    public partial Page<Member> FindByAgeGreaterThanOrderById(int age, int pageSize, int pageIndex);

    public partial List<Member> FindByIsActiveAndAgeBetween(bool isActive, int low, int high);

    public partial List<Member> FindByNameOrName(string name, string other);

    public partial List<Member> FindByEmail(string? email);

    public partial List<Member> FindByEmailNot(string? email);

    public partial Page<Member> FindByEmailOrderByName(string? email, int pageSize, int pageIndex);

    public partial List<Member> FindByAgeIn(IReadOnlyList<int> ages);

    public partial int CountByAgeGreaterThan(int age);

    public partial int DeleteByAgeLessThan(int age);
}
