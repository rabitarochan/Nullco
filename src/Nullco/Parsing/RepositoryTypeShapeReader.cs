using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Nullco.Aggregates;
using Nullco.Models;
using NullcoDiagnostics = Nullco.Diagnostics.Diagnostics;

namespace Nullco.Parsing;

internal static class RepositoryTypeShapeReader
{
    public static RepositoryTypeShape Read(INamedTypeSymbol type)
    {
        var outer = new List<string>();
        var name = QualifiedPart(type);
        for (var container = type.ContainingType; container is not null; container = container.ContainingType)
        {
            outer.Insert(0, "partial " + Keyword(container) + " " + AggregateSymbols.Identifier(container.Name) + TypeParameters(container));
            name = QualifiedPart(container) + "." + name;
        }
        return new RepositoryTypeShape(Keyword(type), TypeParameters(type), new EquatableArray<string>(outer.ToArray()), name);
    }

    /// <summary>repository か外側の型が partial でなければ、 その診断。 すべて partial なら null。</summary>
    public static DiagnosticInfo? FindNonPartial(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (current.DeclaringSyntaxReferences.Any(static r => r.GetSyntax() is TypeDeclarationSyntax declaration && declaration.Modifiers.Any(SyntaxKind.PartialKeyword)))
            {
                continue;
            }
            return new DiagnosticInfo(
                NullcoDiagnostics.Nlc002ClassNotPartial,
                current.Locations.FirstOrDefault() is { } location ? LocationInfo.CreateFrom(location) : null,
                new EquatableArray<string>([current.ToDisplayString()]));
        }
        return null;
    }

    private static string QualifiedPart(INamedTypeSymbol type)
        => type.Arity == 0 ? type.Name : type.Name + "_" + type.Arity.ToString(CultureInfo.InvariantCulture);

    private static string TypeParameters(INamedTypeSymbol type)
        => type.Arity == 0 ? string.Empty : "<" + string.Join(", ", type.TypeParameters.Select(static p => AggregateSymbols.Identifier(p.Name))) + ">";

    private static string Keyword(INamedTypeSymbol type) => type switch
    {
        { TypeKind: TypeKind.Interface } => "interface",
        { TypeKind: TypeKind.Struct, IsRecord: true } => "record struct",
        { TypeKind: TypeKind.Struct } => "struct",
        { IsRecord: true } => "record",
        _ => "class",
    };
}
