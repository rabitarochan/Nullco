using System;
using System.Collections.Generic;

namespace Nullco.Abstractions;

public enum StringMatchMode
{
    Exact,
    StartsWith,
    EndsWith,
    Contains,
}

/// <summary>Query by Example の照合方法。 immutable。</summary>
public sealed record ExampleMatcher
{
    /// <summary>全プロパティの AND。</summary>
    public static ExampleMatcher MatchingAll { get; } = new();

    /// <summary>いずれかのプロパティの OR。</summary>
    public static ExampleMatcher MatchingAny { get; } = new() { MatchAny = true };

    public bool MatchAny { get; init; }

    public bool IgnoreCase { get; init; }

    public StringMatchMode StringMatch { get; init; }

    /// <summary><c>true</c> なら <c>null</c> のプロパティも <c>IS NULL</c> として照合する。</summary>
    public bool IncludeNullValues { get; init; }

    /// <summary><c>true</c> なら <c>0</c> や <c>false</c> など型の既定値も照合対象から外す。</summary>
    public bool IgnoreDefaultValues { get; init; }

    public IReadOnlyCollection<string> IgnoredPaths { get; init; } = Array.Empty<string>();

    public ExampleMatcher WithIgnoredPaths(params string[] paths)
    {
        var merged = new List<string>(IgnoredPaths);
        merged.AddRange(paths);
        return this with { IgnoredPaths = merged };
    }
}

/// <summary>
/// 値を埋めた entity (probe) を検索条件として使う。
/// 既定では <c>null</c> と、 未設定の ID / version を無視する。 関連 entity は照合しない。
/// </summary>
public sealed class Example<T>(T probe, ExampleMatcher matcher)
    where T : class
{
    public T Probe { get; } = probe ?? throw new ArgumentNullException(nameof(probe));

    public ExampleMatcher Matcher { get; } = matcher ?? throw new ArgumentNullException(nameof(matcher));
}

public static class Example
{
    public static Example<T> Of<T>(T probe, ExampleMatcher? matcher = null)
        where T : class
        => new(probe, matcher ?? ExampleMatcher.MatchingAll);
}
