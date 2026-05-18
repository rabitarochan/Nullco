using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Nullco;

namespace Nullco.IntegrationTests.Sample.Oracle;

/// <summary>
/// v3.4 追加: Oracle 実 DB 経路の Repository sample。
/// <para>
/// Oracle dialect は <c>:name</c> placeholder を使う。 Nullco の SQL リテラルは
/// 生成時に dialect ParameterPrefix で parameter 名を emit するため、 inline SQL も
/// <c>:</c> prefix で記述して一致させる (Postgres は Npgsql が <c>@</c>/<c>:</c> 両対応のため
/// <c>@</c> 記述で動くが、 Oracle.ManagedDataAccess は <c>:</c> が標準)。
/// </para>
/// <para>
/// Oracle ADO.NET は CommandType.Text の場合、 既定 (BindByName=false) では positional binding。
/// 本 sample では method 引数順 = SQL placeholder 出現順を一致させて記述している。
/// </para>
/// </summary>
[NullcoDialect("Oracle")]
public partial class OrUserRepository
{
    private readonly DbConnection _connection;

    public OrUserRepository(DbConnection connection) => _connection = connection;

    // ----- CRUD (inline) -----

    [NullcoQuery("SELECT id, name, email FROM users WHERE id = :id")]
    public partial OrUser? FindById(int id);

    [NullcoQuery("SELECT id, name, email FROM users ORDER BY id")]
    public partial List<OrUser> ListAll();

    [NullcoQuery("SELECT COUNT(*) FROM users")]
    public partial int Count();

    [NullcoQuery("INSERT INTO users (id, name, email) VALUES (:id, :name, :email)")]
    public partial int Insert(OrUser user);

    // 注: Oracle.ManagedDataAccess の OracleCommand は CommandType.Text 既定で
    // positional binding (BindByName=false)。 Nullco の生成 code は method 引数順で
    // OracleParameter を Add するため、 SQL placeholder 出現順 (:name, :id) と method 引数順
    // (name, id) を一致させる必要がある (CTO 軽微判断、 PR hotfix の SP 制約と同根)。
    [NullcoQuery("UPDATE users SET name = :name WHERE id = :id")]
    public partial Task<int> UpdateNameAsync(string name, int id, CancellationToken ct);

    [NullcoQuery("DELETE FROM users WHERE id = :id")]
    public partial int Delete(int id);

    // ----- Dynamic WHERE (PR#13) -----

    [NullcoQuery(
@"SELECT id, name, email FROM users WHERE 1=1
{{if name != null}} AND name = :name {{/if}}
{{if email != null}} AND email = :email {{/if}}
ORDER BY id")]
    public partial List<OrUser> Search(string? name, string? email);
}
