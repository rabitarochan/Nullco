using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Nullco.Aggregates;

/// <summary>埋め込みを展開した列。</summary>
internal readonly record struct FlatColumn(PropertyModel Property, string Path, string Prefix, string Getter, bool IsNullable, ColumnRole Role)
{
    /// <summary>順序は、 生成コードの ordinal 配列の添字になる。</summary>
    public static IEnumerable<FlatColumn> Flatten(EntityModel entity, string path, string access, string prefix, bool isParentNullable)
    {
        foreach (var property in entity.Properties)
        {
            var propertyPath = path.Length == 0 ? property.Name : path + "." + property.Name;
            var getter = access + "." + AggregateSymbols.Identifier(property.Name);
            if (property.Kind == PropertyKind.Column)
            {
                // Nullable<AggregateReference> は値を取り出すのにも ?. が要る
                var value = property.Value!.ReferenceTypeName is null ? getter : getter + (property.IsNullable ? "?.Id" : ".Id");
                yield return new FlatColumn(property, propertyPath, prefix, value, property.IsNullable || isParentNullable, property.Role);
            }
            else if (property.Kind == PropertyKind.Embedded)
            {
                var isNullable = property.IsNullable || isParentNullable;
                foreach (var column in Flatten(property.Nested!, propertyPath, property.IsNullable ? getter + "?" : getter, prefix + property.Prefix, isNullable))
                {
                    yield return column;
                }
            }
        }
    }

    public bool Is(ColumnRole role) => (Role & role) != 0;
}

/// <param name="Source">対応するプロパティ。</param>
/// <param name="Name">quote 前の列名。</param>
/// <param name="Quoted">quote 済みの列名。</param>
/// <param name="Parameter">この列の値を渡す parameter の名前。</param>
internal sealed record SqlColumn(FlatColumn Source, string Name, string Quoted, string Parameter)
{
    public string Assignment => Quoted + " = " + Parameter;
}

/// <summary>集約内の 1 テーブルと、 その SQL。 同じ型が複数の場所に現れても、 場所ごとに別のテーブルとして扱う。</summary>
internal sealed class SqlTable
{
    private const int MaxLineLength = 100;

    private readonly SqlNames _names;
    private readonly PropertyModel? _relation;
    private readonly SqlTable? _owner;
    private readonly string[] _backReferences;
    private readonly string? _keyColumn;

    private SqlTable(SqlNames names, EntityModel entity, PropertyModel? relation, SqlTable? owner, string path)
    {
        _names = names;
        _relation = relation;
        _owner = owner;
        Entity = entity;
        Path = path;
        Name = names.Raw(entity.ClassName, entity.ExplicitTableName);
        Quoted = names.QuoteTable(entity.Schema, Name);

        var parameters = new ParameterNames(names.Dialect);
        Columns = FlatColumn.Flatten(entity, string.Empty, "e", string.Empty, false)
            .Select(c =>
            {
                var name = names.Raw(c.Property.Name, c.Property.ExplicitColumnName, c.Prefix);
                return new SqlColumn(c, name, names.Quote(name), parameters.Add(ParameterNames.FromPath(c.Path)));
            })
            .ToArray();
        Ids = Columns.Where(static c => c.Source.Is(ColumnRole.Id)).ToArray();
        Version = Columns.FirstOrDefault(static c => c.Source.Is(ColumnRole.Version));
        CurrentVersionParameter = Version is null ? null : parameters.Add("currentVersion");

        _backReferences = Array.Empty<string>();
        LinkParameters = Array.Empty<string>();
        if (owner is not null && relation is not null)
        {
            _backReferences = owner.DefaultBackReferences();
            if (relation.IdColumn is { } idColumn && _backReferences.Length == 1)
            {
                _backReferences = [idColumn];
            }
            if (relation.ChildKind is ChildKind.List or ChildKind.Array or ChildKind.Map)
            {
                _keyColumn = relation.KeyColumn ?? owner.Name + names.KeySuffix;
            }
            LinkParameters = Numbered(parameters, "parentId", _backReferences.Length)
                .Concat(_keyColumn is null ? Array.Empty<string>() : [parameters.Add("key")])
                .ToArray();
        }
        RootParameters = Numbered(new ParameterNames(names.Dialect), "rootId", Root.Ids.Length);
        IsReadOnly = relation is not null && (relation.Role & ColumnRole.ReadOnly) != 0;
        Children = entity.Properties.Where(static p => p.Kind == PropertyKind.Child)
            .Select(p => new SqlTable(names, p.Nested!, p, this, path.Length == 0 ? p.Name : path + "." + p.Name))
            .ToArray();
    }

