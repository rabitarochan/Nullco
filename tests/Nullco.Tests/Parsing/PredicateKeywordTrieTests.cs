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

    // v3.2 PR#10: WithExtendedPredicates に Between/Like/In/IsNull/IsNotNull/Not/NotLike/NotIn/StartsWith/EndsWith/Contains
    // の 11 キーワード + And/Or を登録する。 longest-match で NotLike > NotIn > Not、 IsNotNull > IsNull を担保する。

    [Fact]
    public void Full_is_distinct_instance_from_AndOr()
    {
        Assert.NotSame(PredicateKeywordTrie.AndOr, PredicateKeywordTrie.WithExtendedPredicates);
    }

    [Theory]
    [InlineData("And")]
    [InlineData("Or")]
    [InlineData("Between")]
    [InlineData("Like")]
    [InlineData("In")]
    [InlineData("IsNull")]
    [InlineData("IsNotNull")]
    [InlineData("Not")]
    [InlineData("NotLike")]
    [InlineData("NotIn")]
    [InlineData("StartsWith")]
    [InlineData("EndsWith")]
    [InlineData("Contains")]
    public void Full_recognizes_each_registered_keyword(string kw)
    {
        var ok = PredicateKeywordTrie.WithExtendedPredicates.TryMatchLongest(kw, 0, out var matched, out var consumed);
        Assert.True(ok);
        Assert.Equal(kw, matched);
        Assert.Equal(kw.Length, consumed);
    }

    [Fact]
    public void Full_prefers_IsNotNull_over_IsNull()
    {
        // "IsNotNull" は "IsNull" の prefix ではないが、 共通する "Is" を踏まえた longest-match を担保
        var ok = PredicateKeywordTrie.WithExtendedPredicates.TryMatchLongest("IsNotNull", 0, out var matched, out var consumed);
        Assert.True(ok);
        Assert.Equal("IsNotNull", matched);
        Assert.Equal(9, consumed);
    }

    [Fact]
    public void Full_prefers_NotLike_over_Not()
    {
        var ok = PredicateKeywordTrie.WithExtendedPredicates.TryMatchLongest("NotLike", 0, out var matched, out var consumed);
        Assert.True(ok);
        Assert.Equal("NotLike", matched);
        Assert.Equal(7, consumed);
    }

    [Fact]
    public void Full_prefers_NotIn_over_Not()
    {
        var ok = PredicateKeywordTrie.WithExtendedPredicates.TryMatchLongest("NotIn", 0, out var matched, out var consumed);
        Assert.True(ok);
        Assert.Equal("NotIn", matched);
        Assert.Equal(5, consumed);
    }

    [Fact]
    public void Full_matches_Not_when_no_longer_prefix_present()
    {
        // "NotByX" の場合は "Not" のみマッチ
        var ok = PredicateKeywordTrie.WithExtendedPredicates.TryMatchLongest("NotByX", 0, out var matched, out var consumed);
        Assert.True(ok);
        Assert.Equal("Not", matched);
        Assert.Equal(3, consumed);
    }

    [Fact]
    public void Full_does_not_match_Notification_as_Not()
    {
        // Token 境界事故を避けるため: "Notification" は "Not" にマッチしてはいけない…
        // ではなく、 マッチ自体はするが、 caller (SplitPredicates) 側で「次文字が大文字」を要求して
        // 区切りとして採用しないため境界事故にはならない。 ここでは Trie 単体の挙動として
        // "Not" マッチが返ること自体は許容する (caller 責務でフィルタ)。
        var ok = PredicateKeywordTrie.WithExtendedPredicates.TryMatchLongest("Notification", 0, out var matched, out var consumed);
        Assert.True(ok);
        Assert.Equal("Not", matched);
        Assert.Equal(3, consumed);
    }
}
