using System;
using System.Data.Common;
using Microsoft.Extensions.Logging;

namespace Nullco.Abstractions;

/// <summary>生成コードが repository ごとに渡す実行時設定。</summary>
public sealed class OperationSettings
{
    /// <summary>Activity 名と metrics の tag に使う repository 名。</summary>
    public string RepositoryName { get; init; } = string.Empty;

    /// <summary>connection の取得元。</summary>
    public Func<DbConnection> Connection { get; init; } = static () => throw new InvalidOperationException("No connection source was configured.");

    /// <summary><c>true</c> なら操作ごとに connection を dispose する (<c>Func&lt;DbConnection&gt;</c> の場合)。</summary>
    public bool OwnsConnection { get; init; }

    public AggregateContext Context { get; init; } = AggregateContext.Default;

    public ILogger? Logger { get; init; }

    public bool EmitObservability { get; init; } = true;

    public bool EmitSqlInActivity { get; init; } = true;
}