    public static SqlTable CreateRoot(EntityModel root, SqlNames names) => new(names, root, null, null, string.Empty);

    /// <summary>複数の列で親を参照するのに、 IdColumn が 1 つだけ指定された関連があれば、 その理由を返す。</summary>
    public string? FindInvalidIdColumn()
    {
        foreach (var child in Children)
        {
            if (child._relation?.IdColumn is { } idColumn && child._backReferences.Length > 1)
            {
                return "'" + child.Path + "' references its parent with " + child._backReferences.Length.ToString(CultureInfo.InvariantCulture)
                    + " columns, so the single IdColumn '" + idColumn + "' cannot be applied";
            }
            if (child.FindInvalidIdColumn() is { } nested)
            {
                return nested;
            }
        }
        return null;
    }

    public EntityModel Entity { get; }

    /// <summary>ルートからのプロパティの並び。 ルートは空。</summary>
    public string Path { get; }

    public string Name { get; }

    public string Quoted { get; }

    public SqlColumn[] Columns { get; }

    public SqlColumn[] Ids { get; }

    public SqlColumn? Version { get; }

    public string? CurrentVersionParameter { get; }

    public string[] LinkParameters { get; }

    public string[] RootParameters { get; }

    public bool IsReadOnly { get; }

    public SqlTable[] Children { get; }

    private SqlTable Root => _owner?.Root ?? this;

    public SqlColumn Find(string path) => Columns.First(c => c.Source.Path == path);

    // ---------- 読込 ----------

    public string Select => SelectOf(Columns.Select(static c => c.Quoted));

    public string SelectIds => SelectOf(Ids.Select(static c => c.Quoted));

    public string Count => SelectOf(["COUNT(*)"]);

    public string Exists => SelectOf(["1"]);

    public string SelectById => Select + "\nWHERE " + IdEquals;

    public string ExistsById => Exists + "\nWHERE " + IdEquals;

    public string SelectOf(IEnumerable<string> columns) => Keyword("SELECT", Items(columns)) + "\nFROM " + Quoted;

    /// <param name="keys">単一キーなら parameter 名の並び、 複合キーなら条件の並びを返す式。</param>
    public string SelectByIds(string keys)
        => Select + "\nWHERE " + (Ids.Length == 1 ? Ids[0].Quoted + " IN (" + _names.Embed(keys) + ")" : _names.Embed(keys));

    /// <param name="number">parameter 名に付ける番号を返す式。</param>
    public string IdCondition(string number)
        => "(" + string.Join(" AND ", Ids.Select(c => c.Assignment + "_" + _names.Embed(number))) + ")";

    /// <summary>親に属する行を、 親への参照と一緒に読む。</summary>
    public string SelectByParents(string keys)
    {
        var links = _keyColumn is null ? _backReferences : _backReferences.Concat([_keyColumn]);
        return SelectOf(Columns.Select(static c => c.Quoted).Concat(links.Select(_names.Quote)))
            + "\nWHERE " + (_backReferences.Length == 1 ? _names.Quote(_backReferences[0]) + " IN (" + _names.Embed(keys) + ")" : _names.Embed(keys))
            + (_keyColumn is null ? string.Empty : "\nORDER BY " + _names.Quote(_keyColumn));
    }

