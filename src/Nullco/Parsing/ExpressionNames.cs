using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Nullco.Parsing;

/// <summary>式の値を入れる local 変数と SQL の parameter の名前を決める。</summary>
internal sealed class ExpressionNames(IEnumerable<string> used)
{
    // Oracle 12.1 までの名前は 30 byte まで。 IN 句の番号が付く分を空けておく
    private const int MaxLength = 25;

    // 生成コードがいつも使う local 変数
    private static readonly string[] FixedLocals = ["cmd", "reader"];

    // Oracle は予約語を parameter 名に使えない (ORA-01745)
    private static readonly HashSet<string> OracleReservedWords = new(
        ("ACCESS ADD ALL ALTER AND ANY AS ASC AUDIT BETWEEN BY CHAR CHECK CLUSTER COLUMN COMMENT COMPRESS CONNECT CREATE CURRENT DATE DECIMAL DEFAULT DELETE DESC "
        + "DISTINCT DROP ELSE EXCLUSIVE EXISTS FILE FLOAT FOR FROM GRANT GROUP HAVING IDENTIFIED IMMEDIATE IN INCREMENT INDEX INITIAL INSERT INTEGER INTERSECT INTO "
        + "IS LEVEL LIKE LOCK LONG MAXEXTENTS MINUS MLSLABEL MODE MODIFY NOAUDIT NOCOMPRESS NOT NOWAIT NULL NUMBER OF OFFLINE ON ONLINE OPTION OR ORDER PCTFREE "
        + "PRIOR PUBLIC RAW RENAME RESOURCE REVOKE ROW ROWID ROWNUM ROWS SELECT SESSION SET SHARE SIZE SMALLINT START SUCCESSFUL SYNONYM SYSDATE TABLE THEN TO "
        + "TRIGGER UID UNION UNIQUE UPDATE USER VALIDATE VALUES VARCHAR VARCHAR2 VIEW WHENEVER WHERE WITH").Split(' '),
        StringComparer.OrdinalIgnoreCase);

    // SQL の parameter 名は大文字と小文字を区別しない
    private readonly HashSet<string> _used = new(used.Concat(FixedLocals), StringComparer.OrdinalIgnoreCase);

    /// <summary><c>currentUser.Id</c> は <c>currentUserId</c>、 名前をつなげられない式は <c>expr1</c> から番号を振る。</summary>
    public string ForValue(ExpressionSyntax? expression)
    {
        var name = expression is null ? null : Join(expression);
        if (name is null || name.Length > MaxLength || !IsPlain(name))
        {
            return Numbered("expr", 1);
        }
        return _used.Add(name) ? name : Numbered(name, 2);
    }

    public string ForCondition() => Numbered("condition", 1);

    private string Numbered(string prefix, int from)
    {
        for (var i = from; ; i++)
        {
            var name = prefix + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (_used.Add(name)) return name;
        }
    }

    private static bool IsPlain(string name)
        => name[0] is >= 'a' and <= 'z'
            && name.All(static c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_')
            && SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None
            && SyntaxFacts.GetContextualKeywordKind(name) == SyntaxKind.None
            && !OracleReservedWords.Contains(name);

    private static string? Join(ExpressionSyntax expression)
    {
        var parts = new List<string>();
        if (!Collect(expression, parts))
        {
            return null;
        }
        var name = string.Concat(parts.Select(static p => p.TrimStart('_')).Where(static p => p.Length > 0).Select(static p => char.ToUpperInvariant(p[0]) + p.Substring(1)));
        return name.Length == 0 ? null : char.ToLowerInvariant(name[0]) + name.Substring(1);
    }

    private static bool Collect(ExpressionSyntax expression, List<string> parts)
    {
        switch (expression)
        {
            case ThisExpressionSyntax:
                return true;
            case IdentifierNameSyntax name:
                parts.Add(name.Identifier.ValueText);
                return true;
            case MemberAccessExpressionSyntax { Name: IdentifierNameSyntax } access:
                return Collect(access.Expression, parts) && Collect(access.Name, parts);
            case MemberBindingExpressionSyntax { Name: IdentifierNameSyntax } binding:
                return Collect(binding.Name, parts);
            case ConditionalAccessExpressionSyntax conditional:
                return Collect(conditional.Expression, parts) && Collect(conditional.WhenNotNull, parts);
            case PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } suppressed:
                return Collect(suppressed.Operand, parts);
            default:
                return false;
        }
    }
}
