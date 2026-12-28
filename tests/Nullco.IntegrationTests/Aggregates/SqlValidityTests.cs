using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;
using Nullco.Abstractions;
using Nullco.IntegrationTests.Postgres;
using Nullco.IntegrationTests.SqlServer;

namespace Nullco.IntegrationTests.Aggregates;

/// <summary>生成される SQL が、 どの組み合わせでも各 DB の構文として正しく、 値が SQL として解釈されないことを確認する。</summary>
public abstract class SqlValidityTests : IAsyncLifetime
{
    private static readonly string[] HostileValues =
    {
        "'; DROP TABLE members; --", "\" OR 1=1 --", "%", "_", "!", "!%", "[a-z]", "\\", "\\'", "@p0", ":p0", "?", "{0}", "{@x}", "a\nb", "",
    };

    private AggregateDatabase _db = null!;

    protected abstract AggregateDatabase CreateDatabase();

    protected abstract SqlOperations Operations { get; }

    protected abstract IPlainMemberQueries Plain(DbConnection connection);

    protected abstract string AwkwardSchema { get; }

    /// <summary>文字列を保存して読み戻した値。 Oracle は空文字を NULL として保存する。</summary>
    protected virtual string? Stored(string value) => value;

    private AggregateOperations<Member, int> Members => Operations.Members(_db.Connection);

