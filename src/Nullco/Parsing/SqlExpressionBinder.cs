using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Nullco.Models;
using NullcoDiagnostics = Nullco.Diagnostics.Diagnostics;

namespace Nullco.Parsing;

/// <param name="Sql">式を <c>@name</c> と条件の目印に置き換えた SQL。</param>
/// <param name="Parameters">値の式から作った parameter。</param>
/// <param name="UsedArguments">式が参照するメソッドの引数。</param>
internal sealed record SqlExpressionResult(
    string Sql,
    QueryExpressionSet Expressions,
    IReadOnlyList<ParameterModel> Parameters,
    HashSet<string> UsedArguments,
    IReadOnlyList<DiagnosticInfo> Diagnostics);

/// <summary>
/// SQL の <c>@(…)</c> と <c>{{if …}}</c> の条件を C# の式として検査し、 生成コードに書ける形にする。
/// partial メソッドには本体が無く、 そのままでは引数の見える場所で式を調べられない。 そこで式を本体として仮に付けた構文木を作って調べる。
/// </summary>
internal static class SqlExpressionBinder
{
    private const string LocalPrefix = "__nullcoExpression";

    // 構文木の差し替えは file ごとに 1 回で済ませる
    private static readonly ConditionalWeakTable<Compilation, ConcurrentDictionary<SyntaxTree, Dictionary<MethodDeclarationSyntax, BoundMethod>>> s_cache = new();

    private sealed record BoundMethod(ExpressionSyntax Argument, string Sql, List<SqlExpressionSpan> Spans, List<BoundExpression> Expressions);

    /// <param name="Node">仮の構文木の中の式。 誤りがあれば null。</param>
    private sealed record BoundExpression(ExpressionSyntax? Node, SemanticModel? Model, string? Error, int ErrorStart, int ErrorLength);

    /// <summary>式が無ければ null。</summary>
    public static SqlExpressionResult? Bind(IMethodSymbol method, MethodDeclarationSyntax node, SemanticModel model, CancellationToken cancellationToken)
    {
        var file = s_cache.GetOrCreateValue(model.Compilation)
            .GetOrAdd(node.SyntaxTree, _ => BindFile(model, cancellationToken));
        return file.TryGetValue(node, out var bound) ? Lower(method, bound) : null;
    }

    private static Dictionary<MethodDeclarationSyntax, BoundMethod> BindFile(SemanticModel model, CancellationToken cancellationToken)
    {
        var tree = model.SyntaxTree;
        var options = (CSharpParseOptions)tree.Options;
        var root = tree.GetRoot(cancellationToken);
        var result = new Dictionary<MethodDeclarationSyntax, BoundMethod>();
        var blocks = new Dictionary<MethodDeclarationSyntax, (BlockSyntax Block, SyntaxAnnotation Annotation)>();
        foreach (var method in root.DescendantNodes(static n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax).OfType<MethodDeclarationSyntax>())
        {
            if (method.Body is not null || method.ExpressionBody is not null || FindSqlArgument(method) is not { } argument
                || model.GetConstantValue(argument, cancellationToken).Value is not string sql
                || !SqlExpressionScanner.MayContainExpression(sql))
            {
                continue;
            }
            var spans = SqlExpressionScanner.Scan(sql, options)
                .Where(static s => !s.IsCondition || !DynamicSqlParser.IsSimpleCondition(s.Text))
                .ToList();
            if (spans.Count == 0)
            {
                continue;
            }
            var expressions = spans.Select(s => CheckSyntax(s, options)).ToList();
            result.Add(method, new BoundMethod(argument, sql, spans, expressions));
            blocks.Add(method, (BuildBody(spans, expressions, options), new SyntaxAnnotation()));
        }
        if (result.Count == 0)
        {
            return result;
        }

        var probeTree = tree.WithRootAndOptions(
            root.ReplaceNodes(blocks.Keys, (original, _) => original
                .WithSemicolonToken(default)
                .WithBody(blocks[original].Block)
                .WithAdditionalAnnotations(blocks[original].Annotation)),
            options);
        var probeModel = model.Compilation.ReplaceSyntaxTree(tree, probeTree).GetSemanticModel(probeTree);
        var probeRoot = probeTree.GetRoot(cancellationToken);
        foreach (var pair in result)
        {
            var body = ((MethodDeclarationSyntax)probeRoot.GetAnnotatedNodes(blocks[pair.Key].Annotation).Single()).Body!;
            var errors = probeModel.GetMethodBodyDiagnostics(body.Span, cancellationToken).Where(static d => d.Severity == DiagnosticSeverity.Error).ToList();
            for (var i = 0; i < pair.Value.Expressions.Count; i++)
            {
                if (pair.Value.Expressions[i].Error is null)
                {
                    pair.Value.Expressions[i] = CheckSemantics((LocalDeclarationStatementSyntax)body.Statements[i], probeModel, errors, pair.Value.Spans[i]);
                }
            }
        }
        return result;
    }

