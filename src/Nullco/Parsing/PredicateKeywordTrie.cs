using System.Collections.Generic;

namespace Nullco.Parsing;

/// <summary>
/// v3.2 N-8: derivation 述語キーワード (And/Or、 PR#10 で Between/Like/In/IsNull/Not/Exists を追加予定) を
/// 開始位置から longest-match で認識する Trie。 性能要件は緩い (build 時、 メソッド名長 ≪ 100 文字)。
/// 既定の <see cref="AndOr"/> static instance を <see cref="MethodNameQueryParser"/> から共有する。
/// </summary>
internal sealed class PredicateKeywordTrie
{
    /// <summary>And/Or のみを登録した共有 Trie。 v3.2 N-8 時点ではこれが本番経路で使われる唯一の instance。</summary>
    public static readonly PredicateKeywordTrie AndOr = CreateAndOr();

    private readonly Node _root = new();

    public void RegisterKeyword(string keyword)
    {
        if (string.IsNullOrEmpty(keyword)) return;
        var node = _root;
        for (var i = 0; i < keyword.Length; i++)
        {
            var c = keyword[i];
            if (!node.Children.TryGetValue(c, out var next))
            {
                next = new Node();
                node.Children[c] = next;
            }
            node = next;
        }
        node.Keyword = keyword;
    }

    /// <summary>
    /// <paramref name="startIndex"/> から最長一致するキーワードを返す。 マッチ無しなら false。
    /// </summary>
    public bool TryMatchLongest(string input, int startIndex, out string? keyword, out int consumed)
    {
        keyword = null;
        consumed = 0;
        if (input is null || startIndex < 0 || startIndex >= input.Length) return false;

        var node = _root;
        for (var i = startIndex; i < input.Length; i++)
        {
            if (!node.Children.TryGetValue(input[i], out var next))
            {
                break;
            }
            node = next;
            if (node.Keyword is not null)
            {
                keyword = node.Keyword;
                consumed = i - startIndex + 1;
            }
        }
        return keyword is not null;
    }

    private static PredicateKeywordTrie CreateAndOr()
    {
        var t = new PredicateKeywordTrie();
        t.RegisterKeyword("And");
        t.RegisterKeyword("Or");
        return t;
    }

    private sealed class Node
    {
        public readonly Dictionary<char, Node> Children = new();
        public string? Keyword;
    }
}
