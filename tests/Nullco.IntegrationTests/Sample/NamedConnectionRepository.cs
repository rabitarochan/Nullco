using System.Data.Common;
using Nullco;

namespace Nullco.IntegrationTests.Sample;

// v3.3 PR#16 H-10: named connection ("read"/"write") を method 側 [NullcoUseConnection("name")] で
// 選択する典型例。 default 接続は持たず、 全 method が明示的に named を指定する。
public partial class NamedConnectionRepository
{
    [NullcoConnection("read")]
    private readonly DbConnection _read;
    [NullcoConnection("write")]
    private readonly DbConnection _write;

    public NamedConnectionRepository(DbConnection read, DbConnection write)
    {
        _read = read;
        _write = write;
    }

    public DbConnection ReadConnection => _read;
    public DbConnection WriteConnection => _write;

    [NullcoUseConnection("read")]
    [NullcoQuery("SELECT COUNT(*) FROM users")]
    public partial int CountFromRead();

    [NullcoUseConnection("read")]
    [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
    public partial User? FindFromRead(int id);

    [NullcoUseConnection("write")]
    [NullcoQuery("INSERT INTO users (id, name, email) VALUES (@id, @name, @email)")]
    public partial int InsertToWrite(User user);

    [NullcoUseConnection("write")]
    [NullcoQuery("DELETE FROM users WHERE id = @id")]
    public partial int DeleteFromWrite(int id);
}

// v3.3 PR#16 H-10: default + named 共存。 default は SELECT、 named "write" は更新系。
public partial class DefaultAndNamedRepository
{
    [NullcoConnection]
    private readonly DbConnection _primary;
    [NullcoConnection("audit")]
    private readonly DbConnection _audit;

    public DefaultAndNamedRepository(DbConnection primary, DbConnection audit)
    {
        _primary = primary;
        _audit = audit;
    }

    // attribute 無し → default (_primary) を使う
    [NullcoQuery("SELECT COUNT(*) FROM users")]
    public partial int CountPrimary();

    [NullcoUseConnection("audit")]
    [NullcoQuery("INSERT INTO audit_log (note) VALUES (@note)")]
    public partial int RecordAudit(string note);
}
