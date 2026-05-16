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
                EmitScalar(writer, dialect, cmdVarName, p.Name, p.Name, p.IsNullable, localSuffix: Capitalize(p.Name));
                continue;
            }

            if (p.Kind == ParameterKind.Poco)
            {
                for (var i = 0; i < p.ExpandedProperties.Length; i++)
                {
                    var prop = p.ExpandedProperties[i];
                    var localSuffix = Capitalize(p.Name) + "_" + Capitalize(prop.SqlName);
                    EmitScalar(writer, dialect, cmdVarName, prop.SqlName, prop.AccessExpression, prop.IsNullable, localSuffix);
                }
                continue;
            }

            // CancellationToken / Transaction / InClauseCollection は別経路
        }
    }

    private static void EmitScalar(IndentedWriter writer, IDialect dialect, string cmdVarName, string sqlName, string valueExpression, bool isNullable, string localSuffix)
    {
        var local = "p" + localSuffix;
        var placeholder = dialect.ParameterPrefix + sqlName;

        writer.Write("var ").Write(local).Write(" = ").Write(cmdVarName).WriteLine(".CreateParameter();");
        writer.Write(local).Write(".ParameterName = \"").Write(placeholder).WriteLine("\";");
        if (isNullable)
        {
            writer.Write(local).Write(".Value = (object?)").Write(valueExpression).WriteLine(" ?? global::System.DBNull.Value;");
        }
        else
        {
            writer.Write(local).Write(".Value = ").Write(valueExpression).WriteLine(";");
        }
        writer.Write(cmdVarName).Write(".Parameters.Add(").Write(local).WriteLine(");");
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