    public async Task InitializeAsync()
    {
        _db = CreateDatabase();
        await _db.InitializeAsync();
        if (_db.SkipReason is not null) return;
        foreach (var statement in AwkwardSchema.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            await using var command = _db.Connection.CreateCommand();
            command.CommandText = statement;
            await command.ExecuteNonQueryAsync();
        }
        Members.SaveAll(new[]
        {
            new Member(0, "Alice", "a@x", 30, true), new Member(0, "bob", null, 20, true),
            new Member(0, "Carol", "c@x", 30, false), new Member(0, "dave", "d@x", 50, true),
        });
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private void SkipIfUnavailable() => Skip.If(_db.SkipReason is not null, _db.SkipReason);

    private static IEnumerable<(string Name, Criteria? Value)> AllCriteria()
    {
        yield return ("none", null);
        foreach (var text in HostileValues)
        {
            yield return ("is " + text, Criteria.Where("Name").Is(text));
            yield return ("contains " + text, Criteria.Where("Name").Contains(text));
            yield return ("ci " + text, Criteria.Where("Name").IgnoreCase().StartsWith(text));
            yield return ("in " + text, Criteria.Where("Name").IgnoreCase().In(new[] { text, "x" }));
        }
        foreach (var name in new[] { "Name", "Email" })
        {
            yield return (name + " null", Criteria.Where(name).Is(null));
            yield return (name + " not null", Criteria.Where(name).IsNot(null));
            yield return (name + " not contains", Criteria.Where(name).IgnoreCase().NotContains("z"));
            yield return (name + " not like", Criteria.Where(name).NotLike("z%"));
        }
        yield return ("bool", Criteria.Where("IsActive").IsTrue().Or(Criteria.Where("IsActive").IsFalse()));
        yield return ("between", Criteria.Where("Age").Between(1, 99).And(Criteria.Where("Age").NotBetween(98, 99)));
        yield return ("empty in", Criteria.Where("Age").In(Array.Empty<int>()).Or(Criteria.Where("Age").NotIn(Array.Empty<int>())));
        yield return ("not", Criteria.Where("Age").Is(1).Or(Criteria.Where("Age").Is(2)).Not().And(Criteria.Where("Age").IsNot(3)));
    }

    private static IEnumerable<(string Name, Sort Value)> AllSorts()
    {
        yield return ("none", Sort.Unsorted);
        yield return ("one", Sort.By("Age"));
        yield return ("same twice", Sort.By("Age").And(Sort.By(SortDirection.Descending, "Age")));
        yield return ("case", Sort.By(new SortOrder("Name", IgnoreCase: true), new SortOrder("Name")));
        yield return ("nulls", Sort.By(new SortOrder("Email", SortDirection.Descending, true, NullHandling.NullsLast), new SortOrder("Age", NullHandling: NullHandling.NullsFirst)));
    }

    [SkippableFact]
    public void Every_combination_of_query_options_is_valid_SQL()
    {
        SkipIfUnavailable();
        var failures = new List<string>();
        foreach (var (criteriaName, criteria) in AllCriteria())
        foreach (var (sortName, sort) in AllSorts())
        foreach (var distinct in new[] { false, true })
        foreach (var (limit, offset) in new (int?, long)[] { (null, 0), (2, 0), (null, 1), (2, 1) })
        {
            var query = new AggregateQuery { Criteria = criteria, Sort = sort, Distinct = distinct, Limit = limit, Offset = offset };
            try
            {
                Members.FindList(query);
                if (criteria is null || sortName == "none")
                {
                    Members.Count(query);
                    Members.Exists(query);
                }
            }
            catch (Exception ex)
            {
                failures.Add($"{criteriaName} | {sortName} | distinct={distinct} limit={limit} offset={offset}: {ex.Message.Split('\n')[0]}");
            }
        }
        Assert.True(failures.Count == 0, failures.Count + " failures\n" + string.Join("\n", failures.Take(25)));
    }

    [SkippableFact]
    public void Hostile_values_round_trip_and_match_only_themselves()
    {
        SkipIfUnavailable();
        Members.DeleteAll();
        foreach (var value in HostileValues) Members.Save(new Member(0, "<" + value + ">", value, 1, true));

        foreach (var value in HostileValues)
        {
            Assert.Equal(Stored(value), Members.FindOne(AggregateQuery.Where(Criteria.Where("Name").Is("<" + value + ">")))!.Email);
            var expected = HostileValues.Where(v => ("<" + v + ">").Contains(value, StringComparison.Ordinal)).Order().ToArray();
            var found = Members.FindList(AggregateQuery.Where(Criteria.Where("Name").Contains(value))).Select(m => m.Email ?? "").Order().ToArray();
            Assert.Equal(expected, found);
        }
        Assert.Equal(HostileValues.Length, Members.Count());
    }

    [SkippableFact]
    public void Identifiers_outside_the_mapping_never_reach_the_SQL()
    {
        SkipIfUnavailable();
        foreach (var name in new[] { "Name; DROP TABLE members", "name", "1", "Name DESC", "(SELECT 1)" })
        {
            Assert.Throws<NullcoDataException>(() => Members.FindAll(Sort.By(name)));
            Assert.Throws<NullcoDataException>(() => Members.FindList(AggregateQuery.Where(Criteria.Where(name).Is(1))));
        }
    }

    [SkippableFact]
    public void Awkward_identifiers_and_types_survive_save_update_and_delete()
    {
        SkipIfUnavailable();
        var repository = Operations.Awkward(_db.Connection);
        Awkward Create() => new()
        {
            Order = "o", Quoted = "q", Closing = "c", Small = -5, Tiny = 200, Real = 1.5, Single = 2.5f, Letter = 'x',
            At = new DateTime(2026, 1, 2, 3, 4, 5), Clock = new TimeOnly(6, 7, 8), Moment = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(9)),
            Token = Guid.NewGuid(), Amount = 1.25m, Data = new byte[] { 0, 255 },
            Children = { new AwkwardChild { Items = { new AwkwardGrandchild { Leaves = { [7] = new AwkwardLeaf(1), [3] = new AwkwardLeaf(null) } } } }, new AwkwardChild() },
        };
        var other = repository.Save(Create());
        var saved = repository.Save(Create());
        saved.Small = 1;
        repository.Save(saved);

        var loaded = repository.FindById(saved.Id)!;
        Assert.Equal((1, 200, 1.5, 2.5f, 'x'), (loaded.Small, loaded.Tiny, loaded.Real, loaded.Single, loaded.Letter));
        Assert.Equal((saved.At, saved.Clock, saved.Moment, saved.Token, saved.Amount), (loaded.At, loaded.Clock, loaded.Moment, loaded.Token, loaded.Amount));
        Assert.Equal(("o", "q", "c"), (loaded.Order, loaded.Quoted, loaded.Closing));
        Assert.Equal(new byte[] { 0, 255 }, loaded.Data);
        Assert.Equal(1, loaded.Children[0].Items.Single().Leaves[7].Value);
        Assert.Null(loaded.Children[0].Items.Single().Leaves[3].Value);

        Assert.Single(repository.FindList(AggregateQuery.Where(Criteria.Where("Token").Is(saved.Token).And(Criteria.Where("Clock").Is(saved.Clock)).And(Criteria.Where("At").Is(saved.At)))));
        repository.Save(new Awkward { Order = "nulls", At = saved.At, Letter = 'y' });
        repository.Delete(saved);
        Assert.Equal(1, repository.FindById(other.Id)!.Children[0].Items.Single().Leaves[7].Value);
        repository.Delete(AggregateQuery.Where(Criteria.Where("Order").Is("o")));
        Assert.Equal(1, repository.Count());
        repository.DeleteAll();
    }

