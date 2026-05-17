using Nullco.Dialects;
using Nullco.Models;
using Nullco.Parsing;
using System.Globalization;
using System.Text;

namespace Nullco.Emit;

internal static class MethodEmitter
{
    public static void Emit(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connectionMemberName)
        => Emit(writer, method, dialect, connectionMemberName, NullcoBuildOptions.Empty);

    public static void Emit(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connectionMemberName, NullcoBuildOptions options)
    {
        // Derivation 失敗 stub: NULL013 を別経路で出しつつ、 partial の実装を埋めて CS8795 を抑止する
        if (method.DerivationFailureReason is not null)
        {
            EmitDerivationStub(writer, method);
            return;
        }

        // options.ConfigureAwait == true → user は context を保持したい → .ConfigureAwait(false) を付与しない
        // options.ConfigureAwait == false (default) → ライブラリ層なので .ConfigureAwait(false) を全 await に付与
        var suffix = options.ConfigureAwait ? string.Empty : ".ConfigureAwait(false)";
        switch (method.ReturnShape.Kind)
        {
            case ReturnShapeKind.SingleEntity when method.Entity is not null:
                EmitSingleEntity(writer, method, dialect, connectionMemberName, suffix, options);
                return;
            case ReturnShapeKind.Collection when method.Entity is not null:
                EmitCollection(writer, method, dialect, connectionMemberName, suffix, options);
                return;
            case ReturnShapeKind.AsyncEnumerable when method.Entity is not null:
                EmitAsyncEnumerable(writer, method, dialect, connectionMemberName, suffix, options);
                return;
            case ReturnShapeKind.PageOfEntity when method.Entity is not null:
                EmitPage(writer, method, dialect, connectionMemberName, suffix, options);
                return;
            case ReturnShapeKind.Scalar:
                if (IsRowCountScalar(method))
                {
                    EmitNonQuery(writer, method, dialect, connectionMemberName, hasReturn: true, suffix, options);
                }
                else
                {
                    EmitScalar(writer, method, dialect, connectionMemberName, suffix, options);
                }
                return;
            case ReturnShapeKind.Void:
            case ReturnShapeKind.Task:
                EmitNonQuery(writer, method, dialect, connectionMemberName, hasReturn: false, suffix, options);
                return;
            default:
                return;
        }
    }

    private static void EmitDerivationStub(IndentedWriter writer, QueryMethodModel method)
    {
        EmitSignature(writer, method);
        using (writer.BeginBlock())
        {
            var reason = method.DerivationFailureReason ?? string.Empty;
            var message = "Query Derivation failed for '" + method.MethodName + "': " + reason;
            writer.Write("throw new global::System.NotSupportedException(")
                  .Write(EscapeStringLiteral(message))
                  .WriteLine(");");
            if (method.ReturnShape.Kind == ReturnShapeKind.AsyncEnumerable)
            {
                // unreachable だが、 async iterator は yield を含まないと CS1622 等を招くため明示
                writer.WriteLine("yield break;");
            }
        }
    }

    private static bool IsRowCountScalar(QueryMethodModel method)
    {
        if (method.ReturnShape.Kind != ReturnShapeKind.Scalar)
        {
            return false;
        }
        if (method.ReturnShape.IsNullable)
        {
            return false;
        }
        // 整数系のみ rowcount 候補とする
        var et = method.ReturnShape.ElementType;
        if (et is not ("int" or "long"))
        {
            return false;
        }
        return !SqlTokenizer.StartsWithSelect(method.Sql);
    }

    // v3.2 PR#10: StartsWith/EndsWith/Contains 述語の wrap 変数を method body 冒頭で emit する。
    // 例: var __nameStartsWith = (name ?? "") + "%";
    // SQL リテラル連結 (||/+) を避けるため、 全 dialect で同一動作する C# 側 wrap 戦略を採用。
    private static void EmitDerivedWrapPreamble(IndentedWriter writer, QueryMethodModel method)
    {
        var wraps = method.DerivedWrapParameters;
        for (var i = 0; i < wraps.Length; i++)
        {
            var w = wraps[i];
            var expr = w.Kind switch
            {
                Nullco.Parsing.DerivedWrapKind.StartsWith => "(" + w.SourceParamName + " ?? \"\") + \"%\"",
                Nullco.Parsing.DerivedWrapKind.EndsWith => "\"%\" + (" + w.SourceParamName + " ?? \"\")",
                Nullco.Parsing.DerivedWrapKind.Contains => "\"%\" + (" + w.SourceParamName + " ?? \"\") + \"%\"",
                _ => w.SourceParamName,
            };
            writer.Write("var ").Write(w.LocalVarName).Write(" = ").Write(expr).WriteLine(";");
        }
    }

