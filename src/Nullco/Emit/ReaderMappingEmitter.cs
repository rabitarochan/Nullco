using Nullco.Dialects;
using Nullco.Models;
using System.Collections.Generic;
using System.Globalization;

namespace Nullco.Emit;

internal static class ReaderMappingEmitter
{
    public static void Emit(IndentedWriter writer, EntityShapeModel entity, string readerVarName, int? ctorArgCount = null, IDialect? dialect = null, NullcoBuildOptions? options = null)
    {
        switch (entity.ConstructionMode)
        {
            case EntityConstructionMode.PositionalRecord:
                EmitCtorOnly(writer, entity, readerVarName, entity.Columns.Length, dialect, options);
                break;
            case EntityConstructionMode.CtorAndProps:
                EmitCtorAndProps(writer, entity, readerVarName, ctorArgCount ?? entity.Columns.Length, dialect, options);
                break;
            case EntityConstructionMode.InitProperties:
            default:
                EmitInitProperties(writer, entity, readerVarName, dialect, options);
                break;
        }
    }

    public static void EmitCollectionLoop(
        IndentedWriter writer,
        EntityShapeModel entity,
        string readerVar,
        string resultListVar,
        bool isAsync,
        string? ctVar,
        IDialect? dialect = null,
        string awaitSuffix = ".ConfigureAwait(false)",
        NullcoBuildOptions? options = null)
    {
        var condition = isAsync
            ? "await " + readerVar + ".ReadAsync(" + (ctVar ?? "default(global::System.Threading.CancellationToken)") + ")" + awaitSuffix
            : readerVar + ".Read()";

        writer.Write("while (").Write(condition).WriteLine(")");
        using (writer.BeginBlock())
        {
            writer.Write(resultListVar).Write(".Add(");
            Emit(writer, entity, readerVar, ctorArgCount: null, dialect, options);
            writer.WriteLine(");");
        }
    }

    private static void EmitCtorOnly(IndentedWriter writer, EntityShapeModel entity, string reader, int argCount, IDialect? dialect, NullcoBuildOptions? options)
    {
        writer.Write("new global::").Write(entity.TypeFullName).Write("(");
        for (var i = 0; i < argCount; i++)
        {
            if (i > 0)
            {
                writer.Write(", ");
            }
            writer.Write(BuildReadExpression(entity.Columns[i], i, reader, dialect, options));
        }
        writer.Write(")");
    }

    private static void EmitInitProperties(IndentedWriter writer, EntityShapeModel entity, string reader, IDialect? dialect, NullcoBuildOptions? options)
    {
        writer.Write("new global::").Write(entity.TypeFullName).Write(" { ");
        for (var i = 0; i < entity.Columns.Length; i++)
        {
            if (i > 0)
            {
                writer.Write(", ");
            }
            var col = entity.Columns[i];
            writer.Write(col.MemberName).Write(" = ").Write(BuildReadExpression(col, i, reader, dialect, options));
        }
        writer.Write(" }");
    }

