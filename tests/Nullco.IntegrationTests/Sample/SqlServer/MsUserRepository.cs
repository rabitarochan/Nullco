using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Nullco;

namespace Nullco.IntegrationTests.Sample.SqlServer;

/// <summary>
/// v3.3 PR#18 H-15: SqlServer 実 DB 経路の Repository sample。
/// SqlServer dialect は <c>@</c> prefix なので Nullco の標準 placeholder と一致する。
/// </summary>
[NullcoDialect("SqlServer")]
public partial class MsUserRepository
{
    private readonly DbConnection _connection;

    public MsUserRepository(DbConnection connection) => _connection = connection;

    // ----- CRUD (inline) -----

    [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
    public partial MsUser? FindById(int id);

    [NullcoQuery("SELECT id, name, email FROM users ORDER BY id")]
    public partial List<MsUser> ListAll();

    [NullcoQuery("SELECT COUNT(*) FROM users")]
    public partial int Count();

    [NullcoQuery("INSERT INTO users (id, name, email) VALUES (@id, @name, @email)")]
    public partial int Insert(MsUser user);

    [NullcoQuery("UPDATE users SET name = @name WHERE id = @id")]
    public partial Task<int> UpdateNameAsync(int id, string name, CancellationToken ct);

    [NullcoQuery("DELETE FROM users WHERE id = @id")]
    public partial int Delete(int id);

    // ----- Dynamic WHERE (PR#13) -----

    [NullcoQuery(
@"SELECT id, name, email FROM users WHERE 1=1
{{if name != null}} AND name = @name {{/if}}
{{if email != null}} AND email = @email {{/if}}
ORDER BY id")]
    public partial List<MsUser> Search(string? name, string? email);
}