    // ---------- Scalar (ExecuteScalar) ----------
    private static void EmitScalar(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, string awaitSuffix, NullcoBuildOptions options)
    {
        var isAsync = method.ReturnShape.IsAsync;
        var ctVar = method.CancellationTokenParamName ?? "default(global::System.Threading.CancellationToken)";
        var elementType = FormatScalarReturnType(method.ReturnShape.ElementType);
        var isNullable = method.ReturnShape.IsNullable;

        EmitSignature(writer, method);
        using (writer.BeginBlock())
        {
            EmitDerivedWrapPreamble(writer, method);
            EmitCommandSetup(writer, method, dialect, connection, isAsync, options);
            EmitOpenConnection(writer, connection, isAsync, ctVar, awaitSuffix);

            if (isAsync)
            {
                writer.Write("var __result = await cmd.ExecuteScalarAsync(").Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");
            }
            else
            {
                writer.WriteLine("var __result = cmd.ExecuteScalar();");
            }

            if (isNullable)
            {
                writer.Write("if (__result is null or global::System.DBNull) return ").Write(DefaultLiteralForNullable(elementType)).WriteLine(";");
                writer.Write("return ").Write(BuildScalarConversion(elementType, "__result")).WriteLine(";");
            }
            else
            {
                writer.WriteLine("if (__result is null or global::System.DBNull) throw new global::System.InvalidOperationException(\"Sequence contains no elements.\");");
                writer.Write("return ").Write(BuildScalarConversion(elementType, "__result")).WriteLine(";");
            }
        }
    }

    private static string BuildScalarConversion(string elementType, string source)
    {
        // 数値系は ADO.NET ドライバによって型が揺れる (SQLite COUNT(*) は Int64 など)。
        // 数値系・bool・decimal は Convert.ChangeType で揃える。それ以外は素直にキャスト。
        if (IsConvertibleNumericOrBool(elementType))
        {
            return "(" + elementType + ")global::System.Convert.ChangeType(" + source + ", typeof(" + elementType + "), global::System.Globalization.CultureInfo.InvariantCulture)";
        }
        return "(" + elementType + ")" + source;
    }

    private static bool IsConvertibleNumericOrBool(string elementType) => elementType is
        "bool" or "byte" or "sbyte" or "short" or "ushort" or "int" or "uint" or "long" or "ulong"
        or "float" or "double" or "decimal" or "char";

    private static string DefaultLiteralForNullable(string elementType)
    {
        // value type は default(T?) でなく default で良い (Nullable<T>)、参照型なら null
        return "default(" + elementType + "?)";
    }

    // ---------- NonQuery (ExecuteNonQuery) ----------
    private static void EmitNonQuery(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, bool hasReturn, string awaitSuffix, NullcoBuildOptions options)
    {
        var isAsync = method.ReturnShape.IsAsync;
        var ctVar = method.CancellationTokenParamName ?? "default(global::System.Threading.CancellationToken)";

        EmitSignature(writer, method);
        using (writer.BeginBlock())
        {
            EmitDerivedWrapPreamble(writer, method);
            EmitCommandSetup(writer, method, dialect, connection, isAsync, options);
            EmitOpenConnection(writer, connection, isAsync, ctVar, awaitSuffix);

            if (isAsync)
            {
                if (hasReturn)
                {
                    var elementType = FormatScalarReturnType(method.ReturnShape.ElementType);
                    writer.Write("var __result = await cmd.ExecuteNonQueryAsync(").Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");
                    writer.Write("return (").Write(elementType).WriteLine(")__result;");
                }
                else
                {
                    writer.Write("await cmd.ExecuteNonQueryAsync(").Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");
                }
            }
            else
            {
                if (hasReturn)
                {
                    writer.WriteLine("return cmd.ExecuteNonQuery();");
                }
                else
                {
                    writer.WriteLine("cmd.ExecuteNonQuery();");
                }
            }
        }
    }

    private static string FormatScalarReturnType(string elementType)
    {
        // ElementType は ReturnShapeAnalyzer の FormatType によって "int" / "string" / "Sample.Foo" のいずれか
        return IsPrimitiveTypeKeyword(elementType) ? elementType : "global::" + elementType;
    }