    private static ExpressionSyntax? FindSqlArgument(MethodDeclarationSyntax method)
    {
        foreach (var attribute in method.AttributeLists.SelectMany(static l => l.Attributes))
        {
            var name = attribute.Name switch
            {
                QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
                AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
                SimpleNameSyntax simple => simple.Identifier.ValueText,
                _ => string.Empty,
            };
            if (name is "NullcoQuery" or "NullcoQueryAttribute")
            {
                return attribute.ArgumentList?.Arguments.FirstOrDefault(static a => a.NameEquals is null)?.Expression;
            }
        }
        return null;
    }

    private static BoundExpression CheckSyntax(SqlExpressionSpan span, CSharpParseOptions options)
    {
        if (!span.IsClosed)
        {
            return Failure("the closing ')' is missing", 0, 0);
        }
        if (string.IsNullOrWhiteSpace(span.Text))
        {
            return Failure("the expression is empty", 0, span.Text.Length);
        }
        var expression = SyntaxFactory.ParseExpression(span.Text, options: options);
        if (expression.GetDiagnostics().FirstOrDefault(static d => d.Severity == DiagnosticSeverity.Error) is { } error)
        {
            return Failure(Describe(error), error.Location.SourceSpan.Start, error.Location.SourceSpan.Length);
        }
        foreach (var node in expression.DescendantNodesAndSelf())
        {
            if (FindUnsupported(node) is { } reason)
            {
                return Failure(reason, node.SpanStart, node.Span.Length);
            }
        }
        return new BoundExpression(null, null, null, 0, 0);
    }

