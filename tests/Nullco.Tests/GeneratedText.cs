using System.Text.RegularExpressions;

namespace Nullco.Tests;

/// <summary>生成コードの改行と字下げに左右されずに、 式や SQL の中身を確かめる。</summary>
internal static class GeneratedText
{
    /// <summary>空白の並びを 1 つの空白にし、 開き括弧の直後の空白を除く。</summary>
    public static string SingleLine(string source) => Regex.Replace(source, @"\s+", " ").Replace("( ", "(");
}
