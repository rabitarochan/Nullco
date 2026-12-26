using Nullco.Abstractions;
using Nullco.Dialects;
using Nullco.Models;
using Nullco.Parsing;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Nullco.Emit;

internal static class MethodEmitter
{
    /// <summary>
    /// v3.3 PR#16 H-10: per-method の接続情報。 既存の "connection member 名" だけでなく
    /// 「factory メンバーかどうか」を含める。 factory の場合 emit 段で
    /// <c>using var __nullcoConn = &lt;member&gt;();</c> を書き出し、 以降 __nullcoConn を connection 名として扱う。
    /// </summary>
    internal readonly record struct ConnectionBinding(string MemberName, bool IsFactory);

    public static void Emit(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connectionMemberName)
        => Emit(writer, method, dialect, new ConnectionBinding(connectionMemberName, IsFactory: false), NullcoBuildOptions.Empty, containingClassName: null, loggerFieldName: null);

    public static void Emit(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connectionMemberName, NullcoBuildOptions options)
        => Emit(writer, method, dialect, new ConnectionBinding(connectionMemberName, IsFactory: false), options, containingClassName: null, loggerFieldName: null);

    public static void Emit(IndentedWriter writer, QueryMethodModel method, IDialect dialect, ConnectionBinding connectionBinding, NullcoBuildOptions options)
        => Emit(writer, method, dialect, connectionBinding, options, containingClassName: null, loggerFieldName: null);

    /// <summary>
    /// v3.3 PR#17 H-11: <paramref name="containingClassName"/> は Activity 名 (<c>Class.Method</c>) と Metrics の "repo" タグに使う。
    /// null の場合は method 名のみで Activity 名を組み立てる。 <paramref name="loggerFieldName"/> は
    /// <c>[NullcoLogger]</c> で注釈された Repository の field/property 名 (Microsoft.Extensions.Logging.ILogger 型)、
    /// null の場合は logging emit を一切行わない (opt-in)。
    /// </summary>
    public static void Emit(
        IndentedWriter writer,
        QueryMethodModel method,
        IDialect dialect,
        ConnectionBinding connectionBinding,
        NullcoBuildOptions options,
        string? containingClassName,
        string? loggerFieldName)
    {
        // v3.3 PR#16 H-10: factory メンバーの場合、 method body 冒頭で connection を取り出し、
        // 以降 __nullcoConn を connection 名として扱う。 factoryMemberName が non-null の場合のみ
        // 各サブ Emit* が EmitFactoryPreamble を書き出す。
        string connectionMemberName;
        string? factoryMemberName;
        if (connectionBinding.IsFactory)
        {
            factoryMemberName = connectionBinding.MemberName;
            connectionMemberName = "__nullcoConn";
        }
        else
        {
            factoryMemberName = null;
            connectionMemberName = connectionBinding.MemberName;
        }

        // Derivation 失敗 stub: NULL013 を別経路で出しつつ、 partial の実装を埋めて CS8795 を抑止する
        if (method.DerivationFailureReason is not null)
        {
            EmitDerivationStub(writer, method);
            return;
        }

        // options.ConfigureAwait == true → user は context を保持したい → .ConfigureAwait(false) を付与しない
        // options.ConfigureAwait == false (default) → ライブラリ層なので .ConfigureAwait(false) を全 await に付与
        var suffix = options.ConfigureAwait ? string.Empty : ".ConfigureAwait(false)";
        var obs = new ObservabilityContext(containingClassName, loggerFieldName, dialect.SystemName);
        switch (method.ReturnShape.Kind)
        {
            case ReturnShapeKind.SingleEntity when method.Entity is not null:
                EmitSingleEntity(writer, method, dialect, connectionMemberName, factoryMemberName, suffix, options, obs);
                return;
            case ReturnShapeKind.Collection when method.Entity is not null:
                EmitCollection(writer, method, dialect, connectionMemberName, factoryMemberName, suffix, options, obs);
                return;
            case ReturnShapeKind.AsyncEnumerable when method.Entity is not null:
                EmitAsyncEnumerable(writer, method, dialect, connectionMemberName, factoryMemberName, suffix, options, obs);
                return;
            case ReturnShapeKind.PageOfEntity when method.Entity is not null:
                EmitPage(writer, method, dialect, connectionMemberName, factoryMemberName, suffix, options, obs);
                return;
            case ReturnShapeKind.Scalar:
                if (IsRowCountScalar(method))
                {
                    EmitNonQuery(writer, method, dialect, connectionMemberName, factoryMemberName, hasReturn: true, suffix, options, obs);
                }
                else
                {
                    EmitScalar(writer, method, dialect, connectionMemberName, factoryMemberName, suffix, options, obs);
                }
                return;
            case ReturnShapeKind.Void:
            case ReturnShapeKind.Task:
                EmitNonQuery(writer, method, dialect, connectionMemberName, factoryMemberName, hasReturn: false, suffix, options, obs);
                return;
            case ReturnShapeKind.MultipleResultSetTuple:
                EmitMultipleResultSetTuple(writer, method, dialect, connectionMemberName, factoryMemberName, suffix, options, obs);
                return;
            default:
                return;
        }
    }

    /// <summary>
    /// v3.3 PR#17 H-11: emit 段で Activity / Metrics / Logger 経路に必要な情報をまとめて持ち回す。
    /// 全フィールドは静的 (生成時固定) で、 emit ごとの実 runtime 値は emit コード内で算出する。
    /// </summary>
    private readonly record struct ObservabilityContext(
        string? ContainingClassName,
        string? LoggerFieldName,
        string DialectSystemName);

    /// <summary>
    /// v3.3 PR#16 H-10: factory メンバー (Func&lt;DbConnection&gt;) から connection を取り出す local 宣言を emit する。
    /// 仕様: sync 経路 = <c>using var __nullcoConn = &lt;factoryMember&gt;();</c>、
    /// async 経路 = <c>await using var __nullcoConn = &lt;factoryMember&gt;();</c>。
    /// factoryMemberName が null の場合は no-op (factory ではない通常メンバー経路)。
    /// </summary>
    private static void EmitFactoryPreamble(IndentedWriter writer, string? factoryMemberName, bool isAsync)
    {
        if (factoryMemberName is null) return;
        var prefix = isAsync ? "await using" : "using";
        writer.Write(prefix).Write(" var __nullcoConn = ").Write(factoryMemberName).WriteLine("();");
    }

    // ---------- v3.3 PR#17 H-11: Observability emit helpers ----------

    /// <summary>
    /// Activity / Metrics の preamble + <c>try {</c> 開始を emit する。
    /// observability が無効なら何も emit しない。
    /// </summary>
    private static void EmitObservabilityPreambleAndTryOpen(
        IndentedWriter writer,
        QueryMethodModel method,
        ObservabilityContext obs,
        NullcoBuildOptions options)
    {
        if (!options.EmitObservability) return;

        var activityName = obs.ContainingClassName is null
            ? method.MethodName
            : obs.ContainingClassName + "." + method.MethodName;
        var repoName = obs.ContainingClassName ?? string.Empty;

        // Activity 開始
        writer.Write("using var __nullcoActivity = global::Nullco.Abstractions.NullcoActivity.Source.StartActivity(")
              .Write(EscapeStringLiteral(activityName)).WriteLine(");");

        // Activity タグ群 (db.statement は cmd.CommandText 確定後に EmitDbStatementTagIfEnabled で emit する)
        writer.Write("__nullcoActivity?.SetTag(\"db.system\", ").Write(EscapeStringLiteral(obs.DialectSystemName)).WriteLine(");");
        var dbOperation = ExtractSqlOperation(method);
        writer.Write("__nullcoActivity?.SetTag(\"db.operation\", ").Write(EscapeStringLiteral(dbOperation)).WriteLine(");");
        writer.Write("__nullcoActivity?.SetTag(\"nullco.method\", ").Write(EscapeStringLiteral(method.MethodName)).WriteLine(");");

        // Stopwatch 起動 + Metric tags 配列 (1 行に詰めて生成コードの行数を最小化)
        writer.WriteLine("var __nullcoSw = global::System.Diagnostics.Stopwatch.StartNew();");
        writer.Write("var __nullcoMetricTags = new global::System.Collections.Generic.KeyValuePair<string, object?>[] { ")
              .Write("new global::System.Collections.Generic.KeyValuePair<string, object?>(\"dialect\", ").Write(EscapeStringLiteral(obs.DialectSystemName)).Write("), ")
              .Write("new global::System.Collections.Generic.KeyValuePair<string, object?>(\"repo\", ").Write(EscapeStringLiteral(repoName)).Write("), ")
              .Write("new global::System.Collections.Generic.KeyValuePair<string, object?>(\"method\", ").Write(EscapeStringLiteral(method.MethodName)).WriteLine(") };");

        // 例外発生フラグ
        writer.WriteLine("bool __nullcoErr = false;");

        // try 開始 (BeginBlock 経由で indent も合わせる)
        writer.WriteLine("try");
        // Caller が直後に BeginBlock を開いて本体を emit する
    }

