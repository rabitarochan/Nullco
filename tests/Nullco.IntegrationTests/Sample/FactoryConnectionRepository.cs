using System;
using System.Data.Common;
using Nullco;

namespace Nullco.IntegrationTests.Sample;

// v3.3 PR#16 H-10: Func<DbConnection> factory メンバーの基本パターン。
// method 呼び出しごとに _factory() が呼ばれ、 新しい connection を取り出して using でスコープ管理する。
public partial class FactoryConnectionRepository
{
    [NullcoConnection]
    private readonly Func<DbConnection> _factory;

    public FactoryConnectionRepository(Func<DbConnection> factory) => _factory = factory;

    [NullcoQuery("SELECT COUNT(*) FROM users")]
    public partial int Count();

    [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
    public partial User? FindById(int id);

    [NullcoQuery("INSERT INTO users (id, name, email) VALUES (@id, @name, @email)")]
    public partial int Insert(User user);
}