    // ---------- SingleEntity ----------
    private static void EmitSingleEntity(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, string awaitSuffix, NullcoBuildOptions options)
    {
        var entity = method.Entity!.Value;
        var isAsync = method.ReturnShape.IsAsync;
        var ctVar = method.CancellationTokenParamName ?? "default(global::System.Threading.CancellationToken)";

        EmitSignature(writer, method);

        using (writer.BeginBlock())
        {
            EmitDerivedWrapPreamble(writer, method);
            EmitCommandSetup(writer, method, dialect, connection, isAsync, options);
            EmitOpenConnection(writer, connection, isAsync, ctVar, awaitSuffix);

            if (isAsync)
            {
                writer.Write("await using var reader = await cmd.ExecuteReaderAsync(global::System.Data.CommandBehavior.SingleRow, ")
                      .Write(ctVar)
                      .Write(")").Write(awaitSuffix).WriteLine(";");
                writer.Write("if (!await reader.ReadAsync(").Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(") return null;");
            }
            else
            {
                writer.WriteLine("using var reader = cmd.ExecuteReader(global::System.Data.CommandBehavior.SingleRow);");
                writer.WriteLine("if (!reader.Read()) return null;");
            }

            EmitOrdinalDeclarations(writer, entity);

            writer.Write("return ");
            ReaderMappingEmitter.Emit(writer, entity, "reader", ctorArgCount: null, dialect, options);
            writer.WriteLine(";");
        }
    }

    // ---------- Collection ----------
    private static void EmitCollection(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, string awaitSuffix, NullcoBuildOptions options)
    {
        var entity = method.Entity!.Value;
        var isAsync = method.ReturnShape.IsAsync;
        var ctVar = method.CancellationTokenParamName ?? "default(global::System.Threading.CancellationToken)";
        var entityFullName = "global::" + entity.TypeFullName;
        var listFullName = "global::System.Collections.Generic.List<" + entityFullName + ">";

        EmitSignature(writer, method);

        using (writer.BeginBlock())
        {
            EmitDerivedWrapPreamble(writer, method);
            EmitCommandSetup(writer, method, dialect, connection, isAsync, options);
            EmitOpenConnection(writer, connection, isAsync, ctVar, awaitSuffix);

            if (isAsync)
            {
                writer.Write("await using var reader = await cmd.ExecuteReaderAsync(")
                      .Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");
            }
            else
            {
                writer.WriteLine("using var reader = cmd.ExecuteReader();");
            }

            writer.Write("var __result = new ").Write(listFullName).WriteLine("();");
            EmitOrdinalDeclarations(writer, entity);
            ReaderMappingEmitter.EmitCollectionLoop(writer, entity, "reader", "__result", isAsync, isAsync ? ctVar : null, dialect, awaitSuffix, options);
            writer.WriteLine("return __result;");
        }
    }

