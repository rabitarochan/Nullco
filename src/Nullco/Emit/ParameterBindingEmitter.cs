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
                EmitScalar(writer, dialect, cmdVarName, p.Name, p.Name, p.TypeFullName, p.IsNullable, p.IsEnum, localSuffix: Capitalize(p.Name), options, p.EnumUnderlyingTypeFullName);
                continue;
            }

            if (p.Kind == ParameterKind.Poco)
            {
                for (var i = 0; i < p.ExpandedProperties.Length; i++)
                {
                    var prop = p.ExpandedProperties[i];
                    var localSuffix = Capitalize(p.Name) + "_" + Capitalize(prop.SqlName);
                    EmitScalar(writer, dialect, cmdVarName, prop.SqlName, prop.AccessExpression, prop.TypeFullName, prop.IsNullable, prop.IsEnum, localSuffix, options, enumUnderlyingTypeFullName: null);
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
                      .Write(cmdVarName).Write(", ").Write(p.Name).WriteLine(");");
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
        string localSuffix,
        NullcoBuildOptions? options,
        string? enumUnderlyingTypeFullName = null)
    {
        var local = "p" + localSuffix;
        var placeholder = dialect.ParameterPrefix + sqlName;

        writer.Write("var ").Write(local).Write(" = ").Write(cmdVarName).WriteLine(".CreateParameter();");
        writer.Write(local).Write(".ParameterName = \"").Write(placeholder).WriteLine("\";");

        // v3.0 H-7: TypeHandler が登録されていれば handler.Set(parameter, value) に切替
        if (options is { } o && TryFindHandler(o.TypeHandlers, typeFullName) is { } handlerTargetType)
        {
            var fieldName = "__nullcoHandler_" + RepositoryEmitter.SanitizeIdent(handlerTargetType);
            // 事前に DbType も handler.TargetDbType から設定 (binding 経路の互換性のため)
            writer.Write(local).Write(".DbType = ").Write(fieldName).WriteLine(".TargetDbType;");
            if (isNullable)
            {
                writer.Write("if (").Write(valueExpression).WriteLine(".HasValue)");
                using (writer.BeginBlock())
                {
                    writer.Write(fieldName).Write(".Set(").Write(local).Write(", ").Write(valueExpression).WriteLine(".Value);");
                }
                writer.WriteLine("else");
                using (writer.BeginBlock())
                {
                    writer.Write(local).WriteLine(".Value = global::System.DBNull.Value;");
                }
            }
            else
            {
                writer.Write(fieldName).Write(".Set(").Write(local).Write(", ").Write(valueExpression).WriteLine(");");
            }
            writer.Write(cmdVarName).Write(".Parameters.Add(").Write(local).WriteLine(");");
            return;
        }

        EmitValueAssignment(writer, dialect, local, valueExpression, typeFullName, isNullable, isEnum, enumUnderlyingTypeFullName);
        writer.Write(cmdVarName).Write(".Parameters.Add(").Write(local).WriteLine(");");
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

    private static void EmitValueAssignment(
        IndentedWriter writer,
        IDialect dialect,
        string local,
        string valueExpression,
        string typeFullName,
        bool isNullable,
        bool isEnum,
        string? enumUnderlyingTypeFullName = null)
    {
        var mapping = dialect.ResolveTypeMapping(typeFullName, isEnum);
        var conversion = TryBuildValueConversion(mapping.StorageKind, typeFullName, isEnum, enumUnderlyingTypeFullName);

        if (conversion is null || string.IsNullOrEmpty(mapping.NativeTypeName))
        {
            // 既存挙動: そのまま渡す
            if (isNullable)
            {
                writer.Write(local).Write(".Value = (object?)").Write(valueExpression).WriteLine(" ?? global::System.DBNull.Value;");
            }
            else
            {
                writer.Write(local).Write(".Value = ").Write(valueExpression).WriteLine(";");
            }
            return;
        }

        if (isNullable)
        {
            // 値型: nullable は HasValue / .Value で分岐 (参照型 string は Native パスなので来ない)
            var converted = conversion(valueExpression + ".Value");
            writer.Write(local).Write(".Value = ").Write(valueExpression).Write(".HasValue ? (object)")
                  .Write(converted).Write(" : global::System.DBNull.Value;").WriteLine();
        }
        else
        {
            writer.Write(local).Write(".Value = ").Write(conversion(valueExpression)).WriteLine(";");
        }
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
            case TypeStorageKind.BlobStored:
                return typeFullName is "System.Guid" ? static v => v + ".ToByteArray()" : null;
            default:
                return null;
        }
    }

    private static string Capitalize(string s)
    {
        if (string.IsNullOrEmpty(s))
        {
            return s;
        }
        if (char.IsUpper(s[0]))
        {
            return s;
        }
        return char.ToUpperInvariant(s[0]) + s.Substring(1);
    }
}