    /// <summary>
    /// observability の catch + finally 部分を emit する。
    /// <paramref name="emitCatch"/> false (AsyncEnumerable で yield return がある場合) なら catch を省略し
    /// try/finally のみ emit する (C# 仕様で yield return は try/catch 内不可)。
    /// </summary>
    private static void EmitObservabilityCatchAndFinally(
        IndentedWriter writer,
        QueryMethodModel method,
        NullcoBuildOptions options,
        ObservabilityContext obs,
        bool emitCatch)
    {
        if (!options.EmitObservability) return;

        if (emitCatch)
        {
            writer.WriteLine("catch (global::System.Exception __nullcoEx)");
            using (writer.BeginBlock())
            {
                writer.WriteLine("__nullcoErr = true;");
                writer.WriteLine("__nullcoActivity?.SetStatus(global::System.Diagnostics.ActivityStatusCode.Error, __nullcoEx.Message);");
                writer.WriteLine("__nullcoActivity?.SetTag(\"error\", true);");
                writer.WriteLine("global::Nullco.Abstractions.NullcoMetrics.QueriesErrors.Add(1, __nullcoMetricTags);");
                writer.WriteLine("throw;");
            }
        }
        writer.WriteLine("finally");
        using (writer.BeginBlock())
        {
            writer.WriteLine("__nullcoSw.Stop();");
            writer.WriteLine("var __nullcoElapsed = __nullcoSw.Elapsed.TotalMilliseconds;");
            writer.WriteLine("__nullcoActivity?.SetTag(\"nullco.elapsed.ms\", __nullcoElapsed);");
            writer.WriteLine("if (!__nullcoErr)");
            using (writer.BeginBlock())
            {
                writer.WriteLine("global::Nullco.Abstractions.NullcoMetrics.QueryDuration.Record(__nullcoElapsed, __nullcoMetricTags);");
                writer.WriteLine("global::Nullco.Abstractions.NullcoMetrics.QueriesTotal.Add(1, __nullcoMetricTags);");
                // ILogger emit (opt-in / 段階 3): delegate 名は method ごとに <c>__NullcoLog_&lt;MethodName&gt;</c>。
                // RepositoryEmitter 側で delegate を宣言し、 ここでは call site だけ emit する。
                if (obs.LoggerFieldName is { } loggerField)
                {
                    writer.Write("__NullcoLog_").Write(RepositoryEmitter.SanitizeIdent(method.MethodName)).Write("(").Write(loggerField)
                          .Write(", ").Write(EscapeStringLiteral(obs.ContainingClassName ?? string.Empty))
                          .Write(", ").Write(EscapeStringLiteral(method.MethodName))
                          .WriteLine(", __nullcoElapsed, null);");
                }
            }
            if (!emitCatch)
            {
                // AsyncEnumerable では catch が出せないので、 finally 内で error 経路を別途記録する。
                // (try 内で例外が発生したらここに来るが、 catch が無いので __nullcoErr は false のまま。
                //  従って例外時は finally の "成功時" 経路に入らない設計。 errors counter は計上しない。)
            }
        }
    }

    /// <summary>
    /// Activity / Metrics 経路ありの場合、 サブ Emit* 内で body を <c>try { ... }</c> で囲むかどうか。
    /// 戻り値が true の場合は EmitObservabilityPreambleAndTryOpen / BeginBlock + 本体 + EmitObservabilityCatchAndFinally の
    /// 3 段構成を、 false の場合は素の本体だけを emit する。
    /// </summary>
    private static bool ShouldEmitObservability(NullcoBuildOptions options) => options.EmitObservability;

    /// <summary>
    /// Activity / Metrics の wrapping (preamble + try {...} catch {...} finally {...}) を method body に被せる。
    /// <paramref name="body"/> は try ブロック内の本体を emit するデリゲート。
    /// observability が無効なら body をそのまま素朴に呼ぶ。
    /// </summary>
    private static void WrapWithObservability(
        IndentedWriter writer,
        QueryMethodModel method,
        ObservabilityContext obs,
        NullcoBuildOptions options,
        bool allowCatch,
        System.Action body)
    {
        if (!options.EmitObservability)
        {
            body();
            return;
        }
        EmitObservabilityPreambleAndTryOpen(writer, method, obs, options);
        using (writer.BeginBlock())
        {
            body();
        }
        EmitObservabilityCatchAndFinally(writer, method, options, obs, emitCatch: allowCatch);
    }

    /// <summary>
    /// cmd.CommandText 確定後に <c>db.statement</c> tag を emit する (MSBuild NullcoEmitSqlInActivity=false なら no-op)。
    /// EmitObservability=false の場合は activity 自体が無いので no-op。
    /// </summary>
    private static void EmitDbStatementTagIfEnabled(IndentedWriter writer, NullcoBuildOptions options, string cmdVar)
    {
        if (!options.EmitObservability) return;
        if (!options.EmitSqlInActivity) return;
        writer.Write("__nullcoActivity?.SetTag(\"db.statement\", ").Write(cmdVar).WriteLine(".CommandText);");
    }

    /// <summary>
    /// SP 経路と通常 SQL で SQL 操作 verb を抽出する。 SP の場合は "EXEC"、 通常 SQL は SQL 先頭 token を大文字化して返す。
    /// 解析できない場合は "OTHER"。 OpenTelemetry の <c>db.operation</c> tag に詰める。
    /// </summary>
    private static string ExtractSqlOperation(QueryMethodModel method)
    {
        if (method.IsStoredProcedure) return "EXEC";
        var sql = method.Sql;
        if (string.IsNullOrEmpty(sql)) return "OTHER";
        var i = 0;
        while (i < sql.Length && char.IsWhiteSpace(sql[i])) i++;
        var start = i;
        while (i < sql.Length && (char.IsLetter(sql[i]) || sql[i] == '_')) i++;
        if (i == start) return "OTHER";
        return sql.Substring(start, i - start).ToUpperInvariant();
    }

    /// <summary>
    /// 識別子として使うために non-letter/digit/underscore を _ に置換する。 method 名は通常 C# 識別子なので
    /// そのまま使える想定だが、 safety guard で sanitize する (将来の identifier-like ASCII 拡張のため)。
    /// </summary>
    private static string EscapeIdent(string ident)
    {
        var sb = new StringBuilder(ident.Length);
        for (var i = 0; i < ident.Length; i++)
        {
            var c = ident[i];
            sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        }
        return sb.ToString();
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
        if (et is "bool" or "System.Boolean")
        {
            // v4: 更新系 SQL の bool は「1 行以上変更したか」。 SELECT や WITH は従来どおり値として読む
            return ExtractSqlOperation(method) is "INSERT" or "UPDATE" or "DELETE" or "MERGE"
                && !SqlTokenizer.ContainsReturning(GetCachedTokens(method));
        }
        if (et is not ("int" or "long"))
        {
            return false;
        }
        // v3.4 PR#24: SELECT 始まり、 もしくは PostgreSql の `... RETURNING ...` を含む場合は
        // result set があるので ExecuteScalar 経路 (= !IsRowCountScalar) に流す。
        // N-4 cache 健全性: token 列を一度だけ走査するため cache 済 tokens を利用する。
        var tokens = GetCachedTokens(method);
        if (SqlTokenizer.StartsWithSelect(tokens))
        {
            return false;
        }
        if (SqlTokenizer.ContainsReturning(tokens))
        {
            return false;
        }
        return true;
    }

