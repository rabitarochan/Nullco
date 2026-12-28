using Nullco.Aggregates;
using Nullco.Dialects;
using Nullco.Models;
using System.Collections.Generic;

namespace Nullco.Emit;

internal static class ParameterBindingEmitter
{
    public static void Emit(IndentedWriter writer, IEnumerable<ParameterModel> parameters, IDialect dialect, string cmdVarName)
        => Emit(writer, parameters, dialect, cmdVarName, options: null);

    public static void Emit(IndentedWriter writer, IEnumerable<ParameterModel> parameters, IDialect dialect, string cmdVarName, NullcoBuildOptions? options)
    {
        foreach (var p in parameters)
        {
            if (p.Kind == ParameterKind.Scalar)
            {
                EmitScalar(writer, dialect, cmdVarName, p.Name, AggregateSymbols.Identifier(p.Name), p.TypeFullName, p.IsNullable, p.IsEnum, options, p.EnumUnderlyingTypeFullName);
                continue;
            }

            if (p.Kind == ParameterKind.Poco)
            {
                for (var i = 0; i < p.ExpandedProperties.Length; i++)
                {
                    var prop = p.ExpandedProperties[i];
                    EmitScalar(writer, dialect, cmdVarName, prop.SqlName, prop.AccessExpression, prop.TypeFullName, prop.IsNullable, prop.IsEnum, options, prop.EnumUnderlyingTypeFullName);
                }
                continue;
            }

            // v3.2 PR#14: DbParameterRaw ([NullcoOutput] 付き DbParameter / 派生)。
            // ParameterName / Direction 等は caller 責務。
            // v3.4 hotfix: SqlParameter / NpgsqlParameter 等は内部に Parent (owning collection) 参照を
            // 持っており、 同じ instance を複数 command で使い回すと
            // 「既に別 collection に属する」例外を投げる。 NullcoDbParameter.SafeAdd 経由で
            // 旧 collection から detach してから新 command に Add する emit に切り替え。
            // reflection は Abstractions 1 箇所に閉じ込め、 generator は string emit のみ行う。
            if (p.Kind == ParameterKind.DbParameterRaw)
            {
                writer.Write("global::Nullco.Abstractions.NullcoDbParameter.SafeAdd(")
                      .Write(cmdVarName).Write(", ").Write(AggregateSymbols.Identifier(p.Name)).WriteLine(");");
                continue;
            }

            // CancellationToken / Transaction / InClauseCollection は別経路
        }
    }

    private static void EmitScalar(
        IndentedWriter writer,
        IDialect dialect,
        string cmdVarName,
        string sqlName,
        string valueExpression,
        string typeFullName,
        bool isNullable,
        bool isEnum,
        NullcoBuildOptions? options,
        string? enumUnderlyingTypeFullName = null)
    {
        writer.Write("global::Nullco.Abstractions.NullcoDbParameter.Add(").Write(cmdVarName).Write(", ")
              .Write(SqlLiteralWriter.Escape(dialect.ParameterPrefix + sqlName)).Write(", ");
        if (options is { } o && TryFindHandler(o.TypeHandlers, typeFullName) is { } handlerTargetType)
        {
            writer.Write(valueExpression).Write(", __nullcoHandler_").Write(RepositoryEmitter.SanitizeIdent(handlerTargetType));
        }
        else
        {
            writer.Write(BuildValue(dialect, valueExpression, typeFullName, isNullable, isEnum, enumUnderlyingTypeFullName));
            if (isNullable && NullType(dialect, typeFullName, isEnum, enumUnderlyingTypeFullName) is { } nullType)
            {
                writer.Write(", global::System.Data.DbType.").Write(nullType);
            }
        }
        writer.WriteLine(");");
    }

    private static string? TryFindHandler(EquatableArray<Parsing.TypeHandlerInfo> handlers, string typeFullName)
    {
        for (var i = 0; i < handlers.Length; i++)
        {
            if (string.Equals(handlers[i].TargetTypeFullName, typeFullName, System.StringComparison.Ordinal))
            {
                return handlers[i].TargetTypeFullName;
            }
        }
        return null;
    }

    /// <summary>IN 句の値を渡す。 単独の値と同じ変換をするため、 一致の結果は <c>=</c> と変わらない。</summary>
    public static void EmitList(IndentedWriter writer, ParameterModel parameter, string list, IDialect dialect, string cmdVarName, NullcoBuildOptions options)
    {
        writer.Write("global::Nullco.Abstractions.NullcoDbParameter.AddList(").Write(cmdVarName).Write(", ")
              .Write(SqlLiteralWriter.Escape(dialect.ParameterPrefix + parameter.Name + "_")).Write(", ").Write(list);
        if (parameter.Element is { } element)
        {
            if (TryFindHandler(options.TypeHandlers, element.TypeFullName) is { } handlerTargetType)
            {
                writer.Write(", __nullcoHandler_").Write(RepositoryEmitter.SanitizeIdent(handlerTargetType));
            }
            else
            {
                var value = BuildValue(dialect, "value", element.TypeFullName, element.IsNullableValue, parameter.IsEnum, parameter.EnumUnderlyingTypeFullName);
                if (value != "value") writer.Write(", static value => ").Write(value);
            }
        }
        writer.WriteLine(");");
    }