    public string ParentCondition(string number)
        => "(" + string.Join(" AND ", _backReferences.Select((c, i) => _names.Quote(c) + " = " + LinkParameters[i] + "_" + _names.Embed(number))) + ")";

    public bool HasCompositeParent => _backReferences.Length > 1;

    // ---------- 保存 ----------

    /// <summary>sequence から次の ID を取り出す SELECT。</summary>
    public string? NextId => Ids.Length == 1 && Ids[0].Source.Property.Sequence is { } sequence
        ? _names.Dialect.NextSequenceValue(string.Join(".", sequence.Split('.').Select(_names.Dialect.Quote)))
        : null;

    public string Insert
    {
        get
        {
            var sql = InsertOf(null);
            return HasIntegralId
                ? _names.Dialect.WrapInsertWithExplicitId(sql, Quoted)
                : sql;
        }
    }

    /// <summary>ID 列を省き、 DB が採番した値を受け取る INSERT。</summary>
    public string? InsertGeneratingId => Ids.Length == 1 && NextId is null ? InsertOf(Ids[0]) : null;

    /// <summary>1 文で複数行を入れられるか。 値を渡す列が無ければ、 行ごとの値も無い。</summary>
    public bool CanInsertRows => InsertColumns(null).Count + LinkParameters.Length > 0;

    /// <param name="rows"><see cref="InsertRow"/> の並びを返す式。</param>
    public string InsertRows(string rows)
    {
        var sql = _names.Dialect.MultiRowInsert == MultiRowInsert.InsertAll
            ? "INSERT ALL\n" + _names.Embed(rows) + "\nSELECT 1 FROM DUAL"
            : "INSERT INTO " + Quoted + " " + Parentheses(InsertNames(null)) + "\nVALUES " + _names.Embed(rows);
        return HasIntegralId ? _names.Dialect.WrapInsertWithExplicitId(sql, Quoted) : sql;
    }

    /// <param name="number">parameter 名に付ける番号を返す式。</param>
    public string InsertRow(string number)
    {
        var values = "(" + string.Join(", ", InsertColumns(null).Select(static c => c.Parameter).Concat(LinkParameters).Select(p => p + "_" + _names.Embed(number))) + ")";
        return _names.Dialect.MultiRowInsert == MultiRowInsert.InsertAll
            ? "INTO " + Quoted + " (" + string.Join(", ", InsertNames(null)) + ") VALUES " + values
            : values;
    }

    public string InsertRowSeparator => _names.Dialect.MultiRowInsert == MultiRowInsert.InsertAll ? "\n" : ",\n    ";

    private bool HasIntegralId => Ids.Length == 1 && IsIntegral(Ids[0].Source.Property.Value!.TypeFullName);

    private List<SqlColumn> InsertColumns(SqlColumn? generated)
        => Columns.Where(c => !c.Source.Is(ColumnRole.ReadOnly) && c != generated).ToList();

    private List<string> InsertNames(SqlColumn? generated)
    {
        var names = InsertColumns(generated).Select(static c => c.Quoted).Concat(_backReferences.Select(_names.Quote)).ToList();
        if (_keyColumn is not null) names.Add(_names.Quote(_keyColumn));
        return names;
    }

