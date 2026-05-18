using Nullco;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace NullcoGeneratorSandbox;

public partial class UserRepository
{
    private readonly DbConnection _connection;

    public UserRepository(DbConnection connection) => _connection = connection;

    [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
    public partial User? FindById(int id);

    [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
    public partial Task<User?> FindByIdAsync(int id, CancellationToken cancellationToken);

    [NullcoQuery("SELECT id, name, email FROM users ORDER BY id")]
    public partial List<User> All();

    [NullcoQuery("SELECT id, name, email FROM users WHERE id IN (@ids) ORDER BY id")]
    public partial List<User> ByIds(IEnumerable<int> ids);

    [NullcoQuery("SELECT id, name, email FROM users ORDER BY id")]
    public partial IAsyncEnumerable<User> StreamAll(CancellationToken cancellationToken);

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

    public partial Task<List<User>> FindByNameLikeAsync(string name);

}