    private static string? FindUnsupported(SyntaxNode node) => node switch
    {
        AssignmentExpressionSyntax { Parent: not InitializerExpressionSyntax } => "an assignment cannot be used here; use '==' to compare",
        PrefixUnaryExpressionSyntax prefix when prefix.IsKind(SyntaxKind.PreIncrementExpression) || prefix.IsKind(SyntaxKind.PreDecrementExpression) => "'++' and '--' cannot be used here",
        PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.PostIncrementExpression) || postfix.IsKind(SyntaxKind.PostDecrementExpression) => "'++' and '--' cannot be used here",
        AwaitExpressionSyntax => "'await' cannot be used here",
        QueryExpressionSyntax => "a query expression cannot be used here; call the LINQ methods instead",
        SingleVariableDesignationSyntax => "a variable cannot be declared here",
        AnonymousFunctionExpressionSyntax { Block: not null } => "a function with a block body cannot be used here",
        _ => null,
    };

    /// <summary>式を 1 つずつ local 変数に入れる本体。 文の番号が式の番号と揃う。</summary>
    private static BlockSyntax BuildBody(List<SqlExpressionSpan> spans, List<BoundExpression> expressions, CSharpParseOptions options)
    {
        var body = new StringBuilder("{\n");
        for (var i = 0; i < spans.Count; i++)
        {
            // 式が // comment で終わっても閉じ括弧が残るように、 改行を挟む
            body.Append(spans[i].IsCondition ? "bool " : "var ").Append(LocalPrefix).Append(i).Append(" = (")
                .Append(expressions[i].Error is null ? spans[i].Text : "false").Append("\n);\n");
        }
        return (BlockSyntax)SyntaxFactory.ParseStatement(body.Append("throw null;\n}").ToString(), options: options);
    }

    private static BoundExpression CheckSemantics(LocalDeclarationStatementSyntax statement, SemanticModel model, List<Diagnostic> errors, SqlExpressionSpan span)
    {
        var parenthesized = (ParenthesizedExpressionSyntax)statement.Declaration.Variables[0].Initializer!.Value;
        var textStart = parenthesized.OpenParenToken.Span.End;
        if (errors.FirstOrDefault(e => e.Location.SourceSpan.IntersectsWith(statement.Span)) is { } error)
        {
            var start = error.Location.SourceSpan.Start - textStart;
            // 変数の型を決められない (void や null など) 誤りは、 式の外を指す
            return start < 0 || start + error.Location.SourceSpan.Length > span.Text.Length
                ? Failure(error.Id is "CS0815" or "CS0818" ? "the expression has no value that can be sent to the database" : Describe(error), 0, span.Text.Length)
                : Failure(Describe(error), start, error.Location.SourceSpan.Length);
        }
        var expression = parenthesized.Expression;
        if (expression.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault(n => ExpressionQualifier.IsReducedAfterConditionalAccess(n, model)) is { } invocation)
        {
            return Failure("an extension method cannot be called after '?.'", invocation.SpanStart - textStart, invocation.Span.Length);
        }
        return new BoundExpression(expression, model, null, 0, 0);
    }

    private static BoundExpression Failure(string error, int start, int length) => new(null, null, error, start, length);

    private static string Describe(Diagnostic diagnostic)
        => diagnostic.Id + ": " + diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture);

    private static SqlExpressionResult Lower(IMethodSymbol method, BoundMethod bound)
    {
        var arguments = new HashSet<string>(method.Parameters.Select(static p => p.Name), StringComparer.Ordinal);
        var lowered = new List<(BoundExpression Bound, string Code)>();
        var captured = new HashSet<string>(StringComparer.Ordinal);
        var types = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < bound.Spans.Count; i++)
        {
            var expression = bound.Expressions[i];
            if (expression.Node is null)
            {
                // 誤りは報告済みなので、 生成コードから別の誤りが出ない値を置く
                lowered.Add((expression, bound.Spans[i].IsCondition ? "false" : "default(object)"));
                captured.UnionWith(SyntaxFactory.ParseTokens(bound.Spans[i].Text).Where(static t => t.IsKind(SyntaxKind.IdentifierToken)).Select(static t => t.ValueText));
                continue;
            }
            var qualifier = new ExpressionQualifier(expression.Model!);
            lowered.Add((expression, qualifier.Qualify(expression.Node)));
            captured.UnionWith(qualifier.CapturedNames);
            types.UnionWith(qualifier.TypeNames);
        }

        var names = new ExpressionNames(arguments.Concat(captured).Concat(SqlTokenizer.ExtractPlaceholderNames(bound.Sql)));
        var nameByCode = new Dictionary<(bool IsCondition, string Code), string>();
        var items = new List<QueryExpression>();
        var parameters = new List<ParameterModel>();
        var requirements = new List<ExpressionTypeRequirement>();
        var diagnostics = new List<DiagnosticInfo>();
        var sql = new StringBuilder();
        var cursor = 0;
        for (var i = 0; i < bound.Spans.Count; i++)
        {
            var span = bound.Spans[i];
            var (expression, code) = lowered[i];
            sql.Append(bound.Sql, cursor, span.Start - cursor);
            cursor = span.End;
            if (expression.Error is { } error)
            {
                diagnostics.Add(Report(method, bound, span, error, expression.ErrorStart, expression.ErrorLength));
            }
            if (!nameByCode.TryGetValue((span.IsCondition, code), out var name))
            {
                if (span.IsCondition)
                {
                    name = names.ForCondition();
                    items.Add(new QueryExpression(name, code, span.Text, IsCondition: true));
                }
                else
                {
                    var type = expression.Node is null ? null : expression.Model!.GetTypeInfo(expression.Node).Type;
                    if (type is not null && ParameterBinder.RequiresTypeHandler(type, IsInList(bound.Sql, span)))
                    {
                        requirements.Add(new ExpressionTypeRequirement(span.Text, ParameterBinder.FormatType(type), Locate(bound, span, 0, span.Text.Length)));
                    }
                    if (expression.Node is IdentifierNameSyntax && arguments.Contains(code))
                    {
                        // @(name) は @name と同じ
                        name = code;
                    }
                    else
                    {
                        name = names.ForValue(expression.Node);
                        items.Add(new QueryExpression(name, code, span.Text, IsCondition: false));
                        parameters.Add(ParameterBinder.CreateExpressionParameter(name, type, IsInList(bound.Sql, span)));
                    }
                }
                nameByCode.Add((span.IsCondition, code), name);
            }
            sql.Append(span.IsCondition ? DynamicSqlParser.NamedConditionMarker : '@').Append(name);
        }
        sql.Append(bound.Sql, cursor, bound.Sql.Length - cursor);

        return new SqlExpressionResult(
            sql.ToString(),
            new QueryExpressionSet(
                new EquatableArray<QueryExpression>(items.ToArray()),
                Sorted(nameByCode.Where(static p => !p.Key.IsCondition).Select(static p => p.Value)),
                Sorted(captured),
                Sorted(types),
                new EquatableArray<ExpressionTypeRequirement>(requirements.ToArray())),
            parameters,
            new HashSet<string>(captured.Where(arguments.Contains), StringComparer.Ordinal),
            diagnostics);
    }

    private static EquatableArray<string> Sorted(IEnumerable<string> names) => new(names.OrderBy(static n => n, StringComparer.Ordinal).ToArray());

    private static DiagnosticInfo Report(IMethodSymbol method, BoundMethod bound, SqlExpressionSpan span, string error, int start, int length)
    {
        var location = Locate(bound, span, start, length);
        return span.IsCondition
            ? new DiagnosticInfo(NullcoDiagnostics.Nlc017DynamicWhereSyntaxError, location, new EquatableArray<string>([method.Name, "invalid condition '" + span.Text + "': " + error]))
            : new DiagnosticInfo(NullcoDiagnostics.Nlc024ExpressionInvalid, location, new EquatableArray<string>([span.IsClosed ? "@(" + span.Text + ")" : "@(" + span.Text, error]));
    }

    private static LocationInfo? Locate(BoundMethod bound, SqlExpressionSpan span, int start, int length)
        => LocationInfo.CreateFrom(SqlLiteralMap.Locate(bound.Argument, span.TextStart + start, length));

    /// <summary><c>IN (@(…))</c> の形か。</summary>
    private static bool IsInList(string sql, SqlExpressionSpan span)
    {
        var before = sql.Substring(0, span.Start).TrimEnd();
        if (!before.EndsWith("(", StringComparison.Ordinal) || !sql.Substring(span.End).TrimStart().StartsWith(")", StringComparison.Ordinal))
        {
            return false;
        }
        before = before.Substring(0, before.Length - 1).TrimEnd();
        return before.EndsWith("IN", StringComparison.OrdinalIgnoreCase)
            && (before.Length == 2 || !(char.IsLetterOrDigit(before[before.Length - 3]) || before[before.Length - 3] == '_'));
    }
}