    private string InsertOf(SqlColumn? generated)
    {
        var columns = InsertColumns(generated);
        var names = InsertNames(generated);
        var strategy = _names.Dialect.KeyStrategy;
        var output = generated is not null && strategy == GeneratedKeyStrategy.OutputClause ? "\nOUTPUT INSERTED." + generated.Quoted : string.Empty;

        var sql = "INSERT INTO " + Quoted;
        if (names.Count > 0)
        {
            sql += " " + Parentheses(names) + output + "\nVALUES " + Parentheses(columns.Select(static c => c.Parameter).Concat(LinkParameters).ToList());
        }
        else if (strategy == GeneratedKeyStrategy.ReturningIntoParameter)
        {
            // Oracle に DEFAULT VALUES 構文は無い
            sql += " (" + Columns[0].Quoted + ")\nVALUES (DEFAULT)";
        }
        else
        {
            sql += output + (output.Length > 0 ? "\n" + _names.Dialect.InsertDefaultValues.Trim() : _names.Dialect.InsertDefaultValues);
        }

        return generated is null ? sql : strategy switch
        {
            GeneratedKeyStrategy.LastInsertId => sql + ";\nSELECT LAST_INSERT_ID()",
            GeneratedKeyStrategy.ReturningIntoParameter => sql + "\nRETURNING " + generated.Quoted + " INTO " + _names.Dialect.ParameterPrefix + RelationalDialect.GeneratedIdParameter,
            GeneratedKeyStrategy.ReturningClause => sql + "\nRETURNING " + generated.Quoted,
            _ => sql,
        };
    }

    /// <summary>更新する列が無ければ <c>null</c>。</summary>
    public string? Update(bool isUnversioned)
    {
        var assignments = Columns
            .Where(static c => !c.Source.Is(ColumnRole.Id | ColumnRole.Version | ColumnRole.ReadOnly | ColumnRole.InsertOnly))
            .Concat(Version is null ? Array.Empty<SqlColumn>() : [Version])
            .Select(static c => c.Assignment)
            .ToList();
        return assignments.Count == 0 ? null
            : "UPDATE " + Quoted + "\nSET " + string.Join(",\n    ", assignments) + "\nWHERE " + IdEquals + VersionEquals(isUnversioned);
    }

    // ---------- 削除 ----------

    public string DeleteById => "DELETE FROM " + Quoted + "\nWHERE " + IdEquals;

    /// <param name="keys"><see cref="SelectByIds"/> と同じ。</param>
    public string DeleteByIds(string keys)
        => "DELETE FROM " + Quoted + "\nWHERE " + (Ids.Length == 1 ? Ids[0].Quoted + " IN (" + _names.Embed(keys) + ")" : _names.Embed(keys));

    public string DeleteVersion(bool isUnversioned) => DeleteById + VersionEquals(isUnversioned);

    /// <summary>1 つの集約に属する子行の DELETE。</summary>
    public string DeleteByRoot => "DELETE FROM " + Quoted + "\nWHERE " + _owner!.Owns(Quoted, _backReferences, isQualified: false, RootEquals);

    /// <param name="roots">ルートが単一キーなら parameter 名の並び、 複合キーなら条件の並びを返す式。</param>
    public string DeleteByRoots(string roots)
        => "DELETE FROM " + Quoted + "\nWHERE " + _owner!.Owns(Quoted, _backReferences, isQualified: false, columns => columns.Length == 1
            ? columns[0] + " IN (" + _names.Embed(roots) + ")"
            : "(" + _names.Embed(roots) + ")");

    /// <summary>ルートが複合キーの場合の、 1 集約分の条件。</summary>
    /// <param name="number">parameter 名に付ける番号を返す式。</param>
    public string RootCondition(string number)
    {
        var condition = string.Empty;
        // 条件の列は DeleteByRoots と同じ場所のものなので、 同じ手順で辿る
        _owner!.Owns(Quoted, _backReferences, isQualified: false, columns =>
            condition = "(" + string.Join(" AND ", columns.Select((c, i) => c + " = " + RootParameters[i] + "_" + _names.Embed(number))) + ")");
        return condition;
    }

    public bool HasCompositeRoot => Root.Ids.Length > 1;

    private string RootEquals(string[] columns) => string.Join("\n  AND ", columns.Select((c, i) => c + " = " + RootParameters[i]));

