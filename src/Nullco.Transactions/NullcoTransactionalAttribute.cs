using System;

namespace Nullco.Transactions;

/// <summary>
/// メソッドを transaction の中で実行する。 進行中の transaction があれば参加する。
/// 例外なく終われば commit し、 例外が出れば rollback する。
/// class が実装する interface のメソッドに付け、 生成される <c>AddTransactional{class の名前}</c> で DI に登録する。
/// </summary>
/// <remarks>
/// transaction は interface を通して呼んだときに始まる。 同じ class の中から呼んでも始まらないため、
/// 別の transaction や savepoint が必要な処理には <see cref="DbTransactionManager.RunAsync(Func{System.Threading.Tasks.Task}, Propagation, System.Data.IsolationLevel, System.Threading.CancellationToken)"/> を使う。
/// </remarks>
/// <example>
/// <code>
/// public class OrderService(OrderRepository orders) : IOrderService
/// {
///     [NullcoTransactional]
///     public async Task PlaceAsync(Order order) => await orders.SaveAsync(order);
/// }
///
/// services.AddTransactionalOrderService();
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class NullcoTransactionalAttribute : Attribute
{
    /// <summary>commit してから投げ直す例外の型。 派生型も含む。</summary>
    public Type[] NoRollbackFor { get; set; } = Array.Empty<Type>();
}
