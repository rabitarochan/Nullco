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
    internal const string NullcoQueryFileAttributeMetadataName = "Nullco.NullcoQueryFileAttribute";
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
            ctx.AddSource(
                AttributeSource.PageFileName,
                SourceText.From(AttributeSource.PageSource, Encoding.UTF8));
        });

        var optionsProvider = context.AnalyzerConfigOptionsProvider
            .Select(static (provider, _) => ReadBuildOptions(provider));

        var namingKindProvider = optionsProvider
            .Select(static (options, _) => options.NamingConventionKind);

        var rawMethodsFromQuery = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                NullcoQueryAttributeMetadataName,
                predicate: static (node, _) => node is MethodDeclarationSyntax,
                transform: static (ctx, ct) => QueryMethodParser.Parse(ctx, ct))
            .Where(static m => m is not null)
            .Select(static (m, _) => m!.Value);

        // [NullcoQueryFile] が単独で付いている method を別 pipeline で拾う。
        // [NullcoQuery] と [NullcoQueryFile] が両方付いている場合は rawMethodsFromQuery 側が
        // 採用される (inline SQL 勝ち) ようにマージ段階で de-dup する。
        var rawMethodsFromQueryFile = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                NullcoQueryFileAttributeMetadataName,
                predicate: static (node, _) => node is MethodDeclarationSyntax,
                transform: static (ctx, ct) => QueryMethodParser.ParseQueryFile(ctx, ct))
            .Where(static m => m is not null)
            .Select(static (m, _) => m!.Value);

        // AdditionalTexts: .sql ファイルのみ抽出 (cache: (Path, Content) string pair)
        var queryFiles = context.AdditionalTextsProvider
            .Where(static text => text.Path.EndsWith(".sql", System.StringComparison.OrdinalIgnoreCase))
            .Select(static (text, ct) => (Path: text.Path, Content: text.GetText(ct)?.ToString() ?? string.Empty))
            .Collect();

        // [NullcoQueryFile] 側に AdditionalTexts から SQL を流し込む
        var rawMethodsFromQueryFileResolved = rawMethodsFromQueryFile
            .Combine(queryFiles)
            .Select(static (pair, _) => ResolveQueryFileSql(pair.Left, pair.Right));

        // Query Derivation: 属性なし partial method をメソッド名から SQL に展開
        var rawMethodsFromDerivation = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => QueryDerivationParser.IsCandidateContainer(node),
                transform: static (ctx, ct) => QueryDerivationParser.Parse(ctx, ct))
            .SelectMany(static (list, _) => list);

        // [NullcoQuery] と [NullcoQueryFile] が同一 method に両方付いている場合の de-dup:
        // inline SQL (rawMethodsFromQuery) を優先する。 method 識別は (Ns, Class, Arity, MethodName) で行う。
        // Query Derivation は [NullcoQuery] / [NullcoQueryFile] のいずれもない method にのみ適用される
        // (= 自明に競合しない) ので、 単純連結で OK。
        var rawMethodsDefault = rawMethodsFromQuery
            .Collect()
            .Combine(rawMethodsFromQueryFileResolved.Collect())
            .SelectMany(static (pair, _) => MergeRawMethods(pair.Left, pair.Right))
            .Collect()
            .Combine(rawMethodsFromDerivation.Collect())
            .SelectMany(static (pair, _) => ConcatRawMethods(pair.Left, pair.Right));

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
                    or ReturnShapeKind.AsyncEnumerable
                    or ReturnShapeKind.PageOfEntity)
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

    private static RawQueryMethod ResolveQueryFileSql(
        RawQueryMethod raw,
        ImmutableArray<(string Path, string Content)> files)
    {
        if (string.IsNullOrEmpty(raw.QueryFilePath))
        {
            return raw;
        }

        // suffix match (case insensitive). attribute 側は csproj-relative ("Queries/X.sql") を想定し、
        // AdditionalText.Path (通常は絶対) に対する末尾マッチで解決する。
        var attrPath = raw.QueryFilePath!.Replace('\\', '/');
        string? resolvedSql = null;
        for (var i = 0; i < files.Length; i++)
        {
            var normalized = files[i].Path.Replace('\\', '/');
            if (normalized.EndsWith(attrPath, System.StringComparison.OrdinalIgnoreCase))
            {
                resolvedSql = files[i].Content;
                break;
            }
        }

        if (resolvedSql is null)
        {
            // ファイル未発見: NULL009 (empty SQL) を後付けで載せ、 HasMethodLevelError を立てる
            var emptyDiag = new DiagnosticInfo(
                NullcoDiagnostics.Null009EmptyQuery,
                raw.Method.Location,
                new EquatableArray<string>(new[] { raw.Method.MethodName }));
            var merged = AppendDiagnostic(raw.BindDiagnostics, emptyDiag);
            return raw with { BindDiagnostics = merged, HasMethodLevelError = true };
        }

        var expandedSql = raw.Method.Entity is { } shape && !string.IsNullOrWhiteSpace(resolvedSql)
            ? SelectProjectionAnalyzer.ExpandSelectStar(resolvedSql, shape)
            : resolvedSql;
        var newMethod = raw.Method with { Sql = expandedSql };
        return raw with { Method = newMethod };
    }

    private static EquatableArray<DiagnosticInfo> AppendDiagnostic(EquatableArray<DiagnosticInfo> existing, DiagnosticInfo extra)
    {
        var arr = new DiagnosticInfo[existing.Length + 1];
        for (var i = 0; i < existing.Length; i++)
        {
            arr[i] = existing[i];
        }
        arr[existing.Length] = extra;
        return new EquatableArray<DiagnosticInfo>(arr);
    }

    private static IEnumerable<RawQueryMethod> ConcatRawMethods(
        ImmutableArray<RawQueryMethod> attributed,
        ImmutableArray<RawQueryMethod> derived)
    {
        if (!attributed.IsDefaultOrEmpty)
        {
            for (var i = 0; i < attributed.Length; i++)
            {
                yield return attributed[i];
            }
        }
        if (!derived.IsDefaultOrEmpty)
        {
            for (var i = 0; i < derived.Length; i++)
            {
                yield return derived[i];
            }
        }
    }

    private static IEnumerable<RawQueryMethod> MergeRawMethods(
        ImmutableArray<RawQueryMethod> inlineQueries,
        ImmutableArray<RawQueryMethod> fileQueries)
    {
        // 同一 method (Ns, Class, Arity, MethodName) について
        // inline SQL ([NullcoQuery]) が勝つ。 file 側は捨てる。
        var inlineKeys = new HashSet<(string Ns, string Class, int Arity, string Method)>();
        foreach (var m in inlineQueries)
        {
            inlineKeys.Add((m.ContainingNamespace, m.ContainingClassName, m.ContainingArity, m.Method.MethodName));
            yield return m;
        }
        foreach (var m in fileQueries)
        {
            var key = (m.ContainingNamespace, m.ContainingClassName, m.ContainingArity, m.Method.MethodName);
            if (inlineKeys.Contains(key))
            {
                continue;
            }
            yield return m;
        }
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
        // 候補にする TypeDeclaration:
        // 1) 属性付き method を子に含む (= [NullcoQuery] / [NullcoQueryFile] 経由のメソッド) … partial 制約なし (NULL002 発火用)
        // 2) 属性なしの partial method を子に含む (= Query Derivation 候補メソッド) … partial 必須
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
            if (member is not MethodDeclarationSyntax method) continue;
            if (method.AttributeLists.Count > 0)
            {
                return true;
            }
            if (method.Modifiers.Any(t => t.IsKind(SyntaxKind.PartialKeyword)))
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