    // ---------- Page<T> (二段クエリ: COUNT subquery + SELECT with dialect LIMIT/OFFSET) ----------
    private static void EmitPage(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, string awaitSuffix, NullcoBuildOptions options)
    {
        var entity = method.Entity!.Value;
        var isAsync = method.ReturnShape.IsAsync;
        var ctVar = method.CancellationTokenParamName ?? "default(global::System.Threading.CancellationToken)";
        var entityFullName = "global::" + entity.TypeFullName;
        var listFullName = "global::System.Collections.Generic.List<" + entityFullName + ">";
        var pageSizeParam = FindPageArg(method, "pageSize", "page_size");
        var pageIndexParam = FindPageArg(method, "pageIndex", "page_index");
        var usingPrefix = isAsync ? "await using" : "using";
        var rewrite = SqlRewriter.Analyze(method.Sql, GetCachedTokens(method), method.Parameters);
        var dynamic = rewrite.HasInClauseExpansion || rewrite.HasStructuralFragment;

        EmitSignature(writer, method);
        using (writer.BeginBlock())
        {
            EmitDerivedWrapPreamble(writer, method);
            EmitOpenConnection(writer, connection, isAsync, ctVar, awaitSuffix);

            // __items / __total は外側スコープに置き、 return で参照する
            writer.Write("var __items = new ").Write(listFullName).WriteLine("();");
            writer.WriteLine("int __total;");

            // ---- COUNT cmd: パラメータ binding 用の pXxx ローカルが SELECT 側と衝突しないよう
            // ブロックで囲んで隔離する ----
            writer.WriteLine("// COUNT");
            using (writer.BeginBlock())
            {
                writer.Write(usingPrefix).Write(" var cmd = ").Write(connection).WriteLine(".CreateCommand();");
                EmitPageCommandText(writer, method, rewrite, dynamic, dialect, wrapAsCount: true, appendLimitOffset: false);
                if (method.TransactionParamName is { } txName)
                {
                    writer.Write("if (").Write(txName).Write(" is not null) cmd.Transaction = ").Write(txName).WriteLine(";");
                }
                ParameterBindingEmitter.Emit(writer, FilterBindableParameters(method.Parameters), dialect, "cmd", options);
                if (rewrite.HasInClauseExpansion)
                {
                    EmitInClauseParameterLoop(writer, rewrite, dialect);
                }

                if (isAsync)
                {
                    writer.Write("var __countObj = await cmd.ExecuteScalarAsync(").Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");
                }
                else
                {
                    writer.WriteLine("var __countObj = cmd.ExecuteScalar();");
                }
                writer.WriteLine("__total = (int)global::System.Convert.ChangeType(__countObj!, typeof(int), global::System.Globalization.CultureInfo.InvariantCulture);");
            }

            // ---- SELECT cmd ----
            writer.WriteLine("// SELECT");
            using (writer.BeginBlock())
            {
                writer.Write(usingPrefix).Write(" var cmd = ").Write(connection).WriteLine(".CreateCommand();");
                if (pageSizeParam is not null)
                {
                    writer.Write("var __limit = ").Write(pageSizeParam).WriteLine(";");
                    if (pageIndexParam is not null)
                    {
                        writer.Write("var __offset = ").Write(pageIndexParam).Write(" * ").Write(pageSizeParam).WriteLine(";");
                    }
                    else
                    {
                        writer.WriteLine("var __offset = 0;");
                    }
                }
                EmitPageCommandText(writer, method, rewrite, dynamic, dialect, wrapAsCount: false, appendLimitOffset: pageSizeParam is not null);
                if (method.TransactionParamName is { } txName2)
                {
                    writer.Write("if (").Write(txName2).Write(" is not null) cmd.Transaction = ").Write(txName2).WriteLine(";");
                }
                ParameterBindingEmitter.Emit(writer, FilterBindableParameters(method.Parameters), dialect, "cmd", options);
                if (rewrite.HasInClauseExpansion)
                {
                    EmitInClauseParameterLoop(writer, rewrite, dialect);
                }

                if (isAsync)
                {
                    writer.Write("await using var reader = await cmd.ExecuteReaderAsync(")
                          .Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");
                }
                else
                {
                    writer.WriteLine("using var reader = cmd.ExecuteReader();");
                }
                EmitOrdinalDeclarations(writer, entity);
                ReaderMappingEmitter.EmitCollectionLoop(writer, entity, "reader", "__items", isAsync, isAsync ? ctVar : null, dialect, awaitSuffix, options);
            }

            // ---- Page<T> 構築 ----
            var pageSizeArg = pageSizeParam is null ? "default(int?)" : "(int?)" + pageSizeParam;
            var pageIndexArg = pageIndexParam is null ? "default(int?)" : "(int?)" + pageIndexParam;
            writer.Write("return new global::Nullco.Abstractions.Page<").Write(entityFullName).Write(">(__items, __total, ")
                  .Write(pageSizeArg).Write(", ").Write(pageIndexArg).WriteLine(");");
        }
    }

    /// <summary>
    /// Page<T> 用の cmd.CommandText 構築。 動的 SQL なら __sb で組み立てた値を、
    /// 静的なら文字列リテラルを cmd.CommandText に代入する。 wrapAsCount = true なら
    /// COUNT(*) FROM (...) AS __nullco_count_q で包む。 appendLimitOffset = true なら
    /// 末尾に " LIMIT N OFFSET M" を付加する。
    /// </summary>
    private static void EmitPageCommandText(
        IndentedWriter writer,
        QueryMethodModel method,
        SqlRewriteResult rewrite,
        bool dynamic,
        IDialect dialect,
        bool wrapAsCount,
        bool appendLimitOffset)
    {
        if (dynamic)
        {
            EmitDynamicSqlSetup(writer, method, rewrite, dialect);
            string assigned;
            if (wrapAsCount)
            {
                assigned = "\"SELECT COUNT(*) FROM (\" + __sb.ToString() + \") AS __nullco_count_q\"";
            }
            else if (appendLimitOffset)
            {
                assigned = "__sb.ToString() + \" \" + " + FormatLimitLiteral(dialect);
            }
            else
            {
                assigned = "__sb.ToString()";
            }
            writer.Write("cmd.CommandText = ").Write(assigned).WriteLine(";");
        }
        else
        {
            var sqlLiteral = EscapeStringLiteral(method.Sql);
            if (wrapAsCount)
            {
                // N-5: COUNT wrap 用の派生クエリでは subquery 内の末尾 ORDER BY を除去する
                // (SqlServer / PostgreSql 等 dialect では TOP/OFFSET 無しの subquery 内 ORDER BY が
                // 意味を持たず、 余分なソートで遅延するため)。 本体 SELECT 側の ORDER BY は元 SQL に残る。
                var innerSql = Nullco.Parsing.SqlTokenizer.StripTrailingOrderBy(method.Sql, GetCachedTokens(method));
                var countSql = "SELECT COUNT(*) FROM (" + innerSql + ") AS __nullco_count_q";
                writer.Write("cmd.CommandText = ").Write(EscapeStringLiteral(countSql)).WriteLine(";");
            }
            else if (appendLimitOffset)
            {
                writer.Write("cmd.CommandText = ").Write(sqlLiteral).Write(" + \" \" + ")
                      .Write(FormatLimitLiteral(dialect))
                      .WriteLine(";");
            }
            else
            {
                writer.Write("cmd.CommandText = ").Write(sqlLiteral).WriteLine(";");
            }
        }
    }

