using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Nullco.Abstractions;
using Nullco.Aggregates;
using Nullco.Models;
using Nullco.Naming;
using Nullco.Parsing;
using NullcoDiagnostics = Nullco.Diagnostics.Diagnostics;

namespace Nullco.Analyzers;

/// <summary>
/// NULL021: <c>ORDER BY {@name}</c> の引数にコンパイル時定数を渡している呼び出しで、 対応する列があるかを調べる。
/// repository の interface 経由の呼び出しは、 同じプロジェクトにある実装 class から SQL を引く。
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class OrderByArgumentAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(NullcoDiagnostics.Null021OrderByColumnUnknown);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var options = NullcoSourceGenerator.ReadBuildOptions(start.Options.AnalyzerConfigOptionsProvider);
            if (options.IsCustomNamingConvention)
            {
                // 列名は実行時にしか決まらない
                return;
            }
            var targets = new Targets(start.Compilation, start.Options.AdditionalFiles, options.NamingConventionKind);
            start.RegisterOperationAction(c => Analyze(c, targets), OperationKind.Invocation);
        });
    }

    private static void Analyze(OperationAnalysisContext context, Targets targets)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var method = invocation.TargetMethod.OriginalDefinition;
        if (!method.Parameters.Any(static p => p.Type.SpecialType == SpecialType.System_String)
            || targets.Find(method, context.CancellationToken) is not { } target)
        {
            return;
        }
        foreach (var argument in invocation.Arguments)
        {
            if (argument.Parameter is not { } parameter || !target.Ordinals.Contains(parameter.Ordinal))
            {
                continue;
            }
            foreach (var value in Constants(argument.Value))
            {
                // 式は列名として照合できないが、 定数なら外部の入力は混ざらないので知らせない
                foreach (var name in OrderByText.FindUnknown((string)value.ConstantValue.Value!, target.Columns, out _))
                {
                    context.ReportDiagnostic(Diagnostic.Create(NullcoDiagnostics.Null021OrderByColumnUnknown, value.Syntax.GetLocation(), name, method.Name));
                }
            }
        }
    }

    /// <summary>条件演算子や switch 式は、 分岐ごとの定数を調べる。</summary>
    private static IEnumerable<IOperation> Constants(IOperation operation) => operation switch
    {
        { ConstantValue: { HasValue: true, Value: string text } } => string.IsNullOrWhiteSpace(text) ? Array.Empty<IOperation>() : new[] { operation },
        IConversionOperation conversion => Constants(conversion.Operand),
        IParenthesizedOperation parenthesized => Constants(parenthesized.Operand),
        IConditionalOperation { WhenFalse: { } whenFalse } conditional => Constants(conditional.WhenTrue).Concat(Constants(whenFalse)),
        ICoalesceOperation coalesce => Constants(coalesce.Value).Concat(Constants(coalesce.WhenNull)),
        ISwitchExpressionOperation switched => switched.Arms.SelectMany(static a => Constants(a.Value)),
        _ => Array.Empty<IOperation>(),
    };

    private sealed record Target(ImmutableArray<int> Ordinals, HashSet<string> Columns);

    private sealed class Targets
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<IMethodSymbol, Target?> _cache = new(SymbolEqualityComparer.Default);
        private readonly Lazy<Dictionary<IMethodSymbol, IMethodSymbol>> _implementations;
        private readonly Compilation _compilation;
        private readonly ImmutableArray<AdditionalText> _files;
        private readonly NamingConventionKind _naming;

        public Targets(Compilation compilation, ImmutableArray<AdditionalText> files, NamingConventionKind naming)
        {
            _compilation = compilation;
            _files = files;
            _naming = naming;
            _implementations = new(FindImplementations);
        }

        public Target? Find(IMethodSymbol method, CancellationToken cancellationToken)
        {
            if (_cache.TryGetValue(method, out var cached))
            {
                return cached;
            }
            var implementation = method.ContainingType?.TypeKind == TypeKind.Interface
                ? _implementations.Value.TryGetValue(method, out var found) ? found : null
                : method;
            var target = implementation is null ? null : Resolve(implementation, cancellationToken);
            _cache.TryAdd(method, target);
            return target;
        }

        private Target? Resolve(IMethodSymbol method, CancellationToken cancellationToken)
        {
            if (GetSql(method, cancellationToken) is not { } sql || OrderByText.HasUnknownColumns(sql))
            {
                return null;
            }
            var ordered = SqlTokenizer.FindStructuralPlaceholders(SqlTokenizer.Tokenize(sql))
                .Where(p => OrderByText.IsColumnPosition(sql, p.Position))
                .Select(static p => p.Name)
                .ToList();
            var ordinals = method.Parameters.Where(p => ordered.Contains(p.Name)).Select(static p => p.Ordinal).ToImmutableArray();
            if (ordinals.IsEmpty
                || QueryMethodParser.UnwrapEntityType(method.ReturnType, ReturnShapeAnalyzer.Analyze(method.ReturnType, _compilation), _compilation) is not INamedTypeSymbol entity)
            {
                return null;
            }
            var columns = new HashSet<string>(OrderByText.NamesIn(sql), StringComparer.OrdinalIgnoreCase);
            columns.UnionWith(EntityColumns(method.ContainingType, entity));
            return new Target(ordinals, columns);
        }

        private IEnumerable<string> EntityColumns(INamedTypeSymbol repository, INamedTypeSymbol entity)
        {
            if (AggregateSymbols.TryGetAggregate(repository) is { } contract && SymbolEqualityComparer.Default.Equals(contract.Aggregate, entity))
            {
                return AggregateRepositoryParser.BuildRoot(_compilation, repository, contract.Aggregate) is { } root
                    ? AggregateRepositoryEmitter.ColumnNames(root, _naming)
                    : Array.Empty<string>();
            }
            return EntityShapeAnalyzer.Analyze(entity, _compilation) is { } shape
                ? shape.Columns.Select(c => c.ExplicitColumnName ?? NamingConvention.Convert(_naming, c.MemberName)).ToList()
                : Array.Empty<string>();
        }

        private string? GetSql(IMethodSymbol method, CancellationToken cancellationToken)
        {
            foreach (var attribute in method.GetAttributes())
            {
                if (attribute.ConstructorArguments.Length == 0 || attribute.ConstructorArguments[0].Value is not string text)
                {
                    continue;
                }
                switch (attribute.AttributeClass?.ToDisplayString())
                {
                    case NullcoSourceGenerator.NullcoQueryAttributeMetadataName:
                        return text;
                    case NullcoSourceGenerator.NullcoQueryFileAttributeMetadataName:
                        var path = text.Replace('\\', '/');
                        return _files.FirstOrDefault(f => f.Path.Replace('\\', '/').EndsWith(path, StringComparison.OrdinalIgnoreCase))
                            ?.GetText(cancellationToken)?.ToString();
                }
            }
            return null;
        }

        private Dictionary<IMethodSymbol, IMethodSymbol> FindImplementations()
        {
            var result = new Dictionary<IMethodSymbol, IMethodSymbol>(SymbolEqualityComparer.Default);
            var pending = new Stack<INamespaceOrTypeSymbol>();
            pending.Push(_compilation.Assembly.GlobalNamespace);
            while (pending.Count > 0)
            {
                foreach (var member in pending.Pop().GetMembers().OfType<INamespaceOrTypeSymbol>())
                {
                    pending.Push(member);
                    if (member is not INamedTypeSymbol { TypeKind: TypeKind.Class } type || type.AllInterfaces.IsEmpty
                        || !type.GetMembers().OfType<IMethodSymbol>().Any(static m => HasQueryAttribute(m)))
                    {
                        continue;
                    }
                    foreach (var contract in type.AllInterfaces.SelectMany(static i => i.GetMembers()).OfType<IMethodSymbol>())
                    {
                        if (type.FindImplementationForInterfaceMember(contract) is IMethodSymbol implementation && HasQueryAttribute(implementation))
                        {
                            result[contract.OriginalDefinition] = implementation;
                        }
                    }
                }
            }
            return result;
        }

        private static bool HasQueryAttribute(IMethodSymbol method)
            => method.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString()
                is NullcoSourceGenerator.NullcoQueryAttributeMetadataName or NullcoSourceGenerator.NullcoQueryFileAttributeMetadataName);
    }
}
