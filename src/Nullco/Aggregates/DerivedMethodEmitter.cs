using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Nullco.Emit;
using Nullco.Models;
using Nullco.Parsing;

namespace Nullco.Aggregates;

/// <summary>
/// メソッド名から組み立てた query method の実装を出力する。 SQL はメソッドの中に完成した形で書き、
/// 引数で決まる並び順と件数制限 (Sort / PageRequest / Limit) だけを実行時に足す。
/// </summary>
internal sealed class DerivedMethodEmitter(IndentedWriter writer, SqlNames names, SqlTable root, NullcoBuildOptions options)
{
    private const string Ns = "global::Nullco.Abstractions.";

    /// <param name="method">出力するメソッド。</param>
    /// <param name="projection">DTO に読む場合の、 mapping を指す式。</param>
    public void Emit(DerivedMethodModel method, string? projection)
    {
        writer.WriteLine(method.Signature);
        using (writer.BeginBlock())
        {
            if (method.Failure is { } failure)
            {
                writer.WriteLine("throw new global::System.NotSupportedException(" + AggregateSymbols.Literal(failure) + ");");
                return;
            }
            new Body(writer, names, root, options, method, projection).Emit();
        }
    }

    private sealed class Body(IndentedWriter writer, SqlNames names, SqlTable root, NullcoBuildOptions options, DerivedMethodModel method, string? projection)
    {
        private readonly LocalNames _locals = new(new HashSet<string>(method.ParameterNames, StringComparer.Ordinal));
        private readonly ParameterNames _parameters = new(names.Dialect);
        private readonly List<string> _binds = new();

        private bool IsDynamic => (method.SortParameter ?? method.PageParameter ?? method.LimitParameter) is not null;

        public void Emit()
        {
            var where = EmitConditions();
            if (method.Verb == DerivedVerb.Delete && (root.Children.Length > 0 || method.Limit is not null))
            {
                writer.WriteLine("// 選んだ集約を 1 件ずつ、 " + SqlNames.SqlClass + " の Delete で削除する");
            }
            var statement = method.Verb switch
            {
                DerivedVerb.Count => Statement(root.Count + where),
                DerivedVerb.Exists => Statement(Paged(root.Exists + where, 1)),
                DerivedVerb.Delete when root.Children.Length == 0 && method.Limit is null => Statement(root.DeleteAll + where),
                DerivedVerb.Delete => Statement(SelectRows(root.SelectIds, where, method.Limit), ["SelectsIds = true"]),
                _ => FindStatement(where),
            };
            EmitQuery(statement);
            EmitReturn();
        }

        // ---------- 条件 ----------

        /// <summary>条件ごとに必要な local 変数を出力し、 WHERE 句を返す。</summary>
        private string EmitConditions()
        {
            if (method.Predicates.Length == 0)
            {
                return string.Empty;
            }
            // AND は OR より強く結合する
            var groups = new List<List<string>>();
            foreach (var predicate in method.Predicates)
            {
                if (groups.Count == 0 || predicate.StartsGroup) groups.Add(new List<string>());
                groups[groups.Count - 1].Add(Condition(predicate));
            }
            return "\nWHERE " + (groups.Count == 1
                ? string.Join("\n  AND ", groups[0])
                : string.Join("\n  OR ", groups.Select(static g => g.Count == 1 ? g[0] : "(" + string.Join(" AND ", g) + ")")));
        }

