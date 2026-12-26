using System;
using System.Collections.Generic;
using System.Linq;
using Nullco.Emit;
using Nullco.Models;

namespace Nullco.Aggregates;

/// <summary>集約の保存・読込・削除で実行する SQL を、 定数として出力する。</summary>
internal sealed class AggregateSqlEmitter(IndentedWriter writer, SqlNames names, NullcoBuildOptions options, string runtimeDialect)
{
    private const string Ns = "global::Nullco.Abstractions.";

    private readonly Dictionary<SqlTable, string> _classNames = new();

    public void Emit(SqlTable root)
    {
        writer.WriteLine("/// <summary>保存・読込・削除で実行する SQL。 実行時もこの文字列をそのまま使う。</summary>");
        writer.WriteLine("private static class " + SqlNames.SqlClass);
        using (writer.BeginBlock())
        {
            EmitTable(root, "Root");
            if (options.IsCustomNamingConvention)
            {
                writer.WriteLine();
                writer.WriteLine("private static readonly " + Ns + "INullcoNamingConvention Naming = new global::" + options.CustomNamingConventionTypeName + "();");
                writer.WriteLine();
                writer.WriteLine("/// <summary>命名規則が決めるテーブル名と列名。</summary>");
                writer.WriteLine("public static string Convert(string name) => Naming.Convert(name);");
                writer.WriteLine();
                writer.WriteLine("/// <summary>命名規則が決める名前を、 SQL に書ける形にする。</summary>");
                writer.WriteLine("public static string Name(string name) => Quote(Convert(name));");
                writer.WriteLine();
                writer.WriteLine("public static string Quote(string name) => " + Ns + "RelationalDialect." + runtimeDialect + ".QuoteIdentifier(name);");
            }
        }
    }

    /// <summary>実行時の <c>RootSql</c> を作る式。 SQL の定数を参照するだけで、 組み立ては行わない。</summary>
    public void EmitInstance(SqlTable root)
    {
        writer.WriteLine("new " + Ns + "RootSql");
        EmitMembers(root);
    }

    private void EmitLiteral(string sql)
    {
        // class の中では、 helper を修飾せずに呼べる
        var parts = names.ToParts(sql).ConvertAll(static p => p.IsExpression ? p with { Value = p.Value.Replace(SqlNames.SqlClass + ".", string.Empty) } : p);
        if (sql.StartsWith("SELECT", StringComparison.Ordinal) || sql.IndexOf('\n') >= 0) SqlLiteralWriter.Write(writer, parts, options.UseRawStrings);
        else SqlLiteralWriter.WriteInline(writer, parts);
    }

    private void EmitTable(SqlTable table, string className)
    {
        _classNames.Add(table, className);
        writer.WriteLine("/// <summary>" + Escape(table.Path.Length == 0 ? table.Entity.ClassName : table.Path + " (" + table.Entity.ClassName + ")") + "</summary>");
        writer.WriteLine("public static class " + className);
        using (writer.BeginBlock())
        {
            var isFirst = true;
            foreach (var (name, parameter, sql) in Statements(table))
            {
                if (!isFirst) writer.WriteLine();
                isFirst = false;
                writer.Write(parameter is not null ? "public static string " + name + "(" + parameter + ") => "
                    : names.IsConstant(sql) ? "public const string " + name + " = "
                    : "public static readonly string " + name + " = ");
                EmitLiteral(sql);
                writer.WriteLine(";");
            }
        }
        foreach (var child in table.Children)
        {
            writer.WriteLine();
            var childName = "Child_" + child.Path.Replace(".", "_");
            while (_classNames.ContainsValue(childName)) childName += "_";
            EmitTable(child, childName);
        }
    }

