// v3.0 H-13: netstandard2.0 / net48 ターゲットで TimeOnly 相当の値型を提供する shim。
// net6.0 以降は BCL の `System.TimeOnly` が存在するが、 namespace を
// `Nullco.Abstractions.Polyfills` に分離し internal 公開とすることで
// ambiguous reference を回避し、 全 TFM で同一型名で提供する。
// (D-6 原則: 生成コード側で `#if` 分岐させない方針)

using System;
using System.Globalization;

namespace Nullco.Abstractions.Polyfills;

internal readonly struct TimeOnly : IEquatable<TimeOnly>
{
    public TimeOnly(int hour, int minute, int second)
    {
        Hour = hour;
        Minute = minute;
        Second = second;
    }

    public int Hour { get; }
    public int Minute { get; }
    public int Second { get; }

    public static TimeOnly Parse(string input)
    {
        if (input is null) throw new ArgumentNullException(nameof(input));
        var dt = DateTime.ParseExact(input, "HH:mm:ss", CultureInfo.InvariantCulture);
        return new TimeOnly(dt.Hour, dt.Minute, dt.Second);
    }

    public override string ToString() =>
        $"{Hour:00}:{Minute:00}:{Second:00}";

    public bool Equals(TimeOnly other) =>
        Hour == other.Hour && Minute == other.Minute && Second == other.Second;

    public override bool Equals(object? obj) =>
        obj is TimeOnly other && Equals(other);

    public override int GetHashCode() =>
        unchecked((Hour * 397) ^ (Minute * 31) ^ Second);
}