    /// <summary>識別子の中の <c>"</c>。 Oracle では使えない文字のため、 <c>"</c> で quote する他の DB だけで確認する。</summary>
    protected void AssertDoubleQuotesInIdentifiers(Func<DbConnection, AggregateOperations<DoubleQuoted, int>> operations)
    {
        SkipIfUnavailable();
        using (var command = _db.Connection.CreateCommand())
        {
            command.CommandText = "DROP TABLE IF EXISTS \"a\"\"b\"";
            command.ExecuteNonQuery();
            command.CommandText = "CREATE TABLE \"a\"\"b\" (\"id\" INTEGER PRIMARY KEY, \"c\"\"d\" VARCHAR(20) NOT NULL)";
            command.ExecuteNonQuery();
        }
        var repository = operations(_db.Connection);
        repository.Insert(new DoubleQuoted { Id = 1, Value = "v" });
        Assert.Equal("v", repository.FindOne(AggregateQuery.Where(Criteria.Where("Value").Is("v")).OrderBy(Sort.By("Value")))!.Value);
    }

    [SkippableFact]
    public void Derived_queries_of_plain_repositories_are_valid_SQL()
    {
        SkipIfUnavailable();
        var plain = Plain(_db.Connection);
        static string[] Names(IEnumerable<Member> found) => found.Select(m => m.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "bob" }, Names(plain.FindByAgeLessThan(30)));
        Assert.Equal(3, plain.FindByAgeLessThanEqual(30).Count);
        Assert.Equal(new[] { "dave" }, Names(plain.FindByAgeGreaterThan(30)));
        Assert.Equal(3, plain.FindByAgeGreaterThanEqual(30).Count);
        Assert.Equal(new[] { "bob" }, Names(plain.FindByAgeBefore(30)));
        Assert.Equal(new[] { "dave" }, Names(plain.FindByAgeAfter(30)));
        Assert.Equal(3, plain.FindByIsActiveTrue().Count);
        Assert.Equal(new[] { "Carol" }, Names(plain.FindByIsActiveFalse()));
        Assert.Equal(new[] { "Carol" }, Names(plain.FindByNameStartingWith("Car")));
        Assert.Equal(new[] { "Alice" }, Names(plain.FindByNameEndingWith("lice")));
        Assert.Equal(new[] { "bob" }, Names(plain.FindByNameContaining("ob")));
        Assert.Equal(new[] { "bob" }, Names(plain.FindByEmailNull()));
        Assert.Equal(3, plain.FindByEmailNotNull().Count);
        Assert.Equal(2, plain.FindByAgeBetween(25, 35).Count);
        Assert.Equal(new[] { "dave", "Alice" }, plain.FindByAgeGreaterThanAndIsActiveTrueOrderByNameDesc(20).Select(m => m.Name));
        Assert.Equal(new[] { "bob", "dave" }, Names(plain.FindByNameOrAge("bob", 50)));
        Assert.Equal(2, plain.Top2ByAgeGreaterThan(0).Count);
        Assert.Equal("dave", plain.Top2ByAgeGreaterThanOrderByAgeDesc(0)[0].Name);
        Assert.NotNull(plain.FirstByIsActive(true));
        Assert.Equal(3, plain.FindByAgeGreaterThanOrderById(20, 2, 0).TotalCount);
        Assert.Equal(3, plain.CountByAgeGreaterThan(20));
        Assert.Equal(new[] { "Alice" }, Names(plain.FindByIsActiveAndAgeBetween(true, 25, 35)));
        Assert.Equal(new[] { "Alice", "dave" }, Names(plain.FindByNameOrName("Alice", "dave")));
        Assert.Equal(new[] { "bob" }, Names(plain.FindByEmail(null)));
        Assert.Equal(new[] { "Alice" }, Names(plain.FindByEmail("a@x")));
        Assert.Equal(3, plain.FindByEmailNot(null).Count);
        Assert.Equal(1, plain.FindByEmailOrderByName(null, 10, 0).TotalCount);
        Assert.Equal(new[] { "bob", "dave" }, Names(plain.FindByAgeIn(new[] { 20, 50 })));
        Assert.Equal(1, plain.DeleteByAgeLessThan(30));
        foreach (var value in HostileValues) Assert.Empty(plain.FindByNameStartingWith("<" + value));
        foreach (var value in new[] { "%", "_", "!", "[a-z]", "[^x]" }) Assert.Empty(plain.FindByNameContaining(value));
    }

    [SkippableFact]
    public void Derived_queries_of_aggregates_are_valid_SQL()
    {
        SkipIfUnavailable();
        var derived = Operations.Derived(_db.Connection);
        static string[] Names(IEnumerable<Member> found) => found.Select(m => m.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "Alice" }, Names(derived.FindByName("Alice")));
        Assert.Equal(new[] { "bob" }, Names(derived.FindByNameIgnoreCase("BOB")));
        Assert.Equal(new[] { "Carol", "dave" }, Names(derived.FindByEmailNotIgnoreCase("A@X")));
        Assert.Equal(new[] { "Alice", "Carol", "dave" }, Names(derived.FindByEmailNotIgnoreCase(null)));
        Assert.Equal(new[] { "Carol" }, Names(derived.FindByNameLike("C%l")));
        Assert.Equal(new[] { "Alice", "bob", "dave" }, Names(derived.FindByNameNotLike("C%l")));
        Assert.Equal(new[] { "dave" }, Names(derived.FindByNameStartingWith("da")));
        Assert.Equal(new[] { "Alice" }, Names(derived.FindByNameEndingWithIgnoreCase("ICE")));
        Assert.Equal(new[] { "Alice", "dave" }, Names(derived.FindByNameNotContaining("o")));
        Assert.Equal(new[] { "Alice", "bob" }, Names(derived.FindByNameInIgnoreCase("ALICE", "Bob", "x")));
        Assert.Empty(derived.FindByNameInIgnoreCase());
        Assert.Equal(new[] { "Carol" }, Names(derived.FindByNameNotInIgnoreCaseAndAgeIn(new[] { "alice" }, new HashSet<int> { 30 })));
        Assert.Equal(new[] { "Alice", "Carol" }, Names(derived.FindByNameNotInIgnoreCaseAndAgeIn(Array.Empty<string>(), new HashSet<int> { 30 })));
        Assert.Equal(new[] { "Carol", "dave" }, Names(derived.FindByAgeNotBetweenOrIsActiveFalseAndEmailIsNotNull(20, 40)));
        Assert.Equal(new[] { "Alice", "bob" }, Names(derived.FindByEmailOrEmail(null, "a@x")));
        Assert.Equal(new[] { "dave", "Carol" }, derived.FindByAgeGreaterThanOrderByAgeDesc(20, Sort.By(SortDirection.Descending, "Age", "Name"), Limit.Of(2)).Select(m => m.Name));
        Assert.Equal("dave", derived.FindTop1ByAgeGreaterThan(0, Sort.By(SortDirection.Descending, "Age")).Single().Name);
        Assert.Equal(new[] { 30, 50 }, derived.FindDistinctByIsActive(true).Select(a => a.Age).Order().Skip(1));
        Assert.Equal(new[] { 50, 30 }, derived.FindDistinctTop2ByIsActiveOrderByAgeDesc(true).Select(a => a.Age));
        Assert.Equal(30, derived.FindDistinctTop1ByIsActive(false).Single().Age);
        Assert.Equal(new[] { 30, 50 }, derived.FindDistinctByAgeGreaterThan(20, Sort.By("Age"), Limit.Of(5)).Select(a => a.Age));
        Assert.True(derived.ExistsByAgeGreaterThan(40));
        Assert.False(derived.ExistsByAgeGreaterThan(50));
        foreach (var value in HostileValues)
        {
            Assert.Empty(derived.FindByName("<" + value));
            Assert.Empty(derived.FindByNameStartingWith("<" + value));
            Assert.Empty(derived.FindByNameEndingWithIgnoreCase(value + ">"));
        }

        using (NullcoTransaction.Begin(_db.Connection))
        {
            Assert.Equal(2, derived.FindLockedByAge(30).Count);
            Assert.Equal(50, derived.FindLockedByName("dave")!.Age);
            Assert.Equal(new[] { "dave", "Alice" }, derived.FindTop2ByAgeGreaterThanOrderByAgeDescName(20).Select(m => m.Name));
            Assert.Equal(new[] { "Carol", "bob" }, derived.FindLockedByAgeGreaterThan(0, PageRequest.Of(1, 2, Sort.By(new SortOrder("Age", SortDirection.Descending), new SortOrder("Name")))).Select(m => m.Name));
            Assert.Equal(new[] { "Alice", "Carol", "dave" }, derived.FindLockedByAgeGreaterThanEqual(30, Sort.By("Name", "Age")).Select(m => m.Name).Order(StringComparer.Ordinal));
        }

        Assert.Equal(1, derived.DeleteFirst1ByAgeGreaterThanOrderByAge(0));
        Assert.Equal(2, derived.DeleteByNameIn(new[] { "Alice", "dave", "bob" }));
        Assert.Equal(new[] { "Carol" }, Names(Members.FindAll()));
    }

    [SkippableFact]
    public void Aggregate_with_only_an_ID()
    {
        SkipIfUnavailable();
        var repository = Operations.Bare(_db.Connection);
        var saved = repository.Save(new Bare());
        Assert.True(saved.Id > 0);
        repository.Save(saved);
        Assert.Throws<EntityNotFoundException>(() => repository.Save(new Bare { Id = 999 }));
        Assert.Equal(1, repository.Count());
    }

    [SkippableFact]
    public void Distinct_projection_pages_count_distinct_rows()
    {
        SkipIfUnavailable();
        var page = Operations.DistinctAges(_db.Connection, PageRequest.Of(0, 2, Sort.By("Age")));
        Assert.Equal(new[] { 20, 30 }, page.Items.Select(i => i.Age));
        Assert.Equal(3, page.TotalCount);
        Assert.Single(Operations.DistinctAges(_db.Connection, PageRequest.Of(1, 2, Sort.By(new SortOrder("Age", NullHandling: NullHandling.NullsLast)))).Items);
        Assert.Throws<NullcoDataException>(() => Operations.DistinctAges(_db.Connection, PageRequest.Of(0, 2, Sort.By("Name"))));
    }

    [SkippableFact]
    public void Locks_combine_with_paging_and_sorting()
    {
        SkipIfUnavailable();
        using var transaction = NullcoTransaction.Begin(_db.Connection);
        foreach (var mode in new[] { LockMode.PessimisticRead, LockMode.PessimisticWrite })
        {
            Assert.Equal(2, Members.FindList(AggregateQuery.All.OrderBy(Sort.By("Id")).Skip(1).Take(2).WithLock(mode)).Count);
            Assert.NotNull(Members.FindFirst(AggregateQuery.All.WithLock(mode)));
        }
    }

    [SkippableFact]
    public void Large_ID_lists_stay_within_the_parameter_limit()
    {
        SkipIfUnavailable();
        Assert.Equal(4, Members.FindAllById(Enumerable.Range(1, 5000)).Count);
    }

}

