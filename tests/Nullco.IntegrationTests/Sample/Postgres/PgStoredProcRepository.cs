using System.Data.Common;
using Nullco;

namespace Nullco.IntegrationTests.Sample.Postgres;

/// <summary>
/// v3.3 PR#18 H-15: PostgreSql の Stored Procedure 呼び出し検証用 Repository。
/// <para>
/// PostgreSql の <c>CREATE PROCEDURE</c> (PG 11+) は OUT (INOUT) 引数経由で値を返す。
/// Nullco の [NullcoStoredProcedure] は CommandType.StoredProcedure を設定し、
/// Npgsql は内部で <c>CALL sp_name(...)</c> を発行する。
/// </para>
/// </summary>
[NullcoDialect("PostgreSql")]
public partial class PgStoredProcRepository
{
    private readonly DbConnection _connection;

    public PgStoredProcRepository(DbConnection connection) => _connection = connection;

    /// <summary>
    /// OUT 引数を 1 件含む SP の呼び出し。 fixture で <c>sp_count_users_by_status</c> を
    /// <c>CREATE PROCEDURE</c> で定義。 caller は totalOut パラメータの Direction を InputOutput または Output に設定して渡す。
    /// </summary>
    [NullcoStoredProcedure("sp_count_users_by_status")]
    public partial int CountByStatus(string status, [NullcoOutput] DbParameter totalOut);
}
