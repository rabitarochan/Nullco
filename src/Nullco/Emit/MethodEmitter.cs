using Nullco.Abstractions;
using Nullco.Dialects;
using Nullco.Models;
using Nullco.Parsing;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Nullco.Emit;

internal static class MethodEmitter
{
    /// <summary>
    /// v3.3 PR#16 H-10: per-method の接続情報。 既存の "connection member 名" だけでなく
    /// 「factory メンバーかどうか」を含める。 factory の場合 emit 段で
    /// <c>using var connection = &lt;member&gt;();</c> を書き出し、 以降それを connection 名として扱う。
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
    /// null の場合は logging emit を一切行わない (opt-in)。 <paramref name="sqlFieldName"/> は独自の命名規則で
    /// 組み立てた SQL を持つ static field の名前で、 overload ごとに変える。
    /// </summary>
    public static void Emit(
        IndentedWriter writer,
        QueryMethodModel method,
        IDialect dialect,
        ConnectionBinding connectionBinding,
        NullcoBuildOptions options,
        string? containingClassName,
        string? loggerFieldName,
        int logEventId = 0,
        string? sqlFieldName = null)
    {
        var locals = LocalNames.For(method, connectionBinding.MemberName, loggerFieldName);

        // v3.3 PR#16 H-10: factory メンバーの場合、 method body 冒頭で connection を取り出し、
        // 以降その local 変数を connection 名として扱う。 factoryMemberName が non-null の場合のみ
        // 各サブ Emit* が EmitFactoryPreamble を書き出す。
        string connectionMemberName;
        string? factoryMemberName;
        if (connectionBinding.IsFactory)
        {
            factoryMemberName = connectionBinding.MemberName;
            connectionMemberName = locals["connection"];
        }
        else
        {
            factoryMemberName = null;
            connectionMemberName = connectionBinding.MemberName;
        }

        // Derivation 失敗 stub: NLC013 を別経路で出しつつ、 partial の実装を埋めて CS8795 を抑止する
        if (method.DerivationFailureReason is not null)
        {
            EmitDerivationStub(writer, method);
            return;
        }

        // options.ConfigureAwait == true → user は context を保持したい → .ConfigureAwait(false) を付与しない
        // options.ConfigureAwait == false (default) → ライブラリ層なので .ConfigureAwait(false) を全 await に付与
        var suffix = options.ConfigureAwait ? string.Empty : ".ConfigureAwait(false)";
        var obs = new ObservabilityContext(containingClassName, loggerFieldName, dialect.SystemName, logEventId, sqlFieldName ?? "__Sql_" + method.MethodName, locals);
        if (method.IsDerivedFromMethodName)
        {
            // 改行で位置が変わるため、 cache 済みの token は使わない
            method = method with { Sql = SqlClauseFormatter.BreakClauses(method.Sql), SqlTokens = default };
        }
        if (dialect is OracleDialect && method.Expressions is { } expressions)
        {
            method = method with { Sql = UseOraclePrefix(method.Sql, expressions), SqlTokens = default };
        }
        if (method.ReturnShape.Kind == ReturnShapeKind.PageOfEntity)
        {
            // 件数を数える SQL と LIMIT を後ろに足すため、 文末の ; を除く
            method = method with { Sql = SqlTokenizer.TrimStatementEnd(method.Sql, GetCachedTokens(method)), SqlTokens = default };
        }
        EmitSqlFields(writer, method, dialect, options, locals, obs.SqlFieldName);
        EmitDynamicSqlComment(writer, method);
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
        string DialectSystemName,
        int LogEventId,
        string SqlFieldName,
        LocalNames Locals);

    /// <summary>
    /// v3.3 PR#16 H-10: factory メンバー (Func&lt;DbConnection&gt;) から connection を取り出す local 宣言を emit する。
    /// 仕様: sync 経路 = <c>using var connection = &lt;factoryMember&gt;();</c>、
    /// async 経路 = <c>await using var connection = &lt;factoryMember&gt;();</c> (.NET Framework では <c>using</c>)。
    /// factoryMemberName が null の場合は no-op (factory ではない通常メンバー経路)。
    /// </summary>
    private static void EmitFactoryPreamble(IndentedWriter writer, string connection, string? factoryMemberName, bool isAsync, NullcoBuildOptions options)
    {
        if (factoryMemberName is null) return;
        writer.Write(options.UsingKeyword(isAsync)).Write(" var ").Write(connection).Write(" = ").Write(factoryMemberName).WriteLine("();");
    }

    // ---------- 計測 ----------

    /// <summary>
    /// method body を計測で包む。 計測の手順は実行時の NullcoQueryScope が持ち、 生成コードには開始と失敗の記録だけを書く。
    /// <paramref name="allowCatch"/> が false (yield return を含む IAsyncEnumerable) なら catch を書けないため、
    /// 例外の記録を省く。 計測が無効なら <paramref name="body"/> だけを出力する。
    /// </summary>
    private static void WrapWithObservability(
        IndentedWriter writer,
        QueryMethodModel method,
        ObservabilityContext obs,
        NullcoBuildOptions options,
        bool allowCatch,
        System.Action body)
    {
        var locals = obs.Locals;
        if (!options.EmitObservability)
        {
            body();
            return;
        }
        writer.Write("using var " + locals["scope"] + " = global::Nullco.Abstractions.NullcoQueryScope.Start(")
              .Write(SqlLiteralWriter.Escape(obs.ContainingClassName ?? string.Empty)).Write(", ")
              .Write(SqlLiteralWriter.Escape(method.MethodName)).Write(", ")
              .Write(SqlLiteralWriter.Escape(obs.DialectSystemName)).Write(", ")
              .Write(SqlLiteralWriter.Escape(ExtractSqlOperation(method)));
        if (obs.LoggerFieldName is { } logger)
        {
            writer.Write(", ").Write(logger).Write(", eventId: ").Write(obs.LogEventId.ToString(CultureInfo.InvariantCulture));
        }
        writer.WriteLine(");");
        if (!allowCatch)
        {
            body();
            return;
        }
        writer.WriteLine("try");
        using (writer.BeginBlock())
        {
            body();
        }
        writer.WriteLine("catch (global::System.Exception " + locals["ex"] + ")");
        using (writer.BeginBlock())
        {
            writer.WriteLine(locals["scope"] + ".Fail(" + locals["ex"] + ");");
            writer.WriteLine("throw;");
        }
    }

