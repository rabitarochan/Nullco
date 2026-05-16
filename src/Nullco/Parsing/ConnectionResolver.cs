using Microsoft.CodeAnalysis;
using Nullco.Models;
using System.Collections.Generic;
using System.Linq;

namespace Nullco.Parsing;

internal static class ConnectionResolver
{
    internal const string NullcoConnectionAttributeMetadataName = "Nullco.NullcoConnectionAttribute";
    internal const string DbConnectionMetadataName = "System.Data.Common.DbConnection";

#pragma warning disable RS2008 // Enable analyzer release tracking
    internal static readonly DiagnosticDescriptor Null003ConnectionAmbiguous = new(
        id: "NULL003",
        title: "Cannot resolve DbConnection member",
        messageFormat: "Cannot resolve DbConnection member in '{0}'. Found {1} candidates; annotate one with [NullcoConnection].",
        category: "Nullco",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);
#pragma warning restore RS2008

    public static ConnectionResolution Resolve(INamedTypeSymbol type, Compilation compilation)
    {
        var dbConnectionSymbol = compilation.GetTypeByMetadataName(DbConnectionMetadataName);

        var candidates = new List<(string Name, string Kind, bool HasAttribute, ISymbol Symbol)>();

        foreach (var member in type.GetMembers())
        {
            string? kind;
            ITypeSymbol? memberType;
            switch (member)
            {
                case IFieldSymbol field when !field.IsImplicitlyDeclared:
                    kind = "Field";
                    memberType = field.Type;
                    break;
                case IPropertySymbol property when !property.IsImplicitlyDeclared:
                    kind = "Property";
                    memberType = property.Type;
                    break;
                default:
                    continue;
            }

            if (memberType is null || dbConnectionSymbol is null)
            {
                continue;
            }
            if (!InheritsFromOrEquals(memberType, dbConnectionSymbol))
            {
                continue;
            }

            var hasAttribute = member.GetAttributes().Any(static a =>
                a.AttributeClass?.ToDisplayString() == NullcoConnectionAttributeMetadataName);

            candidates.Add((member.Name, kind, hasAttribute, member));
        }

        var attributed = candidates.Where(c => c.HasAttribute).ToList();

        if (attributed.Count == 1)
        {
            var win = attributed[0];
            return new ConnectionResolution(win.Name, win.Kind, Diagnostic: null);
        }

        if (attributed.Count > 1)
        {
            return AmbiguousDiagnostic(type, attributed.Count);
        }

        if (candidates.Count == 1)
        {
            var only = candidates[0];
            return new ConnectionResolution(only.Name, only.Kind, Diagnostic: null);
        }

        return AmbiguousDiagnostic(type, candidates.Count);
    }

    private static ConnectionResolution AmbiguousDiagnostic(INamedTypeSymbol type, int count)
    {
        var location = type.Locations.FirstOrDefault();
        var locationInfo = location is null ? (LocationInfo?)null : LocationInfo.CreateFrom(location);
        var diag = new DiagnosticInfo(
            Null003ConnectionAmbiguous,
            locationInfo,
            new EquatableArray<string>(new[] { type.ToDisplayString(), count.ToString(System.Globalization.CultureInfo.InvariantCulture) }));
        return new ConnectionResolution(string.Empty, string.Empty, diag);
    }

    private static bool InheritsFromOrEquals(ITypeSymbol type, INamedTypeSymbol target)
    {
        for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, target))
            {
                return true;
            }
        }
        return false;
    }
}
