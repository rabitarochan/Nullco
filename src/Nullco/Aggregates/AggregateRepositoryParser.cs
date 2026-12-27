using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Nullco.Models;
using Nullco.Parsing;
using NullcoDiagnostics = Nullco.Diagnostics.Diagnostics;

namespace Nullco.Aggregates;

/// <summary>ICrudRepository / IAsyncCrudRepository を宣言した class を <see cref="AggregateRepositoryModel"/> に変換する。</summary>
internal static class AggregateRepositoryParser
{
    private static readonly string[] SqlAttributes = { "Query", "QueryFile", "StoredProcedure" };

    // TypeHandler の走査は参照アセンブリ全体に及ぶため、 同じ compilation では 1 度だけ行う
    private static readonly ConditionalWeakTable<Compilation, HashSet<string>> HandledTypes = new();

    public static bool IsCandidate(SyntaxNode node)
        => node is ClassDeclarationSyntax { BaseList: not null } or RecordDeclarationSyntax { BaseList: not null };

    public static AggregateRepositoryModel? Parse(GeneratorSyntaxContext context, CancellationToken cancellationToken)
    {
        var declaration = (TypeDeclarationSyntax)context.Node;
        if (context.SemanticModel.GetDeclaredSymbol(declaration, cancellationToken) is not INamedTypeSymbol type
            || type.IsAbstract
            || AggregateSymbols.TryGetAggregate(type) is not { } contract
            || !IsPrimaryDeclaration(type, declaration, cancellationToken))
        {
            return null;
        }

        if (IsImplementedByHand(type) || InheritsGeneratedRepository(type))
        {
            return null;
        }

        var compilation = context.SemanticModel.Compilation;
        var diagnostics = new List<DiagnosticInfo>();
        var location = LocationInfo.CreateFrom(declaration.Identifier.GetLocation());
        var ns = type.ContainingNamespace is { IsGlobalNamespace: false } symbol ? symbol.ToDisplayString() : string.Empty;

        void Fail(string message, LocationInfo? at = null) => diagnostics.Add(new DiagnosticInfo(
            NullcoDiagnostics.Nlc019AggregateMappingInvalid,
            at ?? location,
            new EquatableArray<string>(new[] { type.Name, message })));

        AggregateRepositoryModel Result(EntityModel? root, List<ForwardedMethodModel> forwarded, List<DerivedMethodModel> derived, ConnectionResolution connection) => new(
            ns,
            type.Name,
            type.IsRecord ? "record" : "class",
            DialectName(type),
            connection.MemberName,
            connection.IsFactory,
            FindContextMember(type),
            LoggerFieldResolver.Resolve(type, compilation),
            AggregateSymbols.Display(contract.Id),
            root,
            new EquatableArray<ForwardedMethodModel>(forwarded.ToArray()),
            new EquatableArray<DerivedMethodModel>(derived.ToArray()),
            new EquatableArray<DiagnosticInfo>(diagnostics.ToArray()),
            ReservedNamesCollector.Collect(type));

        var none = (new List<ForwardedMethodModel>(), new List<DerivedMethodModel>());
        if (!declaration.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            diagnostics.Add(new DiagnosticInfo(NullcoDiagnostics.Nlc002ClassNotPartial, location, new EquatableArray<string>(new[] { type.ToDisplayString() })));
            return Result(null, none.Item1, none.Item2, default);
        }
        if (type.ContainingType is not null || type.IsGenericType)
        {
            Fail("nested and generic repository classes are not supported");
            return Result(null, none.Item1, none.Item2, default);
        }
        if (type.AllInterfaces.Any(i => AggregateSymbols.IsNullcoContract(i) && i.TypeArguments.Length > 0
            && !SymbolEqualityComparer.Default.Equals(i.TypeArguments[0], contract.Aggregate)))
        {
            Fail("one repository class can handle only one aggregate type");
            return Result(null, none.Item1, none.Item2, default);
        }
        if (type.GetMembers("Aggregates").Length > 0)
        {
            Fail("the member name 'Aggregates' is reserved for the generated operations");
            return Result(null, none.Item1, none.Item2, default);
        }

        var connection = ConnectionResolver.Resolve(type, compilation);
        if (string.IsNullOrEmpty(connection.MemberName) && !HasSqlMethod(type))
        {
            // SQL 属性つきのメソッドがあれば、 既存の pipeline が同じ診断を出す
            diagnostics.Add(connection.Diagnostic ?? new DiagnosticInfo(
                NullcoDiagnostics.Nlc003ConnectionUnresolved, location, new EquatableArray<string>(new[] { type.ToDisplayString(), "0" })));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var builder = new EntityModelBuilder(compilation, type, GetHandledTypes(compilation));
        var root = builder.BuildRoot(contract.Aggregate);
        diagnostics.AddRange(builder.Warnings);
        foreach (var (message, at) in builder.Errors)
        {
            // 別アセンブリの entity には source location が無いので repository 側に出す
            Fail(message, at is null ? null : LocationInfo.CreateFrom(at));
        }
        if (builder.Errors.Count == 0 && builder.RootIdType is { } idType
            && !SymbolEqualityComparer.Default.Equals(idType, AggregateSymbols.StripNullable(contract.Id)))
        {
            Fail("the repository declares the ID type '" + contract.Id.ToDisplayString() + "' but '" + contract.Aggregate.Name + "' has an ID of type '" + idType.ToDisplayString() + "'");
        }
        if (root is null || diagnostics.Any(static d => d.Descriptor.DefaultSeverity == DiagnosticSeverity.Error) || string.IsNullOrEmpty(connection.MemberName))
        {
            return Result(null, none.Item1, none.Item2, connection);
        }

        var forwarded = ForwardContractMembers(type);
        var derived = DeriveMethods(type, compilation, new DerivedMethodBuilder(compilation, contract.Aggregate, builder.RootColumns, builder.RootEmbeddeds), diagnostics);
        return Result(root, forwarded, derived, connection);
    }

    /// <summary>mapping だけを組み立てる。 mapping できない entity では <c>null</c>。</summary>
    public static EntityModel? BuildRoot(Compilation compilation, INamedTypeSymbol repository, INamedTypeSymbol aggregate)
        => new EntityModelBuilder(compilation, repository, GetHandledTypes(compilation)).BuildRoot(aggregate);

    /// <summary>partial が複数ファイルに分かれていても 1 度だけ生成するため、 基底リストを持つ最初の宣言だけを対象にする。</summary>
    private static bool IsPrimaryDeclaration(INamedTypeSymbol type, TypeDeclarationSyntax declaration, CancellationToken cancellationToken)
        => type.DeclaringSyntaxReferences
            .Select(r => r.GetSyntax(cancellationToken))
            .OfType<TypeDeclarationSyntax>()
            .FirstOrDefault(d => d.BaseList is not null) == declaration;

    /// <summary>テスト用の fake や decorator のように、 契約の全メンバーを自分で実装している class。</summary>
    private static bool IsImplementedByHand(INamedTypeSymbol type)
        => type.AllInterfaces.Where(AggregateSymbols.IsNullcoContract)
            .SelectMany(static i => i.GetMembers())
            .All(m => type.FindImplementationForInterfaceMember(m) is not null);

    /// <summary>基底 class の側に生成される実装は、 ここからはまだ見えない。</summary>
    private static bool InheritsGeneratedRepository(INamedTypeSymbol type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (!current.IsAbstract && AggregateSymbols.TryGetAggregate(current) is not null)
            {
                return true;
            }
        }
        return false;
    }

