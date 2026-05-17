using System.Data.Common;
using Nullco;

namespace Nullco.IntegrationTests.Sample;

public partial class UserRepository
{
    private readonly DbConnection _connection;

    public UserRepository(DbConnection connection) => _connection = connection;

    [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
    public partial User? FindById(int id);

    [NullcoQuery("SELECT COUNT(*) FROM users")]
    public partial int Count();

    [NullcoQuery("SELECT name FROM users WHERE id = @id")]
    public partial string? FindName(int id);

    [NullcoQuery("INSERT INTO users (id, name, email) VALUES (@id, @name, @email)")]
    public partial int Insert(User user);

    [NullcoQuery("DELETE FROM users WHERE id = @id")]
    public partial int Delete(int id);

    [NullcoQuery("UPDATE users SET name = @name WHERE id = @id")]
    public partial Task UpdateNameAsync(int id, string name, CancellationToken ct);

    // v3.4 PR#24: PostgreSql `INSERT ... RETURNING id` 対応の検証。
    // Sqlite 3.35+ で同構文 (`RETURNING`) を解釈するので、 generator の判定経路の end-to-end 検証は
    // Sqlite (Docker 不要) でも実行可能。
    [NullcoQuery("INSERT INTO users (id, name, email) VALUES (@id, @name, @email) RETURNING id")]
    public partial int InsertReturningId(User user);

    [NullcoQuery("INSERT INTO users (id, name, email) VALUES (@id, @name, @email) RETURNING id, name, email")]
    public partial User? InsertReturningRow(User user);
}