public sealed class SqliteSqlValidityTests : SqlValidityTests
{
    protected override AggregateDatabase CreateDatabase() => new SqliteAggregateDatabase();

    protected override SqlOperations Operations { get; } = new(
        c => new SqliteQueryRepository(c).Operations,
        c => new SqliteAwkwardRepository(c).Operations,
        c => new SqliteBareRepository(c).Operations,
        (c, page) => new SqliteQueryRepository(c).FindDistinctByAgeGreaterThan(0, page),
        c => new SqliteQueryRepository(c));

    protected override IPlainMemberQueries Plain(DbConnection connection) => new SqlitePlainMemberRepository(connection);

    [SkippableFact]
    public void Double_quotes_in_identifiers() => AssertDoubleQuotesInIdentifiers(c => new SqliteDoubleQuotedRepository(c).Operations);

    protected override string AwkwardSchema => """"
        CREATE TABLE "select" (
            "id" INTEGER PRIMARY KEY AUTOINCREMENT, "order" TEXT NOT NULL, "a b'c" TEXT NULL, "xy`z]w" TEXT NULL,
            "small" SMALLINT NOT NULL, "tiny" INTEGER NOT NULL, "real" REAL NOT NULL, "single" REAL NOT NULL,
            "letter" TEXT NOT NULL, "at" TEXT NOT NULL, "clock" TEXT NOT NULL, "moment" TEXT NULL,
            "token" TEXT NULL, "amount" DECIMAL(10, 2) NULL, "data" BLOB NULL);
        CREATE TABLE "from" ("id" INTEGER PRIMARY KEY AUTOINCREMENT, "group" INTEGER NOT NULL REFERENCES "select" ("id"), "key" INTEGER NOT NULL);
        CREATE TABLE "where" ("id" INTEGER PRIMARY KEY AUTOINCREMENT, "from" INTEGER NOT NULL REFERENCES "from" ("id"));
        CREATE TABLE "table" ("where" INTEGER NOT NULL REFERENCES "where" ("id"), "where_key" INTEGER NOT NULL, "in" INTEGER NULL);
        CREATE TABLE "bare" ("id" INTEGER PRIMARY KEY AUTOINCREMENT)
        """";
}

