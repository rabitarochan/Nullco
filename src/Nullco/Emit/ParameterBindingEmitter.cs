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
            if (p.Kind != ParameterKind.Scalar)
            {
                // CancellationToken / Transaction / Poco / InClauseCollection は別 Emitter (v1 では Scalar 以外未対応)
                continue;
            }

            var local = "p" + Capitalize(p.Name);
            var placeholder = dialect.ParameterPrefix + p.Name;

            writer.Write("var ").Write(local).Write(" = ").Write(cmdVarName).WriteLine(".CreateParameter();");
            writer.Write(local).Write(".ParameterName = \"").Write(placeholder).WriteLine("\";");
            if (p.IsNullable)
            {
                writer.Write(local).Write(".Value = (object?)").Write(p.Name).WriteLine(" ?? global::System.DBNull.Value;");
            }
            else
            {
                writer.Write(local).Write(".Value = ").Write(p.Name).WriteLine(";");
            }
            writer.Write(cmdVarName).Write(".Parameters.Add(").Write(local).WriteLine(");");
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
