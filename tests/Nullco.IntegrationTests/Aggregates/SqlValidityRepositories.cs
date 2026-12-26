using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;
using Nullco.Abstractions;
using Nullco.IntegrationTests.Postgres;
using Nullco.IntegrationTests.SqlServer;

namespace Nullco.IntegrationTests.Aggregates;

/// <summary>予約語、 空白、 引用符を含む識別子と、 driver ごとに扱いの違う型。</summary>
[NullcoTable("select")]
public class Awkward
{
    public int Id { get; set; }

    [NullcoColumn("order")]
    public string Order { get; set; } = "";

    [NullcoColumn("a b'c")]
    public string? Quoted { get; set; }

    [NullcoColumn("xy`z]w")]
    public string? Closing { get; set; }

    public short Small { get; set; }

    public byte Tiny { get; set; }

    public double Real { get; set; }

    public float Single { get; set; }

    public char Letter { get; set; }

    public DateTime At { get; set; }

    public TimeOnly Clock { get; set; }

    public DateTimeOffset? Moment { get; set; }

    public Guid? Token { get; set; }

    public decimal? Amount { get; set; }

    public byte[]? Data { get; set; }

    [NullcoMappedCollection(IdColumn = "group", KeyColumn = "key")]
    public List<AwkwardChild> Children { get; set; } = new();
}

[NullcoTable("from")]
public class AwkwardChild
{
    public int Id { get; set; }

    public HashSet<AwkwardGrandchild> Items { get; set; } = new();
}

[NullcoTable("where")]
public class AwkwardGrandchild
{
    public int Id { get; set; }

    public Dictionary<int, AwkwardLeaf> Leaves { get; set; } = new();
}

[NullcoTable("table")]
public sealed record AwkwardLeaf([NullcoColumn("in")] int? Value);

[NullcoTable("a\"b")]
public class DoubleQuoted
{
    public int Id { get; set; }

    [NullcoColumn("c\"d")]
    public string Value { get; set; } = "";
}

/// <summary>ID 以外の列が無い集約。</summary>
[NullcoTable("bare")]
public class Bare
{
    public int Id { get; set; }
}

public sealed record AgeOnly(int Age);

public sealed record SqlOperations(
    Func<DbConnection, AggregateOperations<Member, int>> Members,
    Func<DbConnection, AggregateOperations<Awkward, int>> Awkward,
    Func<DbConnection, AggregateOperations<Bare, int>> Bare,
    Func<DbConnection, PageRequest, Page<AgeOnly>> DistinctAges,
    Func<DbConnection, IDerivedQueries> Derived);

/// <summary>メソッド名から組み立てる SQL の、 演算子、 並び順、 件数制限、 lock の組み合わせ。</summary>
public interface IDerivedQueries
{
    // 引数名は Oracle の予約語
    IReadOnlyList<Member> FindByName(string date);

    IReadOnlyList<Member> FindByNameIgnoreCase(string comment);

    IReadOnlyList<Member> FindByEmailNotIgnoreCase(string? email);

    IReadOnlyList<Member> FindByNameLike(string pattern);

    IReadOnlyList<Member> FindByNameNotLike(string pattern);

    IReadOnlyList<Member> FindByNameStartingWith(string prefix);

    IReadOnlyList<Member> FindByNameEndingWithIgnoreCase(string suffix);

    IReadOnlyList<Member> FindByNameNotContaining(string part);

    IReadOnlyList<Member> FindByNameInIgnoreCase(params string[] names);

    IReadOnlyList<Member> FindByNameNotInIgnoreCaseAndAgeIn(IReadOnlyList<string> names, HashSet<int> ages);

    IReadOnlyList<Member> FindByAgeNotBetweenOrIsActiveFalseAndEmailIsNotNull(int low, int high);

    IReadOnlyList<Member> FindByEmailOrEmail(string? first, string? second);

    IReadOnlyList<Member> FindByAgeGreaterThanOrderByAgeDesc(int size, Sort sort, Limit limit);

    IReadOnlyList<Member> FindTop1ByAgeGreaterThan(int age, Sort sort);

    [NullcoLock(NullcoLockMode.PessimisticRead)]
    IReadOnlyList<Member> FindLockedByAge(int age);

    [NullcoLock(NullcoLockMode.PessimisticWrite)]
    Member? FindLockedByName(string name);

    [NullcoLock(NullcoLockMode.PessimisticWrite)]
    IReadOnlyList<Member> FindTop2ByAgeGreaterThanOrderByAgeDescName(int age);

    [NullcoLock(NullcoLockMode.PessimisticWrite)]
    IReadOnlyList<Member> FindLockedByAgeGreaterThan(int age, PageRequest page);

    [NullcoLock(NullcoLockMode.PessimisticRead)]
    IReadOnlyList<Member> FindLockedByAgeGreaterThanEqual(int age, Sort sort);

    IReadOnlyList<AgeOnly> FindDistinctByIsActive(bool isActive);