    /// <summary>
    /// 確定した cmd.CommandText を <c>db.statement</c> tag に記録する (MSBuild NullcoEmitSqlInActivity=false なら no-op)。
    /// </summary>
    private static void EmitDbStatementTagIfEnabled(IndentedWriter writer, NullcoBuildOptions options, ObservabilityContext obs, string cmdVar)
    {
        var locals = obs.Locals;
        if (options.EmitObservability && options.EmitSqlInActivity)
        {
            writer.Write(locals["scope"] + ".SetStatement(").Write(cmdVar).WriteLine(".CommandText);");
        }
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

    private static void EmitDerivationStub(IndentedWriter writer, QueryMethodModel method)
    {
        EmitSignature(writer, method);
        using (writer.BeginBlock())
        {
            var reason = method.DerivationFailureReason ?? string.Empty;
            var message = "Query Derivation failed for '" + method.MethodName + "': " + reason;
            writer.Write("throw new global::System.NotSupportedException(")
                  .Write(SqlLiteralWriter.Escape(message))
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
                && !SqlTokenizer.ReturnsRows(GetCachedTokens(method));
        }
        return et is "int" or "long" && !SqlTokenizer.ReturnsRows(GetCachedTokens(method));
    }

    /// <summary>SQL を組み立てる前に、 parameter に渡す値と条件を local 変数に入れる。</summary>
    private static void EmitPreamble(IndentedWriter writer, QueryMethodModel method, IDialect dialect)
    {
        EmitDerivedWrapPreamble(writer, method, dialect);
        EmitExpressions(writer, method);
    }

    /// <summary>SQL の中の C# の式を 1 回ずつ評価する。 {{if}} の中だけで使う値は、 条件が成り立つときだけ評価する。</summary>
    private static void EmitExpressions(IndentedWriter writer, QueryMethodModel method)
    {
        if (method.Expressions is not { } expressions)
        {
            return;
        }
        // 値の式は条件に左右されるため、 条件を先に評価する
        foreach (var expression in expressions.Items.Where(static e => e.IsCondition))
        {
            writer.Write("var ").Write(expression.Name).Write(" = ").Write(expression.Code).WriteLine(";");
        }
        var gates = CollectBindingGates(method);
        foreach (var expression in expressions.Items.Where(static e => !e.IsCondition))
        {
            writer.Write("var ").Write(expression.Name).Write(" = ");
            if (gates.TryGetValue(expression.Name, out var gate) && gate is not null)
            {
                writer.Write(gate).Write(" ? ").Write(expression.Code).WriteLine(" : default;");
            }
            else
            {
                writer.Write(expression.Code).WriteLine(";");
            }
        }
    }

    // v3.2 PR#10: StartsWith/EndsWith/Contains 述語の wrap 変数を method body 冒頭で emit する。
    // 例: var wrapNameStartsWith = NullcoDbParameter.EscapeLike(name) + "%"; (v3.4 hotfix-B 以降は letter 始まり、 Oracle bind 名規則準拠)
    // SQL リテラル連結 (||/+) を避けるため、 全 dialect で同一動作する C# 側 wrap 戦略を採用。
    private static void EmitDerivedWrapPreamble(IndentedWriter writer, QueryMethodModel method, IDialect dialect)
    {
        // SQL Server の LIKE は [ も特別に扱う
        var escapeEnd = dialect is SqlServerDialect ? ", escapeBrackets: true)" : ")";
        var wraps = method.DerivedWrapParameters;
        for (var i = 0; i < wraps.Length; i++)
        {
            var w = wraps[i];
            var text = "global::Nullco.Abstractions.NullcoDbParameter.EscapeLike(" + w.SourceParamName + escapeEnd;
            var expr = w.Kind switch
            {
                Nullco.Parsing.DerivedWrapKind.StartsWith => text + " + \"%\"",
                Nullco.Parsing.DerivedWrapKind.EndsWith => "\"%\" + " + text,
                Nullco.Parsing.DerivedWrapKind.Contains => "\"%\" + " + text + " + \"%\"",
                _ => w.SourceParamName,
            };
            writer.Write("var ").Write(w.LocalVarName).Write(" = ").Write(expr).WriteLine(";");
        }
    }

    // ---------- Scalar (ExecuteScalar) ----------
    private static void EmitScalar(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, string? factoryMemberName, string awaitSuffix, NullcoBuildOptions options, ObservabilityContext obs)
    {
        var locals = obs.Locals;
        var isAsync = method.ReturnShape.IsAsync;
        var ctVar = method.CancellationTokenParamName ?? "default(global::System.Threading.CancellationToken)";
        var elementType = FormatScalarReturnType(method.ReturnShape.ElementType);
        var isNullable = method.ReturnShape.IsNullable;

        EmitSignature(writer, method);
        using (writer.BeginBlock())
        {
            WrapWithObservability(writer, method, obs, options, allowCatch: true, () =>
            {
                EmitFactoryPreamble(writer, connection, factoryMemberName, isAsync, options);
                EmitPreamble(writer, method, dialect);
                EmitCommandSetup(writer, method, dialect, connection, isAsync, options, obs);
                EmitDbStatementTagIfEnabled(writer, options, obs, "cmd");
                EmitOpenConnection(writer, connection, isAsync, ctVar, awaitSuffix);

                if (!IsConvertibleNumericOrBool(elementType) && elementType != "string")
                {
                    // driver が返す型は DB の保存形式によって違うため、 列と同じ方法で読む
                    writer.WriteLine(isAsync
                        ? options.UsingKeyword(isAsync: true) + " var reader = await cmd.ExecuteReaderAsync(global::System.Data.CommandBehavior.SingleRow, " + ctVar + ")" + awaitSuffix + ";"
                        : "using var reader = cmd.ExecuteReader(global::System.Data.CommandBehavior.SingleRow);");
                    var column = new EntityColumnBinding(string.Empty, string.Empty, method.ReturnShape.ElementType, IsNullable: false,
                        IsEnum: method.ReturnShape.EnumUnderlyingTypeFullName is not null, EnumUnderlyingTypeFullName: method.ReturnShape.EnumUnderlyingTypeFullName);
                    writer.WriteLine("if (!" + (isAsync ? "await reader.ReadAsync(" + ctVar + ")" + awaitSuffix : "reader.Read()") + " || reader.IsDBNull(0)) "
                        + (isNullable ? "return null;" : "throw new global::System.InvalidOperationException(\"Sequence contains no elements.\");"));
                    writer.WriteLine("return " + ReaderMappingEmitter.BuildTypedReadExpression(column, "0", "reader", dialect, options) + ";");
                    return;
                }

                if (isAsync)
                {
                    writer.Write("var " + locals["result"] + " = await cmd.ExecuteScalarAsync(").Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");
                }
                else
                {
                    writer.WriteLine("var " + locals["result"] + " = cmd.ExecuteScalar();");
                }

                if (isNullable)
                {
                    writer.Write("if (" + locals["result"] + " is null or global::System.DBNull) return ").Write(DefaultLiteralForNullable(elementType)).WriteLine(";");
                    writer.Write("return ").Write(BuildScalarConversion(elementType, locals["result"])).WriteLine(";");
                }
                else
                {
                    writer.WriteLine("if (" + locals["result"] + " is null or global::System.DBNull) throw new global::System.InvalidOperationException(\"Sequence contains no elements.\");");
                    writer.Write("return ").Write(BuildScalarConversion(elementType, locals["result"])).WriteLine(";");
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
        var locals = obs.Locals;
        var isAsync = method.ReturnShape.IsAsync;
        var ctVar = method.CancellationTokenParamName ?? "default(global::System.Threading.CancellationToken)";
        var emitObs = options.EmitObservability;
        var isBool = hasReturn && method.ReturnShape.ElementType is "bool" or "System.Boolean";

        EmitSignature(writer, method);
        using (writer.BeginBlock())
        {
            WrapWithObservability(writer, method, obs, options, allowCatch: true, () =>
            {
                EmitFactoryPreamble(writer, connection, factoryMemberName, isAsync, options);
                EmitPreamble(writer, method, dialect);
                EmitCommandSetup(writer, method, dialect, connection, isAsync, options, obs);
                EmitDbStatementTagIfEnabled(writer, options, obs, "cmd");
                EmitOpenConnection(writer, connection, isAsync, ctVar, awaitSuffix);

                if (isAsync)
                {
                    if (hasReturn)
                    {
                        var elementType = FormatScalarReturnType(method.ReturnShape.ElementType);
                        writer.Write("var " + locals["result"] + " = await cmd.ExecuteNonQueryAsync(").Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");
                        if (emitObs)
                        {
                            writer.WriteLine(locals["scope"] + ".SetRowsAffected(" + locals["result"] + ");");
                        }
                        writer.WriteLine(isBool ? "return " + locals["result"] + " > 0;" : "return (" + elementType + ")" + locals["result"] + ";");
                    }
                    else
                    {
                        if (emitObs)
                        {
                            writer.Write("var " + locals["result"] + " = await cmd.ExecuteNonQueryAsync(").Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");
                            writer.WriteLine(locals["scope"] + ".SetRowsAffected(" + locals["result"] + ");");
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
                            writer.WriteLine("var " + locals["result"] + " = cmd.ExecuteNonQuery();");
                            writer.WriteLine(locals["scope"] + ".SetRowsAffected(" + locals["result"] + ");");
                            writer.WriteLine(isBool ? "return " + locals["result"] + " > 0;" : "return " + locals["result"] + ";");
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
                            writer.WriteLine("var " + locals["result"] + " = cmd.ExecuteNonQuery();");
                            writer.WriteLine(locals["scope"] + ".SetRowsAffected(" + locals["result"] + ");");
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
        return ReaderMappingEmitter.FormatTypeArgument(elementType);
    }

    // ---------- SingleEntity ----------
    private static void EmitSingleEntity(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, string? factoryMemberName, string awaitSuffix, NullcoBuildOptions options, ObservabilityContext obs)
    {
        var locals = obs.Locals;
        var entity = method.Entity!.Value;
        var isAsync = method.ReturnShape.IsAsync;
        var ctVar = method.CancellationTokenParamName ?? "default(global::System.Threading.CancellationToken)";

        EmitSignature(writer, method);

        using (writer.BeginBlock())
        {
            WrapWithObservability(writer, method, obs, options, allowCatch: true, () =>
            {
                EmitFactoryPreamble(writer, connection, factoryMemberName, isAsync, options);
                EmitOrderByWarnings(writer, method, options, obs);
                EmitPreamble(writer, method, dialect);
                EmitCommandSetup(writer, method, dialect, connection, isAsync, options, obs);
                EmitDbStatementTagIfEnabled(writer, options, obs, "cmd");
                EmitOpenConnection(writer, connection, isAsync, ctVar, awaitSuffix);

                if (method.ReturnsAggregate)
                {
                    EmitMaterializeAggregates(writer, locals["result"], connection, isAsync, ctVar, awaitSuffix);
                    writer.WriteLine("if (" + locals["result"] + ".Count == 0) " + NoRowStatement(method));
                    writer.WriteLine("return " + locals["result"] + "[0];");
                    return;
                }

                if (isAsync)
                {
                    writer.Write(options.UsingKeyword(isAsync: true)).Write(" var reader = await cmd.ExecuteReaderAsync(global::System.Data.CommandBehavior.SingleRow, ")
                          .Write(ctVar)
                          .Write(")").Write(awaitSuffix).WriteLine(";");
                    writer.Write("if (!await reader.ReadAsync(").Write(ctVar).Write(")").Write(awaitSuffix).Write(") ").WriteLine(NoRowStatement(method));
                }
                else
                {
                    writer.WriteLine("using var reader = cmd.ExecuteReader(global::System.Data.CommandBehavior.SingleRow);");
                    writer.WriteLine("if (!reader.Read()) " + NoRowStatement(method));
                }

                EmitOrdinalDeclarations(writer, method, entity, options);

                writer.Write("return ");
                ReaderMappingEmitter.Emit(writer, entity, "reader", ctorArgCount: null, dialect, options, OrdinalNames(method, entity));
                writer.WriteLine(";");
            });
        }
    }

    /// <summary>行が無いときの文。 null にならない戻り値の型なら、 null を黙って返さず例外にする。</summary>
    private static string NoRowStatement(QueryMethodModel method)
        => method.ReturnShape.RequiresRow
            ? "throw new global::System.InvalidOperationException(" + SqlLiteralWriter.Escape("'" + method.MethodName + "' returned no rows. Make the return type nullable if the row may be missing.") + ");"
            : "return null;";

    // ---------- Collection ----------
    private static void EmitCollection(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, string? factoryMemberName, string awaitSuffix, NullcoBuildOptions options, ObservabilityContext obs)
    {
        var locals = obs.Locals;
        var entity = method.Entity!.Value;
        var isAsync = method.ReturnShape.IsAsync;
        var ctVar = method.CancellationTokenParamName ?? "default(global::System.Threading.CancellationToken)";
        var entityFullName = ReaderMappingEmitter.TypeName(entity);
        var listFullName = "global::System.Collections.Generic.List<" + entityFullName + ">";
        var emitObs = options.EmitObservability;

        EmitSignature(writer, method);

        using (writer.BeginBlock())
        {
            WrapWithObservability(writer, method, obs, options, allowCatch: true, () =>
            {
                EmitFactoryPreamble(writer, connection, factoryMemberName, isAsync, options);
                EmitOrderByWarnings(writer, method, options, obs);
                EmitPreamble(writer, method, dialect);
                EmitCommandSetup(writer, method, dialect, connection, isAsync, options, obs);
                EmitDbStatementTagIfEnabled(writer, options, obs, "cmd");
                EmitOpenConnection(writer, connection, isAsync, ctVar, awaitSuffix);

                if (method.ReturnsAggregate)
                {
                    EmitMaterializeAggregates(writer, locals["result"], connection, isAsync, ctVar, awaitSuffix);
                    if (emitObs)
                    {
                        writer.WriteLine(locals["scope"] + ".SetRowCount(" + locals["result"] + ".Count);");
                    }
                    writer.WriteLine("return " + locals["result"] + ";");
                    return;
                }

                if (isAsync)
                {
                    writer.Write(options.UsingKeyword(isAsync: true)).Write(" var reader = await cmd.ExecuteReaderAsync(")
                          .Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");
                }
                else
                {
                    writer.WriteLine("using var reader = cmd.ExecuteReader();");
                }

                writer.Write("var " + locals["result"] + " = new ").Write(listFullName).WriteLine("();");
                EmitOrdinalDeclarations(writer, method, entity, options);
                ReaderMappingEmitter.EmitCollectionLoop(writer, entity, "reader", locals["result"], isAsync, isAsync ? ctVar : null, dialect, awaitSuffix, options, OrdinalNames(method, entity));
                if (emitObs)
                {
                    writer.WriteLine(locals["scope"] + ".SetRowCount(" + locals["result"] + ".Count);");
                }
                writer.WriteLine("return " + locals["result"] + ";");
            });
        }
    }

    // ---------- Page<T> (二段クエリ: COUNT subquery + SELECT with dialect LIMIT/OFFSET) ----------
    private static void EmitPage(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, string? factoryMemberName, string awaitSuffix, NullcoBuildOptions options, ObservabilityContext obs)
    {
        var locals = obs.Locals;
        var entity = method.Entity!.Value;
        var isAsync = method.ReturnShape.IsAsync;
        var ctVar = method.CancellationTokenParamName ?? "default(global::System.Threading.CancellationToken)";
        var entityFullName = ReaderMappingEmitter.TypeName(entity);
        var listFullName = "global::System.Collections.Generic.List<" + entityFullName + ">";
        var pageSizeParam = FindPageArg(method, "pageSize", "page_size");
        var pageIndexParam = FindPageArg(method, "pageIndex", "page_index");
        var usingPrefix = options.UsingKeyword(isAsync);
        var rewrite = SqlRewriter.Analyze(method.Sql, GetCachedTokens(method), method.Parameters);
        var emitObs = options.EmitObservability;

        EmitSignature(writer, method);
        using (writer.BeginBlock())
        {
            WrapWithObservability(writer, method, obs, options, allowCatch: true, () =>
            {
                EmitFactoryPreamble(writer, connection, factoryMemberName, isAsync, options);
                EmitOrderByWarnings(writer, method, options, obs);
                EmitPreamble(writer, method, dialect);
                EmitListSetup(writer, method, rewrite, dialect, obs.Locals);
                EmitDynamicSqlSetup(writer, method, rewrite, obs.Locals);
                EmitOpenConnection(writer, connection, isAsync, ctVar, awaitSuffix);

                writer.WriteLine("// COUNT");
                writer.Write(usingPrefix).Write(" var " + locals["countCmd"] + " = ").Write(connection).WriteLine(".CreateCommand();");
                EmitCommandText(writer, method, rewrite, dialect, options, obs, locals["countCmd"], SqlPurpose.PageCount);
                EmitTransaction(writer, method.TransactionParamName, locals["countCmd"]);
                EmitParameters(writer, method, rewrite, dialect, options, obs.Locals, locals["countCmd"]);
                EmitBindByName(writer, method, dialect, locals["countCmd"]);
                writer.WriteLine(isAsync
                    ? "var " + locals["count"] + " = await " + locals["countCmd"] + ".ExecuteScalarAsync(" + ctVar + ")" + awaitSuffix + ";"
                    : "var " + locals["count"] + " = " + locals["countCmd"] + ".ExecuteScalar();");
                writer.WriteLine("var " + locals["total"] + " = global::System.Convert.ToInt32(" + locals["count"] + ", global::System.Globalization.CultureInfo.InvariantCulture);");
                writer.WriteLine();

                writer.WriteLine("// SELECT");
                writer.Write(usingPrefix).Write(" var cmd = ").Write(connection).WriteLine(".CreateCommand();");
                EmitCommandText(writer, method, rewrite, dialect, options, obs, "cmd", pageSizeParam is null ? SqlPurpose.Query : SqlPurpose.PageItems);
                EmitTransaction(writer, method.TransactionParamName, "cmd");
                EmitParameters(writer, method, rewrite, dialect, options, obs.Locals, "cmd");
                if (pageSizeParam is not null)
                {
                    EmitParameter(writer, dialect, LimitParameter, pageSizeParam);
                    EmitParameter(writer, dialect, OffsetParameter, pageIndexParam is null ? "0" : "(long)" + pageIndexParam + " * " + pageSizeParam);
                }
                EmitBindByName(writer, method, dialect, "cmd", hasOtherParameters: pageSizeParam is not null);
                // 計測に残す SQL は、 件数ではなく行を読む方にする
                EmitDbStatementTagIfEnabled(writer, options, obs, "cmd");

                if (method.ReturnsAggregate)
                {
                    EmitMaterializeAggregates(writer, locals["items"], connection, isAsync, ctVar, awaitSuffix);
                }
                else
                {
                    writer.WriteLine(isAsync
                        ? options.UsingKeyword(isAsync) + " var reader = await cmd.ExecuteReaderAsync(" + ctVar + ")" + awaitSuffix + ";"
                        : "using var reader = cmd.ExecuteReader();");
                    EmitOrdinalDeclarations(writer, method, entity, options);
                    writer.Write("var " + locals["items"] + " = new ").Write(listFullName).WriteLine("();");
                    ReaderMappingEmitter.EmitCollectionLoop(writer, entity, "reader", locals["items"], isAsync, isAsync ? ctVar : null, dialect, awaitSuffix, options, OrdinalNames(method, entity));
                }
                writer.WriteLine();

                if (emitObs)
                {
                    writer.WriteLine(locals["scope"] + ".SetRowCount(" + locals["items"] + ".Count);");
                    writer.WriteLine(locals["scope"] + ".SetPageTotal(" + locals["total"] + ");");
                }
                writer.Write("return new global::Nullco.Abstractions.Page<").Write(entityFullName).Write(">(" + locals["items"] + ", " + locals["total"] + ", ")
                      .Write(pageSizeParam ?? "null").Write(", ").Write(pageIndexParam ?? "null").WriteLine(");");
            });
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

    // ---------- AsyncEnumerable ----------
    private static void EmitAsyncEnumerable(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, string? factoryMemberName, string awaitSuffix, NullcoBuildOptions options, ObservabilityContext obs)
    {
        var locals = obs.Locals;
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
                EmitFactoryPreamble(writer, connection, factoryMemberName, isAsync: true, options);
                EmitOrderByWarnings(writer, method, options, obs);
                EmitPreamble(writer, method, dialect);
                EmitCommandSetup(writer, method, dialect, connection, isAsync: true, options, obs);
                EmitDbStatementTagIfEnabled(writer, options, obs, "cmd");
                EmitOpenConnection(writer, connection, isAsync: true, ctVar, awaitSuffix);

                if (method.ReturnsAggregate)
                {
                    EmitMaterializeAggregates(writer, locals["result"], connection, isAsync: true, ctVar, awaitSuffix);
                    if (emitObs)
                    {
                        writer.WriteLine(locals["scope"] + ".SetRowCount(" + locals["result"] + ".Count);");
                    }
                    writer.WriteLine("foreach (var " + locals["item"] + " in " + locals["result"] + ") yield return " + locals["item"] + ";");
                    return;
                }

                writer.Write(options.UsingKeyword(isAsync: true)).Write(" var reader = await cmd.ExecuteReaderAsync(")
                      .Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(";");

                EmitOrdinalDeclarations(writer, method, entity, options);
                if (emitObs)
                {
                    // yield return ごとに行数をカウント (= 最終的に消費された行数)
                    writer.WriteLine("long " + locals["rowCount"] + " = 0;");
                }

                writer.Write("while (await reader.ReadAsync(").Write(ctVar).Write(")").Write(awaitSuffix).WriteLine(")");
                using (writer.BeginBlock())
                {
                    if (emitObs)
                    {
                        writer.WriteLine(locals["rowCount"] + "++;");
                    }
                    writer.Write("yield return ");
                    ReaderMappingEmitter.Emit(writer, entity, "reader", ctorArgCount: null, dialect, options, OrdinalNames(method, entity));
                    writer.WriteLine(";");
                }
                if (emitObs)
                {
                    writer.WriteLine(locals["scope"] + ".SetRowCount(" + locals["rowCount"] + ");");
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
    private static void EmitTransaction(IndentedWriter writer, string? transactionParameter, string cmdVar)
    {
        writer.Write("global::Nullco.Abstractions.NullcoTransaction.Enlist(").Write(cmdVar).WriteLine(");");
        if (transactionParameter is not null)
        {
            writer.Write("if (").Write(transactionParameter).Write(" is not null) ").Write(cmdVar).Write(".Transaction = ").Write(transactionParameter).WriteLine(";");
        }
    }

    // ---------- Command 構築 (SQL + Transaction + パラメータ) ----------
    private static void EmitCommandSetup(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, bool isAsync, NullcoBuildOptions options, ObservabilityContext obs)
    {
        // Stored Procedure は SQL の解析と動的 SQL を通さず、 名前を直接渡す
        if (method.IsStoredProcedure)
        {
            writer.Write(options.UsingKeyword(isAsync)).Write(" var cmd = ").Write(connection).WriteLine(".CreateCommand();");
            writer.Write("cmd.CommandText = ").Write(SqlLiteralWriter.Escape(method.StoredProcedureName ?? method.Sql)).WriteLine(";");
            writer.WriteLine("cmd.CommandType = global::System.Data.CommandType.StoredProcedure;");
            EmitTransaction(writer, method.TransactionParamName, "cmd");
            ParameterBindingEmitter.Emit(writer, FilterBindableParameters(method.Parameters), dialect, "cmd", options);
            return;
        }

        var rewrite = SqlRewriter.Analyze(method.Sql, GetCachedTokens(method), method.Parameters);
        EmitListSetup(writer, method, rewrite, dialect, obs.Locals);
        EmitDynamicSqlSetup(writer, method, rewrite, obs.Locals);
        writer.Write(options.UsingKeyword(isAsync)).Write(" var cmd = ").Write(connection).WriteLine(".CreateCommand();");
        EmitCommandText(writer, method, rewrite, dialect, options, obs, "cmd", SqlPurpose.Query);
        EmitTransaction(writer, method.TransactionParamName, "cmd");
        EmitParameters(writer, method, rewrite, dialect, options, obs.Locals, "cmd");
        EmitBindByName(writer, method, dialect, "cmd");
    }

    private static void EmitParameters(IndentedWriter writer, QueryMethodModel method, SqlRewriteResult rewrite, IDialect dialect, NullcoBuildOptions options, LocalNames locals, string cmdVar)
    {
        // {{if}} の中だけで使う parameter は、 同じ条件が成り立つときだけ渡す
        if (rewrite.HasDynamicWhere)
        {
            EmitDynamicAwareParameterBinding(writer, method, dialect, cmdVar, options);
        }
        else
        {
            // スカラーパラメータ (structural fragment は除外)
            ParameterBindingEmitter.Emit(writer, FilterBindableParameters(method.Parameters), dialect, cmdVar, options);
        }
        EmitListParameters(writer, method, rewrite, dialect, options, cmdVar, locals);
    }

    private static void EmitParameter(IndentedWriter writer, IDialect dialect, string name, string value)
        => writer.Write("global::Nullco.Abstractions.NullcoDbParameter.Add(cmd, ").Write(SqlLiteralWriter.Escape(dialect.ParameterPrefix + name))
            .Write(", ").Write(value).WriteLine(");");

    // ---------- SQL ----------

    private const string LimitParameter = "nullco_limit";
    private const string OffsetParameter = "nullco_offset";
    private const string CountAlias = "__nullco_count_q";

    private enum SqlPurpose
    {
        /// <summary>method の SQL をそのまま実行する。</summary>
        Query,

        /// <summary>Page の総件数を数える。</summary>
        PageCount,

        /// <summary>Page の 1 ページ分の行を読む。</summary>
        PageItems,
    }

    /// <summary>実行する SQL。 {{if}} を含む SQL は StringBuilder で組み立てるため、 対象外。</summary>
    private static List<SqlPart> BuildSql(QueryMethodModel method, SqlRewriteResult rewrite, IDialect dialect, LocalNames locals, SqlPurpose purpose)
    {
        if (purpose != SqlPurpose.PageCount)
        {
            var query = SplitSql(method.Sql, rewrite, locals, method.Sql.Length);
            if (purpose == SqlPurpose.PageItems)
            {
                query.Add(SqlPart.Text(LimitSuffix(dialect)));
            }
            return query;
        }
        // 件数を数えるだけなら並び順は要らない。 SQL Server は副問い合わせの ORDER BY を受け付けない
        var inner = SqlTokenizer.StripTrailingOrderBy(method.Sql, GetCachedTokens(method));
        var isPrefix = method.Sql.StartsWith(inner, System.StringComparison.Ordinal)
            && !rewrite.Expansions.Any(e => e.Position >= inner.Length);
        var (open, close) = CountWrapper(dialect, isMultiLine: method.Sql.IndexOf('\n') >= 0 || method.Sql.Contains("--"));
        var parts = new List<SqlPart> { SqlPart.Text(open) };
        parts.AddRange(SplitSql(method.Sql, rewrite, locals, isPrefix ? inner.Length : method.Sql.Length));
        parts.Add(SqlPart.Text(close));
        return parts;
    }

    private static string LimitSuffix(IDialect dialect)
        => "\n" + dialect.FormatLimitClause(dialect.ParameterPrefix + LimitParameter, dialect.ParameterPrefix + OffsetParameter);

    private static (string Open, string Close) CountWrapper(IDialect dialect, bool isMultiLine)
    {
        // Oracle は副問い合わせの別名の前の AS と、 引用符の無い _ 始まりの名前を受け付けない
        var alias = dialect.SubqueryAliasUsesAs ? "AS " + CountAlias : dialect.QuoteIdentifier(CountAlias);
        return isMultiLine ? ("SELECT COUNT(*) FROM (\n", "\n) " + alias) : ("SELECT COUNT(*) FROM (", ") " + alias);
    }

    /// <summary>SQL の先頭 <paramref name="length"/> 文字を、 IN 句の parameter 名、 {@name} の断片、 変換する名前の位置で区切る。</summary>
    private static List<SqlPart> SplitSql(string sql, SqlRewriteResult rewrite, LocalNames locals, int length)
    {
        var parts = new List<SqlPart>();
        var cursor = 0;
        foreach (var edit in BuildSortedEdits(rewrite))
        {
            if (edit.Position >= length)
            {
                break;
            }
            AddNamedText(parts, sql.Substring(cursor, edit.Position - cursor));
            if (edit.Kind == DynamicEditKind.InClause)
            {
                parts.Add(SqlPart.Text("IN ("));
                parts.Add(SqlPart.Expression(locals[edit.ParamName + "Names"]));
                parts.Add(SqlPart.Text(")"));
            }
            else
            {
                parts.Add(SqlPart.Expression(edit.ParamName));
            }
            cursor = edit.Position + edit.OriginalLength;
        }
        AddNamedText(parts, sql.Substring(cursor, length - cursor));
        return parts;
    }

    private static void AddNamedText(List<SqlPart> parts, string text)
    {
        foreach (var part in SplitSentinels(text))
        {
            parts.Add(part.IsLiteral ? SqlPart.Text(part.Value) : new SqlPart("__NullcoName(" + SqlLiteralWriter.Escape(part.Value) + ")", IsExpression: true, IsStatic: true));
        }
    }

    /// <summary>実行時に変わる部分が独自の命名規則による名前だけなら、 SQL を static field に 1 回だけ組み立てる。</summary>
    private static bool IsStaticSql(List<SqlPart> parts)
        => parts.Any(static p => p.IsStatic) && parts.All(static p => !p.IsExpression || p.IsStatic);

    private static void EmitSqlFields(IndentedWriter writer, QueryMethodModel method, IDialect dialect, NullcoBuildOptions options, LocalNames locals, string fieldName)
    {
        if (!IsCustomNamingActive(options) || method.IsStoredProcedure)
        {
            return;
        }
        var rewrite = SqlRewriter.Analyze(method.Sql, GetCachedTokens(method), method.Parameters);
        if (rewrite.HasDynamicWhere)
        {
            return;
        }
        var isPage = method.ReturnShape.Kind == ReturnShapeKind.PageOfEntity;
        SqlPurpose[] purposes = isPage
            ? [SqlPurpose.PageCount, FindPageArg(method, "pageSize", "page_size") is null ? SqlPurpose.Query : SqlPurpose.PageItems]
            : [SqlPurpose.Query];
        foreach (var purpose in purposes)
        {
            var sql = BuildSql(method, rewrite, dialect, locals, purpose);
            if (!IsStaticSql(sql))
            {
                continue;
            }
            writer.Write("private static readonly string ").Write(SqlFieldName(fieldName, purpose)).Write(" = ");
            SqlLiteralWriter.Write(writer, sql, options.UseRawStrings);
            writer.WriteLine(";");
            writer.WriteLine();
        }
    }

    private static string SqlFieldName(string fieldName, SqlPurpose purpose) => purpose == SqlPurpose.PageCount ? fieldName + "_Count" : fieldName;

    private static void EmitCommandText(
        IndentedWriter writer,
        QueryMethodModel method,
        SqlRewriteResult rewrite,
        IDialect dialect,
        NullcoBuildOptions options,
        ObservabilityContext obs,
        string cmdVar,
        SqlPurpose purpose)
    {
        var locals = obs.Locals;
        writer.Write(cmdVar).Write(".CommandText = ");
        if (rewrite.HasDynamicWhere)
        {
            var (open, close) = CountWrapper(dialect, isMultiLine: true);
            writer.WriteLine(purpose switch
            {
                SqlPurpose.PageCount => SqlLiteralWriter.Escape(open) + " + " + locals["sql"] + (FindTrailingOrderBy(method) is null ? ".ToString()" : ".ToString(0, " + locals["countLength"] + ")") + " + " + SqlLiteralWriter.Escape(close) + ";",
                SqlPurpose.PageItems => locals["sql"] + ".ToString() + " + SqlLiteralWriter.Escape(LimitSuffix(dialect)) + ";",
                _ => locals["sql"] + ".ToString();",
            });
            return;
        }
        var sql = BuildSql(method, rewrite, dialect, locals, purpose);
        if (IsStaticSql(sql))
        {
            writer.Write(SqlFieldName(obs.SqlFieldName, purpose));
        }
        else
        {
            SqlLiteralWriter.Write(writer, sql, options.UseRawStrings);
        }
        writer.WriteLine(";");
    }

    /// <summary>式は dialect が決まる前に <c>@name</c> へ置き換えてある。 Oracle は <c>@</c> の parameter を受け付けないため <c>:name</c> に直す。</summary>
    private static string UseOraclePrefix(string sql, QueryExpressionSet expressions)
    {
        var characters = sql.ToCharArray();
        foreach (var token in SqlTokenizer.Tokenize(sql))
        {
            if (token.Kind == SqlTokenKind.Placeholder && token.Text[0] == '@' && expressions.ParameterNames.Contains(token.Text.Substring(1)))
            {
                characters[token.Position] = ':';
            }
        }
        return new string(characters);
    }

    /// <summary>{{if}} を含む SQL は断片に分かれるため、 元の SQL を comment に残す。</summary>
    private static void EmitDynamicSqlComment(IndentedWriter writer, QueryMethodModel method)
    {
        if (method.IsStoredProcedure || !DynamicSqlParser.ContainsDynamicSyntax(method.Sql))
        {
            return;
        }
        var sql = method.Sql;
        if (method.Expressions is { } expressions)
        {
            foreach (var condition in expressions.Items.Where(static e => e.IsCondition))
            {
                sql = sql.Replace(DynamicSqlParser.NamedConditionMarker + condition.Name + "}", condition.Text + "}")
                    .Replace(DynamicSqlParser.NamedConditionMarker + condition.Name + " ", condition.Text + " ");
            }
        }
        writer.WriteLine("// 条件で変わる SQL:");
        foreach (var line in sql.Split(['\n', '\r', '\u0085', '\u2028', '\u2029'], System.StringSplitOptions.RemoveEmptyEntries))
        {
            writer.WriteLine("//   " + line);
        }
    }

    /// <summary>ODP.NET は既定で parameter を追加順に対応させるため、 名前で対応させる。 引数の順序や、 同じ名前を 2 回使う SQL に影響されなくなる。</summary>
    private static void EmitBindByName(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string cmdVar, bool hasOtherParameters = false)
    {
        if (dialect is OracleDialect
            && (hasOtherParameters || FilterBindableParameters(method.Parameters).Any(static p => p.Kind is ParameterKind.Scalar or ParameterKind.Poco or ParameterKind.InClauseCollection)))
        {
            writer.Write("global::Nullco.Abstractions.NullcoDbCommand.BindByName(").Write(cmdVar).WriteLine(");");
        }
    }

    // ---------- MultipleResultSetTuple (SP の複数 result set) ----------
    private static void EmitMultipleResultSetTuple(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connection, string? factoryMemberName, string awaitSuffix, NullcoBuildOptions options, ObservabilityContext obs)
    {
        var isAsync = method.ReturnShape.IsAsync;
        var ctVar = method.CancellationTokenParamName ?? "default(global::System.Threading.CancellationToken)";
        var usingPrefix = options.UsingKeyword(isAsync);
        var elementTypes = method.ReturnShape.MultipleResultSetElementTypes;

        EmitSignature(writer, method);
        using (writer.BeginBlock())
        {
            WrapWithObservability(writer, method, obs, options, allowCatch: true, () =>
            {
                EmitFactoryPreamble(writer, connection, factoryMemberName, isAsync, options);
                EmitCommandSetup(writer, method, dialect, connection, isAsync, options, obs);
                EmitDbStatementTagIfEnabled(writer, options, obs, "cmd");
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

                // 各 result set を読み出して result0, result1, ... へ格納
                // MultipleResultSetEntities が parser 段で解析済 (空 fallback あり)。 長さは elementTypes と一致。
                for (var i = 0; i < elementTypes.Length; i++)
                {
                    var entityFqName = elementTypes[i];
                    var entity = i < method.MultipleResultSetEntities.Length
                        ? method.MultipleResultSetEntities[i]
                        : CreatePlaceholderEntity(entityFqName);
                    var entityFullName = ReaderMappingEmitter.TypeName(entity);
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
                    writer.Write("var ").Write(ResultSetName(obs.Locals, i))
                          .Write(" = new ").Write(listFullName).WriteLine("();");

                    // ordinal 解決と read loop は ReaderMappingEmitter.EmitCollectionLoop を使うが、
                    // 同じ列名を持つ result set があるため、 各 result set 毎にスコープを分けて衝突回避する。
                    using (writer.BeginBlock())
                    {
                        EmitOrdinalDeclarations(writer, method, entity, options);
                        ReaderMappingEmitter.EmitCollectionLoop(
                            writer,
                            entity,
                            "reader",
                            ResultSetName(obs.Locals, i),
                            isAsync,
                            isAsync ? ctVar : null,
                            dialect,
                            awaitSuffix,
                            options,
                            OrdinalNames(method, entity));
                    }
                }

                // return (result0, result1, ...)
                writer.Write("return (");
                for (var i = 0; i < elementTypes.Length; i++)
                {
                    if (i > 0) writer.Write(", ");
                    writer.Write(ResultSetName(obs.Locals, i));
                }
                writer.WriteLine(");");
            });
        }
    }

    private static string ResultSetName(LocalNames locals, int index) => locals["result" + index.ToString(CultureInfo.InvariantCulture)];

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
        var used = new HashSet<string>(parameters.Where(static p => p.Kind != ParameterKind.Poco).Select(static p => p.Name), System.StringComparer.Ordinal);
        for (var i = 0; i < parameters.Length; i++)
        {
            var p = parameters[i];
            if (p.IsStructuralFragment) continue;
            if (p.IsPageMagicArg) continue;
            if (p.Kind == ParameterKind.Poco)
            {
                // 同じ名前を 2 回渡すと、 driver によっては例外になる。 引数そのものを優先し、 次に先に書いた引数のプロパティを使う
                var properties = p.ExpandedProperties.Where(property => used.Add(property.SqlName)).ToArray();
                yield return p with { ExpandedProperties = new EquatableArray<PocoPropertyBinding>(properties) };
                continue;
            }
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
            writer.WriteLine("global::Nullco.Abstractions.OrderByFragment.WarnIfUnknown(" + logger + ", " + SqlLiteralWriter.Escape(method.MethodName) + ", "
                + placeholder.ParamName + ", " + SqlLiteralWriter.Escape(string.Join("\n", known)) + (method.ReturnsAggregate ? ", Aggregates.ColumnNames" : string.Empty) + ");");
        }
    }

    /// <summary>IN 句の各 collection を list にし、 SQL に書く parameter 名の並びを作る。</summary>
    private static void EmitListSetup(IndentedWriter writer, QueryMethodModel method, SqlRewriteResult rewrite, IDialect dialect, LocalNames locals)
    {
        var declared = new HashSet<string>(System.StringComparer.Ordinal);
        var gates = CollectBindingGates(method);
        foreach (var expansion in rewrite.Expansions)
        {
            var name = expansion.ParamName;
            if (FindParameter(method, name) is not { } parameter || !declared.Add(name))
            {
                continue;
            }
            var list = locals[name + "List"];
            var elementType = parameter.Element?.TypeName ?? ExtractElementType(parameter.TypeFullName);
            // {{if}} の中だけで使う collection は、 条件が成り立たなければ空にして parameter を渡さない
            var gate = gates.TryGetValue(name, out var condition) ? condition : null;
            writer.Write("var ").Write(list).Write(" = global::Nullco.Abstractions.NullcoDbParameter.ToList<").Write(elementType).Write(">(")
                  .Write(gate is null ? name : gate + " ? " + name + " : null").WriteLine(");");
            writer.Write("var ").Write(locals[name + "Names"]).Write(" = global::Nullco.Abstractions.NullcoDbParameter.ListNames(")
                  .Write(SqlLiteralWriter.Escape(dialect.ParameterPrefix + name + "_")).Write(", ").Write(list).Write(".Count, ")
                  .Write(SqlLiteralWriter.Escape(EmptyList(dialect, parameter))).WriteLine(");");
        }
    }

    /// <summary>
    /// 値が無いときに <c>IN (…)</c> の中へ書く SQL。 0 行の問い合わせなので、 IN は常に偽、 NOT IN は常に真になる。
    /// 比べる列と型が合わないと受け付けない DB では、 要素の型を付ける。
    /// </summary>
    private static string EmptyList(IDialect dialect, ParameterModel parameter)
    {
        switch (dialect)
        {
            case SqlServerDialect:
                return "SELECT CAST(NULL AS nvarchar(1)) WHERE 1 = 0";
            case OracleDialect:
                return "SELECT NULL FROM DUAL WHERE 1 = 0";
            case PostgreSqlDialect when parameter.Element is { } element:
                var type = parameter is { IsEnum: true, EnumUnderlyingTypeFullName: "long" or "uint" } ? "bigint" : dialect.ResolveTypeMapping(element.TypeFullName, parameter.IsEnum).NativeTypeName;
                return type.Length == 0 ? "SELECT NULL WHERE 1 = 0" : "SELECT CAST(NULL AS " + type + ") WHERE 1 = 0";
            default:
                return "SELECT NULL WHERE 1 = 0";
        }
    }

    /// <summary>{{if}} を含む SQL を、 条件に応じて __sb に組み立てる。</summary>
    private static void EmitDynamicSqlSetup(IndentedWriter writer, QueryMethodModel method, SqlRewriteResult rewrite, LocalNames locals)
    {
        if (rewrite.HasDynamicWhere)
        {
            writer.WriteLine("var " + locals["sql"] + " = new global::System.Text.StringBuilder();");
            EmitDynamicWhereTemplate(writer, method, locals);
        }
    }

    /// <summary>SQL の断片を __sb に追加する。 IN 句の parameter 名、 {@name} の断片、 独自の命名規則で変換する名前は、 実行時の値を挟む。</summary>
    private static void EmitSbAppend(IndentedWriter writer, QueryMethodModel method, LocalNames locals, string fragment)
    {
        if (string.IsNullOrEmpty(fragment)) return;
        writer.Write(locals["sql"]);
        foreach (var part in SplitSql(fragment, SqlRewriter.Analyze(fragment, method.Parameters), locals, fragment.Length))
        {
            writer.Write(".Append(").Write(part.IsExpression ? part.Value : SqlLiteralWriter.Escape(part.Value)).Write(")");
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
    private static void EmitDynamicWhereTemplate(IndentedWriter writer, QueryMethodModel method, LocalNames locals)
    {
        var template = DynamicSqlParser.Parse(method.Sql);
        if (template.HasParseError)
        {
            // 通常は QueryMethodParser 段で NLC017 として診断済 (parse 失敗時)。
            // 念のためここでも safe stub (空 SQL) を吐く。
            return;
        }

        for (var i = 0; i < template.Blocks.Count; i++)
        {
            var b = template.Blocks[i];
            if (b.Kind == DynamicBlockKind.Static)
            {
                if (string.IsNullOrEmpty(b.Text)) continue;
                if (i == template.Blocks.Count - 1 && FindTrailingOrderBy(method) is { } orderBy)
                {
                    EmitSbAppend(writer, method, locals, b.Text.Substring(0, orderBy));
                    writer.WriteLine("var " + locals["countLength"] + " = " + locals["sql"] + ".Length;");
                    EmitSbAppend(writer, method, locals, b.Text.Substring(orderBy));
                    continue;
                }
                EmitSbAppend(writer, method, locals, b.Text);
            }
            else // If
            {
                writer.Write("if (").Write(EmitDynamicBoolExpression(b.BoolExpression!)).WriteLine(")");
                using (writer.BeginBlock())
                {
                    if (!string.IsNullOrEmpty(b.Text))
                    {
                        EmitSbAppend(writer, method, locals, b.Text);
                    }
                }
                if (b.ElseText is not null)
                {
                    writer.WriteLine("else");
                    using (writer.BeginBlock())
                    {
                        if (b.ElseText.Length > 0)
                        {
                            EmitSbAppend(writer, method, locals, b.ElseText);
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Page の件数を数える SQL で除く ORDER BY の、 最後の断片の中での位置。 件数に並び順は要らず、 SQL Server は副問い合わせの ORDER BY を受け付けない。
    /// Page ではないか、 除ける ORDER BY が無ければ null。
    /// </summary>
    private static int? FindTrailingOrderBy(QueryMethodModel method)
    {
        if (method.ReturnShape.Kind != ReturnShapeKind.PageOfEntity)
        {
            return null;
        }
        var last = DynamicSqlParser.Parse(method.Sql).Blocks.LastOrDefault();
        if (last is not { Kind: DynamicBlockKind.Static })
        {
            return null;
        }
        var counted = SqlTokenizer.StripTrailingOrderBy(method.Sql, GetCachedTokens(method)).Length;
        var start = method.Sql.Length - last.Text.Length;
        return counted >= start && counted < method.Sql.Length ? counted - start : null;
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
            case BoolExprNamed named:
                return named.Name;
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
            DynamicLiteralKind.String => SqlLiteralWriter.Escape(cond.LiteralValue ?? string.Empty),
            _ => "null",
        };
        return cond.ParamName + " " + op + " " + right;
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
        var gates = CollectBindingGates(method);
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

            // どこにも出現しない引数 (NLC005 で別途診断される) は条件なしで渡す
            if (!gates.TryGetValue(p.Name, out var gate) || gate is null)
            {
                ParameterBindingEmitter.Emit(writer, new[] { p }, dialect, cmdVar, options);
                continue;
            }
            writer.Write("if (").Write(gate).WriteLine(")");
            using (writer.BeginBlock())
            {
                ParameterBindingEmitter.Emit(writer, new[] { p }, dialect, cmdVar, options);
            }
        }
    }

    /// <summary>SQL に現れる placeholder ごとに、 使われる条件を C# の式で返す。 いつも使われるなら null。</summary>
    private static Dictionary<string, string?> CollectBindingGates(QueryMethodModel method)
    {
        var gates = new Dictionary<string, string?>(System.StringComparer.Ordinal);
        if (!DynamicSqlParser.ContainsDynamicSyntax(method.Sql))
        {
            return gates;
        }
        var occurrences = new Dictionary<string, List<(BoolExpr Expr, bool InElse)>>(System.StringComparer.Ordinal);
        foreach (var block in DynamicSqlParser.Parse(method.Sql).Blocks)
        {
            if (block.Kind == DynamicBlockKind.Static)
            {
                foreach (var name in SqlTokenizer.ExtractPlaceholderNames(block.Text)) gates[name] = null;
                continue;
            }
            foreach (var name in SqlTokenizer.ExtractPlaceholderNames(block.Text)) AddOccurrence(occurrences, name, block.BoolExpression!, inElse: false);
            foreach (var name in SqlTokenizer.ExtractPlaceholderNames(block.ElseText ?? string.Empty)) AddOccurrence(occurrences, name, block.BoolExpression!, inElse: true);
        }
        foreach (var pair in occurrences)
        {
            if (!gates.ContainsKey(pair.Key)) gates.Add(pair.Key, BuildBindingGateExpression(pair.Value));
        }
        return gates;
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
            var operand = expr is BoolExprNamed ? emitted : "(" + emitted + ")";
            perOccurrenceGates.Add(hasElse ? "!" + operand : operand);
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

    private static void EmitListParameters(IndentedWriter writer, QueryMethodModel method, SqlRewriteResult rewrite, IDialect dialect, NullcoBuildOptions options, string cmdVar, LocalNames locals)
    {
        var bound = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var expansion in rewrite.Expansions)
        {
            if (!bound.Add(expansion.ParamName))
            {
                continue;
            }
            if (FindParameter(method, expansion.ParamName) is { } parameter)
            {
                ParameterBindingEmitter.EmitList(writer, parameter, locals[expansion.ParamName + "List"], dialect, cmdVar, options);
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

    private static bool IsPrimitiveTypeKeyword(string s) => s.TrimEnd('?') is "int" or "long" or "short" or "byte" or "bool"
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
        writer.WriteLine();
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
                    var entityFullName = ReaderMappingEmitter.TypeName(method.Entity!.Value);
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
                    var entityFullName = ReaderMappingEmitter.TypeName(method.Entity!.Value);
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
                    var entityFullName = ReaderMappingEmitter.TypeName(method.Entity!.Value);
                    sb.Append("global::System.Collections.Generic.IAsyncEnumerable<").Append(entityFullName).Append('>');
                }
                break;
            case ReturnShapeKind.PageOfEntity:
                {
                    var entityFullName = ReaderMappingEmitter.TypeName(method.Entity!.Value);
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

    /// <summary>列番号を入れる local 変数の名前。 method の引数や、 生成コードのほかの変数と重ならないようにする。</summary>
    private static IReadOnlyList<string> OrdinalNames(QueryMethodModel method, EntityShapeModel entity)
        => ReaderMappingEmitter.OrdinalNames(entity, method.SignatureParameters.Select(static p => p.Name));

    private static void EmitOrdinalDeclarations(IndentedWriter writer, QueryMethodModel method, EntityShapeModel entity, NullcoBuildOptions options)
    {
        if (entity.ConstructionMode == EntityConstructionMode.SingleValue)
        {
            return;
        }
        var names = OrdinalNames(method, entity);
        if (names.Count > 0)
        {
            writer.WriteLine();
        }
        for (var i = 0; i < entity.Columns.Length; i++)
        {
            var column = entity.Columns[i];
            // [NullcoColumn] で指定された名前は、 独自の命名規則でも変換しない
            var name = options.IsCustomNamingConvention && column.ExplicitColumnName is null
                ? "__nullcoNaming.Convert(" + SqlLiteralWriter.Escape(column.MemberName) + ")"
                : SqlLiteralWriter.Escape(column.ColumnName);
            writer.Write("var ").Write(names[i]).Write(" = reader.GetOrdinal(").Write(name).WriteLine(");");
        }
    }

}
