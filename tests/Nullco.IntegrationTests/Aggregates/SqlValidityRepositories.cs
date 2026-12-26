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
    Func<DbConnection, PageRequest, Page<AgeOnly>> DistinctAges);

[NullcoDialect("Sqlite")]
public partial class SqliteQueryRepository(DbConnection connection) : ICrudRepository<Member, int>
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
public partial class PostgreSqlQueryRepository(DbConnection connection) : ICrudRepository<Member, int>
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
public partial class MySqlQueryRepository(DbConnection connection) : ICrudRepository<Member, int>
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
public partial class SqlServerQueryRepository(DbConnection connection) : ICrudRepository<Member, int>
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