    IReadOnlyList<AgeOnly> FindDistinctTop2ByIsActiveOrderByAgeDesc(bool isActive);

    IReadOnlyList<AgeOnly> FindDistinctTop1ByIsActive(bool isActive);

    IReadOnlyList<AgeOnly> FindDistinctByAgeGreaterThan(int age, Sort sort, Limit limit);

    bool ExistsByAgeGreaterThan(int age);

    long DeleteFirst1ByAgeGreaterThanOrderByAge(int age);

    int DeleteByNameIn(IEnumerable<string> names);
}

[NullcoDialect("Sqlite")]
public partial class SqliteQueryRepository(DbConnection connection) : ICrudRepository<Member, int>, IDerivedQueries
{
    private readonly DbConnection _connection = connection;

    public AggregateOperations<Member, int> Operations => Aggregates;

    public partial Page<AgeOnly> FindDistinctByAgeGreaterThan(int age, PageRequest page);
}

[NullcoDialect("Sqlite")]
public partial class SqliteAwkwardRepository(DbConnection connection) : ICrudRepository<Awkward, int>
{
    private readonly DbConnection _connection = connection;

    public AggregateOperations<Awkward, int> Operations => Aggregates;
}

[NullcoDialect("Sqlite")]
public partial class SqliteBareRepository(DbConnection connection) : ICrudRepository<Bare, int>
{
    private readonly DbConnection _connection = connection;

    public AggregateOperations<Bare, int> Operations => Aggregates;
}

[NullcoDialect("PostgreSql")]
public partial class PostgreSqlQueryRepository(DbConnection connection) : ICrudRepository<Member, int>, IDerivedQueries
{
    private readonly DbConnection _connection = connection;

    public AggregateOperations<Member, int> Operations => Aggregates;

    public partial Page<AgeOnly> FindDistinctByAgeGreaterThan(int age, PageRequest page);
}

[NullcoDialect("PostgreSql")]
public partial class PostgreSqlAwkwardRepository(DbConnection connection) : ICrudRepository<Awkward, int>
{
    private readonly DbConnection _connection = connection;

    public AggregateOperations<Awkward, int> Operations => Aggregates;
}

[NullcoDialect("PostgreSql")]
public partial class PostgreSqlBareRepository(DbConnection connection) : ICrudRepository<Bare, int>
{
    private readonly DbConnection _connection = connection;

    public AggregateOperations<Bare, int> Operations => Aggregates;
}

[NullcoDialect("MySql")]
public partial class MySqlQueryRepository(DbConnection connection) : ICrudRepository<Member, int>, IDerivedQueries
{
    private readonly DbConnection _connection = connection;

    public AggregateOperations<Member, int> Operations => Aggregates;

    public partial Page<AgeOnly> FindDistinctByAgeGreaterThan(int age, PageRequest page);
}

[NullcoDialect("MySql")]
public partial class MySqlAwkwardRepository(DbConnection connection) : ICrudRepository<Awkward, int>
{
    private readonly DbConnection _connection = connection;

    public AggregateOperations<Awkward, int> Operations => Aggregates;
}

[NullcoDialect("MySql")]
public partial class MySqlBareRepository(DbConnection connection) : ICrudRepository<Bare, int>
{
    private readonly DbConnection _connection = connection;

    public AggregateOperations<Bare, int> Operations => Aggregates;
}

[NullcoDialect("SqlServer")]
public partial class SqlServerQueryRepository(DbConnection connection) : ICrudRepository<Member, int>, IDerivedQueries
{
    private readonly DbConnection _connection = connection;

    public AggregateOperations<Member, int> Operations => Aggregates;

    public partial Page<AgeOnly> FindDistinctByAgeGreaterThan(int age, PageRequest page);
}

[NullcoDialect("SqlServer")]
public partial class SqlServerAwkwardRepository(DbConnection connection) : ICrudRepository<Awkward, int>
{
    private readonly DbConnection _connection = connection;

    public AggregateOperations<Awkward, int> Operations => Aggregates;
}

[NullcoDialect("SqlServer")]
public partial class SqlServerBareRepository(DbConnection connection) : ICrudRepository<Bare, int>
{
    private readonly DbConnection _connection = connection;

    public AggregateOperations<Bare, int> Operations => Aggregates;
}

[NullcoDialect("Sqlite")]
public partial class SqliteDoubleQuotedRepository(DbConnection connection) : ICrudRepository<DoubleQuoted, int>
{
    private readonly DbConnection _connection = connection;

    public AggregateOperations<DoubleQuoted, int> Operations => Aggregates;
}

[NullcoDialect("PostgreSql")]
public partial class PostgreSqlDoubleQuotedRepository(DbConnection connection) : ICrudRepository<DoubleQuoted, int>
{
    private readonly DbConnection _connection = connection;

    public AggregateOperations<DoubleQuoted, int> Operations => Aggregates;
}