        private string Condition(DerivedPredicate predicate)
        {
            var column = root.Find(predicate.Path);
            var left = Upper(predicate, column.Quoted);
            var path = AggregateSymbols.Literal(predicate.Path);
            var values = new List<string>();
            foreach (var argument in predicate.Arguments)
            {
                values.Add(_parameters.Add(argument.Name));
            }
            string Name(int index) => AggregateSymbols.Literal(values[index]) + ", ";
            string Argument(int index) => AggregateSymbols.Identifier(predicate.Arguments[index].Name);

            switch (predicate.Operator)
            {
                case DerivedPredicateOperator.IsNull:
                    return column.Quoted + " IS NULL";
                case DerivedPredicateOperator.IsNotNull:
                    return column.Quoted + " IS NOT NULL";
                case DerivedPredicateOperator.IsTrue or DerivedPredicateOperator.IsFalse:
                    // 真偽値の書き方は DB と TypeHandler で異なるため、 値として渡す
                    var flag = _parameters.Add(ParameterNames.FromPath(predicate.Path));
                    _binds.Add("Bind(" + AggregateSymbols.Literal(flag) + ", " + path + ", " + (predicate.Operator == DerivedPredicateOperator.IsTrue ? "true" : "false") + ")");
                    return column.Quoted + " = " + flag;
                case DerivedPredicateOperator.In or DerivedPredicateOperator.NotIn:
                    return ListCondition(predicate, left, values[0], path);
                case DerivedPredicateOperator.Between or DerivedPredicateOperator.NotBetween:
                    _binds.Add("Bind(" + Name(0) + path + ", " + Argument(0) + ")");
                    _binds.Add("Bind(" + Name(1) + path + ", " + Argument(1) + ")");
                    return left + (predicate.Operator == DerivedPredicateOperator.Between ? " BETWEEN " : " NOT BETWEEN ")
                        + Upper(predicate, values[0]) + " AND " + Upper(predicate, values[1]);
                case DerivedPredicateOperator.Like or DerivedPredicateOperator.NotLike:
                    _binds.Add("BindText(" + Name(0) + Argument(0) + ")");
                    return left + (predicate.Operator == DerivedPredicateOperator.Like ? " LIKE " : " NOT LIKE ") + Upper(predicate, values[0]);
                case DerivedPredicateOperator.StartsWith or DerivedPredicateOperator.EndsWith
                    or DerivedPredicateOperator.Contains or DerivedPredicateOperator.NotContains:
                    var bind = predicate.Operator == DerivedPredicateOperator.NotContains ? DerivedPredicateOperator.Contains : predicate.Operator;
                    _binds.Add("Bind" + bind + "(" + Name(0) + Argument(0) + ")");
                    return left + (predicate.Operator == DerivedPredicateOperator.NotContains ? " NOT LIKE " : " LIKE ") + Upper(predicate, values[0]) + " ESCAPE '!'";
            }

            var comparison = left + predicate.Operator switch
            {
                DerivedPredicateOperator.Equal => " = ",
                DerivedPredicateOperator.NotEqual => " <> ",
                DerivedPredicateOperator.LessThan => " < ",
                DerivedPredicateOperator.LessThanOrEqual => " <= ",
                DerivedPredicateOperator.GreaterThan => " > ",
                DerivedPredicateOperator.GreaterThanOrEqual => " >= ",
                _ => throw new ArgumentOutOfRangeException(nameof(predicate)),
            } + Upper(predicate, values[0]);
            var isEquality = predicate.Operator is DerivedPredicateOperator.Equal or DerivedPredicateOperator.NotEqual;
            if (!isEquality || !predicate.Arguments[0].IsNullable)
            {
                _binds.Add("Bind(" + Name(0) + path + ", " + Argument(0) + ")");
                return comparison;
            }
            _binds.Add("BindUnlessNull(" + Name(0) + path + ", " + Argument(0) + ")");
            var local = _locals[predicate.Arguments[0].Name + "Condition"];
            writer.WriteLine("var " + local + " = " + Argument(0) + " is null");
            using (writer.BeginScope())
            {
                writer.Write("? ");
                InlineLiteral(column.Quoted + (predicate.Operator == DerivedPredicateOperator.Equal ? " IS NULL" : " IS NOT NULL"));
                writer.WriteLine();
                writer.Write(": ");
                InlineLiteral(comparison);
                writer.WriteLine(";");
            }
            return names.Embed(local);
        }

        private string ListCondition(DerivedPredicate predicate, string left, string parameter, string path)
        {
            var argument = predicate.Arguments[0];
            var list = _locals[argument.Name + "List"];
            var items = _locals[argument.Name + "Names"];
            writer.WriteLine("var " + list + " = new global::System.Collections.Generic.List<" + argument.ElementTypeName + ">(" + AggregateSymbols.Identifier(argument.Name) + "!);");
            writer.WriteLine("var " + items + " = " + Ns + "SqlStatement.ListOf(" + AggregateSymbols.Literal(parameter) + ", " + list + ".Count"
                + (predicate.IgnoreCase ? ", ignoreCase: true" : string.Empty) + ");");
            _binds.Add("BindList(" + AggregateSymbols.Literal(parameter) + ", " + path + ", " + list + ")");
            if (predicate.Operator == DerivedPredicateOperator.In)
            {
                return left + " IN (" + names.Embed(items) + ")";
            }
            // 空の NOT IN は全ての行に一致する
            var local = _locals[argument.Name + "Condition"];
            writer.Write("var " + local + " = " + list + ".Count == 0 ? \"1 = 1\" : ");
            InlineLiteral(left + " NOT IN (" + names.Embed(items) + ")");
            writer.WriteLine(";");
            return names.Embed(local);
        }

