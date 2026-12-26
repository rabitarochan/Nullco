using System;
using System.Threading.Tasks;
using Nullco.IntegrationTests.Docker;
using Oracle.ManagedDataAccess.Client;
using Testcontainers.Oracle;
using Xunit;

namespace Nullco.IntegrationTests.Oracle;

/// <summary>
/// v3.4 追加: Oracle Database (gvenzl/oracle-free) container を 1 起動して全 Oracle テストで共有する fixture。
/// <para>
/// xunit の <c>ICollectionFixture&lt;OracleContainerFixture&gt;</c> 経由で binding し、
/// container ライフサイクル (起動 / schema 投入 / teardown) を一元化する。
/// Postgres / SqlServer fixture と同じ構造で対称性を保つ。
/// </para>
/// <para>
/// Docker が利用できない / <c>NULLCO_SKIP_DOCKER=true</c> の環境では <see cref="SkipReason"/> に
/// 文字列を設定し、 個別テストは <c>Skip.If(fixture.SkipReason != null, fixture.SkipReason)</c> で skip する。
/// </para>
/// <para>
/// 注意: Oracle container は他 DB より起動が遅い (30-60 秒)。 Testcontainers の wait strategy が
/// gvenzl/oracle-free 用に組まれているのでデフォルト設定で待機する。
/// </para>
/// </summary>
public sealed class OracleContainerFixture : IAsyncLifetime
{
    private OracleContainer? _container;
    private string? _connectionString;

    /// <summary>非 null の場合、 個別テストは skip すべき (理由文字列)。</summary>
    public string? SkipReason { get; private set; }

    /// <summary>container への接続文字列 (skip 時は null)。</summary>
    public string? ConnectionString => _connectionString;

    /// <summary>指定時は container を起動せず、 この DB を使う (table は作り直される)。</summary>
    private static string? ExternalConnectionString => Environment.GetEnvironmentVariable("NULLCO_TEST_ORACLE");

    public async Task InitializeAsync()
    {
        if (ExternalConnectionString is { Length: > 0 } external)
        {
            _connectionString = external;
            await InitializeSchemaAsync();
            return;
        }

        var explicitSkip = DockerAvailability.ExplicitSkipReason();
        if (explicitSkip != null)
        {
            SkipReason = explicitSkip;
            return;
        }

        // 注: OracleConfiguration.BindByName = true を process global で有効化する案も検討したが、
        // CommandType.StoredProcedure 経路で既存 OrStoredProcRepository.CountByName が ORA-01008
        // (バインド変数のプレースホルダの値が指定されません) で破綻するため取り下げ (CTO 軽微判断、
        // SP の OracleParameter 名と SP DDL formal parameter 名の match 要件が厳しくなるため)。
        // 既存の "method 引数順 = SQL placeholder 出現順に揃える" 慣習を維持し、 derivation 経路の
        // Update verb sample は method 引数を (status, id) 順で記述することで対応する
        // (詳細は OrArticleDerivedRepository コメント参照)。

        try
        {
            // gvenzl/oracle-free は Oracle Free Edition (旧 XE) ベースで、 軽量・起動高速、
            // Oracle Free license で test 利用に適する。 :latest は 23ai 系を解決する想定。
            // Testcontainers.Oracle 4.11 では parameterless ctor が obsolete のため image 明示。
            //
            // 注意: Testcontainers.Oracle 4.11 の GetConnectionString() は SERVICE_NAME=XE を
            // 既定で返す (gvenzl/oracle-xe 前提)。 gvenzl/oracle-free では service 名が FREEPDB1 のため
            // ORA-50201 になる。 ここでは GetConnectionString() を使わず、 公開済 host/port から
            // SERVICE_NAME=FREEPDB1 で接続文字列を組み立てる (CTO 軽微判断、 fixture ローカル workaround)。
            _container = new OracleBuilder("gvenzl/oracle-free:latest")
                .Build();
            await _container.StartAsync();

            var host = _container.Hostname;
            var port = _container.GetMappedPublicPort(1521);
            _connectionString =
                $"Data Source=(DESCRIPTION=(ADDRESS=(PROTOCOL=TCP)(HOST={host})(PORT={port}))" +
                "(CONNECT_DATA=(SERVICE_NAME=FREEPDB1)));User Id=oracle;Password=oracle;";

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
            _connectionString = null;
        }
    }

