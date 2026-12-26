using System;
using System.Threading.Tasks;
using Npgsql;
using Nullco.IntegrationTests.Docker;
using Testcontainers.PostgreSql;
using Xunit;

namespace Nullco.IntegrationTests.Postgres;

/// <summary>
/// v3.3 PR#18 H-15: PostgreSql 16 container を 1 起動して全 Postgres テストで共有する fixture。
/// <para>
/// xunit の <c>ICollectionFixture&lt;PostgresContainerFixture&gt;</c> 経由で binding し、
/// container ライフサイクル (起動 / schema 投入 / teardown) を一元化する。
/// </para>
/// <para>
/// Docker が利用できない / <c>NULLCO_SKIP_DOCKER=true</c> の環境では <see cref="SkipReason"/> に
/// 文字列を設定し、 個別テストは <c>Skip.If(fixture.SkipReason != null, fixture.SkipReason)</c> で skip する。
/// </para>
/// </summary>
public sealed class PostgresContainerFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _container;

    /// <summary>非 null の場合、 個別テストは skip すべき (理由文字列)。</summary>
    public string? SkipReason { get; private set; }

    /// <summary>container への接続文字列 (skip 時は null)。</summary>
    public string? ConnectionString => ExternalConnectionString ?? _container?.GetConnectionString();

    /// <summary>Docker の代わりに使う、 テスト専用 DB の接続文字列。</summary>
    private static string? ExternalConnectionString => Environment.GetEnvironmentVariable("NULLCO_TEST_POSTGRES");

    public async Task InitializeAsync()
    {
        if (ExternalConnectionString != null)
        {
            await InitializeSchemaAsync();
            return;
        }

        var explicitSkip = DockerAvailability.ExplicitSkipReason();
        if (explicitSkip != null)
        {
            SkipReason = explicitSkip;
            return;
        }

        try
        {
            _container = new PostgreSqlBuilder("postgres:16")
                .Build();
            await _container.StartAsync();
            await InitializeSchemaAsync();
        }
        catch (Exception ex)
        {
            SkipReason = $"Docker / Testcontainers unavailable: {ex.GetType().Name}: {ex.Message}";
            // 起動 partial 失敗時の cleanup (ConnectionString が取れない可能性)
            try
            {
                if (_container != null) await _container.DisposeAsync();
            }
            catch
            {
                // teardown 失敗は無視
            }
            _container = null;
        }
    }

    public async Task DisposeAsync()
    {
        if (_container != null)
        {
            await _container.DisposeAsync();
            _container = null;
        }
    }

    /// <summary>テストで使う connection を新規 open して返す。 各テストで独立した接続を使う。</summary>
    public async Task<NpgsqlConnection> OpenAsync()
    {
        if (ConnectionString == null)
            throw new InvalidOperationException(
                "PostgresContainerFixture is not available. " +
                $"Use Skip.If(fixture.SkipReason != null, fixture.SkipReason) before opening. SkipReason={SkipReason}");
        var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    /// <summary>各テストの開始前に呼び、 全 table を切り戻して seed を再投入する (test 間隔離)。</summary>
    public async Task ResetAsync()
    {
        await using var conn = await OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
TRUNCATE TABLE users RESTART IDENTITY CASCADE;
TRUNCATE TABLE articles RESTART IDENTITY CASCADE;
";
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task InitializeSchemaAsync()
    {
        await using var conn = await OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS users (
    id INTEGER PRIMARY KEY,
    name TEXT NOT NULL,
    email TEXT NULL
);

CREATE TABLE IF NOT EXISTS articles (
    id INTEGER PRIMARY KEY,
    title TEXT NOT NULL,
    status TEXT NOT NULL,
    category TEXT NOT NULL
);

-- PR#18 SP test: status を受け取り、 該当 users 件数を OUT 引数 (INOUT で代用) に書き戻す。
-- PostgreSql の CALL は INOUT (PG14+) 経由でしか OUT 値を返せないため、 INOUT パラメータで定義。
-- v3.4 hotfix: PG は CALL の named parameter (status =>) で procedure resolve を行うため、
-- IN parameter 名は method 引数名 status と一致させる必要がある。
-- INOUT p_total の方は test 側 NpgsqlParameter p_total と name match させるためそのまま。
CREATE OR REPLACE PROCEDURE sp_count_users_by_status(
    IN status TEXT,
    INOUT p_total INTEGER
)
LANGUAGE plpgsql AS $$
BEGIN
    -- users table に status column は無いので、 name LIKE '%status%' で簡易マッチ
    -- 既存 schema を保ちつつ SP の OUT/INOUT 経路だけ検証する目的。
    IF status = '*' THEN
        SELECT COUNT(*) INTO p_total FROM users;
    ELSE
        SELECT COUNT(*) INTO p_total FROM users WHERE name = status;
    END IF;
END;
$$;
";
        await cmd.ExecuteNonQueryAsync();
    }
}

[CollectionDefinition("Postgres")]
public sealed class PostgresCollection : ICollectionFixture<PostgresContainerFixture>
{
}
