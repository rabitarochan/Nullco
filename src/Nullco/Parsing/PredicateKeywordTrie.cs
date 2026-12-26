using System.Collections.Generic;

namespace Nullco.Parsing;

/// <summary>
/// v3.2 N-8: derivation 述語キーワード (And/Or、 PR#10 で Between/Like/In/IsNull/IsNotNull/Not/NotLike/NotIn/
/// StartsWith/EndsWith/Contains を追加) を開始位置から longest-match で認識する Trie。 性能要件は緩い
/// (build 時、 メソッド名長 ≪ 100 文字)。 既定の <see cref="AndOr"/> および拡張版 <see cref="WithExtendedPredicates"/>
/// static instance を <see cref="MethodNameQueryParser"/> から共有する。
/// </summary>
internal sealed class PredicateKeywordTrie
{
    /// <summary>And/Or のみを登録した共有 Trie。 v3.2 N-8 時点ではこれが本番経路で使われていた。</summary>
    public static readonly PredicateKeywordTrie AndOr = CreateAndOr();

    /// <summary>
    /// v3.2 PR#10: And/Or に加え 11 種の述語キーワード
    /// (Between / Like / In / IsNull / IsNotNull / Not / NotLike / NotIn / StartsWith / EndsWith / Contains) を登録。
    /// longest-match により IsNotNull > IsNull、 NotLike > NotIn > Not の優先性を担保する。
    /// v3.2 PR#11: multi-key OrderBy のための ThenBy を追加 (OrderBy 連鎖の連結子。 predicate 側には現れない)。
    /// </summary>
    public static readonly PredicateKeywordTrie WithExtendedPredicates = CreateWithExtendedPredicates();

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

    private static PredicateKeywordTrie CreateWithExtendedPredicates()
    {
        var t = new PredicateKeywordTrie();
        // connectives
        t.RegisterKeyword("And");
        t.RegisterKeyword("Or");
        // predicate keywords (v3.2 PR#10)
        t.RegisterKeyword("Between");
        t.RegisterKeyword("Like");
        t.RegisterKeyword("In");
        t.RegisterKeyword("IsNull");
        t.RegisterKeyword("IsNotNull");
        t.RegisterKeyword("Not");
        t.RegisterKeyword("NotLike");
        t.RegisterKeyword("NotIn");
        t.RegisterKeyword("StartsWith");
        t.RegisterKeyword("EndsWith");
        t.RegisterKeyword("Contains");
        // v4: Spring Data の述語一式。 右側の別名は Spring 側の綴り
        foreach (var keyword in new[]
        {
            "LessThan", "LessThanEqual", "LessThanOrEqual", "GreaterThan", "GreaterThanEqual", "GreaterThanOrEqual",
            "After", "Before", "Is", "Equals", "IsNot", "Null", "NotNull", "True", "False", "IsTrue", "IsFalse",
            "StartingWith", "EndingWith", "Containing", "NotContains", "NotContaining", "NotBetween",
            "IgnoreCase", "IgnoringCase",
        })
        {
            t.RegisterKeyword(keyword);
        }
        // v3.2 PR#11: multi-key OrderBy chaining keyword
        t.RegisterKeyword("ThenBy");
        return t;
    }

    private sealed class Node
    {
        public readonly Dictionary<char, Node> Children = new();
        public string? Keyword;
    }
}
