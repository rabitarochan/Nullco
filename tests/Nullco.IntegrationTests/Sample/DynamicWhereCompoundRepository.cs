using System.Collections.Generic;
using System.Data.Common;
using Nullco;

namespace Nullco.IntegrationTests.Sample;

/// <summary>
/// v3.4 PR#26: 複合条件 (&amp;&amp; / || / !) と {{else}} を含む End-to-End 用 Repository。
/// </summary>
public partial class DynamicWhereCompoundRepository
{
    private readonly DbConnection _connection;

    public DynamicWhereCompoundRepository(DbConnection connection) => _connection = connection;

    // (1) AND 複合: name と email の両方が指定された場合のみ AND 連結
    [NullcoQuery(
@"SELECT id, name, email FROM users WHERE 1=1
{{if name != null && email != null}} AND name = @name AND email = @email {{/if}}
ORDER BY id")]
    public partial List<User> SearchAndOnly(string? name, string? email);

    // (2) OR 複合: name または email のどちらかが指定されたら OR で絞り込み
    [NullcoQuery(
@"SELECT id, name, email FROM users WHERE 1=1
{{if name != null || email != null}} AND (name = @name OR email = @email) {{/if}}
ORDER BY id")]
    public partial List<User> SearchOrOnly(string? name, string? email);

    // (3) {{else}} 分岐: name が指定されていれば name で絞り込み、 そうでなければ email IS NULL を絞り込み
    [NullcoQuery(
@"SELECT id, name, email FROM users WHERE 1=1
{{if name != null}} AND name = @name {{else}} AND email IS NULL {{/if}}
ORDER BY id")]
    public partial List<User> SearchNameOrEmailIsNull(string? name);

    // (4) NOT + 括弧: name が空文字でない場合のみ条件適用
    [NullcoQuery(
@"SELECT id, name, email FROM users WHERE 1=1
{{if !(name == null)}} AND name = @name {{/if}}
ORDER BY id")]
    public partial List<User> SearchNotNull(string? name);

    // (5) then と else で別 placeholder を使用
    [NullcoQuery(
@"SELECT id, name, email FROM users WHERE 1=1
{{if name != null}} AND name = @name {{else}} AND name = @fallback {{/if}}
ORDER BY id")]
    public partial List<User> SearchWithFallback(string? name, string fallback);
}
