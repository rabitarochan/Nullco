// v3.0 H-13: netstandard2.0 / net48 ターゲットで DateOnly 相当の値型を提供する shim。
// net6.0 以降は BCL の `System.DateOnly` が存在するため shim 定義は不要。
//
// 実装方針:
// - 生成コード (ReaderMappingEmitter) は v2 H-8 で TextStored 経路 (string parse) を採用しているため、
//   shim 自体は parse / ToString round-trip ができれば最小要件を満たす。
// - net8.0 など BCL DateOnly が存在する環境で本ファイルを include しても、 namespace が
//   `Nullco.Abstractions.Polyfills` で、 かつ internal なので ambiguous reference は発生しない。
//   `#if !NET6_0_OR_GREATER` ガードは付けず、 全 TFM で shim 型を提供しておく方が
//   生成コード側の `#if` 分岐を不要にできる (D-6 原則と整合)。

using System;
using System.Globalization;

namespace Nullco.Abstractions.Polyfills;

internal readonly struct DateOnly : IEquatable<DateOnly>
{
    public DateOnly(int year, int month, int day)
    {
        Year = year;
        Month = month;
        Day = day;
    }

    public int Year { get; }
    public int Month { get; }
    public int Day { get; }

    public static DateOnly Parse(string input)
    {
        if (input is null) throw new ArgumentNullException(nameof(input));
        var dt = DateTime.ParseExact(input, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        return new DateOnly(dt.Year, dt.Month, dt.Day);
    }

    public override string ToString() =>
        $"{Year:0000}-{Month:00}-{Day:00}";

    public bool Equals(DateOnly other) =>
        Year == other.Year && Month == other.Month && Day == other.Day;

    public override bool Equals(object? obj) =>
        obj is DateOnly other && Equals(other);

    public override int GetHashCode() =>
        unchecked((Year * 397) ^ (Month * 31) ^ Day);
}
