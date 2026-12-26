namespace Nullco.Emit;

/// <summary>SQL の一部分。 そのまま出力する文字列か、 実行時に評価する C# の式 (IN 句の parameter 名の並びなど)。</summary>
/// <param name="Value">SQL の文字列、 または C# の式。</param>
/// <param name="IsExpression"><paramref name="Value"/> が C# の式か。</param>
/// <param name="IsStatic">引数に依存せず、 1 回だけ評価すればよい式か (独自の命名規則による名前の変換)。</param>
internal readonly record struct SqlPart(string Value, bool IsExpression = false, bool IsStatic = false)
{
    public static SqlPart Text(string value) => new(value);

    public static SqlPart Expression(string value) => new(value, IsExpression: true);
}