    private static string? FindPageArg(QueryMethodModel method, params string[] candidateNames)
    {
        // 大小文字 / snake_case の両方をマッチさせる。型は int (Scalar) を要求。
        for (var i = 0; i < method.Parameters.Length; i++)
        {
            var p = method.Parameters[i];
            if (p.Kind != ParameterKind.Scalar) continue;
            if (p.TypeFullName != "int") continue;
            foreach (var candidate in candidateNames)
            {
                if (string.Equals(p.Name, candidate, System.StringComparison.OrdinalIgnoreCase))
                {
                    return p.Name;
                }
            }
        }
        return null;
    }

    private static string FormatLimitLiteral(IDialect dialect)
    {
        // v3.1 N-7: dialect 固有の OFFSET/LIMIT C# 連結式を取得する。
        return dialect.FormatLimitClause("__limit", "__offset");
    }

    // ---------- AsyncEnumerable ----------
    private static void EmitAsyncEnumerable(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, string awaitSuffix, NullcoBuildOptions options)
    {
        var entity = method.Entity!.Value;
        var ctVar = method.CancellationTokenParamName ?? "default(global::System.Threading.CancellationToken)";

        EmitSignature(writer, method);

        using (writer.BeginBlock())
        {
            EmitDerivedWrapPreamble(writer, method);
            EmitCommandSetup(writer, method, dialect, connection, isAsync: true, options);
            EmitOpenConnection(writer, connection, isAsync: true, ctVar, awaitSuffix);

            writer.Write("await using var reader = await cmd.ExecuteReaderAsync(")
                  .Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");

            EmitOrdinalDeclarations(writer, entity);

            writer.Write("while (await reader.ReadAsync(").Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(")");
            using (writer.BeginBlock())
            {
                writer.Write("yield return ");
                ReaderMappingEmitter.Emit(writer, entity, "reader", ctorArgCount: null, dialect, options);
                writer.WriteLine(";");
            }
        }
    }

    // ---------- Command 構築 (IN 句展開 + 動的 SQL + パラメータバインド + Transaction) ----------
    private static void EmitCommandSetup(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, bool isAsync, NullcoBuildOptions options)
    {
        var usingPrefix = isAsync ? "await using" : "using";
        var rewrite = SqlRewriter.Analyze(method.Sql, GetCachedTokens(method), method.Parameters);
        var dynamic = rewrite.HasInClauseExpansion || rewrite.HasStructuralFragment;

        if (dynamic)
        {
            EmitDynamicSqlSetup(writer, method, rewrite, dialect);
            writer.Write(usingPrefix).Write(" var cmd = ").Write(connection).WriteLine(".CreateCommand();");
            writer.WriteLine("cmd.CommandText = __sb.ToString();");
        }
        else
        {
            writer.Write(usingPrefix).Write(" var cmd = ").Write(connection).WriteLine(".CreateCommand();");
            writer.Write("cmd.CommandText = ").Write(EscapeStringLiteral(method.Sql)).WriteLine(";");
        }

        if (method.TransactionParamName is { } txName)
        {
            writer.Write("if (").Write(txName).Write(" is not null) cmd.Transaction = ").Write(txName).WriteLine(";");
        }

        // スカラーパラメータ (structural fragment は除外)
        ParameterBindingEmitter.Emit(writer, FilterBindableParameters(method.Parameters), dialect, "cmd", options);

        // IN 句展開のパラメータループ
        if (rewrite.HasInClauseExpansion)
        {
            EmitInClauseParameterLoop(writer, rewrite, dialect);
        }
    }

    private static System.Collections.Generic.IEnumerable<ParameterModel> FilterBindableParameters(EquatableArray<ParameterModel> parameters)
    {
        for (var i = 0; i < parameters.Length; i++)
        {
            var p = parameters[i];
            if (p.IsStructuralFragment) continue;
            if (p.IsPageMagicArg) continue;
            yield return p;
        }
    }