    // v3.2 PR#10: StartsWith/EndsWith/Contains 述語の wrap 変数を method body 冒頭で emit する。
    // 例: var wrapNameStartsWith = (name ?? "") + "%"; (v3.4 hotfix-B 以降は letter 始まり、 Oracle bind 名規則準拠)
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
    private static void EmitScalar(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, string? factoryMemberName, string awaitSuffix, NullcoBuildOptions options, ObservabilityContext obs)
    {
        var isAsync = method.ReturnShape.IsAsync;
        var ctVar = method.CancellationTokenParamName ?? "default(global::System.Threading.CancellationToken)";
        var elementType = FormatScalarReturnType(method.ReturnShape.ElementType);
        var isNullable = method.ReturnShape.IsNullable;

        EmitSignature(writer, method);
        using (writer.BeginBlock())
        {
            WrapWithObservability(writer, method, obs, options, allowCatch: true, () =>
            {
                EmitFactoryPreamble(writer, factoryMemberName, isAsync);
                EmitDerivedWrapPreamble(writer, method);
                EmitCommandSetup(writer, method, dialect, connection, isAsync, options);
                EmitDbStatementTagIfEnabled(writer, options, "cmd");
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
            });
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
    private static void EmitNonQuery(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, string? factoryMemberName, bool hasReturn, string awaitSuffix, NullcoBuildOptions options, ObservabilityContext obs)
    {
        var isAsync = method.ReturnShape.IsAsync;
        var ctVar = method.CancellationTokenParamName ?? "default(global::System.Threading.CancellationToken)";
        var emitObs = options.EmitObservability;
        var isBool = hasReturn && method.ReturnShape.ElementType is "bool" or "System.Boolean";

        EmitSignature(writer, method);
        using (writer.BeginBlock())
        {
            WrapWithObservability(writer, method, obs, options, allowCatch: true, () =>
            {
                EmitFactoryPreamble(writer, factoryMemberName, isAsync);
                EmitDerivedWrapPreamble(writer, method);
                EmitCommandSetup(writer, method, dialect, connection, isAsync, options);
                EmitDbStatementTagIfEnabled(writer, options, "cmd");
                EmitOpenConnection(writer, connection, isAsync, ctVar, awaitSuffix);

                if (isAsync)
                {
                    if (hasReturn)
                    {
                        var elementType = FormatScalarReturnType(method.ReturnShape.ElementType);
                        writer.Write("var __result = await cmd.ExecuteNonQueryAsync(").Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");
                        if (emitObs)
                        {
                            writer.WriteLine("__nullcoActivity?.SetTag(\"nullco.rows.affected\", __result);");
                        }
                        writer.WriteLine(isBool ? "return __result > 0;" : "return (" + elementType + ")__result;");
                    }
                    else
                    {
                        if (emitObs)
                        {
                            writer.Write("var __result = await cmd.ExecuteNonQueryAsync(").Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");
                            writer.WriteLine("__nullcoActivity?.SetTag(\"nullco.rows.affected\", __result);");
                        }
                        else
                        {
                            writer.Write("await cmd.ExecuteNonQueryAsync(").Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");
                        }
                    }
                }
                else
                {
                    if (hasReturn)
                    {
                        if (emitObs)
                        {
                            writer.WriteLine("var __result = cmd.ExecuteNonQuery();");
                            writer.WriteLine("__nullcoActivity?.SetTag(\"nullco.rows.affected\", __result);");
                            writer.WriteLine(isBool ? "return __result > 0;" : "return __result;");
                        }
                        else
                        {
                            writer.WriteLine(isBool ? "return cmd.ExecuteNonQuery() > 0;" : "return cmd.ExecuteNonQuery();");
                        }
                    }
                    else
                    {
                        if (emitObs)
                        {
                            writer.WriteLine("var __result = cmd.ExecuteNonQuery();");
                            writer.WriteLine("__nullcoActivity?.SetTag(\"nullco.rows.affected\", __result);");
                        }
                        else
                        {
                            writer.WriteLine("cmd.ExecuteNonQuery();");
                        }
                    }
                }
            });
        }
    }

    private static string FormatScalarReturnType(string elementType)
    {
        // ElementType は ReturnShapeAnalyzer の FormatType によって "int" / "string" / "Sample.Foo" のいずれか
        return IsPrimitiveTypeKeyword(elementType) ? elementType : "global::" + elementType;
    }

    // ---------- SingleEntity ----------
    private static void EmitSingleEntity(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, string? factoryMemberName, string awaitSuffix, NullcoBuildOptions options, ObservabilityContext obs)
    {
        var entity = method.Entity!.Value;
        var isAsync = method.ReturnShape.IsAsync;
        var ctVar = method.CancellationTokenParamName ?? "default(global::System.Threading.CancellationToken)";

        EmitSignature(writer, method);

        using (writer.BeginBlock())
        {
            WrapWithObservability(writer, method, obs, options, allowCatch: true, () =>
            {
                EmitFactoryPreamble(writer, factoryMemberName, isAsync);
                EmitOrderByWarnings(writer, method, options, obs);
                EmitDerivedWrapPreamble(writer, method);
                EmitCommandSetup(writer, method, dialect, connection, isAsync, options);
                EmitDbStatementTagIfEnabled(writer, options, "cmd");
                EmitOpenConnection(writer, connection, isAsync, ctVar, awaitSuffix);

                if (method.ReturnsAggregate)
                {
                    EmitMaterializeAggregates(writer, "__result", connection, isAsync, ctVar, awaitSuffix);
                    writer.WriteLine("return __result.Count == 0 ? null : __result[0];");
                    return;
                }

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

                EmitOrdinalDeclarations(writer, entity, options.IsCustomNamingConvention);

                writer.Write("return ");
                ReaderMappingEmitter.Emit(writer, entity, "reader", ctorArgCount: null, dialect, options);
                writer.WriteLine(";");
            });
        }
    }

    // ---------- Collection ----------
    private static void EmitCollection(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, string? factoryMemberName, string awaitSuffix, NullcoBuildOptions options, ObservabilityContext obs)
    {
        var entity = method.Entity!.Value;
        var isAsync = method.ReturnShape.IsAsync;
        var ctVar = method.CancellationTokenParamName ?? "default(global::System.Threading.CancellationToken)";
        var entityFullName = "global::" + entity.TypeFullName;
        var listFullName = "global::System.Collections.Generic.List<" + entityFullName + ">";
        var emitObs = options.EmitObservability;

        EmitSignature(writer, method);

        using (writer.BeginBlock())
        {
            WrapWithObservability(writer, method, obs, options, allowCatch: true, () =>
            {
                EmitFactoryPreamble(writer, factoryMemberName, isAsync);
                EmitOrderByWarnings(writer, method, options, obs);
                EmitDerivedWrapPreamble(writer, method);
                EmitCommandSetup(writer, method, dialect, connection, isAsync, options);
                EmitDbStatementTagIfEnabled(writer, options, "cmd");
                EmitOpenConnection(writer, connection, isAsync, ctVar, awaitSuffix);

                if (method.ReturnsAggregate)
                {
                    EmitMaterializeAggregates(writer, "__result", connection, isAsync, ctVar, awaitSuffix);
                    if (emitObs)
                    {
                        writer.WriteLine("__nullcoActivity?.SetTag(\"nullco.row.count\", __result.Count);");
                    }
                    writer.WriteLine("return __result;");
                    return;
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

                writer.Write("var __result = new ").Write(listFullName).WriteLine("();");
                EmitOrdinalDeclarations(writer, entity, options.IsCustomNamingConvention);
                ReaderMappingEmitter.EmitCollectionLoop(writer, entity, "reader", "__result", isAsync, isAsync ? ctVar : null, dialect, awaitSuffix, options);
                if (emitObs)
                {
                    writer.WriteLine("__nullcoActivity?.SetTag(\"nullco.row.count\", __result.Count);");
                }
                writer.WriteLine("return __result;");
            });
        }
    }

    // ---------- Page<T> (二段クエリ: COUNT subquery + SELECT with dialect LIMIT/OFFSET) ----------
    private static void EmitPage(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, string? factoryMemberName, string awaitSuffix, NullcoBuildOptions options, ObservabilityContext obs)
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
        var dynamic = rewrite.HasInClauseExpansion || rewrite.HasStructuralFragment || rewrite.HasDynamicWhere || IsCustomNamingActive(options);
        var emitObs = options.EmitObservability;

        EmitSignature(writer, method);
        using (writer.BeginBlock())
        {
            WrapWithObservability(writer, method, obs, options, allowCatch: true, () =>
            {
            EmitFactoryPreamble(writer, factoryMemberName, isAsync);
            EmitOrderByWarnings(writer, method, options, obs);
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
                EmitPageCommandText(writer, method, rewrite, dynamic, dialect, options, wrapAsCount: true, appendLimitOffset: false);
                EmitTransaction(writer, method.TransactionParamName);
                if (rewrite.HasDynamicWhere)
                {
                    EmitDynamicAwareParameterBinding(writer, method, dialect, "cmd", options);
                }
                else
                {
                    ParameterBindingEmitter.Emit(writer, FilterBindableParameters(method.Parameters), dialect, "cmd", options);
                }
                if (rewrite.HasInClauseExpansion)
                {
                    EmitInClauseParameterLoop(writer, method, rewrite, dialect);
                }
                EmitBindByName(writer, method, dialect);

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
                EmitPageCommandText(writer, method, rewrite, dynamic, dialect, options, wrapAsCount: false, appendLimitOffset: pageSizeParam is not null);
                // Page<T> は COUNT + SELECT の二段クエリだが、 ユーザー視点では SELECT が代表的。
                // db.statement tag は SELECT 側の cmd.CommandText を採用する (CTO 軽微判断)。
                EmitDbStatementTagIfEnabled(writer, options, "cmd");
                EmitTransaction(writer, method.TransactionParamName);
                if (rewrite.HasDynamicWhere)
                {
                    EmitDynamicAwareParameterBinding(writer, method, dialect, "cmd", options);
                }
                else
                {
                    ParameterBindingEmitter.Emit(writer, FilterBindableParameters(method.Parameters), dialect, "cmd", options);
                }
                if (rewrite.HasInClauseExpansion)
                {
                    EmitInClauseParameterLoop(writer, method, rewrite, dialect);
                }
                EmitBindByName(writer, method, dialect);

                if (method.ReturnsAggregate)
                {
                    EmitMaterializeAggregates(writer, "__aggregates", connection, isAsync, ctVar, awaitSuffix);
                    writer.WriteLine("__items.AddRange(__aggregates);");
                }
                else
                {
                    if (isAsync)
                    {
                        writer.Write("await using var reader = await cmd.ExecuteReaderAsync(")
                              .Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");
                    }
                    else
                    {
                        writer.WriteLine("using var reader = cmd.ExecuteReader();");
                    }
                    EmitOrdinalDeclarations(writer, entity, options.IsCustomNamingConvention);
                    ReaderMappingEmitter.EmitCollectionLoop(writer, entity, "reader", "__items", isAsync, isAsync ? ctVar : null, dialect, awaitSuffix, options);
                }
            }

            // ---- Page<T> 構築 ----
            var pageSizeArg = pageSizeParam is null ? "default(int?)" : "(int?)" + pageSizeParam;
            var pageIndexArg = pageIndexParam is null ? "default(int?)" : "(int?)" + pageIndexParam;
            if (emitObs)
            {
                writer.WriteLine("__nullcoActivity?.SetTag(\"nullco.row.count\", __items.Count);");
                writer.WriteLine("__nullcoActivity?.SetTag(\"nullco.page.total\", __total);");
            }
            writer.Write("return new global::Nullco.Abstractions.Page<").Write(entityFullName).Write(">(__items, __total, ")
                  .Write(pageSizeArg).Write(", ").Write(pageIndexArg).WriteLine(");");
            });
        }
    }

    /// <summary>
    /// Page<T> 用の cmd.CommandText 構築。 動的 SQL なら __sb で組み立てた値を、
    /// 静的なら文字列リテラルを cmd.CommandText に代入する。 wrapAsCount = true なら
    /// COUNT(*) FROM (...) AS __nullco_count_q で包む (dialect が SubqueryAliasUsesAs = false
    /// を返す場合は AS を省略、 Oracle 用 hotfix-A)。 appendLimitOffset = true なら
    /// 末尾に " LIMIT N OFFSET M" を付加する。
    /// </summary>
    private static void EmitPageCommandText(
        IndentedWriter writer,
        QueryMethodModel method,
        SqlRewriteResult rewrite,
        bool dynamic,
        IDialect dialect,
        NullcoBuildOptions options,
        bool wrapAsCount,
        bool appendLimitOffset)
    {
        // v3.4 hotfix-A: Oracle は subquery alias の前に AS を許容しない (ORA-03048)。
        // SubqueryAliasUsesAs = false の dialect では "AS " を省略する。
        // 同時に Oracle は unquoted identifier がアンダースコア始まり ("__nullco_count_q") を
        // 許容しない (ORA-00911) ため、 dialect.QuoteIdentifier で wrap してアンダースコア始まりを
        // 通す。 SubqueryAliasUsesAs を Oracle 固有 hotfix の判定軸として AS 省略 + alias quote を
        // 同時に切り替える (CTO 軽微判断、 ORA-00911 を踏んだため hotfix-A 範囲を一段拡張)。
        var aliasKeyword = dialect.SubqueryAliasUsesAs ? "AS " : string.Empty;
        var aliasName = dialect.SubqueryAliasUsesAs ? "__nullco_count_q" : dialect.QuoteIdentifier("__nullco_count_q");
        // closeAndAlias は subquery 閉じ括弧 + (AS) + alias 名 (例: `) AS __nullco_count_q` or `) "__nullco_count_q"`)。
        var closeAndAlias = ") " + aliasKeyword + aliasName;

        if (dynamic)
        {
            EmitDynamicSqlSetup(writer, method, rewrite, dialect, options);
            string assigned;
            if (wrapAsCount)
            {
                // closeAndAlias は生 SQL fragment。 C# string literal に埋めるため
                // EscapeStringLiteral で dquote をエスケープする。
                assigned = "\"SELECT COUNT(*) FROM (\" + __sb.ToString() + " + EscapeStringLiteral(closeAndAlias);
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
                var countSql = "SELECT COUNT(*) FROM (" + innerSql + closeAndAlias;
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
    private static void EmitAsyncEnumerable(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, string? factoryMemberName, string awaitSuffix, NullcoBuildOptions options, ObservabilityContext obs)
    {
        var entity = method.Entity!.Value;
        var ctVar = method.CancellationTokenParamName ?? "default(global::System.Threading.CancellationToken)";
        var emitObs = options.EmitObservability;

        EmitSignature(writer, method);

        using (writer.BeginBlock())
        {
            // CTO 軽微判断: yield return が try/catch 内不可なため、 AsyncEnumerable は try/finally のみで囲む。
            // 例外時の QueriesErrors / SetStatus(Error) は emit しない (catch 不可)。
            WrapWithObservability(writer, method, obs, options, allowCatch: false, () =>
            {
                EmitFactoryPreamble(writer, factoryMemberName, isAsync: true);
                EmitOrderByWarnings(writer, method, options, obs);
                EmitDerivedWrapPreamble(writer, method);
                EmitCommandSetup(writer, method, dialect, connection, isAsync: true, options);
                EmitDbStatementTagIfEnabled(writer, options, "cmd");
                EmitOpenConnection(writer, connection, isAsync: true, ctVar, awaitSuffix);

                if (method.ReturnsAggregate)
                {
                    EmitMaterializeAggregates(writer, "__result", connection, isAsync: true, ctVar, awaitSuffix);
                    if (emitObs)
                    {
                        writer.WriteLine("__nullcoActivity?.SetTag(\"nullco.row.count\", __result.Count);");
                    }
                    writer.WriteLine("foreach (var __item in __result) yield return __item;");
                    return;
                }

                writer.Write("await using var reader = await cmd.ExecuteReaderAsync(")
                      .Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");

                EmitOrdinalDeclarations(writer, entity, options.IsCustomNamingConvention);
                if (emitObs)
                {
                    // yield return ごとに行数をカウント (= 最終的に消費された行数)
                    writer.WriteLine("long __nullcoRowCount = 0;");
                }

                writer.Write("while (await reader.ReadAsync(").Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(")");
                using (writer.BeginBlock())
                {
                    if (emitObs)
                    {
                        writer.WriteLine("__nullcoRowCount++;");
                    }
                    writer.Write("yield return ");
                    ReaderMappingEmitter.Emit(writer, entity, "reader", ctorArgCount: null, dialect, options);
                    writer.WriteLine(";");
                }
                if (emitObs)
                {
                    writer.WriteLine("__nullcoActivity?.SetTag(\"nullco.row.count\", __nullcoRowCount);");
                }
            });
        }
    }

    /// <summary>
    /// v4: 手書き SQL の結果を集約として読む。 関連の読み込みに同じ connection を使うため、 先に全行を読み切る。
    /// </summary>
    private static void EmitMaterializeAggregates(IndentedWriter writer, string resultVar, string connection, bool isAsync, string ctVar, string awaitSuffix)
    {
        writer.Write("var ").Write(resultVar).WriteLine(isAsync
            ? " = await Aggregates.MaterializeAsync(" + connection + ", await cmd.ExecuteReaderAsync(" + ctVar + ")" + awaitSuffix + ", " + ctVar + ")" + awaitSuffix + ";"
            : " = Aggregates.Materialize(" + connection + ", cmd.ExecuteReader());");
    }

    /// <summary>v4: 進行中の NullcoTransaction があれば参加し、 引数で渡された transaction があればそちらを優先する。</summary>
    private static void EmitTransaction(IndentedWriter writer, string? transactionParameter)
    {
        writer.WriteLine("global::Nullco.Abstractions.NullcoTransaction.Enlist(cmd);");
        if (transactionParameter is not null)
        {
            writer.Write("if (").Write(transactionParameter).Write(" is not null) cmd.Transaction = ").Write(transactionParameter).WriteLine(";");
        }
    }

    // ---------- Command 構築 (IN 句展開 + 動的 SQL + パラメータバインド + Transaction) ----------
    private static void EmitCommandSetup(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, bool isAsync, NullcoBuildOptions options)
    {
        var usingPrefix = isAsync ? "await using" : "using";

        // v3.2 PR#14: Stored Procedure 経路。 SQL 解析・動的 SQL を完全にスキップして、
        // SP 名を直接 CommandText に代入 + CommandType = StoredProcedure に切り替える。
        if (method.IsStoredProcedure)
        {
            writer.Write(usingPrefix).Write(" var cmd = ").Write(connection).WriteLine(".CreateCommand();");
            writer.Write("cmd.CommandText = ").Write(EscapeStringLiteral(method.StoredProcedureName ?? method.Sql)).WriteLine(";");
            writer.WriteLine("cmd.CommandType = global::System.Data.CommandType.StoredProcedure;");
            EmitTransaction(writer, method.TransactionParamName);
            ParameterBindingEmitter.Emit(writer, FilterBindableParameters(method.Parameters), dialect, "cmd", options);
            return;
        }

        var rewrite = SqlRewriter.Analyze(method.Sql, GetCachedTokens(method), method.Parameters);
        var dynamic = rewrite.HasInClauseExpansion || rewrite.HasStructuralFragment || rewrite.HasDynamicWhere || IsCustomNamingActive(options);

        if (dynamic)
        {
            EmitDynamicSqlSetup(writer, method, rewrite, dialect, options);
            writer.Write(usingPrefix).Write(" var cmd = ").Write(connection).WriteLine(".CreateCommand();");
            writer.WriteLine("cmd.CommandText = __sb.ToString();");
        }
        else
        {
            writer.Write(usingPrefix).Write(" var cmd = ").Write(connection).WriteLine(".CreateCommand();");
            writer.Write("cmd.CommandText = ").Write(EscapeStringLiteral(method.Sql)).WriteLine(";");
        }

        EmitTransaction(writer, method.TransactionParamName);

        // v3.2 PR#13: 動的 WHERE 経由のパラメータ binding は if 条件と一致させる (CTO 軽微判断)。
        // → If block 内の placeholder は、 元 method parameter が null/false 等で句スキップされた場合 bind しない。
        // 実装: 動的 WHERE の場合は ParameterBindingEmitter を条件付きラップで emit する。
        if (rewrite.HasDynamicWhere)
        {
            EmitDynamicAwareParameterBinding(writer, method, dialect, "cmd", options);
        }
        else
        {
            // スカラーパラメータ (structural fragment は除外)
            ParameterBindingEmitter.Emit(writer, FilterBindableParameters(method.Parameters), dialect, "cmd", options);
        }

        // IN 句展開のパラメータループ
        if (rewrite.HasInClauseExpansion)
        {
            EmitInClauseParameterLoop(writer, method, rewrite, dialect);
        }
        EmitBindByName(writer, method, dialect);
    }

    /// <summary>ODP.NET は既定で parameter を追加順に対応させるため、 名前で対応させる。 引数の順序や、 同じ名前を 2 回使う SQL に影響されなくなる。</summary>
    private static void EmitBindByName(IndentedWriter writer, QueryMethodModel method, IDialect dialect)
    {
        if (dialect is OracleDialect && FilterBindableParameters(method.Parameters).Any(static p => p.Kind is ParameterKind.Scalar or ParameterKind.Poco or ParameterKind.InClauseCollection))
        {
            writer.WriteLine("global::Nullco.Abstractions.NullcoDbCommand.BindByName(cmd);");
        }
    }

    // ---------- MultipleResultSetTuple (SP の複数 result set) ----------
    private static void EmitMultipleResultSetTuple(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, string? factoryMemberName, string awaitSuffix, NullcoBuildOptions options, ObservabilityContext obs)
    {
        var isAsync = method.ReturnShape.IsAsync;
        var ctVar = method.CancellationTokenParamName ?? "default(global::System.Threading.CancellationToken)";
        var usingPrefix = isAsync ? "await using" : "using";
        var elementTypes = method.ReturnShape.MultipleResultSetElementTypes;

        EmitSignature(writer, method);
        using (writer.BeginBlock())
        {
            WrapWithObservability(writer, method, obs, options, allowCatch: true, () =>
            {
                EmitFactoryPreamble(writer, factoryMemberName, isAsync);
                EmitCommandSetup(writer, method, dialect, connection, isAsync, options);
                EmitDbStatementTagIfEnabled(writer, options, "cmd");
                EmitOpenConnection(writer, connection, isAsync, ctVar, awaitSuffix);

                if (isAsync)
                {
                    writer.Write(usingPrefix).Write(" var reader = await cmd.ExecuteReaderAsync(")
                          .Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");
                }
                else
                {
                    writer.Write(usingPrefix).Write(" var reader = cmd.ExecuteReader();").WriteLine();
                }

                // 各 result set を読み出して __r0, __r1, ..., __rN-1 へ格納
                // MultipleResultSetEntities が parser 段で解析済 (空 fallback あり)。 長さは elementTypes と一致。
                for (var i = 0; i < elementTypes.Length; i++)
                {
                    var entityFqName = elementTypes[i];
                    var entity = i < method.MultipleResultSetEntities.Length
                        ? method.MultipleResultSetEntities[i]
                        : CreatePlaceholderEntity(entityFqName);
                    var entityFullName = "global::" + entity.TypeFullName;
                    var listFullName = "global::System.Collections.Generic.List<" + entityFullName + ">";

                    if (i > 0)
                    {
                        if (isAsync)
                        {
                            writer.Write("await reader.NextResultAsync(").Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");
                        }
                        else
                        {
                            writer.WriteLine("reader.NextResult();");
                        }
                    }
                    writer.Write("var __r").Write(i.ToString(System.Globalization.CultureInfo.InvariantCulture))
                          .Write(" = new ").Write(listFullName).WriteLine("();");

                    // ordinal 解決と read loop は ReaderMappingEmitter.EmitCollectionLoop を使うが、
                    // EmitOrdinalDeclarations が「o0..oN を 1 行で」生成する仕様なので、 各 result set 毎にスコープを分けて衝突回避する。
                    using (writer.BeginBlock())
                    {
                        EmitOrdinalDeclarations(writer, entity, options.IsCustomNamingConvention);
                        ReaderMappingEmitter.EmitCollectionLoop(
                            writer,
                            entity,
                            "reader",
                            "__r" + i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            isAsync,
                            isAsync ? ctVar : null,
                            dialect,
                            awaitSuffix,
                            options);
                    }
                }

                // return (__r0, __r1, ...)
                writer.Write("return (");
                for (var i = 0; i < elementTypes.Length; i++)
                {
                    if (i > 0) writer.Write(", ");
                    writer.Write("__r").Write(i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                writer.WriteLine(");");
            });
        }
    }

    /// <summary>
    /// v3.2 PR#14: tuple 各 element に対応する entity を解析できなかった場合の最小限の placeholder。
    /// EntityConstructionMode.PositionalRecord で 0 カラムの shape を作る → ReaderMappingEmitter は
    /// 0 引数 ctor を呼ぶ emit となるため、 実用は要 entity 解析。 ここでは型エラー無し emit を主眼とする。
    /// </summary>
    private static EntityShapeModel CreatePlaceholderEntity(string fqName)
    {
        return new EntityShapeModel(
            TypeFullName: fqName,
            ConstructionMode: EntityConstructionMode.PositionalRecord,
            Columns: EquatableArray<EntityColumnBinding>.Empty);
    }

    /// <summary>
    /// v3.2 PR#13: Custom NamingConvention が有効か (MSBuild NullcoNamingConvention=Custom:Ns.Type)。
    /// 有効の場合は column/table 名展開を runtime SQL 構築化する。
    /// </summary>
    private static bool IsCustomNamingActive(NullcoBuildOptions options)
        => options.IsCustomNamingConvention;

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

    /// <summary>v4: ORDER BY {@name} に実行時の文字列が渡されたとき、 対応する列が無ければ logger に警告する。</summary>
    private static void EmitOrderByWarnings(IndentedWriter writer, QueryMethodModel method, NullcoBuildOptions options, ObservabilityContext obs)
    {
        if (obs.LoggerFieldName is not { } logger || method.Entity is not { } entity || OrderByText.HasUnknownColumns(method.Sql)
            || (options.IsCustomNamingConvention && !method.ReturnsAggregate))
        {
            return;
        }
        var warned = new HashSet<string>();
        foreach (var placeholder in SqlRewriter.Analyze(method.Sql, GetCachedTokens(method), method.Parameters).StructuralFragments)
        {
            if (!OrderByText.IsColumnPosition(method.Sql, placeholder.Position) || !warned.Add(placeholder.ParamName))
            {
                continue;
            }
            var known = new SortedSet<string>(OrderByText.NamesIn(method.Sql), System.StringComparer.OrdinalIgnoreCase);
            if (!method.ReturnsAggregate)
            {
                foreach (var column in entity.Columns) known.Add(column.ColumnName);
            }
            writer.WriteLine("global::Nullco.Abstractions.OrderByFragment.WarnIfUnknown(" + logger + ", " + EscapeStringLiteral(method.MethodName) + ", "
                + placeholder.ParamName + ", " + EscapeStringLiteral(string.Join("\n", known)) + (method.ReturnsAggregate ? ", Aggregates.ColumnNames" : string.Empty) + ");");
        }
    }

    private static void EmitDynamicSqlSetup(IndentedWriter writer, QueryMethodModel method, SqlRewriteResult rewrite, IDialect dialect, NullcoBuildOptions options)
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

        writer.WriteLine("var __sb = new global::System.Text.StringBuilder();");

        if (rewrite.HasDynamicWhere)
        {
            EmitDynamicWhereTemplate(writer, method, rewrite, dialect);
        }
        else
        {
            EmitStaticSqlWithEdits(writer, method.Sql, rewrite, dialect);
        }
    }

    /// <summary>
    /// 静的 SQL を IN 句 expansion / structural fragment の編集点で分割して StringBuilder に積む。
    /// </summary>
    private static void EmitStaticSqlWithEdits(IndentedWriter writer, string sql, SqlRewriteResult rewrite, IDialect dialect)
    {
        var cursor = 0;
        var edits = BuildSortedEdits(rewrite);
        foreach (var edit in edits)
        {
            var prefix = sql.Substring(cursor, edit.Position - cursor);
            if (edit.Kind == DynamicEditKind.InClause)
            {
                EmitSbAppendWithSentinels(writer, prefix + "IN (");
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
                if (prefix.Length > 0)
                {
                    EmitSbAppendWithSentinels(writer, prefix);
                }
                writer.Write("__sb.Append(").Write(edit.ParamName).WriteLine(");");
            }
            cursor = edit.Position + edit.OriginalLength;
        }
        if (cursor < sql.Length)
        {
            var suffix = sql.Substring(cursor);
            EmitSbAppendWithSentinels(writer, suffix);
        }
    }

    /// <summary>
    /// v3.2 PR#13: Custom NamingConvention sentinel を含む可能性のある SQL 断片を __sb に Append する。
    /// sentinel が無ければ素の literal Append、 あれば
    /// <c>__sb.Append("prefix").Append(__nullcoQuoteOpen).Append(__nullcoNaming.Convert("Member")).Append(__nullcoQuoteClose).Append("suffix");</c>
    /// 形式に展開する。 改行は避けるため 1 行に詰める。
    /// </summary>
    private static void EmitSbAppendWithSentinels(IndentedWriter writer, string fragment)
    {
        if (string.IsNullOrEmpty(fragment)) return;
        var parts = SplitSentinels(fragment);
        if (parts.Count == 1 && parts[0].IsLiteral)
        {
            writer.Write("__sb.Append(").Write(EscapeStringLiteral(parts[0].Value)).WriteLine(");");
            return;
        }
        writer.Write("__sb");
        foreach (var p in parts)
        {
            if (p.IsLiteral)
            {
                if (p.Value.Length == 0) continue;
                writer.Write(".Append(").Write(EscapeStringLiteral(p.Value)).Write(")");
            }
            else if (p.SentinelTag == "COL")
            {
                writer.Write(".Append(__nullcoQuoteOpen).Append(__nullcoNaming.Convert(").Write(EscapeStringLiteral(p.Value)).Write(")).Append(__nullcoQuoteClose)");
            }
            else // TBL
            {
                writer.Write(".Append(__nullcoQuoteOpen).Append(__nullcoNaming.Convert(").Write(EscapeStringLiteral(p.Value)).Write(")).Append(__nullcoQuoteClose)");
            }
        }
        writer.WriteLine(";");
    }

    private readonly record struct SentinelPart(bool IsLiteral, string Value, string? SentinelTag);

    /// <summary>
    /// SQL 断片を sentinel 区切りで <see cref="SentinelPart"/> 列に分解する。
    /// sentinel 形式: COL:MemberName / TBL:ClassName。
    /// </summary>
    private static System.Collections.Generic.List<SentinelPart> SplitSentinels(string fragment)
    {
        var list = new System.Collections.Generic.List<SentinelPart>();
        if (string.IsNullOrEmpty(fragment))
        {
            return list;
        }
        var openChar = Parsing.MethodNameQueryParser.NamingSentinelOpen;
        var closeChar = Parsing.MethodNameQueryParser.NamingSentinelClose;
        var cursor = 0;
        while (cursor < fragment.Length)
        {
            var openIdx = fragment.IndexOf(openChar, cursor);
            if (openIdx < 0)
            {
                list.Add(new SentinelPart(IsLiteral: true, Value: fragment.Substring(cursor), SentinelTag: null));
                break;
            }
            if (openIdx > cursor)
            {
                list.Add(new SentinelPart(IsLiteral: true, Value: fragment.Substring(cursor, openIdx - cursor), SentinelTag: null));
            }
            var closeIdx = fragment.IndexOf(closeChar, openIdx + 1);
            if (closeIdx < 0)
            {
                // 不正 sentinel (閉じが無い): 残り全部を literal として扱う
                list.Add(new SentinelPart(IsLiteral: true, Value: fragment.Substring(openIdx), SentinelTag: null));
                break;
            }
            var body = fragment.Substring(openIdx + 1, closeIdx - openIdx - 1);
            string tag;
            string name;
            if (body.StartsWith(Parsing.MethodNameQueryParser.ColumnSentinelTag, System.StringComparison.Ordinal))
            {
                tag = "COL";
                name = body.Substring(Parsing.MethodNameQueryParser.ColumnSentinelTag.Length);
            }
            else if (body.StartsWith(Parsing.MethodNameQueryParser.TableSentinelTag, System.StringComparison.Ordinal))
            {
                tag = "TBL";
                name = body.Substring(Parsing.MethodNameQueryParser.TableSentinelTag.Length);
            }
            else
            {
                // 不明 tag: literal 扱い
                list.Add(new SentinelPart(IsLiteral: true, Value: fragment.Substring(openIdx, closeIdx - openIdx + 1), SentinelTag: null));
                cursor = closeIdx + 1;
                continue;
            }
            list.Add(new SentinelPart(IsLiteral: false, Value: name, SentinelTag: tag));
            cursor = closeIdx + 1;
        }
        return list;
    }

    /// <summary>
    /// v3.2 PR#13 / v3.4 PR#26: 動的 WHERE template (DynamicSqlParser) を StringBuilder に展開する。
    /// Static block はそのまま Append。 If block は <c>if (cond) { Append(then); } else { Append(else); }</c> に変換。
    /// 条件式の C# 化は <see cref="EmitDynamicBoolExpression"/>。
    /// </summary>
    private static void EmitDynamicWhereTemplate(IndentedWriter writer, QueryMethodModel method, SqlRewriteResult rewrite, IDialect dialect)
    {
        var template = DynamicSqlParser.Parse(method.Sql);
        if (template.HasParseError)
        {
            // 通常は QueryMethodParser 段で NULL017 として診断済 (parse 失敗時)。
            // 念のためここでも safe stub (空 SQL) を吐く。
            return;
        }

        for (var i = 0; i < template.Blocks.Count; i++)
        {
            var b = template.Blocks[i];
            if (b.Kind == DynamicBlockKind.Static)
            {
                if (string.IsNullOrEmpty(b.Text)) continue;
                // 静的 block でも IN 句 expansion / structural fragment が含まれうるが、
                // v3.2 範囲では「動的 WHERE と IN/structural の共存」は最小サポートとし、
                // ここでは literal Append (Custom NamingConvention の sentinel は展開する)。
                EmitSbAppendWithSentinels(writer, b.Text);
            }
            else // If
            {
                writer.Write("if (").Write(EmitDynamicBoolExpression(b.BoolExpression!)).WriteLine(")");
                using (writer.BeginBlock())
                {
                    if (!string.IsNullOrEmpty(b.Text))
                    {
                        EmitSbAppendWithSentinels(writer, b.Text);
                    }
                }
                if (b.ElseText is not null)
                {
                    writer.WriteLine("else");
                    using (writer.BeginBlock())
                    {
                        if (b.ElseText.Length > 0)
                        {
                            EmitSbAppendWithSentinels(writer, b.ElseText);
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// 動的 WHERE BoolExpr を C# の if 式に変換する。
    /// 演算子優先順位は C# 準拠 (<c>!</c> &gt; <c>&amp;&amp;</c> &gt; <c>||</c>)。
    /// AST 構造に従い、 子式は <c>( ... )</c> で常に括る安全側方針で emit。
    /// </summary>
    private static string EmitDynamicBoolExpression(BoolExpr expr)
    {
        switch (expr)
        {
            case BoolExprComparison c:
                return EmitDynamicConditionExpression(c.Condition);
            case BoolExprNot n:
                return "!(" + EmitDynamicBoolExpression(n.Operand) + ")";
            case BoolExprAnd a:
                return "(" + EmitDynamicBoolExpression(a.Left) + ") && (" + EmitDynamicBoolExpression(a.Right) + ")";
            case BoolExprOr o:
                return "(" + EmitDynamicBoolExpression(o.Left) + ") || (" + EmitDynamicBoolExpression(o.Right) + ")";
            case BoolExprGroup g:
                return "(" + EmitDynamicBoolExpression(g.Inner) + ")";
            default:
                return "false";
        }
    }

    /// <summary>
    /// 動的 WHERE 条件式 (DynamicCondition) を C# の比較式に変換する。
    /// </summary>
    private static string EmitDynamicConditionExpression(DynamicCondition cond)
    {
        var op = cond.Operator switch
        {
            DynamicComparisonOperator.Equal => "==",
            DynamicComparisonOperator.NotEqual => "!=",
            DynamicComparisonOperator.GreaterThan => ">",
            DynamicComparisonOperator.LessThan => "<",
            DynamicComparisonOperator.GreaterOrEqual => ">=",
            DynamicComparisonOperator.LessOrEqual => "<=",
            _ => "==",
        };
        var right = cond.LiteralKind switch
        {
            DynamicLiteralKind.Null => "null",
            DynamicLiteralKind.Integer => cond.LiteralValue ?? "0",
            DynamicLiteralKind.Boolean => cond.LiteralValue ?? "false",
            DynamicLiteralKind.String => "\"" + EscapeForCSharpStringLiteralBody(cond.LiteralValue ?? string.Empty) + "\"",
            _ => "null",
        };
        return cond.ParamName + " " + op + " " + right;
    }

    private static string EscapeForCSharpStringLiteralBody(string s)
    {
        var sb = new StringBuilder(s.Length);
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
        return sb.ToString();
    }

    /// <summary>
    /// v3.2 PR#13 / v3.4 PR#26: 動的 WHERE 経由の parameter binding。
    /// 静的 SQL 部分の placeholder は無条件 bind (既存挙動)。
    /// {{if}} の then ブロックのみで使われる placeholder は条件 <c>cond</c> で gate。
    /// {{else}} ブロックのみで使われる placeholder は <c>!(cond)</c> で gate。
    /// then と else の両方で使われる場合は <c>(cond) || !(cond)</c> = 常に true なので無条件 bind。
    /// </summary>
    private static void EmitDynamicAwareParameterBinding(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string cmdVar, NullcoBuildOptions options)
    {
        var template = DynamicSqlParser.Parse(method.Sql);
        // placeholder → 出現位置 (Static / If-then / If-else) を収集
        var staticPlaceholders = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
        // {{if}} ブロック単位の出現追跡。 ph → list of (BoolExpr, isElseBranch)
        var ifOccurrences = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<(BoolExpr Expr, bool InElse)>>(System.StringComparer.Ordinal);

        for (var i = 0; i < template.Blocks.Count; i++)
        {
            var b = template.Blocks[i];
            if (b.Kind == DynamicBlockKind.Static)
            {
                if (string.IsNullOrEmpty(b.Text)) continue;
                foreach (var ph in SqlTokenizer.ExtractPlaceholderNames(b.Text))
                {
                    staticPlaceholders.Add(ph);
                }
            }
            else // If
            {
                if (!string.IsNullOrEmpty(b.Text))
                {
                    foreach (var ph in SqlTokenizer.ExtractPlaceholderNames(b.Text))
                    {
                        AddOccurrence(ifOccurrences, ph, b.BoolExpression!, inElse: false);
                    }
                }
                if (!string.IsNullOrEmpty(b.ElseText))
                {
                    foreach (var ph in SqlTokenizer.ExtractPlaceholderNames(b.ElseText!))
                    {
                        AddOccurrence(ifOccurrences, ph, b.BoolExpression!, inElse: true);
                    }
                }
            }
        }

        foreach (var p in FilterBindableParameters(method.Parameters))
        {
            // structural fragment / page magic / collection は元の経路任せ。
            if (p.IsStructuralFragment || p.IsPageMagicArg) continue;
            if (p.Kind == ParameterKind.InClauseCollection) continue;

            // Poco の場合は p.ExpandedProperties の各 SqlName を見て個別に gate を判定する
            // が、 v3.2 範囲では Poco × 動的 WHERE は要件範囲外 (CTO 軽微判断: Scalar gate のみ)。
            if (p.Kind == ParameterKind.Poco)
            {
                ParameterBindingEmitter.Emit(writer, new[] { p }, dialect, cmdVar, options);
                continue;
            }

            if (staticPlaceholders.Contains(p.Name))
            {
                ParameterBindingEmitter.Emit(writer, new[] { p }, dialect, cmdVar, options);
                continue;
            }

            if (ifOccurrences.TryGetValue(p.Name, out var occList) && occList.Count > 0)
            {
                var gate = BuildBindingGateExpression(occList);
                if (gate is null)
                {
                    // gate なし (常に true 相当) — 無条件 bind
                    ParameterBindingEmitter.Emit(writer, new[] { p }, dialect, cmdVar, options);
                }
                else
                {
                    writer.Write("if (").Write(gate).WriteLine(")");
                    using (writer.BeginBlock())
                    {
                        ParameterBindingEmitter.Emit(writer, new[] { p }, dialect, cmdVar, options);
                    }
                }
            }
            else
            {
                // どこにも出現しない (= 純粋に未使用 — NULL005 で別途診断される) → 既存通り bind
                ParameterBindingEmitter.Emit(writer, new[] { p }, dialect, cmdVar, options);
            }
        }
    }

    private static void AddOccurrence(
        System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<(BoolExpr Expr, bool InElse)>> map,
        string ph,
        BoolExpr expr,
        bool inElse)
    {
        if (!map.TryGetValue(ph, out var list))
        {
            list = new System.Collections.Generic.List<(BoolExpr, bool)>();
            map[ph] = list;
        }
        list.Add((expr, inElse));
    }

    /// <summary>
    /// 出現 list から、 「いずれかの出現に対応する gate が成立」 → bind するという OR ゲートを構築する。
    /// 単一の if-then 出現なら <c>(cond)</c>、 else-only なら <c>!(cond)</c>、 then+else 両方なら gate なし (常に true)。
    /// 複数 if ブロックなら OR 連結。
    /// </summary>
    private static string? BuildBindingGateExpression(System.Collections.Generic.List<(BoolExpr Expr, bool InElse)> occurrences)
    {
        // 同一 BoolExpression が then と else 両方で出現するなら常に true なので、 gate 不要を返す。
        // それ以外は per-occurrence の gate を OR 連結。
        var perOccurrenceGates = new System.Collections.Generic.List<string>(occurrences.Count);
        // (Expr identity, hasThen, hasElse) を集約
        var occByExpr = new System.Collections.Generic.List<(BoolExpr Expr, bool HasThen, bool HasElse)>();
        foreach (var (expr, inElse) in occurrences)
        {
            var idx = -1;
            for (var i = 0; i < occByExpr.Count; i++)
            {
                if (ReferenceEquals(occByExpr[i].Expr, expr)) { idx = i; break; }
            }
            if (idx < 0)
            {
                occByExpr.Add((expr, !inElse, inElse));
            }
            else
            {
                var entry = occByExpr[idx];
                occByExpr[idx] = (entry.Expr, entry.HasThen || !inElse, entry.HasElse || inElse);
            }
        }

        foreach (var (expr, hasThen, hasElse) in occByExpr)
        {
            if (hasThen && hasElse)
            {
                // この {{if}} ブロックでは then / else 両方で参照 → 常に bind 対象 → gate 不要
                return null;
            }
            var emitted = EmitDynamicBoolExpression(expr);
            perOccurrenceGates.Add(hasElse ? "!(" + emitted + ")" : "(" + emitted + ")");
        }

        if (perOccurrenceGates.Count == 0) return null;
        if (perOccurrenceGates.Count == 1) return perOccurrenceGates[0];
        return string.Join(" || ", perOccurrenceGates);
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

    private static void EmitInClauseParameterLoop(IndentedWriter writer, QueryMethodModel method, SqlRewriteResult rewrite, IDialect dialect)
    {
        foreach (var exp in rewrite.Expansions)
        {
            writer.Write("for (int i = 0; i < __").Write(exp.ParamName).WriteLine(".Count; i++)");
            using (writer.BeginBlock())
            {
                writer.WriteLine("var p = cmd.CreateParameter();");
                writer.Write("p.ParameterName = \"").Write(dialect.ParameterPrefix).Write(exp.ParamName).WriteLine("_\" + i;");
                if (dialect.ResolveTypeMapping("System.Guid").StorageKind == TypeStorageKind.BlobStored
                    && FindParameter(method, exp.ParamName) is { } list && list.TypeFullName.Contains("System.Guid"))
                {
                    writer.Write("p.Value = __").Write(exp.ParamName).WriteLine("[i] is global::System.Guid guid ? guid.ToByteArray() : (object)global::System.DBNull.Value;");
                }
                else
                {
                    writer.Write("p.Value = (object?)__").Write(exp.ParamName).WriteLine("[i] ?? global::System.DBNull.Value;");
                }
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
            case ReturnShapeKind.MultipleResultSetTuple:
                {
                    // (global::System.Collections.Generic.IReadOnlyList<global::Sample.A>, ...)
                    var tupleType = BuildMultipleResultSetTupleType(method.ReturnShape.MultipleResultSetElementTypes);
                    if (isAsync)
                    {
                        sb.Append("global::System.Threading.Tasks.Task<").Append(tupleType).Append('>');
                    }
                    else
                    {
                        sb.Append(tupleType);
                    }
                }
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

    private static string BuildMultipleResultSetTupleType(EquatableArray<string> elementTypes)
    {
        var sb = new StringBuilder("(");
        for (var i = 0; i < elementTypes.Length; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append("global::System.Collections.Generic.IReadOnlyList<global::").Append(elementTypes[i]).Append('>');
        }
        sb.Append(')');
        return sb.ToString();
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
    }

    private static string FormatParameterType(ParameterModel p)
    {
        if (p.Kind == ParameterKind.InClauseCollection)
        {
            var head = "global::" + p.TypeFullName;
            return p.IsNullable ? head + "?" : head;
        }
        if (p.Kind == ParameterKind.DbParameterRaw)
        {
            // System.Data.Common.DbParameter / 派生 — 常に reference 型なので "?" は IsNullable に従う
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
        => EmitOrdinalDeclarations(writer, entity, isCustomNaming: false);

    private static void EmitOrdinalDeclarations(IndentedWriter writer, EntityShapeModel entity, bool isCustomNaming)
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
            writer.Write("o" + i.ToString(CultureInfo.InvariantCulture));
            if (isCustomNaming && entity.Columns[i].ExplicitColumnName is null)
            {
                // v3.2 PR#13: Custom NamingConvention 経路では runtime convert で column 名を組み立てる。
                // ExplicitColumnName が指定されている場合は user の指定が優先 (literal そのまま)。
                writer.Write(" = reader.GetOrdinal(__nullcoNaming.Convert(\"")
                      .Write(entity.Columns[i].MemberName)
                      .Write("\"))");
            }
            else
            {
                writer.Write(" = reader.GetOrdinal(\"").Write(entity.Columns[i].ColumnName).Write("\")");
            }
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
