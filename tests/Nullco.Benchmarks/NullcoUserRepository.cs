using System.Data.Common;
using Nullco;
using Nullco.Benchmarks.Models;

namespace Nullco.Benchmarks;

/// <summary>
/// Nullco partial repository used by the benchmarks. The actual method bodies are emitted
/// by the Nullco source generator at compile time.
/// </summary>
public partial class NullcoUserRepository
{
    private readonly DbConnection _connection;

    public NullcoUserRepository(DbConnection connection) => _connection = connection;

    [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
    public partial User? FindById(int id);

    [NullcoQuery("SELECT id, name, email FROM users ORDER BY id")]
    public partial List<User> ListAll();

    [NullcoQuery("INSERT INTO users (id, name, email) VALUES (@id, @name, @email)")]
    public partial int Insert(User user);

    [NullcoQuery("SELECT id, name, email FROM users WHERE id IN (@ids) ORDER BY id")]
    public partial List<User> FindByIds(IEnumerable<int> ids);
}
