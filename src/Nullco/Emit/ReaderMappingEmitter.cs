using Nullco.Aggregates;
using Nullco.Dialects;
using Nullco.Models;
using System.Collections.Generic;
using System.Globalization;

namespace Nullco.Emit;

internal static class ReaderMappingEmitter
{
    public static void Emit(IndentedWriter writer, EntityShapeModel entity, string readerVarName, int? ctorArgCount = null, IDialect? dialect = null, NullcoBuildOptions? options = null, IReadOnlyList<string>? ordinalNames = null)
    {
        var columns = entity.Columns;
        var ordinals = ordinalNames ?? OrdinalNames(entity, []);
        var argumentCount = entity.ConstructionMode switch
        {
            EntityConstructionMode.PositionalRecord => columns.Length,
            EntityConstructionMode.CtorAndProps => ctorArgCount ?? CountConstructorArguments(entity),
            _ => 0,
        };
        if (entity.ConstructionMode == EntityConstructionMode.SingleValue)
        {
            writer.Write(BuildReadExpression(columns[0], ordinals[0], readerVarName, dialect, options));
            return;
        }

        // 1 行に 1 列ずつ書き、 SQL の列と見比べられるようにする
        writer.Write("new ").Write(entity.Implementation is { } implementation
            ? RepositoryEmitter.ProjectionsClass + "." + implementation.Name
            : TypeName(entity));
        if (argumentCount > 0 || columns.Length == 0)
        {
            writer.Write("(");
        }
        using (writer.BeginScope())
        {
            for (var i = 0; i < argumentCount; i++)
            {
                writer.WriteLine(i == 0 ? string.Empty : ",");
                if (columns[i].ConstructorParameterName is { } parameter)
                {
                    writer.Write(AggregateSymbols.Identifier(parameter)).Write(": ");
                }
                writer.Write(BuildReadExpression(columns[i], ordinals[i], readerVarName, dialect, options));
            }
        }
        if (argumentCount > 0 || columns.Length == 0)
        {
            writer.Write(")");
        }
        if (argumentCount == columns.Length)
        {
            return;
        }
        writer.WriteLine();
        writer.WriteLine("{");
        using (writer.BeginScope())
        {
            for (var i = argumentCount; i < columns.Length; i++)
            {
                writer.Write(AggregateSymbols.Identifier(columns[i].MemberName)).Write(" = ")
                      .Write(BuildReadExpression(columns[i], ordinals[i], readerVarName, dialect, options)).WriteLine(",");
            }
        }
        writer.Write("}");
    }

    /// <summary>1 行を読んだ結果の型。</summary>
    public static string TypeName(EntityShapeModel entity)
        => entity.ConstructionMode == EntityConstructionMode.SingleValue
            ? FormatTypeArgument(entity.TypeFullName) + (entity.Columns[0].IsNullable ? "?" : string.Empty)
            : "global::" + entity.TypeFullName;

    /// <summary>列番号を入れる local 変数の名前 (<c>UserName</c> なら <c>userNameColumn</c>)。 <paramref name="reserved"/> とは重ならない。</summary>
    public static IReadOnlyList<string> OrdinalNames(EntityShapeModel entity, IEnumerable<string> reserved)
    {
        if (entity.ConstructionMode == EntityConstructionMode.SingleValue)
        {
            return ["0"];
        }
        var used = new HashSet<string>(reserved, System.StringComparer.Ordinal);
        var names = new List<string>(entity.Columns.Length);
        foreach (var column in entity.Columns)
        {
            var stem = char.ToLowerInvariant(column.MemberName[0]) + column.MemberName.Substring(1) + "Column";
            var name = stem;
            for (var i = 2; !used.Add(name); i++)
            {
                name = stem + i.ToString(CultureInfo.InvariantCulture);
            }
            names.Add(name);
        }
        return names;
    }

    /// <summary>constructor に渡す列は先頭に並んでいる。 残りは object initializer で設定する。</summary>
    private static int CountConstructorArguments(EntityShapeModel entity)
    {
        var count = 0;
        while (count < entity.Columns.Length && entity.Columns[count].ConstructorParameterName is not null)
        {
            count++;
        }
        return count == 0 ? entity.Columns.Length : count;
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
        NullcoBuildOptions? options = null,
        IReadOnlyList<string>? ordinalNames = null)
    {
        var condition = isAsync
            ? "await " + readerVar + ".ReadAsync(" + (ctVar ?? "default(global::System.Threading.CancellationToken)") + ")" + awaitSuffix
            : readerVar + ".Read()";

        writer.Write("while (").Write(condition).WriteLine(")");
        using (writer.BeginBlock())
        {
            writer.Write(resultListVar).Write(".Add(");
            Emit(writer, entity, readerVar, ctorArgCount: null, dialect, options, ordinalNames);
            writer.WriteLine(");");
        }
    }

