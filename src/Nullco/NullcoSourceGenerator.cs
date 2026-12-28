using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Nullco.Aggregates;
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
    // v3.2 PR#14
    internal const string NullcoStoredProcedureAttributeMetadataName = "Nullco.NullcoStoredProcedureAttribute";
    internal const string BuildPropertyDefaultDialect = "build_property.NullcoDialect";
    internal const string BuildPropertyNamingConvention = "build_property.NullcoNamingConvention";
    internal const string BuildPropertyConfigureAwait = "build_property.NullcoConfigureAwait";
    // v3.3 PR#17 H-11: OpenTelemetry / Metrics 経路 (Activity + Stopwatch + Counter/Histogram) を emit するか。
    // default = true (= emit する)。 false で全 method の observability 経路を停止 (regression 防止用 escape hatch)。
    internal const string BuildPropertyEmitObservability = "build_property.NullcoEmitObservability";
    // v3.3 PR#17 H-11: Activity の <c>db.statement</c> tag に SQL を emit するか。
    // default = true。 false で SQL の機密情報を tracer から隠したい場合に opt-out。
    internal const string BuildPropertyEmitSqlInActivity = "build_property.NullcoEmitSqlInActivity";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterPostInitializationOutput(static ctx =>
        {
            ctx.AddSource(
                AttributeSource.FileName,
                SourceText.From(AttributeSource.Source, Encoding.UTF8));
            // v3.0 H-12: Page<T> は Nullco.Abstractions アセンブリ提供に切り替わったため、
            // post-init source emit は行わない。
        });

        var optionsRaw = context.AnalyzerConfigOptionsProvider
            .Select(static (provider, _) => ReadBuildOptions(provider));

        // v3.0 D-5: MetadataReference 探索基盤を transform 内で 1 回だけ実行。
        // CompilationProvider を使うため後段 pipeline 配置に注意 (B 章 pipeline 規律)。
        // scanner の出力は EquatableArray<T> なので cache 健全性を保つ。
        var scanResult = context.CompilationProvider
            .Select(static (compilation, _) => MetadataReferenceScanner.Scan(compilation));

        // options に scanner 結果を合流させる: Custom NamingConvention の型解決状況 + TypeHandler 一覧を持ち回す。
        var optionsProvider = optionsRaw
            .Combine(scanResult)
            .Select(static (pair, _) => MergeScanIntoOptions(pair.Left, pair.Right))
            .Combine(context.ParseOptionsProvider)
            .Select(static (pair, _) => pair.Left with { UseRawStrings = pair.Right is not CSharpParseOptions { LanguageVersion: < LanguageVersion.CSharp11 } })
            .Combine(context.CompilationProvider.Select(static (compilation, _) => SupportsAsyncDispose(compilation)))
            .Select(static (pair, _) => pair.Left with { SupportsAsyncDispose = pair.Right });

        var namingKindProvider = optionsProvider
            .Select(static (options, _) => options.NamingConventionKind);

        // v3.2 PR#13: Custom NamingConvention (MSBuild "Custom:Ns.Type") の有効性を別 provider で配信。
        // NamingConventionRewriter で sentinel 化を分岐するために使う。
        var namingFlagProvider = optionsProvider
            .Select(static (options, _) => (Kind: options.NamingConventionKind, IsCustom: options.IsCustomNamingConvention, options.DefaultDialect));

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

        // v3.2 PR#14: [NullcoStoredProcedure("sp_name")] pipeline。 SQL 解析を完全にスキップし、
        // ParseStoredProcedure 経路で SP 名と DbParameter raw bind の情報だけを QueryMethodModel に詰める。
        var rawMethodsFromStoredProcedure = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                NullcoStoredProcedureAttributeMetadataName,
                predicate: static (node, _) => node is MethodDeclarationSyntax,
                transform: static (ctx, ct) => QueryMethodParser.ParseStoredProcedure(ctx, ct))
            .Where(static m => m is not null)
            .Select(static (m, _) => m!.Value);

        // [NullcoQuery] と [NullcoQueryFile] が同一 method に両方付いている場合の de-dup:
        // inline SQL (rawMethodsFromQuery) を優先する。 method 識別は (Ns, Class, Shape, MethodName) で行う。
        // Query Derivation は [NullcoQuery] / [NullcoQueryFile] のいずれもない method にのみ適用される
        // (= 自明に競合しない) ので、 単純連結で OK。
        // v3.2 PR#14: [NullcoStoredProcedure] は最後にマージし、 inline SQL ([NullcoQuery]) / [NullcoQueryFile] と
        // 同一 method に共存していたら inline 側を採用する (仕様 §1 排他扱い、 既存挙動踏襲)。
        var rawMethodsDefault = rawMethodsFromQuery
            .Collect()
            .Combine(rawMethodsFromQueryFileResolved.Collect())
            .SelectMany(static (pair, _) => MergeRawMethods(pair.Left, pair.Right))
            .Collect()
            .Combine(rawMethodsFromDerivation.Collect())
            .SelectMany(static (pair, _) => ConcatRawMethods(pair.Left, pair.Right))
            .Collect()
            .Combine(rawMethodsFromStoredProcedure.Collect())
            .SelectMany(static (pair, _) => MergeRawMethods(pair.Left, pair.Right));

        // 命名規約は MSBuild プロパティに依存するため、 ForAttributeWithMetadataName の transform 内では
        // 注入できない (transform は context only)。 ここで Combine + Rewrite し、 デフォルトの snake_case
        // で解析済みの RawQueryMethod を実際の規約に書き換える。 メソッド名からの SQL は dialect にも依存するため、 同じく組み立て直す。
        var rawMethods = rawMethodsDefault
            .Combine(namingFlagProvider)
            .Select(static (pair, _) => NamingConventionRewriter.Rewrite(pair.Left, pair.Right.Kind, pair.Right.IsCustom, pair.Right.DefaultDialect));

        var connections = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => RepositoryCandidate.IsCandidateForGenerator(node),
                transform: static (ctx, ct) => ResolveRepositoryConnection(ctx, ct))
            .Where(static c => c is not null)
            .Select(static (c, _) => c!.Value);

        var connectionsCollected = connections.Collect();

        var repositories = rawMethods
            .Collect()
            .Combine(connectionsCollected)
            .SelectMany(static (pair, _) => GroupIntoRepositories(pair.Left, pair.Right));

        ReportDiagnostics(context, repositories.Select(static (repo, _) => repo.Diagnostics));

        var repositoriesWithOptions = repositories.Combine(optionsProvider);
        ReportDiagnostics(context, repositoriesWithOptions.Select(static (pair, _) => FindUnsupportedExpressionTypes(pair.Left, pair.Right)));

        context.RegisterSourceOutput(repositoriesWithOptions, static (spc, pair) =>
        {
            var (repo, options) = pair;

            // 接続解決に失敗 (NLC003 / 接続メンバ未確定) の場合は生成しない
            // v3.3 PR#16 H-10: default 接続が無くても named connection が 1 件以上あれば
            // method 側 [NullcoUseConnection("name")] による routing が可能なので生成を続行する。
            if (string.IsNullOrEmpty(repo.ConnectionMemberName) && repo.NamedConnections.Length == 0)
            {
                return;
            }

            // dialect 解決優先順位: Repository class の [NullcoDialect] > MSBuild プロパティ NullcoDialect > DefaultDialect
            var effectiveDialectName = repo.DialectTypeName ?? options.DefaultDialect;
            var dialect = DialectRegistry.Resolve(effectiveDialectName);
            if (dialect is null)
            {
                spc.ReportDiagnostic(new DiagnosticInfo(
                    NullcoDiagnostics.Nlc011DialectNotRegistered,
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
                // v3.2 PR#14: SP の複数 result set tuple は ReturnShape のみで判定可能 (entity は per-element に解決)。
                if (m.ReturnShape.Kind == ReturnShapeKind.MultipleResultSetTuple)
                {
                    hasGeneratable = true;
                    break;
                }
            }
            if (!hasGeneratable)
            {
                return;
            }

            var source = TypeNameShortener.Shorten(RepositoryEmitter.Emit(repo, dialect, options), repo.Namespace, repo.ReservedNames, CollectExpressionTypes(repo));

            var hintName = string.IsNullOrEmpty(repo.Namespace)
                ? $"{repo.TypeShape.QualifiedName}.g.cs"
                : $"{repo.Namespace}.{repo.TypeShape.QualifiedName}.g.cs";
            spc.AddSource(hintName, SourceText.From(source, Encoding.UTF8));
        });

        // v4: ICrudRepository / IAsyncCrudRepository を宣言した class に、 集約の永続化を実装する。
        // 同じ class の [NullcoQuery] などは上の pipeline が従来どおり処理する。
        var aggregateRepositories = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => AggregateRepositoryParser.IsCandidate(node),
                transform: static (ctx, ct) => AggregateRepositoryParser.Parse(ctx, ct))
            .Where(static m => m is not null);

        ReportDiagnostics(context, aggregateRepositories.Select(static (repo, _) => repo!.Diagnostics));

        context.RegisterSourceOutput(
            aggregateRepositories.Combine(optionsProvider),
            static (spc, pair) => EmitAggregateRepository(spc, pair.Left!, pair.Right));
    }

    /// <summary>SQL の <c>@(…)</c> のうち、 型 handler が無く DB に渡せない型の式を報告する。</summary>
    private static EquatableArray<DiagnosticInfo> FindUnsupportedExpressionTypes(RepositoryModel repository, NullcoBuildOptions options)
    {
        List<DiagnosticInfo>? diagnostics = null;
        foreach (var method in repository.Methods)
        {
            if (method.Expressions is not { } expressions)
            {
                continue;
            }
            foreach (var requirement in expressions.TypeRequirements)
            {
                if (options.TypeHandlers.Any(h => h.TargetTypeFullName == requirement.TypeFullName))
                {
                    continue;
                }
                (diagnostics ??= []).Add(new DiagnosticInfo(
                    NullcoDiagnostics.Nlc024ExpressionInvalid,
                    requirement.Location,
                    new EquatableArray<string>(["@(" + requirement.Text + ")", "a value of type '" + requirement.TypeFullName + "' cannot be sent as a parameter; use one of its members, or add an INullcoTypeHandler for it"])));
            }
        }
        return diagnostics is null ? EquatableArray<DiagnosticInfo>.Empty : new EquatableArray<DiagnosticInfo>(diagnostics.ToArray());
    }

    private static HashSet<string> CollectExpressionTypes(RepositoryModel repository)
    {
        var types = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var method in repository.Methods)
        {
            if (method.Expressions is { } expressions) types.UnionWith(expressions.TypeNames);
        }
        return types;
    }

    /// <summary>
    /// 診断を、 今の compilation の構文木に結び付けて報告する。 compilation は編集のたびに変わるため、
    /// コードの出力とは分け、 診断があるときだけ合流させる (コードの出力の cache を保つ)。
    /// </summary>
    private static void ReportDiagnostics(
        IncrementalGeneratorInitializationContext context,
        IncrementalValuesProvider<EquatableArray<DiagnosticInfo>> diagnostics)
    {
        context.RegisterSourceOutput(
            diagnostics.Where(static d => d.Length > 0).Combine(context.CompilationProvider),
            static (spc, pair) =>
            {
                foreach (var diagnostic in pair.Left)
                {
                    spc.ReportDiagnostic(diagnostic.ToDiagnostic(pair.Right));
                }
            });
    }

    private static void EmitAggregateRepository(SourceProductionContext context, AggregateRepositoryModel repository, NullcoBuildOptions options)
    {
        if (repository.Root is null)
        {
            return;
        }
        var dialectName = repository.DialectName ?? options.DefaultDialect;
        var dialect = DialectRegistry.Resolve(dialectName);
        if (dialect is null)
        {
            context.ReportDiagnostic(new DiagnosticInfo(
                NullcoDiagnostics.Nlc011DialectNotRegistered,
                Location: null,
                new EquatableArray<string>(new[] { dialectName ?? string.Empty })).ToDiagnostic());
            return;
        }
        if (AggregateRepositoryEmitter.FindInvalidMapping(repository.Root, dialect, dialectName, options) is { } reason)
        {
            context.ReportDiagnostic(new DiagnosticInfo(
                NullcoDiagnostics.Nlc019AggregateMappingInvalid,
                Location: null,
                new EquatableArray<string>(new[] { repository.ClassName, reason })).ToDiagnostic());
            return;
        }
        var prefix = repository.Namespace.Length == 0 ? string.Empty : repository.Namespace + ".";
        context.AddSource(
            prefix + repository.ClassName + ".Aggregate.g.cs",
            SourceText.From(AggregateRepositoryEmitter.Emit(repository, dialect, dialectName, options), Encoding.UTF8));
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
            // v3.2 PR#15: ファイル未発見は NLC016 専用 diagnostic に分離。
            // 旧 NLC009 (empty SQL) との排他: ファイル自体がある場合のみ NLC009、
            // ファイル未発見は NLC016。 generation は停止 (HasMethodLevelError = true)。
            var notFoundDiag = new DiagnosticInfo(
                NullcoDiagnostics.Nlc016QueryFileNotFound,
                raw.Method.Location,
                new EquatableArray<string>(new[] { raw.QueryFilePath! }));
            var merged = AppendDiagnostic(raw.BindDiagnostics, notFoundDiag);
            return raw with { BindDiagnostics = merged, HasMethodLevelError = true };
        }

        // v3.2 PR#15: ファイル発見はしたが SQL が空 (or whitespace only) → NLC009 (empty SQL)。
        // 既存 QueryMethodParser.Parse は queryFilePath != null の場合 NLC009 を遅延させる
        // ため、 ここで AdditionalTexts 解決後に再評価する。
        if (string.IsNullOrWhiteSpace(resolvedSql))
        {
            var emptyDiag = new DiagnosticInfo(
                NullcoDiagnostics.Nlc009EmptyQuery,
                raw.Method.Location,
                new EquatableArray<string>(new[] { raw.Method.MethodName }));
            var merged = AppendDiagnostic(raw.BindDiagnostics, emptyDiag);
            return raw with { BindDiagnostics = merged, HasMethodLevelError = true };
        }

        var expandedSql = raw.Method.Entity is { } shape && !raw.Method.ReturnsAggregate && !string.IsNullOrWhiteSpace(resolvedSql)
            ? SelectProjectionAnalyzer.ExpandSelectStar(resolvedSql, shape)
            : resolvedSql;
        // N-4: AdditionalTexts 合流で SQL が確定したので tokens を作り直して持ち回す
        var tokens = string.IsNullOrEmpty(expandedSql)
            ? EquatableArray<SqlToken>.Empty
            : new EquatableArray<SqlToken>(TokensArray(expandedSql));
        var newMethod = raw.Method with { Sql = expandedSql, SqlTokens = tokens };
        if (expandedSql != resolvedSql)
        {
            raw = raw with { UnexpandedSql = resolvedSql };
        }
        // 型の検査に要る compilation をここでは使えない (使うと編集のたびに全 .sql を解析し直す)
        foreach (var expression in SqlExpressionScanner.Scan(resolvedSql, options: null))
        {
            if (!expression.IsCondition)
            {
                raw = raw with
                {
                    BindDiagnostics = AppendDiagnostic(raw.BindDiagnostics, new DiagnosticInfo(
                        NullcoDiagnostics.Nlc024ExpressionInvalid,
                        raw.Method.Location,
                        new EquatableArray<string>(["@(" + expression.Text + (expression.IsClosed ? ")" : string.Empty), "expressions are supported only in [NullcoQuery], not in .sql files"]))),
                };
            }
        }
        // v3.2 PR#15: SQL に動的 WHERE DSL が含まれていて parse 失敗するなら NLC017 を後付け追加する。
        // QueryMethodParser.Parse 段では SQL が空 (file 未解決) のためチェックできず、 ここで再評価する。
        var dynamicDiag = TryBuildDynamicWhereSyntaxDiagnostic(raw.Method.MethodName, expandedSql, raw.Method.Location);
        if (dynamicDiag is { } d)
        {
            var merged = AppendDiagnostic(raw.BindDiagnostics, d);
            return raw with { Method = newMethod, BindDiagnostics = merged };
        }
        return raw with { Method = newMethod };
    }

    /// <summary>
    /// v3.2 PR#15: 動的 WHERE syntax error 専用診断 (NLC017) を組み立てる。 該当なしの場合 null。
    /// QueryMethodParser.AppendDynamicWhereSyntaxDiagnostics と同等の判定を pipeline 後段で再利用するためのヘルパ。
    /// </summary>
    private static DiagnosticInfo? TryBuildDynamicWhereSyntaxDiagnostic(string methodName, string? sql, LocationInfo? location)
    {
        if (string.IsNullOrEmpty(sql)) return null;
        if (!DynamicSqlParser.ContainsDynamicSyntax(sql)) return null;
        var template = DynamicSqlParser.Parse(sql);
        if (!template.HasParseError) return null;
        return new DiagnosticInfo(
            NullcoDiagnostics.Nlc017DynamicWhereSyntaxError,
            location,
            new EquatableArray<string>(new[] { methodName, template.ParseErrorMessage ?? string.Empty }));
    }

    private static SqlToken[] TokensArray(string sql)
    {
        var list = SqlTokenizer.Tokenize(sql);
        var arr = new SqlToken[list.Count];
        for (var i = 0; i < list.Count; i++)
        {
            arr[i] = list[i];
        }
        return arr;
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
        // 同一 method (Ns, Class, Shape, MethodName) について
        // inline SQL ([NullcoQuery]) が勝つ。 file 側は捨てる。
        var inlineKeys = new HashSet<(string Ns, string Class, RepositoryTypeShape Shape, string Method)>();
        foreach (var m in inlineQueries)
        {
            inlineKeys.Add((m.ContainingNamespace, m.ContainingClassName, m.ContainingShape, m.Method.MethodName));
            yield return m;
        }
        foreach (var m in fileQueries)
        {
            var key = (m.ContainingNamespace, m.ContainingClassName, m.ContainingShape, m.Method.MethodName);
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
        string? customNamingTypeName = null;
        var configureAwait = false;
        if (global.TryGetValue(BuildPropertyDefaultDialect, out var d) && !string.IsNullOrWhiteSpace(d))
        {
            defaultDialect = d;
        }
        if (global.TryGetValue(BuildPropertyNamingConvention, out var n) && !string.IsNullOrWhiteSpace(n))
        {
            // v3.2 PR#13: "Custom:Ns.Type" 形式を検出。 namingConvention は built-in 5 種 fallback のため残し、
            // CustomNamingConventionTypeName に型名を格納する。 emit 段 (RepositoryEmitter / MethodEmitter) は
            // この型名で runtime field を emit し、 SQL 構築化を runtime 経路に切替える。
            const string CustomPrefix = "Custom:";
            if (n.StartsWith(CustomPrefix, System.StringComparison.OrdinalIgnoreCase))
            {
                var typeName = n.Substring(CustomPrefix.Length).Trim();
                if (!string.IsNullOrEmpty(typeName))
                {
                    customNamingTypeName = typeName;
                }
                // built-in fallback は SnakeCase
                namingConvention = "snake_case";
            }
            else
            {
                namingConvention = n;
            }
        }
        if (global.TryGetValue(BuildPropertyConfigureAwait, out var c)
            && bool.TryParse(c, out var parsed))
        {
            configureAwait = parsed;
        }
        // v3.3 PR#17 H-11: 2 つの observability MSBuild プロパティを解析する。
        // 不正値は default (true) のまま (= 既存挙動 = 有効)。
        var emitObservability = true;
        if (global.TryGetValue(BuildPropertyEmitObservability, out var eo)
            && bool.TryParse(eo, out var eoParsed))
        {
            emitObservability = eoParsed;
        }
        var emitSqlInActivity = true;
        if (global.TryGetValue(BuildPropertyEmitSqlInActivity, out var es)
            && bool.TryParse(es, out var esParsed))
        {
            emitSqlInActivity = esParsed;
        }
        return new NullcoBuildOptions(
            DefaultDialect: defaultDialect,
            NamingConvention: namingConvention,
            ConfigureAwait: configureAwait,
            TypeHandlers: default,
            CustomNamingConventionTypeName: customNamingTypeName,
            EmitObservability: emitObservability,
            EmitSqlInActivity: emitSqlInActivity);
    }

    /// <summary>
    /// v3.0 D-5: MetadataReferenceScanner の結果 (TypeHandler 一覧) を MSBuild options に合流させる。
    /// emit 側で TargetTypeFullName ごとに参照する。
    /// </summary>
    internal static NullcoBuildOptions MergeScanIntoOptions(NullcoBuildOptions raw, Parsing.MetadataScanResult scan)
    {
        return raw with
        {
            TypeHandlers = scan.TypeHandlers,
        };
    }

    /// <summary>
    /// ターゲットフレームワークの名前ではなく型で判断する。 3 つの型は .NET Core 3.0 / netstandard2.1 で同時に IAsyncDisposable になったため、
    /// DbCommand だけを見る。
    /// </summary>
    private static bool SupportsAsyncDispose(Compilation compilation)
        => compilation.GetTypeByMetadataName("System.Data.Common.DbCommand") is not { } command
            || command.AllInterfaces.Any(static i => i.ToDisplayString() == "System.IAsyncDisposable");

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
        // v3.3 PR#17 H-11: [NullcoLogger] が付いた field/property を 1 件検出 (opt-in)。
        var loggerField = LoggerFieldResolver.Resolve(type, context.SemanticModel.Compilation);
        var ns = type.ContainingNamespace is { IsGlobalNamespace: false } nsSym
            ? nsSym.ToDisplayString()
            : string.Empty;
        return new RepositoryConnection(ns, type.Name, RepositoryTypeShapeReader.Read(type), resolution, LoggerFieldName: loggerField, ReservedNames: ReservedNamesCollector.Collect(type));
    }

    private static IEnumerable<RepositoryModel> GroupIntoRepositories(
        ImmutableArray<RawQueryMethod> items,
        ImmutableArray<RepositoryConnection> connections)
    {
        if (items.IsDefaultOrEmpty)
        {
            yield break;
        }

        // v3.3 PR#17 H-11: Connection + LoggerFieldName をまとめて引くために、
        // 解決済 RepositoryConnection ごとマップする (loggerField は ConnectionResolution に含まれない)。
        var connectionMap = new Dictionary<(string Ns, string Name, RepositoryTypeShape Shape), RepositoryConnection>();
        if (!connections.IsDefaultOrEmpty)
        {
            for (var i = 0; i < connections.Length; i++)
            {
                var c = connections[i];
                var ckey = (c.ContainingNamespace, c.ContainingClassName, c.ContainingShape);
                // partial class は複数 syntax 宣言から重複して入る。最初に Diagnostic なしを優先採用
                if (!connectionMap.TryGetValue(ckey, out var existing))
                {
                    connectionMap.Add(ckey, c);
                }
                else if (existing.Resolution.Diagnostic is not null && c.Resolution.Diagnostic is null)
                {
                    connectionMap[ckey] = c;
                }
                else if (existing.LoggerFieldName is null && c.LoggerFieldName is not null)
                {
                    // partial 宣言間で logger field 注釈の存在が異なる場合、 注釈ありを採用 (CTO 軽微判断)。
                    connectionMap[ckey] = existing with { LoggerFieldName = c.LoggerFieldName };
                }
            }
        }

        var groups = new Dictionary<(string Ns, string Name, RepositoryTypeShape Shape), List<RawQueryMethod>>();
        var order = new List<(string Ns, string Name, RepositoryTypeShape Shape)>();
        foreach (var item in items)
        {
            var key = (item.ContainingNamespace, item.ContainingClassName, item.ContainingShape);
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

            // connection pipeline で解決済の Resolution を引く。
            // 不一致時 (predicate が partial を要求しているため partial 抜けクラスなど) はフォールバックで欠落扱い
            string? loggerFieldName = null;
            ReservedNames? reservedNames = null;
            ConnectionResolution connection;
            if (!connectionMap.TryGetValue(key, out var rc))
            {
                connection = new ConnectionResolution(string.Empty, string.Empty, Diagnostic: null);
            }
            else
            {
                connection = rc.Resolution;
                loggerFieldName = rc.LoggerFieldName;
                reservedNames = rc.ReservedNames;
            }

            // v3.3 PR#16 H-10: 各 method の [NullcoUseConnection("name")] を解決する。
            // - 名前一致しなかった → NLC003 (該当 method は emit スキップ)
            // - 名前指定なし & default 接続なし & named は 1 件以上 → NLC003 (どの接続を使うか曖昧)
            // - 名前指定なし & default あり / 名前指定あり & 一致あり → method を emit candidate に追加
            var hasDefault = !string.IsNullOrEmpty(connection.MemberName);
            var namedMap = new Dictionary<string, ConnectionMember>(System.StringComparer.Ordinal);
            for (var i = 0; i < connection.Named.Length; i++)
            {
                namedMap[connection.Named[i].Name] = connection.Named[i];
            }
            for (var i = 0; i < list.Count; i++)
            {
                if (list[i].HasMethodLevelError)
                {
                    // bind diagnostics は下で集約するため、 method 追加だけスキップ
                    continue;
                }
                var method = list[i].Method;
                if (!string.IsNullOrEmpty(method.UseConnectionName))
                {
                    if (!namedMap.ContainsKey(method.UseConnectionName!))
                    {
                        // 指定 named が見つからない → NLC003 (修飾名 "<ns>.<class>.<method>" / 候補 "0")
                        var qualified = string.IsNullOrEmpty(first.ContainingNamespace)
                            ? first.ContainingClassName + "." + method.MethodName
                            : first.ContainingNamespace + "." + first.ContainingClassName + "." + method.MethodName;
                        extraDiags.Add(new DiagnosticInfo(
                            NullcoDiagnostics.Nlc003ConnectionUnresolved,
                            method.Location,
                            new EquatableArray<string>(new[] { qualified, "0" })));
                        continue;
                    }
                }
                else
                {
                    // attribute 無し method: default が必須
                    if (!hasDefault)
                    {
                        var qualified = string.IsNullOrEmpty(first.ContainingNamespace)
                            ? first.ContainingClassName + "." + method.MethodName
                            : first.ContainingNamespace + "." + first.ContainingClassName + "." + method.MethodName;
                        extraDiags.Add(new DiagnosticInfo(
                            NullcoDiagnostics.Nlc003ConnectionUnresolved,
                            method.Location,
                            new EquatableArray<string>(new[] { qualified, "0" })));
                        continue;
                    }
                }
                methods.Add(method);
            }

            for (var i = 0; i < list.Count; i++)
            {
                for (var j = 0; j < list[i].BindDiagnostics.Length; j++)
                {
                    extraDiags.Add(list[i].BindDiagnostics[j]);
                }
            }

            yield return RepositoryParser.Build(
                containingNamespace: first.ContainingNamespace,
                containingClassName: first.ContainingClassName,
                containingAccessibility: first.ContainingAccessibility,
                typeShape: first.ContainingShape,
                connection: connection,
                methods: methods.Count == 0
                    ? EquatableArray<QueryMethodModel>.Empty
                    : new EquatableArray<QueryMethodModel>(methods.ToArray()),
                extraDiagnostics: extraDiags.Count == 0 ? EquatableArray<DiagnosticInfo>.Empty : new EquatableArray<DiagnosticInfo>(extraDiags.ToArray()),
                dialectName: first.ContainingDialectName,
                loggerFieldName: loggerFieldName,
                reservedNames: reservedNames);
        }
    }
}
