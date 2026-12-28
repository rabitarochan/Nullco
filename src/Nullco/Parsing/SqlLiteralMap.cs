using System;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Nullco.Parsing;

/// <summary>SQL の文字列の中の位置を、 ソースコード上の位置に直す。 式の誤りを、 書いた場所に表示するために使う。</summary>
internal static class SqlLiteralMap
{
    /// <summary>1 つの文字列リテラルでない場合 (定数の連結や補間) は、 属性の引数全体を返す。</summary>
    public static Location Locate(ExpressionSyntax argument, int start, int length)
    {
        if (argument is LiteralExpressionSyntax literal
            && FindPosition(literal.Token, start) is { } from
            && FindPosition(literal.Token, start + length) is { } to
            && from <= to && to <= literal.Span.End)
        {
            return Location.Create(argument.SyntaxTree, TextSpan.FromBounds(from, to));
        }
        return argument.GetLocation();
    }

    private static int? FindPosition(SyntaxToken token, int offset)
    {
        var text = token.Text;
        switch (token.Kind())
        {
            case SyntaxKind.StringLiteralToken when text.StartsWith("@", StringComparison.Ordinal):
                return token.SpanStart + Walk(text, 2, offset, static (t, i) => t[i] == '"' ? 2 : 1);
            case SyntaxKind.StringLiteralToken:
                return Walk(text, 1, offset, EscapeLength) is { } index ? token.SpanStart + index : null;
            case SyntaxKind.SingleLineRawStringLiteralToken:
                return token.SpanStart + CountQuotes(text) + offset;
            case SyntaxKind.MultiLineRawStringLiteralToken:
                return FindInMultiLine(token, offset);
            default:
                return null;
        }
    }

    private static int? Walk(string text, int index, int offset, Func<string, int, int?> lengthAt)
    {
        for (var i = 0; i < offset; i++)
        {
            if (index >= text.Length || lengthAt(text, index) is not { } length)
            {
                return null;
            }
            index += length;
        }
        return index;
    }

    private static int? EscapeLength(string text, int index)
        => text[index] != '\\' ? 1 : text[index + 1] switch
        {
            'u' => 6,
            // 長さが決まらないか、 2 文字になる
            'x' or 'U' => null,
            _ => 2,
        };

    private static int CountQuotes(string text)
    {
        var count = 0;
        while (count < text.Length && text[count] == '"') count++;
        return count;
    }

    private static int? FindInMultiLine(SyntaxToken token, int offset)
    {
        var value = token.ValueText;
        if (offset > value.Length)
        {
            return null;
        }
        var line = 0;
        var lineStart = 0;
        for (var i = 0; i < offset; i++)
        {
            if (value[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }
        var source = token.SyntaxTree!.GetText();
        var lines = source.Lines;
        var lastLine = lines[lines.GetLineFromPosition(token.Span.End).LineNumber];
        var indentation = 0;
        while (char.IsWhiteSpace(source[lastLine.Start + indentation])) indentation++;
        var target = lines[lines.GetLineFromPosition(token.SpanStart).LineNumber + 1 + line];
        return target.Start + indentation + offset - lineStart;
    }
}