    private static void EmitDynamicSqlSetup(IndentedWriter writer, QueryMethodModel method, SqlRewriteResult rewrite, IDialect dialect)
    {
        // 各 IN 句 expansion 対象パラメータについて IReadOnlyList<T> へのキャストを emit
        foreach (var exp in rewrite.Expansions)
        {
            var p = FindParameter(method, exp.ParamName);
            if (p is null) continue;
            var elementType = ExtractElementType(p.Value.TypeFullName);
            writer.Write("var __").Write(exp.ParamName).Write(" = ").Write(exp.ParamName)
                  .Write(" as global::System.Collections.Generic.IReadOnlyList<").Write(elementType).Write(">")
                  .Write(" ?? global::System.Linq.Enumerable.ToList(").Write(exp.ParamName).WriteLine(");");
        }

        // StringBuilder 組み立て
        // SQL を 編集点 (IN 句 expansion + structural fragment) で分割し、それぞれを動的に挿入。
        writer.Write("var __sb = new global::System.Text.StringBuilder();");
        writer.WriteLine();

        var sql = method.Sql;
        var cursor = 0;
        var edits = BuildSortedEdits(rewrite);
        foreach (var edit in edits)
        {
            var prefix = sql.Substring(cursor, edit.Position - cursor);
            if (edit.Kind == DynamicEditKind.InClause)
            {
                // IN (param) → IN (@param_0, @param_1, ...)
                writer.Write("__sb.Append(").Write(EscapeStringLiteral(prefix + "IN (")).WriteLine(");");
                writer.Write("for (int i = 0; i < __").Write(edit.ParamName).WriteLine(".Count; i++)");
                using (writer.BeginBlock())
                {
                    writer.WriteLine("if (i > 0) __sb.Append(',');");
                    writer.Write("__sb.Append(\"").Write(dialect.ParameterPrefix).Write(edit.ParamName).WriteLine("_\").Append(i);");
                }
                writer.WriteLine("__sb.Append(')');");
            }
            else
            {
                // {@param} → 引数値そのものを連結 (identifier 断片)
                if (prefix.Length > 0)
                {
                    writer.Write("__sb.Append(").Write(EscapeStringLiteral(prefix)).WriteLine(");");
                }
                writer.Write("__sb.Append(").Write(edit.ParamName).WriteLine(");");
            }
            cursor = edit.Position + edit.OriginalLength;
        }
        if (cursor < sql.Length)
        {
            var suffix = sql.Substring(cursor);
            writer.Write("__sb.Append(").Write(EscapeStringLiteral(suffix)).WriteLine(");");
        }
    }

    private enum DynamicEditKind { InClause, Structural }

    private readonly record struct DynamicEdit(DynamicEditKind Kind, string ParamName, int Position, int OriginalLength);

    private static DynamicEdit[] BuildSortedEdits(SqlRewriteResult rewrite)
    {
        var list = new System.Collections.Generic.List<DynamicEdit>(rewrite.Expansions.Length + rewrite.StructuralFragments.Length);
        for (var i = 0; i < rewrite.Expansions.Length; i++)
        {
            var e = rewrite.Expansions[i];
            list.Add(new DynamicEdit(DynamicEditKind.InClause, e.ParamName, e.Position, e.OriginalLength));
        }
        for (var i = 0; i < rewrite.StructuralFragments.Length; i++)
        {
            var s = rewrite.StructuralFragments[i];
            list.Add(new DynamicEdit(DynamicEditKind.Structural, s.ParamName, s.Position, s.OriginalLength));
        }
        list.Sort(static (a, b) => a.Position.CompareTo(b.Position));
        return list.ToArray();
    }

    private static void EmitInClauseParameterLoop(IndentedWriter writer, SqlRewriteResult rewrite, IDialect dialect)
    {
        foreach (var exp in rewrite.Expansions)
        {
            writer.Write("for (int i = 0; i < __").Write(exp.ParamName).WriteLine(".Count; i++)");
            using (writer.BeginBlock())
            {
                writer.WriteLine("var p = cmd.CreateParameter();");
                writer.Write("p.ParameterName = \"").Write(dialect.ParameterPrefix).Write(exp.ParamName).WriteLine("_\" + i;");
                writer.Write("p.Value = (object?)__").Write(exp.ParamName).WriteLine("[i] ?? global::System.DBNull.Value;");
                writer.WriteLine("cmd.Parameters.Add(p);");
            }
        }
    }