    /// <summary>parameter に渡す値の式。 null は実行時に DBNull へ変わる。</summary>
    private static string BuildValue(IDialect dialect, string valueExpression, string typeFullName, bool isNullable, bool isEnum, string? enumUnderlyingTypeFullName)
    {
        var conversion = FindConversion(dialect, typeFullName, isEnum, enumUnderlyingTypeFullName);
        if (conversion is null)
        {
            return valueExpression;
        }
        // 変換が要るのは値型だけなので、 null は HasValue で分ける
        return isNullable
            ? valueExpression + ".HasValue ? (object)(" + conversion(valueExpression + ".Value") + ") : null"
            : conversion(valueExpression);
    }

    /// <summary>driver に渡す前の変換。 そのまま渡せる型なら null。</summary>
    internal static System.Func<string, string>? FindConversion(IDialect dialect, string typeFullName, bool isEnum, string? enumUnderlyingTypeFullName)
    {
        // 符号無し整数と sbyte を受け付ける driver は SQLite と MySQL だけなので、 値が収まる型にする
        if (dialect is PostgreSqlDialect or SqlServerDialect or OracleDialect
            && (isEnum ? enumUnderlyingTypeFullName : typeFullName) switch { "sbyte" => "short", "ushort" => "int", "uint" => "long", "ulong" => "decimal", _ => null } is { } wider)
        {
            // enum から decimal へは直接変換できない
            var underlying = isEnum && wider == "decimal" ? "(ulong)" : string.Empty;
            return v => "(" + wider + ")" + underlying + v;
        }
        if (dialect is PostgreSqlDialect && typeFullName == "System.DateTimeOffset")
        {
            // timestamptz は UTC の瞬間だけを保存し、 Npgsql は offset が 0 でない値を拒否する
            return static v => v + ".ToUniversalTime()";
        }
        var mapping = dialect.ResolveTypeMapping(typeFullName, isEnum);
        return mapping.NativeTypeName.Length == 0 ? null : TryBuildValueConversion(mapping.StorageKind, typeFullName, isEnum, enumUnderlyingTypeFullName);
    }

    /// <summary>
    /// 値が null のときに付ける型。 PostgreSQL は <c>@p IS NULL</c> のように型を推測できない SQL を拒否し、
    /// SQL Server は型の無い null を varbinary の列に入れられない。
    /// </summary>
    private static string? NullType(IDialect dialect, string typeFullName, bool isEnum, string? enumUnderlyingTypeFullName)
    {
        if (typeFullName is "byte[]")
        {
            return "Binary";
        }
        if (dialect is not PostgreSqlDialect)
        {
            return null;
        }
        return (isEnum ? enumUnderlyingTypeFullName : typeFullName) switch
        {
            "bool" => "Boolean",
            "byte" or "sbyte" or "short" => "Int16",
            "ushort" or "int" => "Int32",
            "uint" or "long" => "Int64",
            "float" => "Single",
            "double" => "Double",
            "ulong" or "decimal" => "Decimal",
            "string" or "char" => "String",
            "System.Guid" => "Guid",
            // Npgsql の DateTime は timestamptz、 DateTime2 は timestamp を指す
            "System.DateTime" => "DateTime2",
            "System.DateTimeOffset" => "DateTimeOffset",
            "System.DateOnly" => "Date",
            "System.TimeOnly" => "Time",
            _ => null,
        };
    }

    internal static System.Func<string, string>? TryBuildValueConversion(TypeStorageKind kind, string typeFullName, bool isEnum, string? enumUnderlyingTypeFullName = null)
    {
        switch (kind)
        {
            case TypeStorageKind.Native:
                return null;
            case TypeStorageKind.IntegerStored:
                if (isEnum)
                {
                    // v3.0 N-1: enum underlying ごとに cast を出し分け、 DbParameter.Value に boxing する。
                    // 例: long underlying なら (long)value、 byte underlying なら (byte)value。
                    var underlying = enumUnderlyingTypeFullName ?? "int";
                    return v => "(" + underlying + ")" + v;
                }
                if (typeFullName is "bool" or "System.Boolean")
                {
                    return v => v + " ? 1 : 0";
                }
                return null;
            case TypeStorageKind.TextStored:
                switch (typeFullName)
                {
                    case "System.Guid":
                        return v => v + ".ToString(\"D\")";
                    case "System.DateOnly":
                        return v => v + ".ToString(\"yyyy-MM-dd\", global::System.Globalization.CultureInfo.InvariantCulture)";
                    case "System.TimeOnly":
                        return v => v + ".ToString(\"HH:mm:ss.fffffff\", global::System.Globalization.CultureInfo.InvariantCulture)";
                    case "System.DateTimeOffset":
                        return v => v + ".ToString(\"O\", global::System.Globalization.CultureInfo.InvariantCulture)";
                    case "System.DateTime":
                        return v => v + ".ToString(\"O\", global::System.Globalization.CultureInfo.InvariantCulture)";
                    case "decimal":
                    case "System.Decimal":
                        return v => v + ".ToString(global::System.Globalization.CultureInfo.InvariantCulture)";
                    case "char":
                    case "System.Char":
                        return v => v + ".ToString()";
                    default:
                        return null;
                }
            case TypeStorageKind.DateTimeStored:
                return typeFullName is "System.DateOnly"
                    ? static v => v + ".ToDateTime(default(global::System.TimeOnly))"
                    : static v => v + ".ToTimeSpan()";
            case TypeStorageKind.BlobStored:
                return typeFullName is "System.Guid" ? static v => v + ".ToByteArray()" : null;
            default:
                return null;
        }
    }

}
