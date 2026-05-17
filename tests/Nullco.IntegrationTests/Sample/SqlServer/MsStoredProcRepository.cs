using System.Data.Common;
using Nullco;

namespace Nullco.IntegrationTests.Sample.SqlServer;

/// <summary>
/// v3.3 PR#18 H-15: SqlServer の Stored Procedure 呼び出し検証用 Repository。
/// <para>
/// SqlServer の <c>CREATE PROCEDURE</c> + OUTPUT parameter で OUT 経路を検証する。
/// Nullco の [NullcoStoredProcedure] は CommandType.StoredProcedure を設定し、
/// SqlClient は SP 名 + Parameters でそのまま発行する。
/// </para>
/// </summary>
[NullcoDialect("SqlServer")]
public partial class MsStoredProcRepository
{
    private readonly DbConnection _connection;

    public MsStoredProcRepository(DbConnection connection) => _connection = connection;

    /// <summary>
    /// scalar (rowcount) を返さず、 OUT 引数 1 件で件数を返す SP。
    /// </summary>
    [NullcoStoredProcedure("sp_count_users_by_name")]
    public partial int CountByName(string name, [NullcoOutput] DbParameter totalOut);
}