        private static string Upper(DerivedPredicate predicate, string expression)
            => predicate.IgnoreCase ? "UPPER(" + expression + ")" : expression;

        // ---------- SELECT ----------

        private string FindStatement(string where)
        {
            var columns = method.Projection?.Paths.Select(p => root.Find(p).Quoted).ToList();
            var select = columns is null ? root.Select : root.SelectOf(columns);
            var members = new List<string>();
            var count = root.Count + where;
            string sql;
            if (method.IsDistinct)
            {
                // SELECT DISTINCT は ORDER BY に書ける式を制限するため、 並び順が実行時に決まるか、 件数だけを絞る場合は外側に書く
                var distinct = "SELECT DISTINCT" + select.Substring("SELECT".Length) + where;
                var rows = "(" + SqlTable.Indent("\n" + distinct) + "\n) nullco_distinct";
                count = "SELECT COUNT(*)\nFROM " + rows;
                var limit = StaticLimit;
                sql = IsDynamic ? OuterSelect(columns!, rows)
                    : limit is null || method.Orders.Length > 0 ? Paged(distinct + OrderBy, limit)
                    : Paged(OuterSelect(columns!, rows), limit);
            }
            else if (!IsDynamic)
            {
                sql = SelectRows(select, where, StaticLimit);
            }
            else if (method.Lock != LockMode.None && !names.Dialect.SupportsLockWithPaging && (method.PageParameter ?? method.LimitParameter) is not null)
            {
                sql = select;
                members.Add("RowSelect = " + Local("rowSql", "SELECT ROWID\nFROM " + root.Quoted + where));
            }
            else
            {
                sql = select + names.Dialect.LockTableHint(method.Lock) + where;
            }
            if (IsDynamic) members.Add("AcceptsPaging = true");
            if (method.Shape == ResultShape.Page) members.Add("CountSql = " + Local("countSql", count));
            return Statement(sql, members);
        }

        private static string OuterSelect(List<string> columns, string rows) => "SELECT " + string.Join(", ", columns) + "\nFROM " + rows;

        /// <summary>1 件を返すメソッドは、 複数件の一致を検出するために 2 件まで読む。</summary>
        private int? StaticLimit => method.Shape is ResultShape.Single or ResultShape.RequiredSingle
            ? Math.Min(method.Limit ?? 2, 2)
            : method.Limit;

        private string OrderBy => method.Orders.Length == 0 ? string.Empty
            : "\nORDER BY " + string.Join(", ", method.Orders.Select(o => root.Find(o.Path).Quoted + (o.IsDescending ? " DESC" : string.Empty)));

        private string SelectRows(string select, string where, int? limit)
        {
            var dialect = names.Dialect;
            var suffix = dialect.LockSuffix(method.Lock).Trim();
            if (suffix.Length > 0) suffix = "\n" + suffix;
            if (method.Lock != LockMode.None && limit is not null && !dialect.SupportsLockWithPaging)
            {
                // 件数制限と行 lock を同じ SELECT に書けないため、 対象の行を subquery で選ぶ
                var rows = Paged("SELECT ROWID\nFROM " + root.Quoted + where + OrderBy, limit);
                return select + "\nWHERE ROWID IN (" + SqlTable.Indent("\n" + rows) + "\n)" + OrderBy + suffix;
            }
            return Paged(select + dialect.LockTableHint(method.Lock) + where + OrderBy, limit) + suffix;
        }

        private string Paged(string sql, int? limit)
        {
            var paging = new StringBuilder();
            names.Dialect.AppendPaging(paging, limit, 0, isSorted: method.Orders.Length > 0);
            return paging.Length == 0 ? sql : sql + "\n" + SqlClauseFormatter.BreakClauses(paging.ToString().Trim());
        }

        // ---------- 出力 ----------

        private void Literal(string sql) => SqlLiteralWriter.Write(writer, names.ToParts(sql), options.UseRawStrings);

        private void InlineLiteral(string sql) => SqlLiteralWriter.WriteInline(writer, names.ToParts(sql));

