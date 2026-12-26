using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace Nullco.Abstractions;

/// <summary>
/// 1 回の repository 操作で使う connection と実行方式。
/// <see cref="IsAsync"/> が <c>false</c> のときは同期 API だけを呼ぶため、 返す <see cref="ValueTask"/> は常に完了済みになる。
/// これにより集約の処理本体を同期・非同期で共有する。
/// </summary>
internal sealed class DbSession(DbConnection connection, bool isAsync, RelationalDialect dialect, Activity? activity, CancellationToken cancellationToken, int statementCount = 0)
{
    // activity に記録済みの文の数
    private int _statementCount = statementCount;
    private readonly Stack<Action> _undo = new();
    private readonly List<Action> _afterCommit = new();

    public DbConnection Connection { get; } = connection;

    public bool IsAsync { get; } = isAsync;

    public RelationalDialect Dialect { get; } = dialect;

    public CancellationToken CancellationToken { get; } = cancellationToken;

    /// <summary>採番値や version を設定する。 mutable な entity では、 失敗したときに元の値へ戻せるよう記録する。</summary>
    public TEntity Assign<TEntity>(ColumnMapping<TEntity> column, TEntity entity, object? value)
        where TEntity : class
    {
        var previous = column.Get(entity);
        var assigned = column.With(entity, value);
        if (ReferenceEquals(assigned, entity))
        {
            OnFailure(() => column.With(entity, previous));
        }
        return assigned;
    }

    public void OnFailure(Action undo) => _undo.Push(undo);

    public void AfterCommit(Action action) => _afterCommit.Add(action);

    /// <summary>rollback された操作が entity に残した変更を、 新しい順に取り消す。</summary>
    public void Undo()
    {
        while (_undo.Count > 0) _undo.Pop()();
    }

    public void Complete()
    {
        _undo.Clear();
        foreach (var action in _afterCommit) action();
    }

    public SqlText Sql() => new(Dialect);

    public SqlText Sql(string text) => new SqlText(Dialect).Append(text);

    public async ValueTask<int> ExecuteAsync(SqlText sql)
    {
        using var command = CreateCommand(sql);
        return IsAsync
            ? await command.ExecuteNonQueryAsync(CancellationToken).ConfigureAwait(false)
            : command.ExecuteNonQuery();
    }

    public async ValueTask<object?> ScalarAsync(SqlText sql)
    {
        using var command = CreateCommand(sql);
        var value = IsAsync
            ? await command.ExecuteScalarAsync(CancellationToken).ConfigureAwait(false)
            : command.ExecuteScalar();
        return value is DBNull ? null : value;
    }

    public async ValueTask<long> CountAsync(SqlText sql)
        => Convert.ToInt64(await ScalarAsync(sql).ConfigureAwait(false), CultureInfo.InvariantCulture);

    /// <summary>INSERT を実行し、 出力 parameter に入った採番値を返す (Oracle)。</summary>
    public async ValueTask<object?> ExecuteWithOutputAsync(SqlText sql, DbParameterFactory outputParameter)
    {
        using var command = CreateCommand(sql);
        var output = outputParameter(command);
        command.Parameters.Add(output);
        if (IsAsync)
        {
            await command.ExecuteNonQueryAsync(CancellationToken).ConfigureAwait(false);
        }
        else
        {
            command.ExecuteNonQuery();
        }
        return output.Value is DBNull ? null : output.Value;
    }

    /// <summary>全行を読み切ってから reader を閉じる。 同じ connection で後続の query を実行できるようにするため。</summary>
    public async ValueTask QueryAsync(SqlText sql, Action<DbDataReader> onRow)
    {
        using var command = CreateCommand(sql);
        var reader = IsAsync
            ? await command.ExecuteReaderAsync(CancellationToken).ConfigureAwait(false)
            : command.ExecuteReader();
        await ReadToEndAsync(reader, onRow).ConfigureAwait(false);
    }

    public async ValueTask ReadToEndAsync(DbDataReader reader, Action<DbDataReader> onRow)
    {
        try
        {
            while (await ReadAsync(reader).ConfigureAwait(false))
            {
                onRow(reader);
            }
        }
        finally
        {
            await CloseAsync(reader).ConfigureAwait(false);
        }
    }

    public async ValueTask<bool> ReadAsync(DbDataReader reader)
        => IsAsync
            ? await reader.ReadAsync(CancellationToken).ConfigureAwait(false)
            : reader.Read();

    public async ValueTask CloseAsync(DbDataReader reader)
    {
        // netstandard2.0 の DbDataReader は IAsyncDisposable を公開しないが、 .NET Core 3.0 以降の実体は実装している
        if (IsAsync && (object)reader is IAsyncDisposable asyncReader)
        {
            await asyncReader.DisposeAsync().ConfigureAwait(false);
        }
        else
        {
            reader.Dispose();
        }
    }

    public DbCommand CreateCommand(SqlText sql)
    {
        var command = Connection.CreateCommand();
        NullcoTransaction.Enlist(command);
        sql.ApplyTo(command);
        if (activity is not null)
        {
            // 1 操作が複数の文を発行するため、 2 文目以降は連番を付ける
            var tag = _statementCount == 0 ? "db.statement" : "db.statement." + _statementCount;
            activity.SetTag(tag, command.CommandText);
            _statementCount++;
        }
        return command;
    }
}

internal delegate DbParameter DbParameterFactory(DbCommand command);