    private static IEnumerable<(string Name, string? Parameter, string Sql)> Statements(SqlTable table)
    {
        var isRoot = table.Path.Length == 0;
        if (isRoot)
        {
            yield return ("Table", null, table.Quoted);
            yield return ("Select", null, table.Select);
            yield return ("SelectById", null, table.SelectById);
            yield return ("SelectByIds", "string ids", table.SelectByIds("ids"));
            if (table.Ids.Length > 1) yield return ("IdCondition", "int i", table.IdCondition("i"));
            yield return ("SelectIds", null, table.SelectIds);
            yield return ("Exists", null, table.Exists);
            yield return ("ExistsById", null, table.ExistsById);
            yield return ("Count", null, table.Count);
        }
        else
        {
            yield return ("SelectByParents", "string parents", table.SelectByParents("parents"));
            if (table.HasCompositeParent) yield return ("ParentCondition", "int i", table.ParentCondition("i"));
            if (table.IsReadOnly) yield break;
        }

        if (table.NextId is { } nextId) yield return ("NextId", null, nextId);
        if (table.InsertGeneratingId is { } generating) yield return ("InsertGeneratingId", null, generating);
        yield return ("Insert", null, table.Insert);
        if (table.CanInsertRows)
        {
            yield return ("InsertRows", "string rows", table.InsertRows("rows"));
            yield return ("InsertRow", "int i", table.InsertRow("i"));
        }

        if (!isRoot)
        {
            yield return ("Delete", null, table.DeleteByRoot);
            yield return ("DeleteByRoots", "string roots", table.DeleteByRoots("roots"));
            if (table.HasCompositeRoot) yield return ("RootCondition", "int i", table.RootCondition("i"));
            yield return ("DeleteAll", null, table.DeleteAll);
            yield break;
        }
        var isVersionNullable = table.Version?.Source.Property.Value!.IsNullable == true;
        if (table.Update(isUnversioned: false) is { } update)
        {
            yield return ("Update", null, update);
            if (isVersionNullable) yield return ("UpdateUnversioned", null, table.Update(isUnversioned: true)!);
        }
        yield return ("Delete", null, table.DeleteById);
        yield return ("DeleteByIds", "string ids", table.DeleteByIds("ids"));
        if (table.Version is not null)
        {
            yield return ("DeleteVersion", null, table.DeleteVersion(isUnversioned: false));
            if (isVersionNullable) yield return ("DeleteUnversioned", null, table.DeleteVersion(isUnversioned: true));
        }
        yield return ("DeleteAll", null, table.DeleteAll);
    }

    private void EmitMembers(SqlTable table)
    {
        writer.WriteLine("{");
        using (writer.BeginScope())
        {
            foreach (var (name, _, _) in Statements(table))
            {
                writer.WriteLine(name + " = " + SqlNames.SqlClass + "." + _classNames[table] + "." + name + ",");
            }
            if (table is { CanInsertRows: true, IsReadOnly: false })
            {
                writer.WriteLine("InsertRowSeparator = " + AggregateSymbols.Literal(table.InsertRowSeparator) + ",");
            }
            if (table.Path.Length == 0)
            {
                if (table.CurrentVersionParameter is { } version) writer.WriteLine("CurrentVersionParameter = " + AggregateSymbols.Literal(version) + ",");
            }
            else
            {
                writer.WriteLine("LinkParameters = new[] { " + string.Join(", ", table.LinkParameters.Select(AggregateSymbols.Literal)) + " },");
                if (!table.IsReadOnly)
                {
                    writer.WriteLine("RootParameters = new[] { " + string.Join(", ", table.RootParameters.Select(AggregateSymbols.Literal)) + " },");
                }
            }
            if (table.Children.Length > 0)
            {
                writer.WriteLine("Children = new[]");
                writer.WriteLine("{");
                using (writer.BeginScope())
                {
                    foreach (var child in table.Children)
                    {
                        writer.WriteLine("new " + Ns + "ChildSql");
                        EmitMembers(child);
                    }
                }
                writer.WriteLine("},");
            }
        }
        writer.WriteLine("},");
    }

    private static string Escape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;");
}