[Collection("Postgres")]
public sealed class PostgreSqlSqlValidityTests(PostgresContainerFixture fixture) : SqlValidityTests
{
    protected override AggregateDatabase CreateDatabase() => new PostgreSqlAggregateDatabase(fixture);

    protected override SqlOperations Operations { get; } = new(
        c => new PostgreSqlQueryRepository(c).Operations,
        c => new PostgreSqlAwkwardRepository(c).Operations,
        c => new PostgreSqlBareRepository(c).Operations,
        (c, page) => new PostgreSqlQueryRepository(c).FindDistinctByAgeGreaterThan(0, page),
        c => new PostgreSqlQueryRepository(c));

    protected override IPlainMemberQueries Plain(DbConnection connection) => new PostgreSqlPlainMemberRepository(connection);

    [SkippableFact]
    public void Double_quotes_in_identifiers() => AssertDoubleQuotesInIdentifiers(c => new PostgreSqlDoubleQuotedRepository(c).Operations);

    protected override string AwkwardSchema => """"
        DROP TABLE IF EXISTS "table";
        DROP TABLE IF EXISTS "where";
        DROP TABLE IF EXISTS "from";
        DROP TABLE IF EXISTS "select";
        DROP TABLE IF EXISTS "bare";
        CREATE TABLE "select" (
            "id" SERIAL PRIMARY KEY, "order" TEXT NOT NULL, "a b'c" TEXT NULL, "xy`z]w" TEXT NULL,
            "small" SMALLINT NOT NULL, "tiny" SMALLINT NOT NULL, "real" DOUBLE PRECISION NOT NULL, "single" REAL NOT NULL,
            "letter" TEXT NOT NULL, "at" TIMESTAMP NOT NULL, "clock" TIME NOT NULL, "moment" TIMESTAMPTZ NULL,
            "token" UUID NULL, "amount" DECIMAL(10, 2) NULL, "data" BYTEA NULL);
        CREATE TABLE "from" ("id" SERIAL PRIMARY KEY, "group" INTEGER NOT NULL REFERENCES "select" ("id"), "key" INTEGER NOT NULL);
        CREATE TABLE "where" ("id" SERIAL PRIMARY KEY, "from" INTEGER NOT NULL REFERENCES "from" ("id"));
        CREATE TABLE "table" ("where" INTEGER NOT NULL REFERENCES "where" ("id"), "where_key" INTEGER NOT NULL, "in" INTEGER NULL);
        CREATE TABLE "bare" ("id" SERIAL PRIMARY KEY)
        """";
}

