using Microsoft.CodeAnalysis;
using Nullco.Diagnostics;
using Nullco.Models;
using System.Collections.Generic;
using System.Linq;

namespace Nullco.Parsing;

internal static class ConnectionResolver
{
    internal const string NullcoConnectionAttributeMetadataName = "Nullco.NullcoConnectionAttribute";
    internal const string DbConnectionMetadataName = "System.Data.Common.DbConnection";
    internal const string FuncMetadataName = "System.Func`1";

    public static ConnectionResolution Resolve(INamedTypeSymbol type, Compilation compilation)
    {
        var dbConnectionSymbol = compilation.GetTypeByMetadataName(DbConnectionMetadataName);
        var funcSymbol = compilation.GetTypeByMetadataName(FuncMetadataName);

        var candidates = new List<Candidate>();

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

            var isFactory = IsFuncOfDbConnection(memberType, dbConnectionSymbol, funcSymbol);
            var directConnection = InheritsFromOrEquals(memberType, dbConnectionSymbol);
            if (!isFactory && !directConnection)
            {
                continue;
            }

            // v3.3 PR#16 H-10: [NullcoConnection] / [NullcoConnection("name")] を識別する。
            var attributeData = member.GetAttributes().FirstOrDefault(static a =>
                a.AttributeClass?.ToDisplayString() == NullcoConnectionAttributeMetadataName);
            string? name = null;
            var hasAttribute = false;
            if (attributeData is not null)
            {
                hasAttribute = true;
                if (attributeData.ConstructorArguments.Length > 0
                    && attributeData.ConstructorArguments[0].Value is string s
                    && !string.IsNullOrEmpty(s))
                {
                    name = s;
                }
            }

            candidates.Add(new Candidate(member.Name, kind, hasAttribute, name, isFactory));
        }

        // v3.3 PR#16 H-10: 名前付き候補を Named map に集約する (重複名は NULL003)。
        var named = new List<ConnectionMember>();
        var seenNames = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var c in candidates)
        {
            if (c.Name is null) continue;
            if (!seenNames.Add(c.Name))
            {
                return AmbiguousDiagnostic(type, candidates.Count);
            }
            named.Add(new ConnectionMember(c.Name, c.MemberName, c.Kind, c.IsFactory));
        }
        var namedArray = named.Count == 0
            ? EquatableArray<ConnectionMember>.Empty
            : new EquatableArray<ConnectionMember>(named.ToArray());

        // 引数なし [NullcoConnection] = default
        var defaultAttributed = candidates.Where(c => c.HasAttribute && c.Name is null).ToList();
        if (defaultAttributed.Count == 1)
        {
            var d = defaultAttributed[0];
            return new ConnectionResolution(
                MemberName: d.MemberName,
                MemberKind: d.Kind,
                Diagnostic: null,
                IsFactory: d.IsFactory,
                DefaultMemberName: d.MemberName,
                Named: namedArray);
        }
        if (defaultAttributed.Count > 1)
        {
            return AmbiguousDiagnostic(type, defaultAttributed.Count);
        }

        // attribute 付き default が無く、 named のみが存在する場合 → MemberName 空、 NULL003 は出さず Named だけ返す
        // (default 不在の判定は pipeline 後段の method routing 段階で行う)
        if (namedArray.Length > 0)
        {
            return new ConnectionResolution(
                MemberName: string.Empty,
                MemberKind: string.Empty,
                Diagnostic: null,
                IsFactory: false,
                DefaultMemberName: null,
                Named: namedArray);
        }

        // attribute も name も無い → 候補 1 個なら自動 default (v3.2 までの推論挙動を維持)
        var unattributed = candidates.Where(c => !c.HasAttribute).ToList();
        if (unattributed.Count == 1)
        {
            var only = unattributed[0];
            return new ConnectionResolution(
                MemberName: only.MemberName,
                MemberKind: only.Kind,
                Diagnostic: null,
                IsFactory: only.IsFactory,
                DefaultMemberName: only.MemberName,
                Named: EquatableArray<ConnectionMember>.Empty);
        }

        return AmbiguousDiagnostic(type, candidates.Count);
    }

    private static ConnectionResolution AmbiguousDiagnostic(INamedTypeSymbol type, int count)
    {
        var location = type.Locations.FirstOrDefault();
        var locationInfo = location is null ? (LocationInfo?)null : LocationInfo.CreateFrom(location);
        var diag = new DiagnosticInfo(
            Diagnostics.Diagnostics.Null003ConnectionUnresolved,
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

    // v3.3 PR#16 H-10: Func<DbConnection> もしくは Func<TConn> (TConn は DbConnection サブクラス) を検出する。
    // 検出された型は emit 段で「メンバー呼び出し → DbConnection 取得 → using」経路に切り替えられる。
    private static bool IsFuncOfDbConnection(ITypeSymbol memberType, INamedTypeSymbol dbConnectionSymbol, INamedTypeSymbol? funcSymbol)
    {
        if (funcSymbol is null) return false;
        if (memberType is not INamedTypeSymbol named) return false;
        if (!named.IsGenericType) return false;
        if (!SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, funcSymbol)) return false;
        if (named.TypeArguments.Length != 1) return false;
        return InheritsFromOrEquals(named.TypeArguments[0], dbConnectionSymbol);
    }

    private readonly record struct Candidate(string MemberName, string Kind, bool HasAttribute, string? Name, bool IsFactory);
}