    // N-4: pipeline で cache 済 token 列を取り出す。 テスト fixture 等が SqlTokens を渡さない場合は
    // フォールバックで tokenize する (本番 pipeline では parser 段で必ず詰めるので空にはならない)。
    private static System.Collections.Generic.IReadOnlyList<Nullco.Parsing.SqlToken> GetCachedTokens(QueryMethodModel method)
    {
        if (method.SqlTokens.Length > 0)
        {
            var arr = new Nullco.Parsing.SqlToken[method.SqlTokens.Length];
            for (var i = 0; i < method.SqlTokens.Length; i++)
            {
                arr[i] = method.SqlTokens[i];
            }
            return arr;
        }
        if (string.IsNullOrEmpty(method.Sql))
        {
            return System.Array.Empty<Nullco.Parsing.SqlToken>();
        }
        return Nullco.Parsing.SqlTokenizer.Tokenize(method.Sql);
    }

    private static ParameterModel? FindParameter(QueryMethodModel method, string name)
    {
        for (var i = 0; i < method.Parameters.Length; i++)
        {
            if (method.Parameters[i].Name == name)
            {
                return method.Parameters[i];
            }
        }
        return null;
    }

    private static string ExtractElementType(string collectionTypeFullName)
    {
        // "System.Collections.Generic.IEnumerable<int>" → "int"
        // "System.Collections.Generic.List<global::Sample.User>" → "global::Sample.User"
        var open = collectionTypeFullName.IndexOf('<');
        var close = collectionTypeFullName.LastIndexOf('>');
        if (open > 0 && close > open)
        {
            var inner = collectionTypeFullName.Substring(open + 1, close - open - 1).Trim();
            // プリミティブはそのまま、それ以外は global:: をつけてもよい
            if (IsPrimitiveTypeKeyword(inner))
            {
                return inner;
            }
            if (inner.StartsWith("global::", System.StringComparison.Ordinal))
            {
                return inner;
            }
            return "global::" + inner;
        }
        return "object";
    }

    private static bool IsPrimitiveTypeKeyword(string s) => s is "int" or "long" or "short" or "byte" or "bool"
        or "string" or "decimal" or "double" or "float" or "char" or "sbyte" or "ushort" or "uint" or "ulong" or "object";

    private static void EmitOpenConnection(IndentedWriter writer, string connection, bool isAsync, string ctVar, string awaitSuffix)
    {
        writer.WriteLine("if (" + connection + ".State != global::System.Data.ConnectionState.Open)");
        using (writer.BeginScope())
        {
            if (isAsync)
            {
                writer.Write("await ").Write(connection).Write(".OpenAsync(").Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");
            }
            else
            {
                writer.Write(connection).WriteLine(".Open();");
            }
        }
    }

    // ---------- Signature ----------
    private static void EmitSignature(IndentedWriter writer, QueryMethodModel method)
    {
        var isAsync = method.ReturnShape.IsAsync;
        var nullableMark = method.ReturnShape.IsNullable ? "?" : string.Empty;
        var isAsyncEnumerable = method.ReturnShape.Kind == ReturnShapeKind.AsyncEnumerable;

        var sb = new StringBuilder();
        sb.Append("public ");
        if (isAsync || isAsyncEnumerable)
        {
            sb.Append("async ");
        }
        sb.Append("partial ");

        switch (method.ReturnShape.Kind)
        {
            case ReturnShapeKind.SingleEntity:
                {
                    var entityFullName = "global::" + method.Entity!.Value.TypeFullName;
                    if (isAsync)
                    {
                        sb.Append("global::System.Threading.Tasks.Task<").Append(entityFullName).Append(nullableMark).Append('>');
                    }
                    else
                    {
                        sb.Append(entityFullName).Append(nullableMark);
                    }
                }
                break;
            case ReturnShapeKind.Collection:
                {
                    var entityFullName = "global::" + method.Entity!.Value.TypeFullName;
                    var list = "global::System.Collections.Generic.List<" + entityFullName + ">";
                    if (isAsync)
                    {
                        sb.Append("global::System.Threading.Tasks.Task<").Append(list).Append('>');
                    }
                    else
                    {
                        sb.Append(list);
                    }
                }
                break;
            case ReturnShapeKind.AsyncEnumerable:
                {
                    var entityFullName = "global::" + method.Entity!.Value.TypeFullName;
                    sb.Append("global::System.Collections.Generic.IAsyncEnumerable<").Append(entityFullName).Append('>');
                }
                break;
            case ReturnShapeKind.PageOfEntity:
                {
                    var entityFullName = "global::" + method.Entity!.Value.TypeFullName;
                    var pageType = "global::Nullco.Abstractions.Page<" + entityFullName + ">";
                    if (isAsync)
                    {
                        sb.Append("global::System.Threading.Tasks.Task<").Append(pageType).Append('>');
                    }
                    else
                    {
                        sb.Append(pageType);
                    }
                }
                break;
            case ReturnShapeKind.Scalar:
                {
                    var et = FormatScalarReturnType(method.ReturnShape.ElementType);
                    if (isAsync)
                    {
                        sb.Append("global::System.Threading.Tasks.Task<").Append(et).Append(nullableMark).Append('>');
                    }
                    else
                    {
                        sb.Append(et).Append(nullableMark);
                    }
                }
                break;
            case ReturnShapeKind.Void:
                sb.Append("void");
                break;
            case ReturnShapeKind.Task:
                sb.Append("global::System.Threading.Tasks.Task");
                break;
        }

        sb.Append(' ').Append(method.MethodName).Append('(');

        var dataLookup = BuildDataParameterLookup(method.Parameters);
        var first = true;
        foreach (var sp in method.SignatureParameters)
        {
            if (!first) sb.Append(", ");
            first = false;
            AppendSignatureParameter(sb, sp, dataLookup, isAsyncEnumerable);
        }
        sb.Append(')');
        writer.WriteLine(sb.ToString());
    }