[Collection("MySql")]
public sealed class MySqlSqlValidityTests : SqlValidityTests
{
    protected override AggregateDatabase CreateDatabase() => new MySqlAggregateDatabase();

    protected override SqlOperations Operations { get; } = new(
        c => new MySqlQueryRepository(c).Operations,
        c => new MySqlAwkwardRepository(c).Operations,
        c => new MySqlBareRepository(c).Operations,
        (c, page) => new MySqlQueryRepository(c).FindDistinctByAgeGreaterThan(0, page),
        c => new MySqlQueryRepository(c));

    protected override IPlainMemberQueries Plain(DbConnection connection) => new MySqlPlainMemberRepository(connection);

    protected override string AwkwardSchema => """"
        DROP TABLE IF EXISTS `table`;
        DROP TABLE IF EXISTS `where`;
        DROP TABLE IF EXISTS `from`;
        DROP TABLE IF EXISTS `select`;
        DROP TABLE IF EXISTS `bare`;
        CREATE TABLE `select` (
            `id` INTEGER AUTO_INCREMENT PRIMARY KEY, `order` VARCHAR(200) COLLATE utf8mb4_bin NOT NULL, `a b'c` VARCHAR(200) COLLATE utf8mb4_bin NULL, `xy``z]w` VARCHAR(200) COLLATE utf8mb4_bin NULL,
            `small` SMALLINT NOT NULL, `tiny` TINYINT UNSIGNED NOT NULL, `real` DOUBLE NOT NULL, `single` FLOAT NOT NULL,
            `letter` VARCHAR(200) COLLATE utf8mb4_bin NOT NULL, `at` DATETIME NOT NULL, `clock` TIME NOT NULL, `moment` DATETIME(6) NULL,
            `token` CHAR(36) NULL, `amount` DECIMAL(10, 2) NULL, `data` BLOB NULL);
        CREATE TABLE `from` (`id` INTEGER AUTO_INCREMENT PRIMARY KEY, `group` INTEGER NOT NULL REFERENCES `select` (`id`), `key` INTEGER NOT NULL);
        CREATE TABLE `where` (`id` INTEGER AUTO_INCREMENT PRIMARY KEY, `from` INTEGER NOT NULL REFERENCES `from` (`id`));
        CREATE TABLE `table` (`where` INTEGER NOT NULL REFERENCES `where` (`id`), `where_key` INTEGER NOT NULL, `in` INTEGER NULL);
        CREATE TABLE `bare` (`id` INTEGER AUTO_INCREMENT PRIMARY KEY)
        """";
}

