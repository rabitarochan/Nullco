using System.Data.Common;
using Nullco;

namespace Nullco.IntegrationTests.Sample.Oracle;

/// <summary>
/// v3.4 追加: Oracle の Stored Procedure 呼び出し検証用 Repository。
/// <para>
/// Oracle PL/SQL <c>CREATE OR REPLACE PROCEDURE</c> で OUT parameter 経由で件数を返す。
/// Nullco の [NullcoStoredProcedure] は CommandType.StoredProcedure を設定し、
/// Oracle.ManagedDataAccess は SP 名 + Parameters を CALL する。
/// </para>
/// <para>
/// Oracle CommandType.StoredProcedure では既定 positional binding。
/// 本 method の引数順 (name, totalOut) と SP DDL の parameter 順 (name IN VARCHAR2, totalOut OUT NUMBER)
/// が一致するように fixture 側 DDL を組んでいる (PR hotfix で確認した重要事項: SP の IN
/// パラメータ名は method 引数名と一致させる)。
/// </para>
/// </summary>
[NullcoDialect("Oracle")]
public partial class OrStoredProcRepository
{
    private readonly DbConnection _connection;

    public OrStoredProcRepository(DbConnection connection) => _connection = connection;

    /// <summary>
    /// OUT 引数 1 件で件数を返す SP。 caller は totalOut の Direction = Output を設定して渡す。
    /// </summary>
    [NullcoStoredProcedure("sp_count_users_by_name")]
    public partial int CountByName(string name, [NullcoOutput] DbParameter totalOut);
}
