using Nullco;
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
}