[Collection("SqlServer")]
public sealed class SqlServerSqlValidityTests(SqlServerContainerFixture fixture) : SqlValidityTests
{
    protected override AggregateDatabase CreateDatabase() => new SqlServerAggregateDatabase(fixture);

    protected override SqlOperations Operations { get; } = new(
        c => new SqlServerQueryRepository(c).Operations,
        c => new SqlServerAwkwardRepository(c).Operations,
        c => new SqlServerBareRepository(c).Operations,
        (c, page) => new SqlServerQueryRepository(c).FindDistinctByAgeGreaterThan(0, page),
        c => new SqlServerQueryRepository(c));

    protected override IPlainMemberQueries Plain(DbConnection connection) => new SqlServerPlainMemberRepository(connection);

    protected override string AwkwardSchema => """"
        DROP TABLE IF EXISTS [table];
        DROP TABLE IF EXISTS [where];
        DROP TABLE IF EXISTS [from];
        DROP TABLE IF EXISTS [select];
        DROP TABLE IF EXISTS [bare];
        CREATE TABLE [select] (
            [id] INTEGER IDENTITY PRIMARY KEY, [order] NVARCHAR(200) NOT NULL, [a b'c] NVARCHAR(200) NULL, [xy`z]]w] NVARCHAR(200) NULL,
            [small] SMALLINT NOT NULL, [tiny] TINYINT NOT NULL, [real] FLOAT NOT NULL, [single] REAL NOT NULL,
            [letter] NVARCHAR(200) NOT NULL, [at] DATETIME2 NOT NULL, [clock] TIME NOT NULL, [moment] DATETIMEOFFSET NULL,
            [token] UNIQUEIDENTIFIER NULL, [amount] DECIMAL(10, 2) NULL, [data] VARBINARY(MAX) NULL);
        CREATE TABLE [from] ([id] INTEGER IDENTITY PRIMARY KEY, [group] INTEGER NOT NULL REFERENCES [select] ([id]), [key] INTEGER NOT NULL);
        CREATE TABLE [where] ([id] INTEGER IDENTITY PRIMARY KEY, [from] INTEGER NOT NULL REFERENCES [from] ([id]));
        CREATE TABLE [table] ([where] INTEGER NOT NULL REFERENCES [where] ([id]), [where_key] INTEGER NOT NULL, [in] INTEGER NULL);
        CREATE TABLE [bare] ([id] INTEGER IDENTITY PRIMARY KEY)
        """";
}
