using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Nullco.Abstractions;

namespace Nullco.IntegrationTests.Aggregates;

/// <summary>1 つの DB に対する接続と repository 一式。</summary>
public abstract class AggregateDatabase : IAsyncLifetime
{
    public DbConnection Connection { get; private set; } = null!;

    public AggregateContext Context { get; } = new();

    public abstract string? SkipReason { get; }

    public abstract DbConnection CreateConnection();

    public abstract string Schema { get; }

    public abstract IOrderRepository Orders { get; }

    public abstract IMemberRepository Members { get; }

    public abstract IStockRepository Stocks { get; }

    public abstract IDocumentRepository Documents { get; }

    public async Task InitializeAsync()
    {
        if (SkipReason is not null) return;
        Connection = CreateConnection();
        await Connection.OpenAsync();
        foreach (var statement in Schema.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            await using var command = Connection.CreateCommand();
            command.CommandText = statement;
            await command.ExecuteNonQueryAsync();
        }
    }

    public async Task DisposeAsync()
    {
        if (Connection is not null) await Connection.DisposeAsync();
    }

    public virtual long Scalar(string sql)
    {
        using var command = Connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }
}

/// <summary>全 dialect で同じ振る舞いになることを確認する。 派生 class が DB を決める。</summary>
public abstract class AggregateTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
    private AggregateDatabase _db = null!;

    protected abstract AggregateDatabase CreateDatabase();

    public async Task InitializeAsync()
    {
        _db = CreateDatabase();
        await _db.InitializeAsync();
        _db.Context.Clock = () => Now;
        _db.Context.CurrentAuditor = () => "alice";
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private void SkipIfUnavailable() => Skip.If(_db.SkipReason is not null, _db.SkipReason);

    private static PurchaseOrder NewOrder(string customer = "acme", string city = "Tokyo")
    {
        var order = new PurchaseOrder
        {
            Customer = customer,
            Status = OrderStatus.Placed,
            Total = 12.5m,
            DueOn = new DateOnly(2026, 2, 1),
            TrackingCode = Guid.NewGuid(),
            Attachment = new byte[] { 1, 2, 3 },
            ShipTo = new Address("1-1", city),
            Memo = "not stored",
            Tags = { new OrderTag("rush"), new OrderTag("gift") },
            Notes = { ["ja"] = new OrderNote("こんにちは"), ["en"] = new OrderNote("hello") },
            Receipt = new Receipt { Number = "R-1", Items = { new ReceiptItem("a"), new ReceiptItem("b") } },
        };
        order.Lines.Add(new OrderLine { Sku = "z", Quantity = 1, Discounts = { new LineDiscount("D1", 0.5m), new LineDiscount("D2", 1m) } });
        order.Lines.Add(new OrderLine { Sku = "a", Quantity = 2, Discounts = { new LineDiscount("D3", 2m) } });
        return order;
    }

    private static Member NewMember(string name, int age, string? email = null, bool active = true) => new(0, name, email, age, active);

    private void SeedMembers() => _db.Members.SaveAll(new[]
    {
        NewMember("Alice", 30, "alice@example.test"),
        NewMember("bob", 20),
        NewMember("Carol", 40, "carol@example.test", active: false),
        NewMember("dave_x", 50, "dave@example.test"),
    });

    // ---------- 集約の保存と読み込み ----------

    [SkippableFact]
    public async Task Save_and_load_round_trips_the_whole_aggregate()
    {
        SkipIfUnavailable();
        var saved = await _db.Orders.SaveAsync(NewOrder());

        Assert.True(saved.Id > 0);
        Assert.Equal(0, saved.Version);
        Assert.True(saved.Receipt!.Id > 0);

        var loaded = (await _db.Orders.FindByIdAsync(saved.Id))!;
        Assert.Equal("acme", loaded.Customer);
        Assert.Equal(OrderStatus.Placed, loaded.Status);
        Assert.Equal(12.5m, loaded.Total);
        Assert.Equal(new DateOnly(2026, 2, 1), loaded.DueOn);
        Assert.Equal(saved.TrackingCode, loaded.TrackingCode);
        Assert.Equal(new byte[] { 1, 2, 3 }, loaded.Attachment);
        Assert.Equal(new Address("1-1", "Tokyo"), loaded.ShipTo);
        Assert.Null(loaded.BillTo);
        Assert.Null(loaded.ApprovedBy);
        Assert.Null(loaded.Memo);
        Assert.Equal(new[] { "z", "a" }, loaded.Lines.Select(l => l.Sku));
        Assert.Equal(new[] { new LineDiscount("D1", 0.5m), new LineDiscount("D2", 1m) }, loaded.Lines[0].Discounts);
        Assert.Equal(new[] { new LineDiscount("D3", 2m) }, loaded.Lines[1].Discounts);
        Assert.Equal(new[] { "gift", "rush" }, loaded.Tags.Select(t => t.Label).Order());
        Assert.Equal("こんにちは", loaded.Notes["ja"].Body);
        Assert.Equal("hello", loaded.Notes["en"].Body);
        Assert.Equal(saved.Receipt.Id, loaded.Receipt!.Id);
        Assert.Equal(new[] { "a", "b" }, loaded.Receipt.Items.Select(i => i.Label));
    }

    [SkippableFact]
    public async Task Update_replaces_children_and_keeps_the_ID_of_child_entities()
    {
        SkipIfUnavailable();
        var other = await _db.Orders.SaveAsync(NewOrder("other"));
        var order = await _db.Orders.SaveAsync(NewOrder());
        var receiptId = order.Receipt!.Id;

        order.Lines.RemoveAt(0);
        order.Lines.Add(new OrderLine { Sku = "new", Quantity = 9 });
        order.Tags.Clear();
        order.Notes.Remove("en");
        order.Receipt.Items.Add(new ReceiptItem("c"));
        order.BillTo = new Address("9-9", "Osaka");
        await _db.Orders.SaveAsync(order);

        var loaded = _db.Orders.FindById(order.Id)!;
        Assert.Equal(1, loaded.Version);
        Assert.Equal(new[] { "a", "new" }, loaded.Lines.Select(l => l.Sku));
        Assert.Single(loaded.Lines[0].Discounts);
        Assert.Empty(loaded.Lines[1].Discounts);
        Assert.Empty(loaded.Tags);
        Assert.Equal(new[] { "ja" }, loaded.Notes.Keys);
        Assert.Equal(receiptId, loaded.Receipt!.Id);
        Assert.Equal(3, loaded.Receipt.Items.Count);
        Assert.Equal(new Address("9-9", "Osaka"), loaded.BillTo);

        var untouched = _db.Orders.FindById(other.Id)!;
        Assert.Equal(2, untouched.Lines.Count);
        Assert.Equal(2, untouched.Receipt!.Items.Count);
    }

    [SkippableFact]
    public async Task Delete_removes_all_rows_of_the_aggregate_only()
    {
        SkipIfUnavailable();
        var first = await _db.Orders.SaveAsync(NewOrder());
        var second = await _db.Orders.SaveAsync(NewOrder("other"));

        await _db.Orders.DeleteByIdAsync(first.Id);
        Assert.False(await _db.Orders.ExistsByIdAsync(first.Id));
        Assert.Equal(2, _db.Scalar("SELECT COUNT(*) FROM order_lines"));
        Assert.Equal(3, _db.Scalar("SELECT COUNT(*) FROM line_discounts"));
        Assert.Equal(2, _db.Scalar("SELECT COUNT(*) FROM receipt_items"));

        await _db.Orders.DeleteAsync(second);
        await _db.Orders.SaveAsync(NewOrder());
        await _db.Orders.DeleteAllAsync();
        foreach (var table in new[] { "purchase_orders", "order_lines", "line_discounts", "order_tags", "order_notes", "receipts", "receipt_items" })
        {
            Assert.Equal(0, _db.Scalar("SELECT COUNT(*) FROM " + table));
        }
    }

    [SkippableFact]
    public void Bulk_operations_and_missing_rows()
    {
        SkipIfUnavailable();
        var saved = _db.Orders.SaveAll(new[] { NewOrder("a"), NewOrder("b"), NewOrder("c") });

        Assert.Equal(3, _db.Orders.Count());
        Assert.All(_db.Orders.FindAll(), o => Assert.Equal(2, o.Lines.Count));
        Assert.Equal(2, _db.Orders.FindAllById(new[] { saved[0].Id, saved[2].Id, -1L }).Count);
        Assert.Null(_db.Orders.FindById(-1));
        Assert.Empty(_db.Orders.FindAllById(Array.Empty<long>()));

        _db.Orders.DeleteAllById(new[] { saved[0].Id });
        _db.Orders.DeleteAll(new[] { saved[1] });
        Assert.Equal("c", Assert.Single(_db.Orders.FindAll()).Customer);
    }

    [SkippableFact]
    public async Task Referenced_aggregates_are_read_with_one_statement()
    {
        SkipIfUnavailable();
        SeedMembers();
        var members = _db.Members.FindAll();
        var orders = members.Take(3).Append(members[0]).Select(m =>
        {
            var order = NewOrder(m.Name);
            order.ApprovedBy = m.Id;
            return order;
        }).Append(NewOrder("unapproved")).ToList();

        using var statements = new StatementRecorder();
        var approvers = await _db.Members.FindReferencedAsync(orders, o => o.ApprovedBy);
        Assert.Single(statements.Sql);
        Assert.Equal(3, approvers.Count);
        Assert.All(orders.Take(4), o => Assert.Equal(o.Customer, approvers[o.ApprovedBy!.Value].Name));
        Assert.Equal(approvers, _db.Members.FindReferenced(orders, o => o.ApprovedBy));

        // 参照が無ければ SQL を発行せず、 存在しない ID は含めない
        statements.Sql.Clear();
        Assert.Empty(await _db.Members.FindReferencedAsync(orders.TakeLast(1), o => o.ApprovedBy));
        Assert.Empty(statements.Sql);
        Assert.Equal(new[] { members[0].Id }, _db.Members.FindMapById(new[] { members[0].Id, -1, members[0].Id }).Keys);
    }

    [SkippableFact]
    public void Aggregates_with_a_composite_ID_are_mapped_by_the_given_ID()
    {
        SkipIfUnavailable();
        var keys = new[] { new StockKey("east", "A"), new StockKey("west", "A"), new StockKey("west", "B") };
        _db.Stocks.SaveAll(keys.Select((k, i) => new Stock(k, i, 0, new[] { new StockMove(i), new StockMove(i + 10) })));

        var found = _db.Stocks.FindMapById(keys.Append(new StockKey("north", "A")));
        Assert.Equal(3, found.Count);
        Assert.Equal(new[] { 2, 12 }, found[new StockKey("west", "B")].Moves.Select(m => m.Delta));

        using var statements = new StatementRecorder();
        _db.Stocks.DeleteAllById(keys.Take(2));
        Assert.Equal(2, statements.Sql.Count);
        Assert.Equal(keys[2], Assert.Single(_db.Stocks.FindAll()).Key);
        Assert.Equal(2, _db.Scalar("SELECT COUNT(*) FROM stock_moves"));
    }

    [SkippableFact]
    public async Task Bulk_writes_share_statements_between_aggregates()
    {
        SkipIfUnavailable();
        var bystander = await _db.Orders.SaveAsync(NewOrder("bystander"));
        var orders = Enumerable.Range(0, 30).Select(i =>
        {
            var order = NewOrder("c" + i);
            for (var n = 0; n < 4; n++) order.Lines.Add(new OrderLine { Sku = $"{i}-{n}", Quantity = n, Discounts = { new LineDiscount("N", n) } });
            return order;
        }).ToList();

        // 採番する注文と受領書は 1 件ずつ、 残りの表は 400 parameter ごとに 1 文
        using var statements = new StatementRecorder();
        var saved = await _db.Orders.SaveAllAsync(orders);
        Assert.Equal(new Dictionary<string, int>
        {
            ["purchase_orders"] = 30, ["order_lines"] = 2, ["line_discounts"] = 3, ["order_tags"] = 1, ["order_notes"] = 1, ["receipts"] = 30, ["receipt_items"] = 1,
        }, statements.CountByTable("INSERT"));
        Check(saved);

        statements.Sql.Clear();
        foreach (var order in saved) order.Lines.RemoveAt(1);
        saved = await _db.Orders.SaveAllAsync(saved);
        Assert.All(statements.CountByTable("DELETE"), t => Assert.Equal(1, t.Value));
        // 受領書は ID が決まったので、 まとめて入れ直せる
        Assert.Equal(1, statements.CountByTable("INSERT")["receipts"]);
        Check(saved);

        Assert.Equal(2, (await _db.Orders.FindByIdAsync(bystander.Id))!.Lines.Count);
        await _db.Orders.DeleteAllAsync(saved);
        Assert.Equal(bystander.Id, Assert.Single(_db.Orders.FindAll()).Id);
        Assert.Equal(3, _db.Scalar("SELECT COUNT(*) FROM line_discounts"));
        Assert.Equal(2, _db.Scalar("SELECT COUNT(*) FROM receipt_items"));

        void Check(IReadOnlyList<PurchaseOrder> expected)
        {
            var loaded = _db.Orders.FindMapById(expected.Select(o => o.Id));
            Assert.Equal(30, loaded.Count);
            foreach (var order in expected)
            {
                var actual = loaded[order.Id];
                Assert.Equal(order.Customer, actual.Customer);
                Assert.Equal(order.Lines.Select(l => (l.Sku, l.Quantity)), actual.Lines.Select(l => (l.Sku, l.Quantity)));
                Assert.Equal(order.Lines.SelectMany(l => l.Discounts), actual.Lines.SelectMany(l => l.Discounts));
                Assert.Equal(order.Receipt!.Id, actual.Receipt!.Id);
                Assert.Equal(new[] { "a", "b" }, actual.Receipt.Items.Select(i => i.Label));
                Assert.Equal("hello", actual.Notes["en"].Body);
            }
        }
    }

    [SkippableFact]
    public void The_same_aggregate_twice_is_saved_twice()
    {
        SkipIfUnavailable();
        var order = NewOrder();
        _db.Orders.SaveAll(new[] { order, NewOrder("other"), order });
        Assert.Equal(1, order.Version);
        Assert.Equal(2, _db.Orders.Count());
        Assert.Equal(2, _db.Orders.FindById(order.Id)!.Lines.Count);

        var key = new StockKey("east", "A");
        var first = _db.Stocks.Save(new Stock(key, 1, 0, new[] { new StockMove(1) }));
        _db.Stocks.SaveAll(new[] { first, first with { Version = first.Version + 1, Moves = new[] { new StockMove(2), new StockMove(3) } } });
        Assert.Equal(new[] { 2, 3 }, _db.Stocks.FindById(key)!.Moves.Select(m => m.Delta));
    }

    [SkippableFact]
    public void A_stale_aggregate_in_the_middle_rolls_back_the_whole_batch()
    {
        SkipIfUnavailable();
        var saved = _db.Orders.SaveAll(new[] { NewOrder("a"), NewOrder("b"), NewOrder("c") });
        var fresh = _db.Orders.FindById(saved[1].Id)!;
        _db.Orders.Save(fresh);
        foreach (var order in saved) order.Lines.Clear();

        Assert.Throws<OptimisticLockingException>(() => _db.Orders.SaveAll(saved));
        Assert.Throws<OptimisticLockingException>(() => _db.Orders.DeleteAll(saved));
        Assert.Equal(new int?[] { 0, 0, 0 }, saved.Select(o => o.Version));
        Assert.Equal(6, _db.Scalar("SELECT COUNT(*) FROM order_lines"));
    }

    // ---------- version、 監査、 書き込み制御 ----------

    [SkippableFact]
    public async Task Stale_version_is_rejected_and_rolled_back()
    {
        SkipIfUnavailable();
        var saved = await _db.Orders.SaveAsync(NewOrder());
        var stale = (await _db.Orders.FindByIdAsync(saved.Id))!;
        saved.Customer = "winner";
        await _db.Orders.SaveAsync(saved);

        stale.Customer = "loser";
        stale.Lines.Clear();
        await Assert.ThrowsAsync<OptimisticLockingException>(() => _db.Orders.SaveAsync(stale));
        await Assert.ThrowsAsync<OptimisticLockingException>(() => _db.Orders.DeleteAsync(stale));

        var loaded = (await _db.Orders.FindByIdAsync(saved.Id))!;
        Assert.Equal("winner", loaded.Customer);
        Assert.Equal(2, loaded.Lines.Count);
    }

    [SkippableFact]
    public async Task Auditing_fills_created_and_modified()
    {
        SkipIfUnavailable();
        var order = await _db.Orders.SaveAsync(NewOrder());
        _db.Context.Clock = () => Now.AddHours(1);
        _db.Context.CurrentAuditor = () => "bob";
        await _db.Orders.SaveAsync(order);

        var loaded = (await _db.Orders.FindByIdAsync(order.Id))!;
        Assert.Equal(Now, loaded.CreatedAt);
        Assert.Equal(Now.AddHours(1), loaded.UpdatedAt);
        Assert.Equal("alice", loaded.CreatedBy);
        Assert.Equal("bob", loaded.UpdatedBy);
    }

    [SkippableFact]
    public async Task Insert_only_and_read_only_columns_are_not_updated()
    {
        SkipIfUnavailable();
        var order = NewOrder();
        order.Region = "ignored";
        await _db.Orders.SaveAsync(order);
        order.Channel = "changed";
        order.Region = "changed";
        await _db.Orders.SaveAsync(order);

        var loaded = (await _db.Orders.FindByIdAsync(order.Id))!;
        Assert.Equal("web", loaded.Channel);
        Assert.Equal("jp", loaded.Region);
    }

    [SkippableFact]
    public void Updating_a_missing_aggregate_fails()
    {
        SkipIfUnavailable();
        Assert.Throws<EntityNotFoundException>(() => _db.Members.Save(new Member(999, "x", null, 1, true)));
    }

    // ---------- ID ----------

    [SkippableFact]
    public void Records_receive_the_generated_ID_in_a_copy()
    {
        SkipIfUnavailable();
        var original = NewMember("Alice", 30);
        var saved = _db.Members.Save(original);

        Assert.Equal(0, original.Id);
        Assert.True(saved.Id > 0);
        Assert.Equal(saved, _db.Members.FindById(saved.Id));
        _db.Members.Save(saved with { Age = 31 });
        Assert.Equal(31, _db.Members.FindById(saved.Id)!.Age);
    }

    [SkippableFact]
    public void Composite_ID()
    {
        SkipIfUnavailable();
        var key = new StockKey("east", "A");
        var saved = _db.Stocks.Save(new Stock(key, 5, 0, new[] { new StockMove(3), new StockMove(2) }));
        _db.Stocks.Save(new Stock(new StockKey("east", "B"), 1, 0, new[] { new StockMove(1) }));
        _db.Stocks.Save(new Stock(new StockKey("west", "A"), 9, 0, Array.Empty<StockMove>()));
        Assert.Equal(1, saved.Version);

        _db.Stocks.Save(saved with { Quantity = 6 });
        var loaded = _db.Stocks.FindById(key)!;
        Assert.Equal(6, loaded.Quantity);
        Assert.Equal(2, loaded.Version);
        Assert.Equal(new[] { 3, 2 }, loaded.Moves.Select(m => m.Delta));
        Assert.Equal(2, _db.Stocks.FindByKeyWarehouse("east").Count);
        Assert.Equal(2, _db.Stocks.FindAllById(new[] { key, new StockKey("west", "A"), new StockKey("west", "B") }).Count);

        _db.Stocks.DeleteById(key);
        Assert.False(_db.Stocks.ExistsById(key));
        Assert.Equal(1, _db.Scalar("SELECT COUNT(*) FROM stock_moves"));
    }

    [SkippableFact]
    public async Task Persistable_decides_between_insert_and_update()
    {
        SkipIfUnavailable();
        var document = new Document { Id = Guid.NewGuid(), Title = "v1", IsNew = true };
        await _db.Documents.SaveAsync(document);
        document.IsNew = false;
        document.Title = "v2";
        await _db.Documents.SaveAsync(document);

        Assert.Equal("v2", (await _db.Documents.FindByIdAsync(document.Id))!.Title);
        Assert.Equal(1, await _db.Documents.CountAsync());
    }

    // ---------- メソッド名クエリ ----------

    [SkippableFact]
    public async Task Derived_queries_on_the_aggregate()
    {
        SkipIfUnavailable();
        var member = _db.Members.Save(NewMember("Alice", 30));
        var first = await _db.Orders.SaveAsync(NewOrder());
        var approved = NewOrder(city: "Osaka");
        approved.ApprovedBy = member.Id;
        await _db.Orders.SaveAsync(approved);
        var late = NewOrder("late");
        late.DueOn = new DateOnly(2027, 1, 1);
        late.Status = OrderStatus.Draft;
        await _db.Orders.SaveAsync(late);

        Assert.Equal(new[] { approved.Id, first.Id }, (await _db.Orders.FindByCustomerOrderByIdDescAsync("acme")).Select(o => o.Id));
        Assert.Equal(approved.Id, Assert.Single(await _db.Orders.FindByShipToCityAsync("Osaka")).Id);
        Assert.Equal(2, await _db.Orders.CountByStatusAsync(OrderStatus.Placed));
        Assert.Equal(first.Id, (await _db.Orders.FindByTrackingCodeAsync(first.TrackingCode))!.Id);
        Assert.Equal(member.Id, Assert.Single(await _db.Orders.FindByApprovedByAsync(member.Id)).ApprovedBy!.Value.Id);
        Assert.Equal(2, (await _db.Orders.FindByDueOnBeforeAsync(new DateOnly(2026, 12, 31))).Count);

        Assert.Equal(2, await _db.Orders.DeleteByCustomerAsync("acme"));
        Assert.Equal(2, _db.Scalar("SELECT COUNT(*) FROM order_lines"));
    }

    [SkippableFact]
    public async Task Derived_query_keywords()
    {
        SkipIfUnavailable();
        SeedMembers();
        var members = _db.Members;
        static string[] Names(IEnumerable<Member> found) => found.Select(m => m.Name).Order(StringComparer.OrdinalIgnoreCase).ToArray();

        Assert.Equal(new[] { "Alice", "Carol" }, Names(members.FindByNameContainingIgnoreCase("L")));
        Assert.Equal(new[] { "dave_x" }, Names(members.FindByNameContainingIgnoreCase("_")));
        Assert.Equal(new[] { "Carol" }, Names(members.FindByNameStartingWith("Car")));
        Assert.Equal(new[] { "Alice", "bob" }, Names(members.FindByAgeBetweenAndIsActiveTrue(20, 40)));
        Assert.Equal(new[] { "Alice", "bob" }, members.FindByAgeLessThanOrEmailIsNullOrderByAgeDescNameAsc(31).Select(m => m.Name));
        Assert.Equal(new[] { "bob" }, Names(members.FindByEmail(null)));
        Assert.Equal(3, members.FindByEmailNot(null).Count);
        Assert.Equal(new[] { "bob", "Carol" }, Names(members.FindByAgeIn(new[] { 20, 40, 99 })));
        Assert.Empty(members.FindByAgeIn(Array.Empty<int>()));
        Assert.Equal(new[] { "Alice", "dave_x" }, Names(members.FindByAgeNotIn(20, 40)));
        Assert.Equal(4, members.FindByAgeNotIn().Count);
        Assert.Equal(new[] { "dave_x", "Carol" }, members.FindTop2ByOrderByAgeDesc().Select(m => m.Name));
        Assert.Equal("bob", members.FindFirstByOrderByAge()!.Name);
        Assert.Equal(30, members.GetByName("Alice").Age);
        Assert.Throws<IncorrectResultSizeException>(() => members.GetByName("nobody"));
        Assert.True(members.ExistsByName("bob"));
        Assert.Equal(2, members.CountByAgeGreaterThanEqual(40));
        Assert.Equal(2, members.FindByAgeGreaterThan(20, Limit.Of(2)).Count);
        Assert.Equal(
            new[] { new MemberName("dave_x", 50), new MemberName("Carol", 40) },
            members.FindNamesByAgeGreaterThan(30, Sort.By(SortDirection.Descending, "Age")));

        var streamed = new List<string>();
        await foreach (var member in members.StreamByAgeGreaterThanOrderByAge(20)) streamed.Add(member.Name);
        Assert.Equal(new[] { "Alice", "Carol", "dave_x" }, streamed);

        await members.DeleteByNameAsync("bob");
        Assert.Equal(3, members.Count());
    }

    [SkippableFact]
    public async Task Interface_projections_read_columns_embedded_objects_and_computed_members()
    {
        SkipIfUnavailable();
        var approver = _db.Members.Save(NewMember("boss", 50));
        var first = NewOrder();
        first.ApprovedBy = new AggregateReference<Member, int>(approver.Id);
        var second = NewOrder(city: "Osaka");
        second.DueOn = null;
        second.BillTo = new Address("2-2", "Kyoto");
        await _db.Orders.SaveAllAsync(new[] { first, second });

        var views = await _db.Orders.FindViewsByCustomerOrderByIdAsync("acme");
        Assert.Equal(2, views.Count);
        Assert.Equal(OrderStatus.Placed, views[0].Status);
        Assert.Equal(new DateOnly(2026, 2, 1), views[0].DueOn);
        Assert.Equal(approver.Id, views[0].ApprovedBy!.Value.Id);
        Assert.Equal("Tokyo", views[0].ShipTo.City);
        Assert.Null(views[0].BillTo);
        Assert.Equal("acme/alice", views[0].Label);
        Assert.Equal("to Tokyo", views[0].Describe("to "));
        Assert.Null(views[1].DueOn);
        Assert.Null(views[1].ApprovedBy);
        Assert.Equal("to Osaka/Kyoto", views[1].Describe("to "));
        Assert.Equal(views, await _db.Orders.FindViewsByCustomerOrderByIdAsync("acme"));

        var destinations = (await _db.Orders.FindDestinationsByCustomerAsync("acme")).OrderBy(d => d.Id).ToList();
        Assert.Equal(new OrderDestination(views[0].Id, new Address("1-1", "Tokyo"), null), destinations[0]);
        Assert.Equal(new OrderDestination(views[1].Id, new Address("1-1", "Osaka"), new Address("2-2", "Kyoto")), destinations[1]);

        var page = _db.Orders.FindHeadlinesByStatus(OrderStatus.Placed, PageRequest.Of(1, 1, Sort.By("Id")));
        Assert.Equal(2, page.TotalCount);
        Assert.Equal(views[1].Id, Assert.Single(page.Items).Id);

        var streamed = new List<long>();
        await foreach (var headline in _db.Orders.StreamHeadlinesByCustomer("acme")) streamed.Add(headline.Id);
        Assert.Equal(views.Select(v => v.Id), streamed.Order());

        Assert.Equal("acme/alice", _db.Orders.FindHeadline(views[0].Id)!.Label);
        Assert.Null(_db.Orders.FindHeadline(-1));
    }

    [SkippableFact]
    public void Paging_and_sorting()
    {
        SkipIfUnavailable();
        SeedMembers();
        var page = _db.Members.FindAll(PageRequest.Of(1, 3, Sort.By("Age")));
        Assert.Equal("dave_x", Assert.Single(page.Items).Name);
        Assert.Equal(4, page.TotalCount);
        Assert.Equal(2, page.TotalPages);
        Assert.False(page.HasNext);
        Assert.True(page.HasPrevious);

        Assert.Equal(3, _db.Members.FindByIsActive(true, PageRequest.Of(0, 2)).TotalCount);
        var slice = _db.Members.FindSliceByAgeGreaterThan(20, PageRequest.Of(0, 2, Sort.By("Age")));
        Assert.True(slice.HasNext);
        Assert.Equal(new[] { "Alice", "Carol" }, slice.Items.Select(m => m.Name));

        var sorted = _db.Members.FindAll(Sort.By(new SortOrder("Name", SortDirection.Descending, IgnoreCase: true)));
        Assert.Equal(new[] { "dave_x", "Carol", "bob", "Alice" }, sorted.Select(m => m.Name));
        var nullsLast = _db.Members.FindAll(Sort.By(new SortOrder("Email", NullHandling: NullHandling.NullsLast)));
        Assert.Equal("bob", nullsLast[^1].Name);
        var nullsFirst = _db.Members.FindAll(Sort.By(new SortOrder("Email", NullHandling: NullHandling.NullsFirst)));
        Assert.Equal("bob", nullsFirst[0].Name);
        Assert.ThrowsAny<Exception>(() => _db.Members.FindAll(Sort.By("Name; DROP TABLE members")));
    }

    [SkippableFact]
    public void Query_by_example()
    {
        SkipIfUnavailable();
        SeedMembers();
        var matcher = new ExampleMatcher { IgnoreDefaultValues = true };
        Assert.Equal("Alice", _db.Members.FindOne(Example.Of(NewMember("Alice", 0), matcher))!.Name);
        Assert.Equal(1, _db.Members.Count(Example.Of(NewMember("CAROL", 0, active: false), matcher with { IgnoreCase = true })));

        var contains = matcher.WithIgnoredPaths("IsActive") with { StringMatch = StringMatchMode.Contains };
        Assert.Equal(2, _db.Members.FindAll(Example.Of(NewMember("Alice", 40), matcher.WithIgnoredPaths("IsActive") with { MatchAny = true })).Count);
        Assert.True(_db.Members.Exists(Example.Of(NewMember("aro", 0), contains)));
        Assert.False(_db.Members.Exists(Example.Of(NewMember("zzz", 0), contains)));
    }

    // ---------- 手書き SQL ----------

    [SkippableFact]
    public async Task Hand_written_queries_load_the_whole_aggregate()
    {
        SkipIfUnavailable();
        var order = await _db.Orders.SaveAsync(NewOrder());

        using (var statements = new StatementRecorder())
        {
            Assert.Equal(2, Assert.Single(await _db.Orders.FindRawAsync("acme")).Lines.Count);
            // 手書きの SQL 1 文と、 子テーブル 6 つ
            Assert.Equal(7, statements.Sql.Count);
        }
        Assert.Equal("R-1", _db.Orders.FindRaw(order.Id)!.Receipt!.Number);
        Assert.Null(_db.Orders.FindRaw(-1));
        Assert.True(await _db.Orders.RenameAsync(order.Id, "renamed"));
        Assert.False(await _db.Orders.RenameAsync(-1, "renamed"));
    }

    // ---------- transaction ----------

    [SkippableFact]
    public async Task Transactions_span_repositories_and_hand_written_SQL()
    {
        SkipIfUnavailable();
        var order = await _db.Orders.SaveAsync(NewOrder());
        await using (await NullcoTransaction.BeginAsync(_db.Connection))
        {
            await _db.Orders.SaveAsync(NewOrder("discarded"));
            _db.Members.Save(NewMember("discarded", 1));
            await _db.Orders.RenameAsync(order.Id, "discarded");
            Assert.NotNull(_db.Orders.FindLocked(order.Id));
        }
        Assert.Equal("acme", Assert.Single(_db.Orders.FindAll()).Customer);
        Assert.Equal(0, _db.Members.Count());

        await using (var transaction = await NullcoTransaction.BeginAsync(_db.Connection))
        {
            await _db.Orders.SaveAsync(NewOrder("kept"));
            transaction.Commit();
        }
        Assert.Equal(2, _db.Orders.Count());
    }

    [SkippableFact]
    public void Failed_save_leaves_nothing_behind()
    {
        SkipIfUnavailable();
        var order = NewOrder();
        order.Lines.Add(new OrderLine { Sku = null! });
        Assert.ThrowsAny<Exception>(() => _db.Orders.Save(order));
        Assert.Equal(0, _db.Orders.Count());
        Assert.Equal(0, _db.Scalar("SELECT COUNT(*) FROM order_lines"));

        // 直してもう一度保存できる
        Assert.Equal((0L, null, 0), (order.Id, order.Version, order.Receipt!.Id));
        order.Lines.RemoveAt(2);
        _db.Orders.Save(order);
        order.Lines.Add(new OrderLine { Sku = null! });
        Assert.ThrowsAny<Exception>(() => _db.Orders.Save(order));
        Assert.Equal(0, order.Version);
        order.Lines.RemoveAt(2);
        Assert.Equal(1, _db.Orders.Save(order).Version);
    }

    [SkippableFact]
    public void Domain_events_of_a_rolled_back_save_are_kept()
    {
        SkipIfUnavailable();
        var published = new List<object>();
        _db.Context.DomainEventPublished += published.Add;
        var good = NewOrder("good");
        good.Ship();
        var bad = NewOrder("bad");
        bad.Lines.Add(new OrderLine { Sku = null! });

        Assert.ThrowsAny<Exception>(() => _db.Orders.SaveAll(new[] { good, bad }));
        Assert.Empty(published);
        _db.Orders.Save(good);
        Assert.Single(published);
    }

    // ---------- event ----------

    [SkippableFact]
    public async Task Events_callbacks_and_domain_events()
    {
        SkipIfUnavailable();
        var events = new List<string>();
        var domainEvents = new List<object>();
        _db.Context.EventPublished += e => events.Add(e.GetType().Name.Split('`')[0]);
        _db.Context.DomainEventPublished += domainEvents.Add;
        _db.Context.AddCallback(new TrimCustomer());

        var order = NewOrder("  acme ");
        order.Ship();
        await _db.Orders.SaveAsync(order);
        Assert.Equal("acme", (await _db.Orders.FindByIdAsync(order.Id))!.Customer);
        await _db.Orders.DeleteAsync(order);

        Assert.Equal(
            new[] { "BeforeConvertEvent", "BeforeSaveEvent", "AfterSaveEvent", "AfterConvertEvent", "BeforeDeleteEvent", "AfterDeleteEvent" },
            events);
        Assert.Equal(new object[] { "shipped:  acme " }, domainEvents);
        Assert.Empty(order.DomainEvents);
    }

    /// <summary>このテストから実行された SQL を、 計測用の activity から集める。</summary>
    private sealed class StatementRecorder : IDisposable
    {
        private static readonly AsyncLocal<StatementRecorder?> Current = new();
        private readonly ActivityListener _listener;

        public StatementRecorder()
        {
            Current.Value = this;
            _listener = new ActivityListener
            {
                ShouldListenTo = static s => ReferenceEquals(s, NullcoActivity.Source),
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStopped = activity =>
                {
                    // 他のテストも並行して動くため、 自分の流れの中で終わったものだけを数える
                    if (Current.Value != this) return;
                    Sql.AddRange(activity.TagObjects.Where(t => t.Key.StartsWith("db.statement", StringComparison.Ordinal)).Select(t => (string)t.Value!));
                },
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public List<string> Sql { get; } = new();

        public Dictionary<string, int> CountByTable(string verb)
            => Sql.Where(s => s.Contains(verb + " ", StringComparison.Ordinal))
                .Select(s => Regex.Match(s, @"(?:INTO|FROM)\s+[""\[`]?(\w+)", RegexOptions.IgnoreCase).Groups[1].Value.ToLowerInvariant())
                .GroupBy(t => t)
                .ToDictionary(g => g.Key, g => g.Count());

        public void Dispose()
        {
            _listener.Dispose();
            Current.Value = null;
        }
    }

    private sealed class TrimCustomer : IBeforeConvertCallback<PurchaseOrder>
    {
        public PurchaseOrder OnBeforeConvert(PurchaseOrder aggregate)
        {
            aggregate.Customer = aggregate.Customer.Trim();
            return aggregate;
        }
    }
}