    /// <summary>子テーブルは他の集約と共有できるため、 この集約の子として保存された行だけを消す。</summary>
    public string DeleteAll => "DELETE FROM " + Quoted + (_owner is null ? string.Empty : "\nWHERE " + _names.Quote(_backReferences[0]) + " IS NOT NULL");

    /// <summary>「<paramref name="table"/> の <paramref name="columns"/> がこのテーブルの行を参照し、 その行が指定の集約ルートに属する」条件。</summary>
    /// <param name="table">参照する側の quote 済みのテーブル名。</param>
    /// <param name="columns">参照する側の列名。</param>
    /// <param name="isQualified">列名をテーブル名で修飾するか。</param>
    /// <param name="matchesRoot">集約ルートの ID を持つ列から、 ルートを絞り込む条件を作る。</param>
    private string Owns(string table, string[] columns, bool isQualified, Func<string[], string> matchesRoot)
    {
        string Column(string column) => (isQualified ? table + "." : string.Empty) + _names.Quote(column);

        if (_owner is null)
        {
            return matchesRoot(columns.Select(Column).ToArray());
        }
        if (Ids.Length == 0)
        {
            // 自前の ID が無い行は親の識別列を引き継いでいるので、 先頭部分がそのまま親への参照になる
            return _owner.Owns(table, columns.Take(_backReferences.Length).ToArray(), isQualified, matchesRoot);
        }
        var conditions = Ids.Select((id, i) => Quoted + "." + id.Quoted + " = " + table + "." + _names.Quote(columns[i]))
            .Concat([_owner.Owns(Quoted, _backReferences, isQualified: true, matchesRoot)]);
        return "EXISTS (" + Indent("\nSELECT 1\nFROM " + Quoted + "\nWHERE " + string.Join("\n  AND ", conditions)) + "\n)";
    }

    private string[] DefaultBackReferences()
    {
        if (_owner is not null && Ids.Length == 0)
        {
            return _keyColumn is null ? _backReferences : [.. _backReferences, _keyColumn];
        }
        // 既定名は Spring Data JDBC と同じく親テーブル名
        return Ids.Length == 1 ? [Name] : Ids.Select(c => Name + "_" + c.Name).ToArray();
    }

    // ---------- 書式 ----------

    private string IdEquals => string.Join("\n  AND ", Ids.Select(static c => c.Assignment));

    private string VersionEquals(bool isUnversioned)
        => Version is null ? string.Empty
            : "\n  AND " + Version.Quoted + (isUnversioned ? " IS NULL" : " = " + CurrentVersionParameter);

    public static string Indent(string text) => text.Replace("\n", "\n    ");

    private static string Keyword(string keyword, string items) => keyword + (items.StartsWith("\n", StringComparison.Ordinal) ? string.Empty : " ") + items;

    /// <summary>長い列の並びは、 1 行に収まる分ずつ折り返す。</summary>
    private static string Items(IEnumerable<string> items)
    {
        var lines = new List<string>();
        foreach (var item in items)
        {
            if (lines.Count > 0 && lines[lines.Count - 1].Length + item.Length + 2 <= MaxLineLength) lines[lines.Count - 1] += ", " + item;
            else lines.Add(item);
        }
        return lines.Count <= 1 ? string.Concat(lines) : "\n    " + string.Join(",\n    ", lines);
    }

    private static string Parentheses(List<string> items)
    {
        var text = Items(items);
        return "(" + text + (text.StartsWith("\n", StringComparison.Ordinal) ? "\n)" : ")");
    }

    private static string[] Numbered(ParameterNames parameters, string name, int count)
        => count == 1
            ? [parameters.Add(name)]
            : Enumerable.Range(1, count).Select(i => parameters.Add(name + i.ToString(CultureInfo.InvariantCulture))).ToArray();

    private static bool IsIntegral(string typeFullName)
        => typeFullName is "long" or "int" or "short" or "byte" or "ulong" or "uint" or "ushort" or "sbyte";
}