    private static List<ForwardedMethodModel> ForwardContractMembers(INamedTypeSymbol type)
    {
        var result = new List<ForwardedMethodModel>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in type.AllInterfaces.Where(AggregateSymbols.IsNullcoContract).SelectMany(i => i.GetMembers()).OfType<IMethodSymbol>())
        {
            var parameters = DerivedMethodBuilder.ParameterList(member, withDefaults: true);
            if (IsDeclared(type, member) || !seen.Add(member.Name + "(" + parameters + ")"))
            {
                continue;
            }
            result.Add(new ForwardedMethodModel(
                "public " + AggregateSymbols.Display(member.ReturnType) + " " + member.Name + "(" + parameters + ")",
                "Aggregates." + member.Name + "(" + string.Join(", ", member.Parameters.Select(p => AggregateSymbols.Identifier(p.Name))) + ")"));
        }
        return result;
    }

    /// <summary>class 側の partial method と、 利用者の interface で宣言されて未実装のメソッドを SQL に変換する。</summary>
    private static List<DerivedMethodModel> DeriveMethods(INamedTypeSymbol type, Compilation compilation, DerivedMethodBuilder builder, List<DiagnosticInfo> diagnostics)
    {
        var result = new List<DerivedMethodModel>();

        void Add(IMethodSymbol method, bool isPartial)
        {
            if (builder.Build(method, isPartial, out var failure) is { } derived)
            {
                result.Add(derived);
                return;
            }
            var at = method.Locations.FirstOrDefault();
            diagnostics.Add(new DiagnosticInfo(
                NullcoDiagnostics.Nlc013QueryDerivationFailed,
                at is null ? null : LocationInfo.CreateFrom(at),
                new EquatableArray<string>(new[] { method.Name, failure ?? "unknown reason" })));
            result.Add(DerivedMethodBuilder.BuildStub(method, isPartial, failure ?? "unknown reason"));
        }

        foreach (var method in type.GetMembers().OfType<IMethodSymbol>())
        {
            if (method is { IsPartialDefinition: true, PartialImplementationPart: null } && !HasSqlAttribute(method)
                && DerivedMethodBuilder.HasKnownVerb(method.Name))
            {
                Add(method, isPartial: true);
            }
        }
        foreach (var contract in type.AllInterfaces.Where(i => !AggregateSymbols.IsNullcoContract(i)))
        {
            foreach (var method in contract.GetMembers().OfType<IMethodSymbol>())
            {
                if (method is { MethodKind: MethodKind.Ordinary, IsAbstract: true, IsStatic: false }
                    && type.FindImplementationForInterfaceMember(method) is null
                    && !HasSqlAttribute(method)
                    && DerivedMethodBuilder.HasKnownVerb(method.Name))
                {
                    Add(method, isPartial: false);
                }
            }
        }
        return result;
    }

    private static bool IsDeclared(INamedTypeSymbol type, IMethodSymbol contractMember)
        => type.GetMembers(contractMember.Name).OfType<IMethodSymbol>().Any(m =>
            m.Parameters.Length == contractMember.Parameters.Length
            && m.Parameters.Zip(contractMember.Parameters, static (a, b) => SymbolEqualityComparer.Default.Equals(a.Type, b.Type)).All(static x => x));

    private static bool HasSqlMethod(INamedTypeSymbol type) => type.GetMembers().OfType<IMethodSymbol>().Any(HasSqlAttribute);

    private static bool HasSqlAttribute(IMethodSymbol method)
        => SqlAttributes.Any(name => AggregateSymbols.FindAttribute(method.GetAttributes(), name) is not null);

    private static string? DialectName(INamedTypeSymbol type)
        => AggregateSymbols.ConstructorString(AggregateSymbols.FindAttribute(type.GetAttributes(), "Dialect"));

    private static string? FindContextMember(INamedTypeSymbol type)
    {
        foreach (var member in type.GetMembers())
        {
            var memberType = member switch
            {
                IFieldSymbol { IsImplicitlyDeclared: false } field => field.Type,
                IPropertySymbol property => property.Type,
                _ => null,
            };
            if (memberType is not null && AggregateSymbols.IsAbstractionsType(memberType, "AggregateContext"))
            {
                return member.Name;
            }
        }
        return null;
    }

    private static HashSet<string> GetHandledTypes(Compilation compilation)
        => HandledTypes.GetValue(compilation, static c =>
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var handler in MetadataReferenceScanner.Scan(c).TypeHandlers)
            {
                names.Add(handler.TargetTypeFullName);
            }
            return names;
        });
}