    public async Task DisposeAsync()
    {
        if (_container != null)
        {
            await _container.DisposeAsync();
            _container = null;
        }
        _connectionString = null;
    }

    /// <summary>テストで使う connection を新規 open して返す。 各テストで独立した接続を使う。</summary>
    public async Task<OracleConnection> OpenAsync()
    {
        if (ConnectionString == null)
            throw new InvalidOperationException(
                "OracleContainerFixture is not available. " +
                $"Use Skip.If(fixture.SkipReason != null, fixture.SkipReason) before opening. SkipReason={SkipReason}");
        var conn = new OracleConnection(ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    /// <summary>各テストの開始前に呼び、 全 table を切り戻して seed を再投入できる状態にする (test 間隔離)。</summary>
    public async Task ResetAsync()
    {
        await using var conn = await OpenAsync();
        // Oracle は単一 ExecuteNonQuery で複数 statement を流せないため個別に発行。
        // TRUNCATE は DDL なので auto-commit 扱いで rollback されないが、 test 間のクリア用途として問題なし。
        await ExecuteAsync(conn, "TRUNCATE TABLE users");
        await ExecuteAsync(conn, "TRUNCATE TABLE articles");
    }

    private async Task InitializeSchemaAsync()
    {
        await using var conn = await OpenAsync();

        // Oracle: quote なし識別子は大文字に正規化される。 Nullco 既定の小文字 SnakeCase
        // (users / id / name) は quote なしで書き、 内部で USERS / ID / NAME に正規化される
        // → quote 無し identifier 参照と一致するので問題なし。
        await ExecuteAsync(conn, "DROP TABLE IF EXISTS users");
        await ExecuteAsync(conn, "DROP TABLE IF EXISTS articles");
        await ExecuteAsync(conn, @"
CREATE TABLE users (
    id NUMBER(10) PRIMARY KEY,
    name VARCHAR2(200) NOT NULL,
    email VARCHAR2(400) NULL
)");

        await ExecuteAsync(conn, @"
CREATE TABLE articles (
    id NUMBER(10) PRIMARY KEY,
    title VARCHAR2(200) NOT NULL,
    status VARCHAR2(50) NOT NULL,
    category VARCHAR2(50) NOT NULL
)");

        // v3.4 追加: Oracle PL/SQL Stored Procedure。
        // - SP DDL の終端 PL/SQL block delimiter "/" は SQL*Plus / SQLcl 等のクライアントが
        //   解釈するもので、 ADO.NET 経由では 1 文 (CREATE OR REPLACE PROCEDURE ... END;)
        //   を ExecuteNonQuery で流せばよい (PR コメントで強調された慣習)。
        // - IN parameter 名 (status) は method 引数名と一致させる必要がある (PR hotfix で学んだ)。
        //   OUT 側は test 側 OracleParameter の名前 (totalOut) と一致させる。
        await ExecuteAsync(conn, @"
CREATE OR REPLACE PROCEDURE sp_count_users_by_name(
    name IN VARCHAR2,
    totalOut OUT NUMBER
) AS
BEGIN
    IF name = '*' THEN
        SELECT COUNT(*) INTO totalOut FROM users;
    ELSE
        SELECT COUNT(*) INTO totalOut FROM users u WHERE u.name = sp_count_users_by_name.name;
    END IF;
END;");
    }

    private static async Task ExecuteAsync(OracleConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }
}

[CollectionDefinition("Oracle")]
public sealed class OracleCollection : ICollectionFixture<OracleContainerFixture>
{
}
