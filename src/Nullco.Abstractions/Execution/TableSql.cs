using System;

namespace Nullco.Abstractions;

/// <summary>集約内の 1 テーブルに対して発行する SQL。 生成コードがコンパイル時に組み立て、 実行時はそのまま使う。</summary>
public abstract class TableSql
{
    private protected TableSql()
    {
    }

    /// <summary>sequence から次の ID を取り出す。 sequence を使わなければ <c>null</c>。</summary>
    public string? NextId { get; init; }

    /// <summary>全ての列の値を渡す INSERT。</summary>
    public string Insert { get; init; } = string.Empty;

    /// <summary>ID を DB に採番させ、 その値を受け取る INSERT。 ID 列が 1 つでなければ <c>null</c>。</summary>
    public string? InsertGeneratingId { get; init; }

    /// <summary>複数行の INSERT。 引数は、 <see cref="InsertRow"/> を <see cref="InsertRowSeparator"/> でつないだもの。</summary>
    public Func<string, string>? InsertRows { get; init; }

    /// <summary><see cref="InsertRows"/> の 1 行分。 引数は parameter 名に付ける番号。</summary>
    public Func<int, string>? InsertRow { get; init; }

    /// <summary><see cref="InsertRow"/> をつなぐ文字列。</summary>
    public string InsertRowSeparator { get; init; } = string.Empty;

    /// <summary>全集約の行を消す DELETE。</summary>
    public string DeleteAll { get; init; } = string.Empty;

    /// <summary>子テーブル。 順序は mapping の関連と同じ。</summary>
    public ChildSql[] Children { get; init; } = Array.Empty<ChildSql>();
}

/// <summary>集約ルートのテーブルの SQL。</summary>
public sealed class RootSql : TableSql
{
    /// <summary>quote 済みのテーブル名。</summary>
    public string Table { get; init; } = string.Empty;

    /// <summary>全件の SELECT。 Criteria や Sort を使う query は、 この後ろに WHERE 以降を足す。</summary>
    public string Select { get; init; } = string.Empty;

    public string SelectById { get; init; } = string.Empty;

    /// <summary>複数の ID の SELECT。 引数は、 parameter 名の並び (<see cref="IdCondition"/> があれば、 それを OR でつないだ条件)。</summary>
    public Func<string, string> SelectByIds { get; init; } = static _ => string.Empty;

    /// <summary>複合キー 1 件分の条件。 引数は parameter 名に付ける番号。 単一キーでは <c>null</c>。</summary>
    public Func<int, string>? IdCondition { get; init; }

    /// <summary>ID の列だけの SELECT。</summary>
    public string SelectIds { get; init; } = string.Empty;

    /// <summary>行の有無を調べる SELECT。 後ろに条件を足して使う。</summary>
    public string Exists { get; init; } = string.Empty;

    public string ExistsById { get; init; } = string.Empty;

    public string Count { get; init; } = string.Empty;

    /// <summary>version 列があれば、 読み込んだ時点の version も照合する。 更新する列が無ければ <c>null</c>。</summary>
    public string? Update { get; init; }

    /// <summary>version がまだ NULL の行の UPDATE。 version 列が null 許容でなければ <c>null</c>。</summary>
    public string? UpdateUnversioned { get; init; }

    /// <summary>ID だけで消す DELETE。</summary>
    public string Delete { get; init; } = string.Empty;

    /// <summary>複数の ID の DELETE。 引数は <see cref="SelectByIds"/> と同じ。</summary>
    public Func<string, string> DeleteByIds { get; init; } = static _ => string.Empty;

    /// <summary>version も照合する DELETE。 version 列が無ければ <c>null</c>。</summary>
    public string? DeleteVersion { get; init; }

    /// <summary>version がまだ NULL の行の DELETE。 version 列が null 許容でなければ <c>null</c>。</summary>
    public string? DeleteUnversioned { get; init; }

    /// <summary><see cref="Update"/> と <see cref="DeleteVersion"/> が照合する version の parameter 名。</summary>
    public string? CurrentVersionParameter { get; init; }
}

/// <summary>子テーブルの SQL。</summary>
public sealed class ChildSql : TableSql
{
    /// <summary>親の一覧に属する行の SELECT。 引数は、 parameter 名の並び (<see cref="ParentCondition"/> があれば、 それを OR でつないだ条件)。</summary>
    public Func<string, string> SelectByParents { get; init; } = static _ => string.Empty;

    /// <summary>親を複数の列で参照する場合の、 親 1 件分の条件。 引数は parameter 名に付ける番号。</summary>
    public Func<int, string>? ParentCondition { get; init; }

    /// <summary>1 つの集約に属する行を消す DELETE。</summary>
    public string Delete { get; init; } = string.Empty;

    /// <summary>複数の集約に属する行を消す DELETE。 引数は、 parameter 名の並び (<see cref="RootCondition"/> があれば、 それを OR でつないだ条件)。</summary>
    public Func<string, string> DeleteByRoots { get; init; } = static _ => string.Empty;

    /// <summary>集約ルートが複合キーの場合の、 1 集約分の条件。 引数は parameter 名に付ける番号。</summary>
    public Func<int, string>? RootCondition { get; init; }

    /// <summary>親への参照と、 List の index や Map の key の parameter 名。</summary>
    public string[] LinkParameters { get; init; } = Array.Empty<string>();

    /// <summary><see cref="Delete"/> に渡す集約ルートの ID の parameter 名。</summary>
    public string[] RootParameters { get; init; } = Array.Empty<string>();
}
