using System;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Nullco.IntegrationTests.Docker;
using Testcontainers.MsSql;
using Xunit;

namespace Nullco.IntegrationTests.SqlServer;

/// <summary>
/// v3.3 PR#18 H-15: SqlServer 2022 container を 1 起動して全 SqlServer テストで共有する fixture。
/// <para>
/// Postgres fixture と対称な作り。 Docker 不在 / NULLCO_SKIP_DOCKER 時は graceful skip。
/// </para>
/// </summary>
public sealed class SqlServerContainerFixture : IAsyncLifetime
{
    private MsSqlContainer? _container;

    /// <summary>非 null なら個別テストは skip すべき (理由文字列)。</summary>
    public string? SkipReason { get; private set; }

    public string? ConnectionString => ExternalConnectionString ?? _container?.GetConnectionString();

    /// <summary>Docker の代わりに使う、 テスト専用 DB の接続文字列。</summary>
    private static string? ExternalConnectionString => Environment.GetEnvironmentVariable("NULLCO_TEST_SQLSERVER");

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
            _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
                .Build();
            await _container.StartAsync();
            await InitializeSchemaAsync();
        }
        catch (Exception ex)
        {
            SkipReason = $"Docker / Testcontainers unavailable: {ex.GetType().Name}: {ex.Message}";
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

    public async Task<SqlConnection> OpenAsync()
    {
        if (ConnectionString == null)
            throw new InvalidOperationException(
                "SqlServerContainerFixture is not available. " +
                $"Use Skip.If(fixture.SkipReason != null, fixture.SkipReason) before opening. SkipReason={SkipReason}");
        var conn = new SqlConnection(ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    public async Task ResetAsync()
    {
        await using var conn = await OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
DELETE FROM users;
DELETE FROM articles;
";
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task InitializeSchemaAsync()
    {
        await using var conn = await OpenAsync();
        // schema DDL は GO で区切れないため individual statements で実行
        await ExecuteAsync(conn, @"
IF OBJECT_ID('dbo.users', 'U') IS NULL
CREATE TABLE dbo.users (
    id INT PRIMARY KEY,
    name NVARCHAR(200) NOT NULL,
    email NVARCHAR(400) NULL
);");
        await ExecuteAsync(conn, @"
IF OBJECT_ID('dbo.articles', 'U') IS NULL
CREATE TABLE dbo.articles (
    id INT PRIMARY KEY,
    title NVARCHAR(200) NOT NULL,
    status NVARCHAR(50) NOT NULL,
    category NVARCHAR(50) NOT NULL
);");
        await ExecuteAsync(conn, @"
IF OBJECT_ID('dbo.sp_count_users_by_name', 'P') IS NOT NULL
DROP PROCEDURE dbo.sp_count_users_by_name;");
        await ExecuteAsync(conn, @"
CREATE PROCEDURE dbo.sp_count_users_by_name
    @name NVARCHAR(200),
    @totalOut INT OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    IF @name = N'*'
        SELECT @totalOut = COUNT(*) FROM dbo.users;
    ELSE
        SELECT @totalOut = COUNT(*) FROM dbo.users WHERE name = @name;
END;");
    }

    private static async Task ExecuteAsync(SqlConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }
}

[CollectionDefinition("SqlServer")]
public sealed class SqlServerCollection : ICollectionFixture<SqlServerContainerFixture>
{
}