    private static System.Collections.Generic.Dictionary<string, ParameterModel> BuildDataParameterLookup(EquatableArray<ParameterModel> parameters)
    {
        var map = new System.Collections.Generic.Dictionary<string, ParameterModel>(parameters.Length, System.StringComparer.Ordinal);
        for (var i = 0; i < parameters.Length; i++)
        {
            map[parameters[i].Name] = parameters[i];
        }
        return map;
    }

    private static void AppendSignatureParameter(
        StringBuilder sb,
        MethodSignatureParameter sp,
        System.Collections.Generic.Dictionary<string, ParameterModel> dataLookup,
        bool isAsyncEnumerable)
    {
        switch (sp.Role)
        {
            case MethodSignatureParameterRole.CancellationToken:
                if (isAsyncEnumerable && !sp.HasEnumeratorCancellation)
                {
                    sb.Append("[global::System.Runtime.CompilerServices.EnumeratorCancellation] ");
                }
                sb.Append("global::System.Threading.CancellationToken ").Append(sp.Name);
                break;
            case MethodSignatureParameterRole.Transaction:
                sb.Append("global::System.Data.Common.DbTransaction? ").Append(sp.Name);
                break;
            case MethodSignatureParameterRole.Data:
                if (dataLookup.TryGetValue(sp.Name, out var data))
                {
                    sb.Append(FormatParameterType(data));
                }
                else
                {
                    var head = IsPrimitiveTypeKeyword(sp.TypeFullName) ? sp.TypeFullName : "global::" + sp.TypeFullName;
                    sb.Append(sp.IsNullable ? head + "?" : head);
                }
                sb.Append(' ').Append(sp.Name);
                break;
        }
        if (sp.DefaultValueLiteral is not null)
        {
            sb.Append(" = ").Append(sp.DefaultValueLiteral);
        }
    }

    private static string FormatParameterType(ParameterModel p)
    {
        if (p.Kind == ParameterKind.InClauseCollection)
        {
            var head = "global::" + p.TypeFullName;
            return p.IsNullable ? head + "?" : head;
        }
        return FormatScalarType(p);
    }

    private static string FormatScalarType(ParameterModel p)
    {
        var t = p.TypeFullName;
        var isPrimitive = t is "int" or "long" or "short" or "byte" or "bool" or "string" or "decimal" or "double" or "float" or "char" or "sbyte" or "ushort" or "uint" or "ulong";
        var head = isPrimitive ? t : "global::" + t;
        return p.IsNullable ? head + "?" : head;
    }

    private static void EmitOrdinalDeclarations(IndentedWriter writer, EntityShapeModel entity)
    {
        if (entity.Columns.Length == 0)
        {
            return;
        }
        writer.Write("int ");
        for (var i = 0; i < entity.Columns.Length; i++)
        {
            if (i > 0)
            {
                writer.Write(", ");
            }
            writer.Write("o" + i.ToString(CultureInfo.InvariantCulture))
                  .Write(" = reader.GetOrdinal(\"").Write(entity.Columns[i].ColumnName).Write("\")");
        }
        writer.WriteLine(";");
    }

    private static string EscapeStringLiteral(string s)
    {
        var sb = new StringBuilder(s.Length + 2);
        sb.Append('"');
        foreach (var c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default: sb.Append(c); break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}
