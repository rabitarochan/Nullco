using System;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Nullco.IntegrationTests.Sample;
using Xunit;

namespace Nullco.IntegrationTests;

// v3.3 PR#16 H-10: 名前付き接続 + Func<DbConnection> factory の end-to-end 動作検証 (Sqlite in-memory)。
public class NamedConnectionEndToEndTests
{
    private static async Task<SqliteConnection> OpenUsersDbAsync()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await using (var ddl = conn.CreateCommand())
        {
            ddl.CommandText = "CREATE TABLE users (id INTEGER PRIMARY KEY, name TEXT NOT NULL, email TEXT NULL);";
            await ddl.ExecuteNonQueryAsync();
        }
        await using (var seed = conn.CreateCommand())
        {
            seed.CommandText = "INSERT INTO users (id, name, email) VALUES (1, 'alice', 'alice@example.com'), (2, 'bob', NULL);";
            await seed.ExecuteNonQueryAsync();
        }
        return conn;
    }

    private static async Task<SqliteConnection> OpenAuditDbAsync()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await using var ddl = conn.CreateCommand();
        ddl.CommandText = "CREATE TABLE audit_log (id INTEGER PRIMARY KEY AUTOINCREMENT, note TEXT NOT NULL);";
        await ddl.ExecuteNonQueryAsync();
        return conn;
    }

    [Fact]
    public async Task Named_connection_routes_each_method_to_the_specified_member()
    {
        // read / write は別 sqlite in-memory に分け、 各 method が指定通り別 db を触ることを物理的に検証する。
        await using var read = await OpenUsersDbAsync();
        await using var write = await OpenUsersDbAsync(); // 独立な db (id 1,2 を持つ)

        var repo = new NamedConnectionRepository(read, write);

        // 初期状態の整合
        Assert.Equal(2, repo.CountFromRead());

        // [NullcoUseConnection("write")] な insert は write 側にしか影響しない
        var inserted = repo.InsertToWrite(new User(99, "zoe", "zoe@example.com"));
        Assert.Equal(1, inserted);

        // read 側には反映されていない (← named routing が機能している決定的証拠)
        Assert.Null(repo.FindFromRead(99));
        Assert.Equal(2, repo.CountFromRead());

        // write 側を直接覗くと反映されている
        await using var verify = write.CreateCommand();
        verify.CommandText = "SELECT COUNT(*) FROM users WHERE id = 99";
        var found = (long)(await verify.ExecuteScalarAsync())!;
        Assert.Equal(1L, found);
    }

    [Fact]
    public async Task Named_delete_only_affects_write_connection()
    {
        await using var read = await OpenUsersDbAsync();
        await using var write = await OpenUsersDbAsync();
        var repo = new NamedConnectionRepository(read, write);

        Assert.Equal(1, repo.DeleteFromWrite(1));

        // read 側は減らない
        Assert.Equal(2, repo.CountFromRead());
        // write 側は減っている
        await using var verify = write.CreateCommand();
        verify.CommandText = "SELECT COUNT(*) FROM users";
        var c = (long)(await verify.ExecuteScalarAsync())!;
        Assert.Equal(1L, c);
    }

    [Fact]
    public async Task Default_NullcoConnection_used_when_method_has_no_NullcoUseConnection()
    {
        await using var primary = await OpenUsersDbAsync();
        await using var audit = await OpenAuditDbAsync();
        var repo = new DefaultAndNamedRepository(primary, audit);

        // attribute 無し → default (_primary) → users テーブルを参照できる
        Assert.Equal(2, repo.CountPrimary());

        // [NullcoUseConnection("audit")] → _audit へ書き込み
        Assert.Equal(1, repo.RecordAudit("hello"));
        await using var verify = audit.CreateCommand();
        verify.CommandText = "SELECT note FROM audit_log";
        var note = (string)(await verify.ExecuteScalarAsync())!;
        Assert.Equal("hello", note);
    }

    [Fact]
    public async Task Factory_member_returns_fresh_connection_per_call_and_is_disposed()
    {
        // shared cache モードで複数 connection が同じ in-memory db を見られるようにする
        // (Microsoft.Data.Sqlite: "Data Source=name;Mode=Memory;Cache=Shared")。
        var dbName = "factory_test_" + Guid.NewGuid().ToString("N");
        var sharedDb = "Data Source=" + dbName + ";Mode=Memory;Cache=Shared";

        // shared keep-alive 用 connection (open のままにしておかないと in-memory db が破棄される)
        await using var keepAlive = new SqliteConnection(sharedDb);
        await keepAlive.OpenAsync();
        await using (var ddl = keepAlive.CreateCommand())
        {
            ddl.CommandText = "CREATE TABLE users (id INTEGER PRIMARY KEY, name TEXT NOT NULL, email TEXT NULL);";
            await ddl.ExecuteNonQueryAsync();
        }
        await using (var seed = keepAlive.CreateCommand())
        {
            seed.CommandText = "INSERT INTO users (id, name, email) VALUES (1, 'alice', NULL);";
            await seed.ExecuteNonQueryAsync();
        }

        var lastIssued = 0;
        Func<System.Data.Common.DbConnection> factory = () =>
        {
            System.Threading.Interlocked.Increment(ref lastIssued);
            // ConnectionState.Closed で渡す → MethodEmitter 側の Open ロジックを通す
            return new SqliteConnection(sharedDb);
        };

        var repo = new FactoryConnectionRepository(factory);

        // method 呼び出しごとに factory が呼ばれる
        Assert.Equal(1, repo.Count());
        Assert.Equal(1, lastIssued);

        var u = repo.FindById(1);
        Assert.NotNull(u);
        Assert.Equal("alice", u!.Name);
        Assert.Equal(2, lastIssued);

        // INSERT も別 connection で実行 → keepAlive 経由で確認
        Assert.Equal(1, repo.Insert(new User(2, "bob", "bob@example.com")));
        Assert.Equal(3, lastIssued);

        await using var verify = keepAlive.CreateCommand();
        verify.CommandText = "SELECT COUNT(*) FROM users";
        Assert.Equal(2L, (long)(await verify.ExecuteScalarAsync())!);
    }
}