        /// <summary>SQL を local 変数として出力し、 その名前を返す。</summary>
        private string Local(string name, string sql)
        {
            var local = _locals[name];
            writer.Write((names.IsConstant(sql) ? "const string " : "var ") + local + " = ");
            Literal(sql);
            writer.WriteLine(";");
            return local;
        }

        private string Statement(string sql, IReadOnlyList<string>? members = null)
        {
            var created = "new " + Ns + "SqlStatement(" + Local("sql", sql) + ")";
            return members is { Count: > 0 } ? created + " { " + string.Join(", ", members) + " }" : created;
        }

        private void EmitQuery(string statement)
        {
            writer.WriteLine("var " + _locals["query"] + " = new " + Ns + "AggregateQuery");
            writer.WriteLine("{");
            using (writer.BeginScope())
            {
                writer.Write("Statement = " + statement);
                using (writer.BeginScope())
                {
                    foreach (var bind in _binds)
                    {
                        writer.WriteLine();
                        writer.Write("." + bind);
                    }
                }
                writer.WriteLine(",");
                if (IsDynamic)
                {
                    EmitPaging();
                }
            }
            writer.WriteLine("};");
        }

        private void EmitPaging()
        {
            // Page と Slice では、 AggregateOperations が PageRequest を反映する
            var page = method.Shape is ResultShape.Page or ResultShape.Slice ? null : method.PageParameter;
            var sorts = new List<string>();
            if (method.Orders.Length > 0)
            {
                sorts.Add(Ns + "Sort.By(" + string.Join(", ", method.Orders.Select(static o => "new " + Ns + "SortOrder(" + AggregateSymbols.Literal(o.Path)
                    + (o.IsDescending ? ", " + Ns + "SortDirection.Descending)" : ")"))) + ")");
            }
            if (method.SortParameter is { } sort) sorts.Add(sort);
            if (page is not null) sorts.Add(page + ".Sort");
            if (sorts.Count > 0)
            {
                writer.WriteLine("Sort = " + sorts[0] + string.Concat(sorts.Skip(1).Select(static s => ".And(" + s + ")")) + ",");
            }
            if (page is not null) writer.WriteLine("Offset = " + page + ".Offset,");
            var limit = page is not null ? page + ".PageSize"
                : method.LimitParameter is { } parameter ? parameter + ".Max"
                : method.Limit?.ToString(CultureInfo.InvariantCulture);
            if (limit is not null) writer.WriteLine("Limit = " + limit + ",");
            if (method.IsDistinct) writer.WriteLine("Distinct = true,");
            if (method.Lock != LockMode.None) writer.WriteLine("Lock = " + Ns + "LockMode." + method.Lock + ",");
        }

        private void EmitReturn()
        {
            var target = projection is null ? "Aggregates" : "Aggregates.Project(" + projection + ")";
            var query = _locals["query"];
            if (method.Shape == ResultShape.Stream)
            {
                writer.WriteLine("return " + target + ".StreamAsync(" + query + CancellationToken + ");");
                return;
            }
            var operation = method.Verb != DerivedVerb.Find ? method.Verb.ToString() : method.Shape switch
            {
                ResultShape.Page => "FindPage",
                ResultShape.Slice => "FindSlice",
                ResultShape.List or ResultShape.Array => "FindList",
                _ => method.Limit == 1 ? "FindFirst" : "FindOne",
            };
            var arguments = query + (method.Shape is ResultShape.Page or ResultShape.Slice ? ", " + method.PageParameter : string.Empty);
            var call = method.IsAsync
                ? "await " + target + "." + operation + "Async(" + arguments + CancellationToken + ").ConfigureAwait(false)"
                : target + "." + operation + "(" + arguments + ")";
            writer.WriteLine(method.Shape switch
            {
                ResultShape.Void => call + ";",
                ResultShape.Array => "return (" + call + ").ToArray();",
                ResultShape.Bool when method.Verb == DerivedVerb.Delete => "return " + call + " > 0;",
                ResultShape.Int => "return checked((int)" + (method.IsAsync ? "(" + call + ")" : call) + ");",
                ResultShape.RequiredSingle => "return " + call + " ?? throw new " + Ns + "IncorrectResultSizeException("
                    + AggregateSymbols.Literal("'" + method.Name + "' expected one result but found none. Return a nullable type to allow no result.") + ");",
                _ => "return " + call + ";",
            });
        }

        private string CancellationToken => method.CancellationToken is null ? string.Empty : ", " + method.CancellationToken;
    }
}
