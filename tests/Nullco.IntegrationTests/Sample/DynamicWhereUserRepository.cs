using System.Collections.Generic;
using System.Data.Common;
using Nullco;

namespace Nullco.IntegrationTests.Sample;

/// <summary>
/// v3.2 PR#13: 動的 WHERE {{if}} block を含む統合テスト用 Repository。
/// </summary>
public partial class DynamicWhereUserRepository
{
    private readonly DbConnection _connection;

    public DynamicWhereUserRepository(DbConnection connection) => _connection = connection;

    // 2 つの optional フィルタ (name / email)。 NULL 引数の {{if}} ブロックがスキップされる。
    [NullcoQuery(
@"SELECT id, name, email FROM users WHERE 1=1
{{if name != null}} AND name = @name {{/if}}
{{if email != null}} AND email = @email {{/if}}
ORDER BY id")]
    public partial List<User> Search(string? name, string? email);
}
