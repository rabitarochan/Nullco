using System.Data.Common;
using Nullco;

namespace Nullco.IntegrationTests.Sample;

// v3.4 PR#23 Bug 1 (N-9): char column を TextStored 経路で読む際の空文字列耐性を end-to-end で検証する。
// dialect Sqlite では char は TEXT に格納されるため、 INSERT で '' (空文字) を入れたケースを再現できる。

public sealed record CharFlag(int Id, char Flag);

[NullcoDialect("Sqlite")]
public partial class CharFlagRepository
{
    private readonly DbConnection _connection;

    public CharFlagRepository(DbConnection connection) => _connection = connection;

    [NullcoQuery("INSERT INTO char_flags (id, flag) VALUES (@id, @flag)")]
    public partial int Insert(int id, string flag);

    [NullcoQuery("SELECT id, flag FROM char_flags WHERE id = @id")]
    public partial CharFlag? FindById(int id);
}
