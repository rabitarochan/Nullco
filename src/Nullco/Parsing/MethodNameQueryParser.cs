using Nullco.Dialects;
using Nullco.Models;
using Nullco.Naming;
using System;
using System.Collections.Generic;
using System.Text;

namespace Nullco.Parsing;

/// <summary>
/// v3.2 PR#10 で導入した述語 wrap 種別。
/// StartsWith/EndsWith/Contains の wrap は dialect 依存の SQL 連結 (||/+) を避けるため、
/// 生成 C# コード側で "value + %" 等のラップを行ってから DbParameter に bind する。
/// </summary>
internal enum DerivedWrapKind
{
    None,
    StartsWith,
    EndsWith,
    Contains,
}

/// <summary>
/// v3.2 PR#10 で導入した述語 operator。 default の Equal は v1 互換 (既存挙動)。
/// </summary>
internal enum DerivedPredicateOperator
{
    Equal,        // column = @value (v1 既定)
    NotEqual,     // column != @value  (= "Not")
    Between,      // column BETWEEN @low AND @high (引数 2)
    Like,         // column LIKE @value (ユーザーがパターン提供)
    NotLike,      // column NOT LIKE @value
    In,           // column IN (@value) — IN 句展開機構を再利用
    NotIn,        // column NOT IN (@value)
    IsNull,       // column IS NULL (引数 0)
    IsNotNull,    // column IS NOT NULL (引数 0)
    StartsWith,   // column LIKE @wrapParamStartsWith (wrap: param + "%")
    EndsWith,     // column LIKE @wrapParamEndsWith   (wrap: "%" + param)
    Contains,     // column LIKE @wrapParamContains   (wrap: "%" + param + "%")
    // v4: Spring Data の残りの述語
    LessThan,
    LessThanOrEqual,
    GreaterThan,
    GreaterThanOrEqual,
    NotBetween,
    NotContains,
    IsTrue,       // 引数 0
    IsFalse,      // 引数 0
}

internal static class MethodNameQueryParser
{
    internal readonly record struct MethodParam(string Name, string TypeFullName, bool IsNullable = false);

    internal readonly record struct DerivedParameter(string ParamName, string ColumnName);

    /// <summary>
    /// v3.2 PR#10: StartsWith/EndsWith/Contains の wrap 用ローカル変数を生成コードに emit するための記述子。
    /// MethodEmitter が method body 冒頭で <c>var {LocalVarName} = ({SourceParamName} ?? "") + "%";</c>
    /// 相当を出し、 DbParameter.Value にはこの local 変数を bind する。
    /// </summary>
    internal readonly record struct DerivedWrapParameter(string LocalVarName, string SourceParamName, DerivedWrapKind Kind);

    internal readonly record struct DerivedQueryResult(
        string Sql,
        EquatableArray<DerivedParameter> Parameters,
        EquatableArray<DerivedWrapParameter> WrapParameters);

    internal enum Conn { And, Or }

    // v3.2 PR#11: Update 動詞を追加。 文法は Update<SetProp>By<PredicateProp> (本 PR では単一 SET column、 単一 Equal predicate のみ)。
    private enum Verb { Find, Count, Delete, Update }

    internal readonly record struct Predicate(string PropName, Conn Connector, DerivedPredicateOperator Operator, bool IgnoreCase = false);

    public static DerivedQueryResult? TryParse(
        string methodName,
        IReadOnlyList<MethodParam> parameters,
        EntityShapeModel entity,
        NamingConventionKind namingKind,
        IDialect dialect,
        string entityClassName)
        => TryParse(methodName, parameters, entity, namingKind, dialect, entityClassName, out _, out _, isCustomNaming: false);

    public static DerivedQueryResult? TryParse(
        string methodName,
        IReadOnlyList<MethodParam> parameters,
        EntityShapeModel entity,
        NamingConventionKind namingKind,
        IDialect dialect,
        string entityClassName,
        out string? failureReason,
        out bool hasRecognizedVerb)
        => TryParse(methodName, parameters, entity, namingKind, dialect, entityClassName, out failureReason, out hasRecognizedVerb, isCustomNaming: false);

    /// <summary>
    /// v3.2 PR#13: Custom NamingConvention sentinel。 emit 段で runtime
    /// __nullcoNaming.Convert(memberName) + dialect quote へ置換される。
    /// SQL に普通出現しない制御文字  ペアで囲む。
    /// </summary>
    internal const char NamingSentinelOpen = '';
    internal const char NamingSentinelClose = '';
    internal const string ColumnSentinelTag = "COL:";
    internal const string TableSentinelTag = "TBL:";

    internal static string MakeColumnSentinel(string memberName)
        => NamingSentinelOpen + ColumnSentinelTag + memberName + NamingSentinelClose;

    internal static string MakeTableSentinel(string className)
        => NamingSentinelOpen + TableSentinelTag + className + NamingSentinelClose;

