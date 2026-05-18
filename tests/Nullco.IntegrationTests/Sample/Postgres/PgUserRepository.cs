using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Nullco;

namespace Nullco.IntegrationTests.Sample.Postgres;

/// <summary>
/// v3.3 PR#18 H-15: PostgreSql 実 DB 経路の Repository sample。
/// <para>
/// Nullco は parameter prefix を dialect 非依存に <c>@</c> で書く。 PostgreSql 側では Npgsql が
/// <c>@</c> プレフィックスをそのまま受け付けるので追加変換は不要。
/// </para>
/// </summary>
[NullcoDialect("PostgreSql")]
public partial class PgUserRepository
{
    private readonly DbConnection _connection;

    public PgUserRepository(DbConnection connection) => _connection = connection;

    // ----- CRUD (inline) -----

    [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
    public partial PgUser? FindById(int id);

    [NullcoQuery("SELECT id, name, email FROM users ORDER BY id")]
    public partial List<PgUser> ListAll();

    [NullcoQuery("SELECT COUNT(*) FROM users")]
    public partial int Count();

    [NullcoQuery("INSERT INTO users (id, name, email) VALUES (@id, @name, @email)")]
    public partial int Insert(PgUser user);

    [NullcoQuery("UPDATE users SET name = @name WHERE id = @id")]
    public partial Task<int> UpdateNameAsync(int id, string name, CancellationToken ct);

    [NullcoQuery("DELETE FROM users WHERE id = @id")]
    public partial int Delete(int id);

    // v3.4 PR#24: PostgreSql `INSERT ... RETURNING id` を Scalar 戻り (int) で受ける。
    // 既存 Insert (rowcount) と並列して同経路で動くことを container 環境で確認する。
    [NullcoQuery("INSERT INTO users (id, name, email) VALUES (@id, @name, @email) RETURNING id")]
    public partial int InsertReturningId(PgUser user);

    // RETURNING で複数 column を返し SingleEntity で受ける経路。
    [NullcoQuery("INSERT INTO users (id, name, email) VALUES (@id, @name, @email) RETURNING id, name, email")]
    public partial PgUser? InsertReturningRow(PgUser user);

    // ----- Dynamic WHERE (PR#13) -----

    [NullcoQuery(
@"SELECT id, name, email FROM users WHERE 1=1
{{if name != null}} AND name = @name {{/if}}
{{if email != null}} AND email = @email {{/if}}
ORDER BY id")]
    public partial List<PgUser> Search(string? name, string? email);

    // ----- Query Derivation -----
    //
    // 備考: v3.3 段階では Postgres dialect (":" prefix) で derivation を走らせると ParameterBinder の
    // SqlTokenizer が PG cast ("::int") 等を誤検知して NULL005 が出ていたが、 v3.4 PR#23 で解消。
    // derived 経路用 sample は inline と method 名衝突を避けるため別 class
    // <see cref="PgArticleDerivedRepository"/> に分離している。
}
