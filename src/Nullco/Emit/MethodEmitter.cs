using Nullco.Dialects;
using Nullco.Models;
using System.Globalization;
using System.Text;

namespace Nullco.Emit;

internal static class MethodEmitter
{
    public static void Emit(IndentedWriter writer, QueryMethodModel method, IDialect dialect, string connectionMemberName)
    {
        if (method.ReturnShape.Kind != ReturnShapeKind.SingleEntity || method.Entity is null)
        {
            // v1 では SingleEntity 以外は生成しない (Scalar/Collection/Void/... は E-7/E-8 で対応)
            return;
        }

        var entity = method.Entity.Value;
        var isAsync = method.ReturnShape.IsAsync;
        var ctVar = method.CancellationTokenParamName ?? "default(global::System.Threading.CancellationToken)";

        EmitSignature(writer, method, isAsync);

        using (writer.BeginBlock())
        {
            var usingPrefix = isAsync ? "await using" : "using";
            writer.Write(usingPrefix).Write(" var cmd = ").Write(connectionMemberName).WriteLine(".CreateCommand();");
            writer.Write("cmd.CommandText = ").Write(EscapeStringLiteral(method.Sql)).WriteLine(";");

            ParameterBindingEmitter.Emit(writer, method.Parameters, dialect, "cmd");

            // 接続を開く
            writer.WriteLine("if (" + connectionMemberName + ".State != global::System.Data.ConnectionState.Open)");
            using (writer.BeginScope())
            {
                if (isAsync)
                {
                    writer.Write("await ").Write(connectionMemberName).Write(".OpenAsync(").Write(ctVar).WriteLine(").ConfigureAwait(false);");
                }
                else
                {
                    writer.Write(connectionMemberName).WriteLine(".Open();");
                }
            }

            // reader を取得
            if (isAsync)
            {
                writer.Write("await using var reader = await cmd.ExecuteReaderAsync(global::System.Data.CommandBehavior.SingleRow, ")
                      .Write(ctVar)
                      .WriteLine(").ConfigureAwait(false);");
                writer.Write("if (!await reader.ReadAsync(").Write(ctVar).WriteLine(").ConfigureAwait(false)) return null;");
            }
            else
            {
                writer.WriteLine("using var reader = cmd.ExecuteReader(global::System.Data.CommandBehavior.SingleRow);");
                writer.WriteLine("if (!reader.Read()) return null;");
            }

            // GetOrdinal 行
            EmitOrdinalDeclarations(writer, entity);

            // 戻り値構築
            writer.Write("return ");
            ReaderMappingEmitter.Emit(writer, entity, "reader");
            writer.WriteLine(";");
        }
    }

    private static void EmitSignature(IndentedWriter writer, QueryMethodModel method, bool isAsync)
    {
        // Signature: <accessibility> [async] partial <ReturnType> Name(params)
        // accessibility は public 固定 (v1)
        var entityFullName = method.Entity!.Value.TypeFullName;
        var nullableMark = method.ReturnShape.IsNullable ? "?" : string.Empty;
        var sb = new StringBuilder();
        sb.Append("public ");
        if (isAsync)
        {
            sb.Append("async ");
        }
        sb.Append("partial ");
        if (isAsync)
        {
            sb.Append("global::System.Threading.Tasks.Task<global::").Append(entityFullName).Append(nullableMark).Append(">");
        }
        else
        {
            sb.Append("global::").Append(entityFullName).Append(nullableMark);
        }
        sb.Append(' ').Append(method.MethodName).Append('(');

        // パラメータ: CancellationToken / Transaction も含めて宣言を出す
        var first = true;
        foreach (var p in method.Parameters)
        {
            if (!first)
            {
                sb.Append(", ");
            }
            first = false;
            switch (p.Kind)
            {
                case ParameterKind.CancellationToken:
                    sb.Append("global::System.Threading.CancellationToken ").Append(p.Name);
                    break;
                case ParameterKind.Transaction:
                    sb.Append("global::System.Data.Common.DbTransaction").Append(p.IsNullable ? "?" : string.Empty)
                      .Append(' ').Append(p.Name);
                    break;
                default:
                    sb.Append(FormatScalarType(p)).Append(' ').Append(p.Name);
                    break;
            }
        }
        sb.Append(')');
        writer.WriteLine(sb.ToString());
    }

    private static string FormatScalarType(ParameterModel p)
    {
        // primitives are kept as-is (e.g. "int"); ref types may be nullable
        var t = p.TypeFullName;
        // primitive keywords don't need global::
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