    /// <summary>
    /// 失敗時の理由 (NLC013 用) と verb の認識可否を返すオーバーロード。
    /// hasRecognizedVerb=false の場合は「derivation 対象外」として silently 扱う。
    /// isCustomNaming = true の場合は column / table 名を sentinel に置換し、 emit 段で
    /// runtime <c>__nullcoNaming.Convert(...)</c> へ置き換える (v3.2 PR#13)。
    ///
    /// v3.4: ~Async suffix strip-on-failure fallback。
    /// C# 慣習の <c>FooAsync</c> 命名を許容するため、 第 1 試行 (素の name) が失敗した時のみ、
    /// 末尾が大文字始まりの "Async" であり (= strict、 ~async / ~ASYNC は対象外)、 かつ strip 後が
    /// 既知 verb で始まる場合に限り、 末尾 Async を剥がして 1 回だけ再試行する。
    /// 第 1 試行で成功した結果 (例: entity に IsAsync 列が存在 → FindByIsAsync が Equal 述語として成功) は
    /// そのまま採用するため、 既存挙動の regression は発生しない。
    /// </summary>
    public static DerivedQueryResult? TryParse(
        string methodName,
        IReadOnlyList<MethodParam> parameters,
        EntityShapeModel entity,
        NamingConventionKind namingKind,
        IDialect dialect,
        string entityClassName,
        out string? failureReason,
        out bool hasRecognizedVerb,
        bool isCustomNaming)
    {
        // 第 1 試行: 既存挙動のまま method 名全体を parse 試行。
        var firstResult = TryParseCore(
            methodName, parameters, entity, namingKind, dialect, entityClassName,
            out failureReason, out hasRecognizedVerb, isCustomNaming);
        if (firstResult is not null)
        {
            return firstResult;
        }

        // 第 2 試行: 第 1 試行が失敗 AND 末尾が "Async" (strict 大文字 'A') AND strip 後が verb 始まり、
        // の場合のみ Async を剥がして 1 回だけ再 parse 試行。
        // strict 判定: 末尾 5 文字が "Async" であること。 ~async / ~ASYNC 等は対象外。
        if (HasStrictAsyncSuffix(methodName))
        {
            var stripped = methodName.Substring(0, methodName.Length - 5);
            if (stripped.Length > 0 && StartsWithKnownVerb(stripped))
            {
                var secondResult = TryParseCore(
                    stripped, parameters, entity, namingKind, dialect, entityClassName,
                    out var secondReason, out var secondHasVerb, isCustomNaming);
                if (secondResult is not null)
                {
                    // 第 2 試行成功 → out 引数も上書きしてクリーンに返す
                    failureReason = null;
                    hasRecognizedVerb = secondHasVerb;
                    return secondResult;
                }
                // 第 2 試行も失敗 → 第 1 試行の失敗理由を優先 (元の method 名に基づく方が user-friendly)
                // ただし第 1 試行が verb 未認識で sliently null だった場合に限り、 第 2 試行の情報を採用
                if (!hasRecognizedVerb && secondHasVerb)
                {
                    failureReason = secondReason;
                    hasRecognizedVerb = true;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// v3.4: 末尾が strict 大文字 "Async" であるか判定。 "Async" の前は必ず 1 文字以上 (空文字 "Async" 単体は対象外)。
    /// </summary>
    private static bool HasStrictAsyncSuffix(string methodName)
    {
        const string suffix = "Async";
        if (methodName.Length <= suffix.Length) return false;
        return string.CompareOrdinal(methodName, methodName.Length - suffix.Length, suffix, 0, suffix.Length) == 0;
    }

    /// <summary>
    /// v3.4: strip 後の名前が既知 verb (Find/Get/Count/Delete/Update/Top<N>/First) で始まるか。
    /// 末尾 Async strip 後の文字列が verb 始まりでなければ、 random な ~Async 終わり method を誤認するリスクがあるため抑止する。
    /// </summary>
    private static bool StartsWithKnownVerb(string name)
    {
        if (name.StartsWith("Find", StringComparison.Ordinal)) return true;
        if (name.StartsWith("Get", StringComparison.Ordinal)) return true;
        if (name.StartsWith("Count", StringComparison.Ordinal)) return true;
        if (name.StartsWith("Delete", StringComparison.Ordinal)) return true;
        if (name.StartsWith("Update", StringComparison.Ordinal)) return true;
        if (name.StartsWith("First", StringComparison.Ordinal)) return true;
        if (name.StartsWith("Top", StringComparison.Ordinal)
            && name.Length > 3
            && char.IsDigit(name[3]))
        {
            // "Top<digit>" の形でないと TryConsumeVerb は受理しないため、 ここでも同様に判定
            return true;
        }
        return false;
    }

    /// <summary>
    /// 既存の parse 本体。 TryParse の wrapper から第 1 試行 / 第 2 試行 (Async strip 後) の双方で呼ばれる。
    /// </summary>
    private static DerivedQueryResult? TryParseCore(
        string methodName,
        IReadOnlyList<MethodParam> parameters,
        EntityShapeModel entity,
        NamingConventionKind namingKind,
        IDialect dialect,
        string entityClassName,
        out string? failureReason,
        out bool hasRecognizedVerb,
        bool isCustomNaming)
    {
        failureReason = null;
        hasRecognizedVerb = false;

        if (string.IsNullOrEmpty(methodName))
        {
            return null;
        }

        // 文法: Verb "By" Prop (Op)? ( ("And"|"Or") Prop (Op)? )* ("OrderBy" Prop ("Asc"|"Desc")?)?
        if (!TryConsumeVerb(methodName, out var verb, out var rest, out var limit))
        {
            return null;
        }
        hasRecognizedVerb = true;

        // v3.2 PR#11: Update<SetProp>By<PredicateProp> の SET 列を抽出。
        // SET prop 名は entity の列から longest-match で決定。 後続は通常の By + predicate に流す。
        EntityColumnBinding? updateSetColumn = null;
        string? updateSetParamName = null;
        if (verb == Verb.Update)
        {
            var (setProp, byTail) = ExtractUpdateSetProp(rest, entity);
            if (setProp is null || byTail is null)
            {
                failureReason = "Update verb requires <SetProp>By<PredicateProp> form on entity '" + entityClassName + "'";
                return null;
            }
            updateSetColumn = FindColumn(entity, setProp);
            if (updateSetColumn is null)
            {
                failureReason = "Update SET property '" + setProp + "' not found on entity '" + entityClassName + "'";
                return null;
            }
            // SET 値の method パラメータ名 (camelCase の prop 名と一致するもの)
            var setParamCamel = ToCamel(setProp);
            var setMatch = MatchParamByName(parameters, setParamCamel);
            if (setMatch is null)
            {
                failureReason = "Update SET requires method parameter named '" + setParamCamel + "'";
                return null;
            }
            updateSetParamName = setMatch.Value.Name;
            rest = byTail; // rest は "<PredicateProp>..." (By を除いた部分)
        }

        // v3.2 PR#11: "All" (述語なし) を許容。 "FindAll" → "All" → 残りを OrderBy として扱う。
        // 例: FindAllOrderByCreatedAtDescThenByName, FindAll (述語なし) など。
        // Update verb には適用しない (SET prop extraction で既に rest が処理されている)。
        bool hasAllOnly = false;
        // v4: FindAllByStatus は FindByStatus と同じ
        if (rest.StartsWith("AllBy", StringComparison.Ordinal))
        {
            rest = rest.Substring(3);
        }
        if (verb != Verb.Update
            && rest.StartsWith("All", StringComparison.Ordinal)
            && (rest.Length == 3 || char.IsUpper(rest[3])))
        {
            // 述語不要パス: "All" の後は OrderBy のみ許容 (もしくは空)
            rest = rest.Substring(3);
            hasAllOnly = true;
        }
        else if (verb != Verb.Update)
        {
            const string by = "By";
            if (!rest.StartsWith(by, StringComparison.Ordinal))
            {
                failureReason = "expected 'By' after verb";
                return null;
            }
            rest = rest.Substring(by.Length);
            if (rest.Length == 0)
            {
                failureReason = "no predicate property after 'By'";
                return null;
            }
        }

        // 末尾の "OrderBy<Prop>(Asc|Desc)? (ThenBy<Prop>(Asc|Desc)?)*" を切り出す
        string? orderByClause = null;
        var orderByIdx = rest.IndexOf("OrderBy", StringComparison.Ordinal);
        if (orderByIdx >= 0)
        {
            var orderBySuffix = rest.Substring(orderByIdx + "OrderBy".Length);
            rest = rest.Substring(0, orderByIdx);
            orderByClause = BuildOrderByClause(orderBySuffix, entity, dialect, isCustomNaming);
            if (orderByClause is null)
            {
                failureReason = "OrderBy property '" + orderBySuffix + "' not found on entity '" + entityClassName + "'";
                return null;
            }
        }
        else if (hasAllOnly && rest.Length > 0)
        {
            // FindAll の後に OrderBy 以外のキーワードが続いた場合は derivation 失敗。
            failureReason = "unexpected tokens after 'All': '" + rest + "'";
            return null;
        }

        List<Predicate>? predicates = null;
        if (!hasAllOnly)
        {
            predicates = SplitPredicates(rest, entity);
            if (predicates is null || predicates.Count == 0)
            {
                failureReason = "no predicates parsed";
                return null;
            }
        }

        var whereSb = new StringBuilder();
        var derived = new List<DerivedParameter>(predicates?.Count ?? 0);
        var wraps = new List<DerivedWrapParameter>();
        var arguments = predicates is null ? [] : AssignParameters(predicates, parameters, updateSetParamName);

        for (var i = 0; predicates is not null && i < predicates.Count; i++)
        {
            var pred = predicates[i];
            if (pred.IgnoreCase)
            {
                failureReason = "IgnoreCase is supported only in aggregate repositories (ICrudRepository)";
                return null;
            }
            var column = FindColumn(entity, pred.PropName);
            if (column is null)
            {
                failureReason = "property '" + pred.PropName + "' not found on entity '" + entityClassName + "'";
                return null;
            }

            if (i > 0)
            {
                whereSb.Append(pred.Connector == Conn.And ? " AND " : " OR ");
            }

            // v3.2 PR#12: column 名は dialect.QuoteIdentifier を経由して emit する。
            // 結果として PostgreSql/Oracle は "user_name"、 SqlServer/Sqlite は [user_name]、
            // DefaultDialect は素 (user_name) を返す。 SQL キーワード (AND/OR/IS NULL/BETWEEN/LIKE 等)
            // は quote 対象外で、 column 名のみを quote する。
            // v3.2 PR#13: Custom NamingConvention 有効時は sentinel を埋め、 emit 段で runtime convert に切替。
            var quotedCol = ColumnSql(column.Value, dialect, isCustomNaming);
            var p = arguments[i].Length == 1 ? arguments[i][0] : (MethodParam?)null;
            switch (pred.Operator)
            {
                case DerivedPredicateOperator.IsNull:
                    whereSb.Append(quotedCol).Append(" IS NULL");
                    break;
                case DerivedPredicateOperator.IsNotNull:
                    whereSb.Append(quotedCol).Append(" IS NOT NULL");
                    break;
                case DerivedPredicateOperator.Between:
                    {
                        if (arguments[i].Length != 2)
                        {
                            failureReason = "Between predicate '" + pred.PropName + "' requires 2 method parameters";
                            return null;
                        }
                        var (low, high) = (arguments[i][0], arguments[i][1]);
                        whereSb.Append(quotedCol).Append(" BETWEEN ")
                               .Append(dialect.ParameterPrefix).Append(low.Name)
                               .Append(" AND ").Append(dialect.ParameterPrefix).Append(high.Name);
                        derived.Add(new DerivedParameter(low.Name, column.Value.ColumnName));
                        derived.Add(new DerivedParameter(high.Name, column.Value.ColumnName));
                        break;
                    }
                case DerivedPredicateOperator.Like:
                    {
                        if (p is null) { failureReason = MissingParamReason(pred); return null; }
                        whereSb.Append(quotedCol).Append(" LIKE ").Append(dialect.ParameterPrefix).Append(p.Value.Name);
                        derived.Add(new DerivedParameter(p.Value.Name, column.Value.ColumnName));
                        break;
                    }
                case DerivedPredicateOperator.NotLike:
                    {
                        if (p is null) { failureReason = MissingParamReason(pred); return null; }
                        whereSb.Append(quotedCol).Append(" NOT LIKE ").Append(dialect.ParameterPrefix).Append(p.Value.Name);
                        derived.Add(new DerivedParameter(p.Value.Name, column.Value.ColumnName));
                        break;
                    }
                case DerivedPredicateOperator.In:
                    {
                        if (p is null) { failureReason = MissingParamReason(pred); return null; }
                        whereSb.Append(quotedCol).Append(" IN (").Append(dialect.ParameterPrefix).Append(p.Value.Name).Append(')');
                        derived.Add(new DerivedParameter(p.Value.Name, column.Value.ColumnName));
                        break;
                    }
                case DerivedPredicateOperator.NotIn:
                    {
                        if (p is null) { failureReason = MissingParamReason(pred); return null; }
                        whereSb.Append(quotedCol).Append(" NOT IN (").Append(dialect.ParameterPrefix).Append(p.Value.Name).Append(')');
                        derived.Add(new DerivedParameter(p.Value.Name, column.Value.ColumnName));
                        break;
                    }
                case DerivedPredicateOperator.NotEqual:
                    {
                        if (p is null) { failureReason = MissingParamReason(pred); return null; }
                        AppendEquality(whereSb, quotedCol, dialect, p.Value, isNegated: true);
                        derived.Add(new DerivedParameter(p.Value.Name, column.Value.ColumnName));
                        break;
                    }
                case DerivedPredicateOperator.StartsWith:
                case DerivedPredicateOperator.EndsWith:
                case DerivedPredicateOperator.Contains:
                    {
                        if (p is null) { failureReason = MissingParamReason(pred); return null; }
                        var wrapKind = pred.Operator switch
                        {
                            DerivedPredicateOperator.StartsWith => DerivedWrapKind.StartsWith,
                            DerivedPredicateOperator.EndsWith => DerivedWrapKind.EndsWith,
                            _ => DerivedWrapKind.Contains,
                        };
                        var suffix = wrapKind switch
                        {
                            DerivedWrapKind.StartsWith => "StartsWith",
                            DerivedWrapKind.EndsWith => "EndsWith",
                            _ => "Contains",
                        };
                        // v3.4 hotfix-B: Oracle bind 名は letter 始まり必須 (ORA-00911)。
                        // 旧 "__<src><Suffix>" は underscore 始まりで Oracle 不可だったため、
                        // "wrap" + PascalCase(src) + Suffix へ変更 (letter 始まり + camelCase 慣習)。
                        // "wrap" prefix は Nullco 内部生成変数識別子として user parameter との衝突を回避する。
                        var localName = "wrap" + PascalizeFirstChar(p.Value.Name) + suffix;
                        whereSb.Append(quotedCol).Append(" LIKE ").Append(dialect.ParameterPrefix).Append(localName).Append(" ESCAPE '!'");
                        derived.Add(new DerivedParameter(localName, column.Value.ColumnName));
                        var wrap = new DerivedWrapParameter(localName, p.Value.Name, wrapKind);
                        if (!wraps.Contains(wrap)) wraps.Add(wrap);
                        break;
                    }
                case DerivedPredicateOperator.LessThan:
                case DerivedPredicateOperator.LessThanOrEqual:
                case DerivedPredicateOperator.GreaterThan:
                case DerivedPredicateOperator.GreaterThanOrEqual:
                    {
                        if (p is null) { failureReason = MissingParamReason(pred); return null; }
                        var comparison = pred.Operator switch
                        {
                            DerivedPredicateOperator.LessThan => " < ",
                            DerivedPredicateOperator.LessThanOrEqual => " <= ",
                            DerivedPredicateOperator.GreaterThan => " > ",
                            _ => " >= ",
                        };
                        whereSb.Append(quotedCol).Append(comparison).Append(dialect.ParameterPrefix).Append(p.Value.Name);
                        derived.Add(new DerivedParameter(p.Value.Name, column.Value.ColumnName));
                        break;
                    }
                case DerivedPredicateOperator.IsTrue:
                case DerivedPredicateOperator.IsFalse:
                    {
                        var isTrue = pred.Operator == DerivedPredicateOperator.IsTrue;
                        // boolean 型を持つのは PostgreSql だけで、 他は 1 / 0 で比較できる
                        var literal = dialect is PostgreSqlDialect ? (isTrue ? "TRUE" : "FALSE") : (isTrue ? "1" : "0");
                        whereSb.Append(quotedCol).Append(" = ").Append(literal);
                        break;
                    }
                case DerivedPredicateOperator.NotContains:
                case DerivedPredicateOperator.NotBetween:
                    failureReason = "predicate '" + pred.Operator + "' is supported only in aggregate repositories (ICrudRepository)";
                    return null;
                case DerivedPredicateOperator.Equal:
                default:
                    {
                        var paramName = ToCamel(pred.PropName);
                        if (p is null)
                        {
                            failureReason = "no method parameter matches predicate '" + pred.PropName + "' (expected parameter named '" + paramName + "')";
                            return null;
                        }
                        AppendEquality(whereSb, quotedCol, dialect, p.Value, isNegated: false);
                        derived.Add(new DerivedParameter(p.Value.Name, column.Value.ColumnName));
                        break;
                    }
            }
        }

        // v3.2 PR#11: Update は本 PR 範囲では単一 SET column + 単一 Equal predicate のみ。
        // multi-column SET / extended predicates (Between, Like 等) は将来 PR で対応。
        if (verb == Verb.Update)
        {
            if (predicates is null || predicates.Count != 1)
            {
                failureReason = "Update verb requires exactly one predicate property (multi-predicate not supported in this version)";
                return null;
            }
            if (predicates[0].Operator != DerivedPredicateOperator.Equal)
            {
                failureReason = "Update verb only supports Equal predicate (extended predicates like Between/Like are not supported in this version)";
                return null;
            }
        }

        var tableName = ResolveTableName(entity, entityClassName, namingKind);
        // v3.2 PR#12: table 名も dialect 経由で quote。 PostgreSql/Oracle で mixed-case
        // table 名 (例 "UserAccount") が正しく case-preserving に emit されるために必要。
        // v3.2 PR#13: Custom NamingConvention 有効時は sentinel を埋め、 emit 段で runtime convert に切替。
        var quotedTable = isCustomNaming && string.IsNullOrEmpty(entity.TableName)
            ? MakeTableSentinel(entityClassName)
            : dialect.QuoteIdentifier(tableName);
        var updateSetColumnQuoted = updateSetColumn is { } setCol
            ? ColumnSql(setCol, dialect, isCustomNaming)
            : string.Empty;
        var whereClause = hasAllOnly ? string.Empty : " WHERE " + whereSb.ToString();
        var baseSql = verb switch
        {
            Verb.Count => "SELECT COUNT(*) FROM " + quotedTable + whereClause,
            Verb.Delete => "DELETE FROM " + quotedTable + whereClause,
            Verb.Update => "UPDATE " + quotedTable + " SET " + updateSetColumnQuoted + " = "
                           + dialect.ParameterPrefix + updateSetParamName + whereClause,
            _ => "SELECT " + BuildSelectList(entity, dialect, isCustomNaming) + " FROM " + quotedTable + whereClause,
        };
        // Update verb の場合は SET parameter を derived に追加 (順序: predicate → SET の順で詰まる)
        if (verb == Verb.Update && updateSetColumn is not null && updateSetParamName is not null)
        {
            derived.Add(new DerivedParameter(updateSetParamName, updateSetColumn.Value.ColumnName));
        }
        if (orderByClause is not null)
        {
            baseSql = baseSql + " ORDER BY " + orderByClause;
        }
        if (limit is int n && verb == Verb.Find)
        {
            var count = n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            baseSql += dialect switch
            {
                // OFFSET / FETCH は SQL Server では ORDER BY が必須
                SqlServerDialect => (orderByClause is null ? " ORDER BY (SELECT NULL)" : string.Empty) + " OFFSET 0 ROWS FETCH NEXT " + count + " ROWS ONLY",
                OracleDialect => " FETCH FIRST " + count + " ROWS ONLY",
                _ => " LIMIT " + count,
            };
        }
        return new DerivedQueryResult(
            baseSql,
            new EquatableArray<DerivedParameter>(derived.ToArray()),
            wraps.Count == 0 ? EquatableArray<DerivedWrapParameter>.Empty : new EquatableArray<DerivedWrapParameter>(wraps.ToArray()));
    }

    /// <summary>
    /// Equal / Like / Not / In 等の単項述語向け: 名前ベースで method 引数を解決する (v1 既存挙動)。
    /// </summary>
    private static MethodParam? MatchParamByName(IReadOnlyList<MethodParam> parameters, string preferredName)
    {
        for (var i = 0; i < parameters.Count; i++)
        {
            if (string.Equals(parameters[i].Name, preferredName, StringComparison.OrdinalIgnoreCase))
            {
                return parameters[i];
            }
        }
        return null;
    }

    /// <summary>
    /// 述語ごとに method の引数を割り当てる。 先に名前で対応づけ、 名前では決まらないもの (範囲の 2 つの値、 同じプロパティに対する
    /// 複数の条件、 比較、 複数形の名前の collection) には、 残った引数を並び順に割り当てる。
    /// 割り当てられなければ空にする。
    /// </summary>
    private static MethodParam[][] AssignParameters(List<Predicate> predicates, IReadOnlyList<MethodParam> parameters, string? updateSetParameter)
    {
        var assigned = new MethodParam[predicates.Count][];
        var remaining = new List<MethodParam>();
        foreach (var parameter in parameters)
        {
            if (parameter.Name != updateSetParameter) remaining.Add(parameter);
        }

        for (var i = 0; i < predicates.Count; i++)
        {
            assigned[i] = [];
            if (ArgumentCount(predicates[i].Operator) != 1 || IsRepeated(predicates, i))
            {
                continue;
            }
            if (MatchParamByName(remaining, ToCamel(predicates[i].PropName)) is { } named)
            {
                assigned[i] = [named];
                remaining.Remove(named);
            }
        }

        for (var i = 0; i < predicates.Count; i++)
        {
            var count = ArgumentCount(predicates[i].Operator);
            if (count == 0 || assigned[i].Length > 0)
            {
                continue;
            }
            if (remaining.Count >= count && (count == 2 || IsRepeated(predicates, i) || CanMatchByPosition(predicates[i].Operator)))
            {
                assigned[i] = remaining.GetRange(0, count).ToArray();
                remaining.RemoveRange(0, count);
            }
            else if (count == 1 && MatchParamByName(parameters, ToCamel(predicates[i].PropName)) is { } shared)
            {
                // 1 つの引数を複数の条件で使う
                assigned[i] = [shared];
            }
        }
        return assigned;
    }

    /// <summary>同じプロパティに、 引数を取る条件がほかにもあるか。</summary>
    private static bool IsRepeated(List<Predicate> predicates, int index)
    {
        for (var i = 0; i < predicates.Count; i++)
        {
            if (i != index && ArgumentCount(predicates[i].Operator) > 0
                && string.Equals(predicates[i].PropName, predicates[index].PropName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool CanMatchByPosition(DerivedPredicateOperator op) => op is
        DerivedPredicateOperator.LessThan or DerivedPredicateOperator.LessThanOrEqual
        or DerivedPredicateOperator.GreaterThan or DerivedPredicateOperator.GreaterThanOrEqual
        or DerivedPredicateOperator.In or DerivedPredicateOperator.NotIn;

    /// <summary>null を渡せる引数は、 値が null なら <c>IS NULL</c> で比べる。 <c>= NULL</c> はどの行にも一致しない。</summary>
    private static void AppendEquality(StringBuilder sql, string column, IDialect dialect, MethodParam parameter, bool isNegated)
    {
        var comparison = column + (isNegated ? " != " : " = ") + dialect.ParameterPrefix + parameter.Name;
        sql.Append(parameter.IsNullable
            ? "{{if " + parameter.Name + " == null}}" + column + (isNegated ? " IS NOT NULL" : " IS NULL") + "{{else}}" + comparison + "{{/if}}"
            : comparison);
    }

    /// <summary>述語が消費するメソッド引数の数。</summary>
    internal static int ArgumentCount(DerivedPredicateOperator op) => op switch
    {
        DerivedPredicateOperator.IsNull or DerivedPredicateOperator.IsNotNull
            or DerivedPredicateOperator.IsTrue or DerivedPredicateOperator.IsFalse => 0,
        DerivedPredicateOperator.Between or DerivedPredicateOperator.NotBetween => 2,
        _ => 1,
    };

    private static string MissingParamReason(Predicate pred)
        => "no method parameter matches predicate '" + pred.PropName + "'";

    /// <summary>
    /// v3.2 PR#11: "EmailById" / "StatusByEmail" 等を分割する。
    /// 戻り値の Item1 は SET prop 名、 Item2 は "By" を除いた predicate 側。
    /// 解決ルール: rest 内で "By" の出現位置を順に試し、 直前の部分文字列が entity のいずれかの prop 名に
    /// 完全一致した最初の "By" を採用する。 これは "UpdateNotificationByName" のような "Not"/"By" を含む
    /// prop と "By" 連結の混在を安全に扱うため。
    /// </summary>
    private static (string?, string?) ExtractUpdateSetProp(string rest, EntityShapeModel entity)
    {
        var cursor = 0;
        while (cursor < rest.Length)
        {
            var idx = rest.IndexOf("By", cursor, StringComparison.Ordinal);
            if (idx <= 0) break;
            // "By" の次は大文字 (PredicateProp 開始) でなければならない
            if (idx + 2 >= rest.Length || !char.IsUpper(rest[idx + 2]))
            {
                cursor = idx + 2;
                continue;
            }
            var prefix = rest.Substring(0, idx);
            if (FindColumn(entity, prefix) is not null)
            {
                return (prefix, rest.Substring(idx + 2));
            }
            cursor = idx + 2;
        }
        return (null, null);
    }

    /// <summary>
    /// v3.2 PR#11: multi-key OrderBy。 入力は OrderBy を取り除いた suffix。
    /// 文法: Prop (Asc|Desc)? ( "ThenBy" Prop (Asc|Desc)? )*
    /// 例: "CreatedAtDescThenByName" → "created_at DESC, name ASC"
    /// 単一キーの場合は従来通り 1 要素を出す。 一つでもキー解決失敗があれば null。
    /// </summary>
    private static string? BuildOrderByClause(string suffix, EntityShapeModel entity, IDialect dialect, bool isCustomNaming)
    {
        if (suffix.Length == 0)
        {
            return null;
        }

        // "ThenBy" で分割して各 segment を 1 つの OrderBy key として処理する。
        // 入力に "ThenBy" prefix が含まれることがある (= 1 個目の key が空) のを避けるため、
        // 単純な IndexOf ループで slicing する。
        var segments = SplitByThenBy(suffix);
        if (segments.Count == 0)
        {
            return null;
        }

        var sb = new StringBuilder();
        for (var i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            if (seg.Length == 0)
            {
                return null;
            }
            var direction = "ASC";
            if (seg.EndsWith("Desc", StringComparison.Ordinal))
            {
                direction = "DESC";
                seg = seg.Substring(0, seg.Length - 4);
            }
            else if (seg.EndsWith("Asc", StringComparison.Ordinal))
            {
                seg = seg.Substring(0, seg.Length - 3);
            }
            if (seg.Length == 0)
            {
                return null;
            }
            var col = FindColumn(entity, seg);
            if (col is null)
            {
                return null;
            }
            if (i > 0) sb.Append(", ");
            // v3.2 PR#12: ORDER BY 句の column 名も dialect 経由で quote する。
            // ASC/DESC は SQL キーワードなので quote 対象外。
            sb.Append(ColumnSql(col.Value, dialect, isCustomNaming)).Append(' ').Append(direction);
        }
        return sb.ToString();
    }

    /// <summary>
    /// "CreatedAtDescThenByNameAsc" → ["CreatedAtDesc", "NameAsc"]。
    /// "ThenBy" は常に大文字 'T' 始まりで現れることを仮定する (PascalCase メソッド名)。
    /// </summary>
    private static List<string> SplitByThenBy(string suffix)
    {
        var list = new List<string>();
        var cursor = 0;
        while (cursor < suffix.Length)
        {
            var idx = suffix.IndexOf("ThenBy", cursor, StringComparison.Ordinal);
            if (idx < 0)
            {
                list.Add(suffix.Substring(cursor));
                break;
            }
            list.Add(suffix.Substring(cursor, idx - cursor));
            cursor = idx + "ThenBy".Length;
            if (cursor >= suffix.Length)
            {
                // 末尾が "ThenBy" で終わる → 不正
                list.Add(string.Empty);
                break;
            }
        }
        return list;
    }

    private static bool TryConsumeVerb(string methodName, out Verb verb, out string rest, out int? limit)
    {
        limit = null;
        if (methodName.StartsWith("Find", StringComparison.Ordinal))
        {
            verb = Verb.Find;
            rest = methodName.Substring(4);
            return true;
        }
        // Get は Find と同じ SQL を出す (戻り値が nullable なら null OK、 そうでなければ emitter 側で NULL → 例外)
        if (methodName.StartsWith("Get", StringComparison.Ordinal))
        {
            verb = Verb.Find;
            rest = methodName.Substring(3);
            return true;
        }
        if (methodName.StartsWith("Count", StringComparison.Ordinal))
        {
            verb = Verb.Count;
            rest = methodName.Substring(5);
            return true;
        }
        if (methodName.StartsWith("Delete", StringComparison.Ordinal))
        {
            verb = Verb.Delete;
            rest = methodName.Substring(6);
            return true;
        }
        // v3.2 PR#11: Update<SetProp>By<PredicateProp> (caller 側で SET prop を抜き出す)。
        if (methodName.StartsWith("Update", StringComparison.Ordinal))
        {
            verb = Verb.Update;
            rest = methodName.Substring(6);
            return true;
        }
        // Top<N> / First は Find の代替動詞 (LIMIT を伴う)
        if (methodName.StartsWith("Top", StringComparison.Ordinal))
        {
            var i = 3;
            var start = i;
            while (i < methodName.Length && char.IsDigit(methodName[i])) i++;
            if (i > start
                && int.TryParse(
                    methodName.Substring(start, i - start),
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var n))
            {
                limit = n;
                verb = Verb.Find;
                rest = methodName.Substring(i);
                return true;
            }
        }
        if (methodName.StartsWith("First", StringComparison.Ordinal))
        {
            limit = 1;
            verb = Verb.Find;
            rest = methodName.Substring(5);
            return true;
        }
        verb = Verb.Find;
        rest = string.Empty;
        return false;
    }

    /// <summary>
    /// "Status", "StatusAndCategory", "AgeBetweenAndStatus", "EmailLikeOrPhoneStartsWith" 等を
    /// And/Or 連結子と述語キーワード (Between / Like / In / IsNull / IsNotNull / Not / NotLike / NotIn /
    /// StartsWith / EndsWith / Contains) で切り出し Predicate 列にする。
    /// プロパティ名と述語キーワードの分離は <see cref="PredicateKeywordTrie.WithExtendedPredicates"/> を用いる。
    /// プロパティ名解決は entity の columns 名集合と照合し、 longest-match 述語キーワードが
    /// プロパティ名の一部 (例: "Notification" の "Not") を誤って切り出さないようにする。
    /// </summary>
    internal static List<Predicate>? SplitPredicates(string rest, EntityShapeModel entity)
    {
        var trie = PredicateKeywordTrie.WithExtendedPredicates;
        var list = new List<Predicate>();
        var connector = Conn.And; // 先頭の連結子は使われない
        var i = 0;

        while (i < rest.Length)
        {
            // 1. プロパティ名を取り出す: entity columns に longest match するものを探す。
            //    マッチが取れなければ、 connector / operator キーワード境界まで貪欲に取り、
            //    後で FindColumn で再判定する (= 既存挙動と互換)。
            var propEnd = FindPropertyBoundary(rest, i, entity, trie);
            if (propEnd <= i)
            {
                return null;
            }
            var propName = rest.Substring(i, propEnd - i);
            i = propEnd;

            // 2. 述語キーワード (operator) を試行解釈
            var op = DerivedPredicateOperator.Equal;
            if (i < rest.Length && trie.TryMatchLongest(rest, i, out var opKw, out var opAdv) && opKw is not null)
            {
                var maybeOp = MapPredicateKeyword(opKw);
                if (maybeOp is not null)
                {
                    // 区切り条件: 取った operator の直後が「文字列末尾」または「大文字始まり」(= 次プロパティ or 連結子)
                    if (i + opAdv == rest.Length || char.IsUpper(rest[i + opAdv]))
                    {
                        op = maybeOp.Value;
                        i += opAdv;
                    }
                }
            }

            // v4: 述語の後ろの IgnoreCase / IgnoringCase
            var ignoreCase = false;
            if (i < rest.Length && trie.TryMatchLongest(rest, i, out var caseKw, out var caseAdv)
                && caseKw is "IgnoreCase" or "IgnoringCase"
                && (i + caseAdv == rest.Length || char.IsUpper(rest[i + caseAdv])))
            {
                ignoreCase = true;
                i += caseAdv;
            }

            list.Add(new Predicate(propName, connector, op, ignoreCase));

            // 3. 連結子 (And/Or) を試行
            if (i >= rest.Length) break;
            if (trie.TryMatchLongest(rest, i, out var connKw, out var connAdv)
                && (connKw == "And" || connKw == "Or")
                && i + connAdv < rest.Length
                && char.IsUpper(rest[i + connAdv]))
            {
                connector = connKw == "Or" ? Conn.Or : Conn.And;
                i += connAdv;
            }
            else
            {
                // 連結子が無いのに rest が残っているのは構文エラー
                return null;
            }
        }

        return list;
    }

    /// <summary>
    /// position i から、 entity のプロパティ名として longest-match できる終端を返す。
    /// マッチが無ければ、 連結子/operator のキーワードが現れる直前 (もしくは末尾) までを greedy に取る。
    /// </summary>
    private static int FindPropertyBoundary(string rest, int from, EntityShapeModel entity, PredicateKeywordTrie trie)
    {
        // entity プロパティの longest-match を取る
        var bestEnd = -1;
        for (var j = 0; j < entity.Columns.Length; j++)
        {
            var member = entity.Columns[j].MemberName;
            if (member.Length == 0) continue;
            if (from + member.Length > rest.Length) continue;
            if (string.CompareOrdinal(rest, from, member, 0, member.Length) != 0) continue;
            // 末端は次が文字列末尾 or 大文字 (= キーワード or 次プロパティ) であること
            if (from + member.Length == rest.Length || char.IsUpper(rest[from + member.Length]))
            {
                if (member.Length > (bestEnd - from)) bestEnd = from + member.Length;
            }
        }
        if (bestEnd > 0) return bestEnd;

        // fallback: 大文字開始の塊を 1 つ取り、 keyword 境界に当たるまで進める
        if (from >= rest.Length) return from;
        var k = from;
        if (!char.IsUpper(rest[k])) return from; // identifier 違反
        k++;
        while (k < rest.Length)
        {
            // ここで keyword 候補に当たるなら止める
            if (char.IsUpper(rest[k])
                && trie.TryMatchLongest(rest, k, out var kw, out var adv)
                && kw is not null
                && (k + adv == rest.Length || char.IsUpper(rest[k + adv])))
            {
                // operator / connector の境界候補。 ただし MapPredicateKeyword + And/Or 両方を考慮
                if (IsRecognizedKeyword(kw)) break;
            }
            k++;
        }
        return k;
    }

    private static bool IsRecognizedKeyword(string kw)
        => kw is "And" or "Or" or "Between" or "Like" or "In" or "IsNull" or "IsNotNull"
                or "Not" or "NotLike" or "NotIn" or "StartsWith" or "EndsWith" or "Contains"
            || MapPredicateKeyword(kw) is not null
            || kw is "IgnoreCase" or "IgnoringCase";

    private static DerivedPredicateOperator? MapPredicateKeyword(string kw)
        => kw switch
        {
            "Between" => DerivedPredicateOperator.Between,
            "Like" => DerivedPredicateOperator.Like,
            "In" => DerivedPredicateOperator.In,
            "IsNull" => DerivedPredicateOperator.IsNull,
            "IsNotNull" => DerivedPredicateOperator.IsNotNull,
            "Not" => DerivedPredicateOperator.NotEqual,
            "NotLike" => DerivedPredicateOperator.NotLike,
            "NotIn" => DerivedPredicateOperator.NotIn,
            "StartsWith" => DerivedPredicateOperator.StartsWith,
            "EndsWith" => DerivedPredicateOperator.EndsWith,
            "Contains" => DerivedPredicateOperator.Contains,
            "LessThan" or "Before" => DerivedPredicateOperator.LessThan,
            "LessThanEqual" or "LessThanOrEqual" => DerivedPredicateOperator.LessThanOrEqual,
            "GreaterThan" or "After" => DerivedPredicateOperator.GreaterThan,
            "GreaterThanEqual" or "GreaterThanOrEqual" => DerivedPredicateOperator.GreaterThanOrEqual,
            "Is" or "Equals" => DerivedPredicateOperator.Equal,
            "IsNot" => DerivedPredicateOperator.NotEqual,
            "Null" => DerivedPredicateOperator.IsNull,
            "NotNull" => DerivedPredicateOperator.IsNotNull,
            "True" or "IsTrue" => DerivedPredicateOperator.IsTrue,
            "False" or "IsFalse" => DerivedPredicateOperator.IsFalse,
            "StartingWith" => DerivedPredicateOperator.StartsWith,
            "EndingWith" => DerivedPredicateOperator.EndsWith,
            "Containing" => DerivedPredicateOperator.Contains,
            "NotContains" or "NotContaining" => DerivedPredicateOperator.NotContains,
            "NotBetween" => DerivedPredicateOperator.NotBetween,
            _ => null,
        };

    private static EntityColumnBinding? FindColumn(EntityShapeModel entity, string propName)
    {
        for (var i = 0; i < entity.Columns.Length; i++)
        {
            if (string.Equals(entity.Columns[i].MemberName, propName, StringComparison.OrdinalIgnoreCase))
            {
                return entity.Columns[i];
            }
        }
        return null;
    }

    private static string ToCamel(string value)
    {
        if (string.IsNullOrEmpty(value) || !char.IsUpper(value[0]))
        {
            return value;
        }
        return char.ToLowerInvariant(value[0]) + value.Substring(1);
    }

    /// <summary>
    /// v3.4 hotfix-B: src パラメータ名の先頭 1 文字のみ大文字化する PascalCase 変換。
    /// 先頭が既に大文字 / 空文字 / 非英字の場合はそのまま返す。
    /// 例: "name" → "Name", "createdBy" → "CreatedBy", "t" → "T", "ID" → "ID"。
    /// wrap local 変数名 "wrap<PascalSrc><Suffix>" の生成にのみ使う。
    /// </summary>
    private static string PascalizeFirstChar(string value)
    {
        if (string.IsNullOrEmpty(value) || !char.IsLower(value[0]))
        {
            return value;
        }
        return char.ToUpperInvariant(value[0]) + value.Substring(1);
    }

    private static string ResolveTableName(EntityShapeModel entity, string entityClassName, NamingConventionKind namingKind)
    {
        if (!string.IsNullOrEmpty(entity.TableName))
        {
            return entity.TableName!;
        }
        return NamingConvention.Convert(namingKind, entityClassName);
    }

    /// <summary>SQL に書く列名。 独自の命名規則で変換する名前は、 emit 段で変換する目印にする。 [NullcoColumn] の名前は変換しない。</summary>
    private static string ColumnSql(EntityColumnBinding column, IDialect dialect, bool isCustomNaming)
        => isCustomNaming && column.ExplicitColumnName is null
            ? MakeColumnSentinel(column.MemberName)
            : dialect.QuoteIdentifier(column.ColumnName);

    private static string BuildSelectList(EntityShapeModel entity, IDialect dialect, bool isCustomNaming = false)
    {
        // v3.2 PR#12: SELECT list の各 column 名を dialect 経由で quote する。
        // ", " 区切りで join し、 PostgreSql/Oracle なら "id", "name"、 SqlServer/Sqlite なら
        // [id], [name]、 DefaultDialect なら素 (id, name) を返す。
        // v3.2 PR#13: Custom NamingConvention 有効時は sentinel を埋め、 emit 段で runtime convert に切替。
        var sb = new StringBuilder();
        for (var i = 0; i < entity.Columns.Length; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(ColumnSql(entity.Columns[i], dialect, isCustomNaming));
        }
        return sb.ToString();
    }
}
