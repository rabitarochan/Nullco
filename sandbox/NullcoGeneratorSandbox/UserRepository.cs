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
}