    private static void EmitCtorAndProps(IndentedWriter writer, EntityShapeModel entity, string reader, int ctorArgCount, IDialect? dialect, NullcoBuildOptions? options)
    {
        writer.Write("new global::").Write(entity.TypeFullName).Write("(");
        for (var i = 0; i < ctorArgCount; i++)
        {
            if (i > 0)
            {
                writer.Write(", ");
            }
            writer.Write(BuildReadExpression(entity.Columns[i], i, reader, dialect, options));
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
                writer.Write(col.MemberName).Write(" = ").Write(BuildReadExpression(col, i, reader, dialect, options));
            }
            writer.Write(" }");
        }
    }

    private static string BuildReadExpression(EntityColumnBinding col, int ordinal, string reader, IDialect? dialect, NullcoBuildOptions? options)
    {
        var oVar = "o" + ordinal.ToString(CultureInfo.InvariantCulture);
        var readExpr = BuildTypedReadExpression(col, oVar, reader, dialect, options);
        if (col.IsNullable)
        {
            return reader + ".IsDBNull(" + oVar + ") ? null : " + readExpr;
        }
        return readExpr;
    }

    internal static string BuildTypedReadExpression(EntityColumnBinding col, string oVar, string reader, IDialect? dialect, NullcoBuildOptions? options)
    {
        // v3.0 H-7: TypeHandler が target type に登録されていれば、 4-storage より優先して handler.Get(...) に切替
        if (options is { } o && TryFindHandler(o.TypeHandlers, col.MemberTypeFullName) is { } handlerTargetType)
        {
            return "__nullcoHandler_" + RepositoryEmitter.SanitizeIdent(handlerTargetType) + ".Get(" + reader + ", " + oVar + ")";
        }
        if (dialect is not null)
        {
            var mapping = dialect.ResolveTypeMapping(col.MemberTypeFullName, col.IsEnum);
            // DefaultDialect (NativeTypeName="") is unimplemented through v2.4; fall back to the existing ReaderMethodMap.
            if (!string.IsNullOrEmpty(mapping.NativeTypeName))
            {
                var typed = TryBuildStorageKindExpression(col, oVar, reader, mapping.StorageKind);
                if (typed is not null)
                {
                    return typed;
                }
            }
        }
        // Fallback: pick a Get* method from the legacy ReaderMethodMap.
        return reader + "." + GetReaderMethod(col.MemberTypeFullName) + "(" + oVar + ")";
    }

    internal static string? TryBuildStorageKindExpression(EntityColumnBinding col, string oVar, string reader, TypeStorageKind kind)
    {
        switch (kind)
        {
            case TypeStorageKind.Native:
                // Native types are handled by the existing Get* map.
                return null;
            case TypeStorageKind.IntegerStored:
                if (col.IsEnum)
                {
                    // v3.0 N-1: enum underlying ごとに Get* を出し分ける。 long/byte/short 等の overflow を防ぐ。
                    // ulong/uint/ushort は DbDataReader が直接の Get メソッドを持たないため GetFieldValue<T> に倒す。
                    var underlying = col.EnumUnderlyingTypeFullName ?? "int";
                    var (getExpr, needsObjectCast) = underlying switch
                    {
                        "byte" => (reader + ".GetByte(" + oVar + ")", false),
                        "sbyte" => (reader + ".GetFieldValue<sbyte>(" + oVar + ")", false),
                        "short" => (reader + ".GetInt16(" + oVar + ")", false),
                        "ushort" => (reader + ".GetFieldValue<ushort>(" + oVar + ")", false),
                        "int" => (reader + ".GetInt32(" + oVar + ")", false),
                        "uint" => (reader + ".GetFieldValue<uint>(" + oVar + ")", false),
                        "long" => (reader + ".GetInt64(" + oVar + ")", false),
                        "ulong" => (reader + ".GetFieldValue<ulong>(" + oVar + ")", false),
                        _ => (reader + ".GetInt32(" + oVar + ")", false),
                    };
                    // enum 直接キャスト ((MyEnum)(byte)) で underlying を保つ
                    _ = needsObjectCast;
                    return "(global::" + col.MemberTypeFullName + ")" + getExpr;
                }
                if (col.MemberTypeFullName is "bool" or "System.Boolean")
                {
                    return reader + ".GetInt32(" + oVar + ") != 0";
                }
                return null;
            case TypeStorageKind.TextStored:
                switch (col.MemberTypeFullName)
                {
                    case "System.Guid":
                        return "global::System.Guid.Parse(" + reader + ".GetString(" + oVar + "))";
                    case "System.DateOnly":
                        return "global::System.DateOnly.ParseExact(" + reader + ".GetString(" + oVar + "), \"yyyy-MM-dd\", global::System.Globalization.CultureInfo.InvariantCulture)";
                    case "System.TimeOnly":
                        return "global::System.TimeOnly.ParseExact(" + reader + ".GetString(" + oVar + "), \"HH:mm:ss.fffffff\", global::System.Globalization.CultureInfo.InvariantCulture)";
                    case "System.DateTimeOffset":
                        return "global::System.DateTimeOffset.Parse(" + reader + ".GetString(" + oVar + "), global::System.Globalization.CultureInfo.InvariantCulture, global::System.Globalization.DateTimeStyles.RoundtripKind)";
                    case "System.DateTime":
                        return "global::System.DateTime.Parse(" + reader + ".GetString(" + oVar + "), global::System.Globalization.CultureInfo.InvariantCulture, global::System.Globalization.DateTimeStyles.RoundtripKind)";
                    case "decimal":
                    case "System.Decimal":
                        return "decimal.Parse(" + reader + ".GetString(" + oVar + "), global::System.Globalization.CultureInfo.InvariantCulture)";
                    case "char":
                    case "System.Char":
                        // v3.4 PR#23 Bug 1 (N-9): DB 側が "" (空文字) を返した時に [0] で
                        // IndexOutOfRangeException になるのを防ぐ。 helper method
                        // __NullcoCharFromText は RepositoryEmitter が emit する。
                        return "__NullcoCharFromText(" + reader + ".GetString(" + oVar + "))";
                    default:
                        return null;
                }
            case TypeStorageKind.BlobStored:
                if (col.MemberTypeFullName is "System.Byte[]" or "byte[]")
                {
                    return "(byte[])" + reader + "[" + oVar + "]";
                }
                return null;
            default:
                return null;
        }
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
        // Fallback: unknown types would normally require a GetValue + cast at the call site,
        // but v1 only supports primitives + string. Return the generic GetValue.
        return "GetValue";
    }

    /// <summary>
    /// v3.0 H-7: TypeHandlers から column の MemberTypeFullName と一致する handler を発見し、 TargetTypeFullName を返す。
    /// 見つからなければ null。 (返却値は SanitizeIdent でフィールド名識別子化される)
    /// </summary>
    private static string? TryFindHandler(EquatableArray<Parsing.TypeHandlerInfo> handlers, string memberTypeFullName)
    {
        // 完全一致比較: nullable は呼び出し元の `col.IsNullable` で別途 IsDBNull check されているので、
        // ハンドラ T は non-null T を扱う想定
        for (var i = 0; i < handlers.Length; i++)
        {
            if (string.Equals(handlers[i].TargetTypeFullName, memberTypeFullName, System.StringComparison.Ordinal))
            {
                return handlers[i].TargetTypeFullName;
            }
        }
        return null;
    }
}
