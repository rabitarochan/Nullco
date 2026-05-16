using Nullco.Dialects;
using Nullco.Models;
using System.Collections.Generic;

namespace Nullco.Emit;

internal static class ParameterBindingEmitter
{
    public static void Emit(IndentedWriter writer, IEnumerable<ParameterModel> parameters, IDialect dialect, string cmdVarName)
    {
        foreach (var p in parameters)
        {
            if (p.Kind == ParameterKind.Scalar)
            {
                EmitScalar(writer, dialect, cmdVarName, p.Name, p.Name, p.TypeFullName, p.IsNullable, p.IsEnum, localSuffix: Capitalize(p.Name));
                continue;
            }

            if (p.Kind == ParameterKind.Poco)
            {
                for (var i = 0; i < p.ExpandedProperties.Length; i++)
                {
                    var prop = p.ExpandedProperties[i];
                    var localSuffix = Capitalize(p.Name) + "_" + Capitalize(prop.SqlName);
                    EmitScalar(writer, dialect, cmdVarName, prop.SqlName, prop.AccessExpression, prop.TypeFullName, prop.IsNullable, prop.IsEnum, localSuffix);
                }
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
        string localSuffix)
    {
        var local = "p" + localSuffix;
        var placeholder = dialect.ParameterPrefix + sqlName;

        writer.Write("var ").Write(local).Write(" = ").Write(cmdVarName).WriteLine(".CreateParameter();");
        writer.Write(local).Write(".ParameterName = \"").Write(placeholder).WriteLine("\";");
        EmitValueAssignment(writer, dialect, local, valueExpression, typeFullName, isNullable, isEnum);
        writer.Write(cmdVarName).Write(".Parameters.Add(").Write(local).WriteLine(");");
    }

    private static void EmitValueAssignment(
        IndentedWriter writer,
        IDialect dialect,
        string local,
        string valueExpression,
        string typeFullName,
        bool isNullable,
        bool isEnum)
    {
        var mapping = dialect.ResolveTypeMapping(typeFullName, isEnum);
        var conversion = TryBuildValueConversion(mapping.StorageKind, typeFullName, isEnum);

        if (conversion is null || string.IsNullOrEmpty(mapping.DbType))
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

    private static System.Func<string, string>? TryBuildValueConversion(TypeStorageKind kind, string typeFullName, bool isEnum)
    {
        switch (kind)
        {
            case TypeStorageKind.Native:
                return null;
            case TypeStorageKind.IntegerStored:
                if (isEnum)
                {
                    return v => "(int)" + v;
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
                return null;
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
