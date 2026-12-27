using Microsoft.Data.Sqlite;
using Nullco.IntegrationTests.Sample;

namespace Nullco.IntegrationTests;

/// <summary>SQL の中の C# の式を SQLite で実行する。</summary>
public class ExpressionEndToEndTests
{
    private static async Task<SqliteConnection> OpenSeededAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE tickets (id INTEGER PRIMARY KEY, title TEXT NOT NULL, owner_id INTEGER NOT NULL, status INTEGER NOT NULL);
            INSERT INTO tickets VALUES (1, 'apple', 7, 1), (2, 'avocado', 7, 2), (3, 'banana', 8, 1), (7, 'apricot', 9, 1);
            """;
        await command.ExecuteNonQueryAsync();
        return connection;
    }

    private static long[] Ids(IEnumerable<Ticket> tickets) => tickets.Select(t => t.Id).ToArray();

    [Fact]
    public async Task Value_comes_from_a_primary_constructor_parameter()
    {
        await using var connection = await OpenSeededAsync();
        var repository = new ExpressionRepository(connection, new CurrentUser(7));

        Assert.Equal([1, 2], Ids(repository.FindMine()));
        Assert.Equal(2, repository.CountMine());
    }

    [Fact]
    public async Task Same_expression_is_evaluated_once()
    {
        await using var connection = await OpenSeededAsync();
        var user = new CurrentUser(7);

        var tickets = await new ExpressionRepository(connection, user).FindMineOrSameIdAsync();

        Assert.Equal([1, 2, 7], Ids(tickets));
        Assert.Equal(1, user.Reads);
    }

    [Fact]
    public async Task Fields_enums_and_static_methods_can_be_used()
    {
        await using var connection = await OpenSeededAsync();
        var repository = new ExpressionRepository(connection, new CurrentUser(7));

        Assert.Equal([1], Ids(repository.FindOpenWithPrefix(3)));
        Assert.Equal([1, 7], Ids(repository.FindOpenWithPrefix(10)));
    }

    [Fact]
    public async Task Extension_method_result_is_sent_as_a_parameter()
    {
        await using var connection = await OpenSeededAsync();
        var repository = new ExpressionRepository(connection, new CurrentUser(7));

        Assert.Equal(3, repository.FindByQuotedTitle("\"banana\"")?.Id);
        Assert.Null(repository.FindByQuotedTitle("x' OR 1=1 --"));
    }

    [Fact]
    public async Task Collection_expression_expands_in_list()
    {
        await using var connection = await OpenSeededAsync();
        var repository = new ExpressionRepository(connection, new CurrentUser(7));
        var mine = repository.FindMine();

        Assert.Equal([1, 2], Ids(repository.Reload(mine.Concat(mine))));
    }

    [Fact]
    public async Task Values_inside_if_are_evaluated_only_when_the_condition_holds()
    {
        await using var connection = await OpenSeededAsync();
        var repository = new ExpressionRepository(connection, new CurrentUser(7));

        Assert.Equal([1, 3, 7], Ids(repository.Search(null)));
        Assert.Equal([1], Ids(repository.Search(new TicketFilter(Title: " apple "))));
        Assert.Equal([2], Ids(repository.Search(new TicketFilter(Status: TicketStatus.Closed))));
        Assert.Equal([3, 7], Ids(repository.Search(new TicketFilter(Ids: [2, 3, 7]))));
        Assert.Equal([1, 3, 7], Ids(repository.Search(new TicketFilter(Ids: []))));
    }

    [Fact]
    public async Task Page_uses_the_same_value_for_count_and_items()
    {
        await using var connection = await OpenSeededAsync();
        var user = new CurrentUser(7);
        var repository = new ExpressionRepository(connection, user);

        var all = repository.FindPage(onlyMine: false, pageSize: 3, pageIndex: 0);
        Assert.Equal((4, 0), (all.TotalCount, user.Reads));

        var mine = repository.FindPage(onlyMine: true, pageSize: 1, pageIndex: 1);
        Assert.Equal((2, 1), (mine.TotalCount, user.Reads));
        Assert.Equal([2], Ids(mine.Items));
    }

    [Fact]
    public async Task In_list_and_order_by_fragment_work_with_if_blocks()
    {
        await using var connection = await OpenSeededAsync();
        var repository = new ExpressionRepository(connection, new CurrentUser(7));

        Assert.Equal([3, 1], Ids(repository.FindByIds([1, 3], "id DESC")));
        Assert.Equal([1, 2, 3, 7], Ids(repository.FindByIds(null, "id")));
    }
}