    private static string BuildReadExpression(EntityColumnBinding col, string oVar, string reader, IDialect? dialect, NullcoBuildOptions? options)
    {
        var readExpr = BuildTypedReadExpression(col, oVar, reader, dialect, options);
        return col.IsNullable ? reader + ".IsDBNull(" + oVar + ") ? null : " + readExpr : readExpr;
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
        if (ReaderMethodMap.TryGetValue(col.MemberTypeFullName, out var method))
        {
            return reader + "." + method + "(" + oVar + ")";
        }
        return ReadUnsigned(col.MemberTypeFullName, reader, oVar)
            ?? reader + ".GetFieldValue<" + FormatTypeArgument(col.MemberTypeFullName) + ">(" + oVar + ")";
    }

    /// <summary>DB に無い整数型。 どの幅の列でも読めるように、 driver が返した値を変換する。</summary>
    private static string? ReadUnsigned(string typeFullName, string reader, string ordinal)
    {
        var method = typeFullName switch
        {
            "sbyte" => "ToSByte",
            "ushort" => "ToUInt16",
            "uint" => "ToUInt32",
            "ulong" => "ToUInt64",
            _ => null,
        };
        return method is null ? null : "global::System.Convert." + method + "(" + reader + ".GetValue(" + ordinal + "), global::System.Globalization.CultureInfo.InvariantCulture)";
    }

    /// <summary>生成コードに書く型の名前。 keyword や配列にはそのまま、 それ以外には <c>global::</c> を付ける。</summary>
    internal static string FormatTypeArgument(string typeFullName)
        => typeFullName.StartsWith("global::", System.StringComparison.Ordinal) || typeFullName.IndexOf('.') < 0 && IsKeyword(typeFullName)
            ? typeFullName
            : "global::" + typeFullName;

    private static bool IsKeyword(string typeFullName)
    {
        var end = typeFullName.IndexOfAny(['[', '?']);
        return (end < 0 ? typeFullName : typeFullName.Substring(0, end)) is "bool" or "byte" or "sbyte" or "char" or "short" or "ushort" or "int" or "uint"
            or "long" or "ulong" or "float" or "double" or "decimal" or "string" or "object";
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
                    var underlying = col.EnumUnderlyingTypeFullName ?? "int";
                    var value = ReadUnsigned(underlying, reader, oVar) ?? reader + underlying switch
                    {
                        "byte" => ".GetByte(",
                        "short" => ".GetInt16(",
                        "long" => ".GetInt64(",
                        _ => ".GetInt32(",
                    } + oVar + ")";
                    return "(global::" + col.MemberTypeFullName + ")" + value;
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
                        // SQLite の time() は小数部の無い HH:mm:ss を返す
                        return "global::System.TimeOnly.Parse(" + reader + ".GetString(" + oVar + "), global::System.Globalization.CultureInfo.InvariantCulture)";
                    case "System.DateTimeOffset":
                        return "global::System.DateTimeOffset.Parse(" + reader + ".GetString(" + oVar + "), global::System.Globalization.CultureInfo.InvariantCulture, global::System.Globalization.DateTimeStyles.RoundtripKind)";
                    case "System.DateTime":
                        return "global::System.DateTime.Parse(" + reader + ".GetString(" + oVar + "), global::System.Globalization.CultureInfo.InvariantCulture, global::System.Globalization.DateTimeStyles.RoundtripKind)";
                    case "decimal":
                    case "System.Decimal":
                        // SQLite が数値で保存した小さい値は 1.0e-05 の形になる
                        return "decimal.Parse(" + reader + ".GetString(" + oVar + "), global::System.Globalization.NumberStyles.Float, global::System.Globalization.CultureInfo.InvariantCulture)";
                    case "char":
                    case "System.Char":
                        // v3.4 PR#23 Bug 1 (N-9): DB 側が "" (空文字) を返した時に [0] で
                        // IndexOutOfRangeException になるのを防ぐ。 helper method
                        // __NullcoCharFromText は RepositoryEmitter が emit する。
                        return "__NullcoCharFromText(" + reader + ".GetString(" + oVar + "))";
                    default:
                        return null;
                }
            case TypeStorageKind.DateTimeStored:
                return col.MemberTypeFullName is "System.DateOnly"
                    ? "global::System.DateOnly.FromDateTime(" + reader + ".GetDateTime(" + oVar + "))"
                    : "global::System.TimeOnly.FromTimeSpan(" + reader + ".GetFieldValue<global::System.TimeSpan>(" + oVar + "))";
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
