using System;
using System.Data;

namespace Nullco.Transactions;

/// <summary>
/// メソッドを transaction の中で実行する。 <c>partial</c> メソッドに付け、 本体は <c>Core</c> を加えた名前のメソッドに書く。
/// 例外なく終われば commit し、 例外が出れば rollback する。
/// </summary>
/// <example>
/// <code>
/// [NullcoTransactional]
/// public partial Task PlaceAsync(Order order, CancellationToken cancellationToken);
///
/// private async Task PlaceCoreAsync(Order order, CancellationToken cancellationToken) { … }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class NullcoTransactionalAttribute : Attribute
{
    public Propagation Propagation { get; set; } = Propagation.Required;

    /// <summary>進行中の transaction に参加するときに、 違う分離レベルを指定していると例外になる。</summary>
    public IsolationLevel IsolationLevel { get; set; } = IsolationLevel.Unspecified;

    /// <summary>commit してから投げ直す例外の型。 派生型も含む。</summary>
    public Type[] NoRollbackFor { get; set; } = Array.Empty<Type>();

    /// <summary>使う <see cref="DbTransactionManager"/> の member か引数の名前。 class に 1 つだけなら省略できる。</summary>
    public string? On { get; set; }
}
