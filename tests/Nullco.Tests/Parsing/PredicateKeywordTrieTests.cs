using Nullco.Parsing;

namespace Nullco.Tests.Parsing;

/// <summary>
/// v3.2 N-8: SplitPredicates の Trie 化基盤。 述語キーワード集合 (And/Or、 将来は Between/Like/In/IsNull/Not/Exists)
/// に対し longest-match で開始位置から認識するための共有 Trie。 本 PR では And/Or の 2 語のみを登録し、
/// 既存 derivation の振る舞いを変えないことが最重要。 拡張 API (RegisterKeyword) は PR#10 hand-off 用。
/// </summary>
public class PredicateKeywordTrieTests
{
    [Fact]
    public void TryMatchLongest_returns_false_on_empty_input()
    {
        var trie = PredicateKeywordTrie.AndOr;

        var ok = trie.TryMatchLongest(string.Empty, 0, out var keyword, out var consumed);

        Assert.False(ok);
        Assert.Null(keyword);
        Assert.Equal(0, consumed);
    }

    [Fact]
    public void TryMatchLongest_returns_false_when_startIndex_at_end()
    {
        var trie = PredicateKeywordTrie.AndOr;

        var ok = trie.TryMatchLongest("And", 3, out _, out var consumed);

        Assert.False(ok);
        Assert.Equal(0, consumed);
    }

    [Fact]
    public void TryMatchLongest_matches_And_exactly()
    {
        var trie = PredicateKeywordTrie.AndOr;

        var ok = trie.TryMatchLongest("And", 0, out var keyword, out var consumed);

        Assert.True(ok);
        Assert.Equal("And", keyword);
        Assert.Equal(3, consumed);
    }

    [Fact]
    public void TryMatchLongest_matches_Or_exactly()
    {
        var trie = PredicateKeywordTrie.AndOr;

        var ok = trie.TryMatchLongest("Or", 0, out var keyword, out var consumed);

        Assert.True(ok);
        Assert.Equal("Or", keyword);
        Assert.Equal(2, consumed);
    }

    [Fact]
    public void TryMatchLongest_prefers_longest_keyword_over_shorter_prefix()
    {
        // 拡張 API 経由で And より長いキーワード "Andor" を追加した場合に longest を優先することを検証
        var trie = new PredicateKeywordTrie();
        trie.RegisterKeyword("And");
        trie.RegisterKeyword("Andor");

        var ok = trie.TryMatchLongest("Andor", 0, out var keyword, out var consumed);

        Assert.True(ok);
        Assert.Equal("Andor", keyword);
        Assert.Equal(5, consumed);
    }

    [Fact]
    public void TryMatchLongest_returns_shorter_when_longer_not_present()
    {
        // "AndOr" は "And" の後に大文字 "O" が来るが、 既定 Trie には "AndO..." 経路がないので
        // longest = "And" (3 文字 consume) を返すこと
        var trie = PredicateKeywordTrie.AndOr;

        var ok = trie.TryMatchLongest("AndOr", 0, out var keyword, out var consumed);

        Assert.True(ok);
        Assert.Equal("And", keyword);
        Assert.Equal(3, consumed);
    }

    [Fact]
    public void TryMatchLongest_returns_false_for_non_keyword_input()
    {
        var trie = PredicateKeywordTrie.AndOr;

        var ok = trie.TryMatchLongest("Status", 0, out var keyword, out var consumed);

        Assert.False(ok);
        Assert.Null(keyword);
        Assert.Equal(0, consumed);
    }

    [Fact]
    public void TryMatchLongest_can_match_at_offset()
    {
        // "StatusAndCategory" を index 6 から認識 → "And" (3 文字 consume)
        var trie = PredicateKeywordTrie.AndOr;

        var ok = trie.TryMatchLongest("StatusAndCategory", 6, out var keyword, out var consumed);

        Assert.True(ok);
        Assert.Equal("And", keyword);
        Assert.Equal(3, consumed);
    }

    [Fact]
    public void Empty_trie_matches_nothing()
    {
        var trie = new PredicateKeywordTrie();

        var ok = trie.TryMatchLongest("And", 0, out _, out var consumed);

        Assert.False(ok);
        Assert.Equal(0, consumed);
    }

    [Fact]
    public void RegisterKeyword_after_construction_enables_match()
    {
        var trie = new PredicateKeywordTrie();
        trie.RegisterKeyword("Between");

        var ok = trie.TryMatchLongest("Between", 0, out var keyword, out var consumed);

        Assert.True(ok);
        Assert.Equal("Between", keyword);
        Assert.Equal(7, consumed);
    }
}
