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
    internal const string BuildPropertyConfigureAwait = "build_property.NullcoConfigureAwait";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterPostInitializationOutput(static ctx =>
        {
            ctx.AddSource(
                AttributeSource.FileName,
                SourceText.From(AttributeSource.Source, Encoding.UTF8));
        });

        var optionsProvider = context.AnalyzerConfigOptionsProvider
            .Select(static (provider, _) => ReadBuildOptions(provider));

        var namingKindProvider = optionsProvider
            .Select(static (options, _) => options.NamingConventionKind);

        var rawMethodsDefault = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                NullcoQueryAttributeMetadataName,
                predicate: static (node, _) => node is MethodDeclarationSyntax,
                transform: static (ctx, ct) => QueryMethodParser.Parse(ctx, ct))
            .Where(static m => m is not null)
            .Select(static (m, _) => m!.Value);

        // 命名規約は MSBuild プロパティに依存するため、 ForAttributeWithMetadataName の transform 内では
        // 注入できない (transform は context only)。 ここで Combine + Rewrite し、 デフォルトの snake_case
        // で解析済みの RawQueryMethod を実際の規約に書き換える。 規約が SnakeCase の場合は no-op。
        var rawMethods = rawMethodsDefault
            .Combine(namingKindProvider)
            .Select(static (pair, _) => NamingConventionRewriter.Rewrite(pair.Left, pair.Right));

        var connections = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => IsCandidateRepositoryType(node),
                transform: static (ctx, ct) => ResolveRepositoryConnection(ctx, ct))
            .Where(static c => c is not null)
            .Select(static (c, _) => c!.Value);

        var connectionsCollected = connections.Collect();

        var repositories = rawMethods
            .Collect()
            .Combine(connectionsCollected)
            .SelectMany(static (pair, _) => GroupIntoRepositories(pair.Left, pair.Right));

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

            var source = RepositoryEmitter.Emit(repo, dialect, options);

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
        var configureAwait = false;
        if (global.TryGetValue(BuildPropertyDefaultDialect, out var d) && !string.IsNullOrWhiteSpace(d))
        {
            defaultDialect = d;
        }
        if (global.TryGetValue(BuildPropertyNamingConvention, out var n) && !string.IsNullOrWhiteSpace(n))
        {
            namingConvention = n;
        }
        if (global.TryGetValue(BuildPropertyConfigureAwait, out var c)
            && bool.TryParse(c, out var parsed))
        {
            configureAwait = parsed;
        }
        return new NullcoBuildOptions(defaultDialect, namingConvention, configureAwait);
    }

    private static bool IsCandidateRepositoryType(SyntaxNode node)
    {
        // [NullcoQuery] が付いた MethodDeclarationSyntax を子に含む TypeDeclaration のみ候補にする。
        // partial 未指定でも NULL002 を発火させたいので partial 制約は付けない。
        if (node is not TypeDeclarationSyntax decl)
        {
            return false;
        }
        if (decl is not (ClassDeclarationSyntax or StructDeclarationSyntax or RecordDeclarationSyntax))
        {
            return false;
        }
        foreach (var member in decl.Members)
        {
            if (member is MethodDeclarationSyntax method && method.AttributeLists.Count > 0)
            {
                return true;
            }
        }
        return false;
    }

    private static RepositoryConnection? ResolveRepositoryConnection(GeneratorSyntaxContext context, System.Threading.CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (context.Node is not TypeDeclarationSyntax decl)
        {
            return null;
        }
        if (context.SemanticModel.GetDeclaredSymbol(decl, cancellationToken) is not INamedTypeSymbol type)
        {
            return null;
        }
        var resolution = ConnectionResolver.Resolve(type, context.SemanticModel.Compilation);
        var ns = type.ContainingNamespace is { IsGlobalNamespace: false } nsSym
            ? nsSym.ToDisplayString()
            : string.Empty;
        return new RepositoryConnection(ns, type.Name, type.Arity, resolution);
    }

    private static IEnumerable<RepositoryModel> GroupIntoRepositories(
        ImmutableArray<RawQueryMethod> items,
        ImmutableArray<RepositoryConnection> connections)
    {
        if (items.IsDefaultOrEmpty)
        {
            yield break;
        }

        var connectionMap = new Dictionary<(string Ns, string Name, int Arity), ConnectionResolution>();
        if (!connections.IsDefaultOrEmpty)
        {
            for (var i = 0; i < connections.Length; i++)
            {
                var c = connections[i];
                var ckey = (c.ContainingNamespace, c.ContainingClassName, c.ContainingArity);
                // partial class は複数 syntax 宣言から重複して入る。最初に Diagnostic なしを優先採用
                if (!connectionMap.TryGetValue(ckey, out var existing))
                {
                    connectionMap.Add(ckey, c.Resolution);
                }
                else if (existing.Diagnostic is not null && c.Resolution.Diagnostic is null)
                {
                    connectionMap[ckey] = c.Resolution;
                }
            }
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

            // connection pipeline で解決済の Resolution を引く。
            // 不一致時 (predicate が partial を要求しているため partial 抜けクラスなど) はフォールバックで欠落扱い
            if (!connectionMap.TryGetValue(key, out var connection))
            {
                connection = new ConnectionResolution(string.Empty, string.Empty, Diagnostic: null);
            }

            yield return RepositoryParser.Build(
                containingNamespace: first.ContainingNamespace,
                containingClassName: first.ContainingClassName,
                containingAccessibility: first.ContainingAccessibility,
                connection: connection,
                methods: methods.Count == 0
                    ? EquatableArray<QueryMethodModel>.Empty
                    : new EquatableArray<QueryMethodModel>(methods.ToArray()),
                extraDiagnostics: extraDiags.Count == 0 ? EquatableArray<DiagnosticInfo>.Empty : new EquatableArray<DiagnosticInfo>(extraDiags.ToArray()),
                dialectName: first.ContainingDialectName);
        }
    }
}
