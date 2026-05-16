using Nullco.Models;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Nullco.Emit;

internal static class ReaderMappingEmitter
{
    public static void Emit(IndentedWriter writer, EntityShapeModel entity, string readerVarName, int? ctorArgCount = null)
    {
        switch (entity.ConstructionMode)
        {
            case EntityConstructionMode.PositionalRecord:
                EmitCtorOnly(writer, entity, readerVarName, entity.Columns.Length);
                break;
            case EntityConstructionMode.CtorAndProps:
                EmitCtorAndProps(writer, entity, readerVarName, ctorArgCount ?? entity.Columns.Length);
                break;
            case EntityConstructionMode.InitProperties:
            default:
                EmitInitProperties(writer, entity, readerVarName);
                break;
        }
    }

    public static void EmitCollectionLoop(
        IndentedWriter writer,
        EntityShapeModel entity,
        string readerVar,
        string resultListVar,
        bool isAsync,
        string? ctVar)
    {
        var condition = isAsync
            ? "await " + readerVar + ".ReadAsync(" + (ctVar ?? "default(global::System.Threading.CancellationToken)") + ").ConfigureAwait(false)"
            : readerVar + ".Read()";

        writer.Write("while (").Write(condition).WriteLine(")");
        using (writer.BeginBlock())
        {
            writer.Write(resultListVar).Write(".Add(");
            Emit(writer, entity, readerVar);
            writer.WriteLine(");");
        }
    }

    private static void EmitCtorOnly(IndentedWriter writer, EntityShapeModel entity, string reader, int argCount)
    {
        writer.Write("new global::").Write(entity.TypeFullName).Write("(");
        for (var i = 0; i < argCount; i++)
        {
            if (i > 0)
            {
                writer.Write(", ");
            }
            writer.Write(BuildReadExpression(entity.Columns[i], i, reader));
        }
        writer.Write(")");
    }

    private static void EmitInitProperties(IndentedWriter writer, EntityShapeModel entity, string reader)
    {
        writer.Write("new global::").Write(entity.TypeFullName).Write(" { ");
        for (var i = 0; i < entity.Columns.Length; i++)
        {
            if (i > 0)
            {
                writer.Write(", ");
            }
            var col = entity.Columns[i];
            writer.Write(col.MemberName).Write(" = ").Write(BuildReadExpression(col, i, reader));
        }
        writer.Write(" }");
    }

    private static void EmitCtorAndProps(IndentedWriter writer, EntityShapeModel entity, string reader, int ctorArgCount)
    {
        writer.Write("new global::").Write(entity.TypeFullName).Write("(");
        for (var i = 0; i < ctorArgCount; i++)
        {
            if (i > 0)
            {
                writer.Write(", ");
            }
            writer.Write(BuildReadExpression(entity.Columns[i], i, reader));
        }
        writer.Write(")");

        if (ctorArgCount < entity.Columns.Length)
        {
            writer.Write(" { ");
            for (var i = ctorArgCount; i < entity.Columns.Length; i++)
            {
                if (i > ctorArgCount)
                {
                    writer.Write(", ");
                }
                var col = entity.Columns[i];
                writer.Write(col.MemberName).Write(" = ").Write(BuildReadExpression(col, i, reader));
            }
            writer.Write(" }");
        }
    }

    private static string BuildReadExpression(EntityColumnBinding col, int ordinal, string reader)
    {
        var oVar = "o" + ordinal.ToString(CultureInfo.InvariantCulture);
        var readerCall = reader + "." + GetReaderMethod(col.MemberTypeFullName) + "(" + oVar + ")";
        if (col.IsNullable)
        {
            return reader + ".IsDBNull(" + oVar + ") ? null : " + readerCall;
        }
        return readerCall;
    }

    private static readonly Dictionary<string, string> ReaderMethodMap = new()
    {
        ["bool"] = "GetBoolean",
        ["byte"] = "GetByte",
        ["char"] = "GetChar",
        ["short"] = "GetInt16",
        ["int"] = "GetInt32",
        ["long"] = "GetInt64",
        ["float"] = "GetFloat",
        ["double"] = "GetDouble",
        ["decimal"] = "GetDecimal",
        ["string"] = "GetString",
        ["System.Boolean"] = "GetBoolean",
        ["System.Byte"] = "GetByte",
        ["System.Char"] = "GetChar",
        ["System.Int16"] = "GetInt16",
        ["System.Int32"] = "GetInt32",
        ["System.Int64"] = "GetInt64",
        ["System.Single"] = "GetFloat",
        ["System.Double"] = "GetDouble",
        ["System.Decimal"] = "GetDecimal",
        ["System.String"] = "GetString",
        ["System.DateTime"] = "GetDateTime",
        ["System.Guid"] = "GetGuid",
    };

    private static string GetReaderMethod(string typeFullName)
    {
        if (ReaderMethodMap.TryGetValue(typeFullName, out var method))
        {
            return method;
        }
        // フォールバック: 不明型は GetValue + キャストを呼び出し側で扱う想定だが、
        // v1 はプリミティブ + string 限定。汎用 GetValue + cast を返す。
        return "GetValue";
    }
}
