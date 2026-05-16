using System.Data.Common;

namespace Nullco.IntegrationTests.Sample;

public partial class DerivedUserRepository
{
    private readonly DbConnection _connection;

    public DerivedUserRepository(DbConnection connection) => _connection = connection;

    // Query Derivation: User has columns id/name/email, table inferred from class name "User" -> "user".
    // But the integration DB uses "users". Provide explicit query through derivation by setting [NullcoTable].
    // Since the existing User record has no [NullcoTable], expose a wrapper with one.
    public partial DerivedUser? FindByEmail(string email);
}
