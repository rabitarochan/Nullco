using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Nullco.Attributes;
using Nullco.Dialects;
using Nullco.Emit;
using Nullco.Models;
using Nullco.Parsing;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using NullcoDiagnostics = Nullco.Diagnostics.Diagnostics;

namespace Nullco;

[Generator(LanguageNames.CSharp)]
public class NullcoSourceGenerator : IIncrementalGenerator
{
    internal const string NullcoQueryAttributeMetadataName = "Nullco.NullcoQueryAttribute";
    internal const string BuildPropertyDefaultDialect = "build_property.NullcoDialect";
    internal const string BuildPropertyNamingConvention = "build_property.NullcoNamingConvention";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterPostInitializationOutput(static ctx =>
        {
            ctx.AddSource(
                AttributeSource.FileName,
                SourceText.From(AttributeSource.Source, Encoding.UTF8));
        });

        var rawMethods = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                NullcoQueryAttributeMetadataName,
                predicate: static (node, _) => node is MethodDeclarationSyntax,
                transform: static (ctx, ct) => QueryMethodParser.Parse(ctx, ct))
            .Where(static m => m is not null)
            .Select(static (m, _) => m!.Value);

        var repositories = rawMethods
            .Collect()
            .SelectMany(static (items, _) => GroupIntoRepositories(items));

        var optionsProvider = context.AnalyzerConfigOptionsProvider
            .Select(static (provider, _) => ReadBuildOptions(provider));

        var repositoriesWithOptions = repositories.Combine(optionsProvider);

        context.RegisterSourceOutput(repositoriesWithOptions, static (spc, pair) =>
        {
            var (repo, options) = pair;

            foreach (var diag in repo.Diagnostics)
            {
                spc.ReportDiagnostic(diag.ToDiagnostic());
            }

            // 接続解決に失敗 (NULL003 / 接続メンバ未確定) の場合は生成しない
            if (string.IsNullOrEmpty(repo.ConnectionMemberName))
            {
                return;
            }

            // dialect 解決優先順位: Repository class の [NullcoDialect] > MSBuild プロパティ NullcoDialect > DefaultDialect
            var effectiveDialectName = repo.DialectTypeName ?? options.DefaultDialect;
            var dialect = DialectRegistry.Resolve(effectiveDialectName);
            if (dialect is null)
            {
                spc.ReportDiagnostic(new DiagnosticInfo(
                    NullcoDiagnostics.Null011DialectNotRegistered,
                    Location: null,
                    new EquatableArray<string>(new[] { effectiveDialectName ?? string.Empty })).ToDiagnostic());
                return;
            }

            // v1 で生成可能なメソッドが少なくとも 1 つ無ければ生成しない
            var hasGeneratable = false;
            foreach (var m in repo.Methods)
            {
                if (m.ReturnShape.Kind is ReturnShapeKind.SingleEntity
                    or ReturnShapeKind.Collection
                    or ReturnShapeKind.AsyncEnumerable)
                {
                    if (m.Entity is null) continue;
                    hasGeneratable = true;
                    break;
                }
                if (m.ReturnShape.Kind is ReturnShapeKind.Scalar
                    or ReturnShapeKind.Void
                    or ReturnShapeKind.Task)
                {
                    hasGeneratable = true;
                    break;
                }
            }
            if (!hasGeneratable)
            {
                return;
            }

            var source = RepositoryEmitter.Emit(repo, dialect);

            var hintName = string.IsNullOrEmpty(repo.Namespace)
                ? $"{repo.ClassName}.g.cs"
                : $"{repo.Namespace}.{repo.ClassName}.g.cs";
            spc.AddSource(hintName, SourceText.From(source, Encoding.UTF8));
        });
    }

    internal static NullcoBuildOptions ReadBuildOptions(Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptionsProvider provider)
    {
        var global = provider.GlobalOptions;
        string? defaultDialect = null;
        string? namingConvention = null;
        if (global.TryGetValue(BuildPropertyDefaultDialect, out var d) && !string.IsNullOrWhiteSpace(d))
        {
            defaultDialect = d;
        }
        if (global.TryGetValue(BuildPropertyNamingConvention, out var n) && !string.IsNullOrWhiteSpace(n))
        {
            namingConvention = n;
        }
        return new NullcoBuildOptions(defaultDialect, namingConvention);
    }

    private static IEnumerable<RepositoryModel> GroupIntoRepositories(ImmutableArray<RawQueryMethod> items)
    {
        if (items.IsDefaultOrEmpty)
        {
            yield break;
        }

        var groups = new Dictionary<(string Ns, string Name, int Arity), List<RawQueryMethod>>();
        var order = new List<(string Ns, string Name, int Arity)>();
        foreach (var item in items)
        {
            var key = (item.ContainingNamespace, item.ContainingClassName, item.ContainingArity);
            if (!groups.TryGetValue(key, out var list))
            {
                list = new List<RawQueryMethod>();
                groups.Add(key, list);
                order.Add(key);
            }
            list.Add(item);
        }

        foreach (var key in order)
        {
            var list = groups[key];
            var first = list[0];
            var methods = new List<QueryMethodModel>(list.Count);
            var extraDiags = new List<DiagnosticInfo>();
            for (var i = 0; i < list.Count; i++)
            {
                if (!list[i].HasMethodLevelError)
                {
                    methods.Add(list[i].Method);
                }
                for (var j = 0; j < list[i].BindDiagnostics.Length; j++)
                {
                    extraDiags.Add(list[i].BindDiagnostics[j]);
                }
            }

            yield return RepositoryParser.Build(
                containingNamespace: first.ContainingNamespace,
                containingClassName: first.ContainingClassName,
                containingAccessibility: first.ContainingAccessibility,
                connection: first.Connection,
                methods: methods.Count == 0
                    ? EquatableArray<QueryMethodModel>.Empty
                    : new EquatableArray<QueryMethodModel>(methods.ToArray()),
                extraDiagnostics: extraDiags.Count == 0 ? EquatableArray<DiagnosticInfo>.Empty : new EquatableArray<DiagnosticInfo>(extraDiags.ToArray()),
                dialectName: first.ContainingDialectName);
        }
    }
}
