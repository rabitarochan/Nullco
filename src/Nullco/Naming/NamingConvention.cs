using System;
using System.Text;

namespace Nullco.Naming;

internal enum NamingConventionKind
{
    SnakeCase = 0,
    Preserve,
    CamelCase,
    PascalCase,
    UpperSnakeCase,
}

internal static class NamingConvention
{
    public const NamingConventionKind Default = NamingConventionKind.SnakeCase;

    public static NamingConventionKind Resolve(string? conventionName)
    {
        if (string.IsNullOrWhiteSpace(conventionName))
        {
            return Default;
        }

        // MSBuild プロパティの正式名のみ受け付ける (大小区別なし)。それ以外は default = snake_case
        if (string.Equals(conventionName, "snake_case", StringComparison.OrdinalIgnoreCase))
        {
            return NamingConventionKind.SnakeCase;
        }
        if (string.Equals(conventionName, "preserve", StringComparison.OrdinalIgnoreCase))
        {
            return NamingConventionKind.Preserve;
        }
        if (string.Equals(conventionName, "camelCase", StringComparison.OrdinalIgnoreCase))
        {
            return NamingConventionKind.CamelCase;
        }
        if (string.Equals(conventionName, "PascalCase", StringComparison.OrdinalIgnoreCase))
        {
            return NamingConventionKind.PascalCase;
        }
        if (string.Equals(conventionName, "UPPER_SNAKE_CASE", StringComparison.OrdinalIgnoreCase))
        {
            return NamingConventionKind.UpperSnakeCase;
        }
        return Default;
    }

    public static string Convert(NamingConventionKind kind, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }
        return kind switch
        {
            NamingConventionKind.Preserve => value,
            NamingConventionKind.CamelCase => ToCamelCase(value),
            NamingConventionKind.PascalCase => ToPascalCase(value),
            NamingConventionKind.UpperSnakeCase => ToSnakeCase(value).ToUpperInvariant(),
            _ => ToSnakeCase(value),
        };
    }

    public static string ToSnakeCase(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        var sb = new StringBuilder(value.Length + 4);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsUpper(c))
            {
                if (i > 0)
                {
                    var prev = value[i - 1];
                    var next = i + 1 < value.Length ? value[i + 1] : '\0';
                    // 区切りを挿入する条件:
                    //  - 前文字が小文字または数字 (CamelCase → camel_case)
                    //  - 直後が小文字で前文字も大文字 (HTTPRequest → http_request)
                    var prevIsLowerOrDigit = char.IsLower(prev) || char.IsDigit(prev);
                    var prevIsUpperAndNextIsLower = char.IsUpper(prev) && char.IsLower(next);
                    if (prevIsLowerOrDigit || prevIsUpperAndNextIsLower)
                    {
                        sb.Append('_');
                    }
                }
                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    private static string ToCamelCase(string value)
    {
        // PascalCase / camelCase の頭文字を小文字化。 先頭の連続大文字 (URL, HTMLParser) は
        // 「次に小文字が来る位置の手前まで」を全て小文字化することで頭字語にも対応する。
        // URL → url, HTMLParser → htmlParser, UserName → userName, userName → userName
        if (!char.IsUpper(value[0]))
        {
            return value;
        }
        var chars = value.ToCharArray();
        var len = chars.Length;
        var i = 0;
        // 連続大文字列の長さを数える
        while (i < len && char.IsUpper(chars[i]))
        {
            i++;
        }
        if (i == len)
        {
            // 全て大文字 (URL, ID 等) → 全部小文字
            for (var j = 0; j < len; j++)
            {
                chars[j] = char.ToLowerInvariant(chars[j]);
            }
        }
        else if (i == 1)
        {
            // 先頭 1 文字のみ大文字 (UserName) → 先頭だけ小文字化
            chars[0] = char.ToLowerInvariant(chars[0]);
        }
        else
        {
            // 連続大文字 + その後小文字 (HTMLParser) → 最後の大文字を除いた範囲を小文字化
            // HTMLParser → "HTML" + "Parser" → "html" + "Parser" → htmlParser
            for (var j = 0; j < i - 1; j++)
            {
                chars[j] = char.ToLowerInvariant(chars[j]);
            }
        }
        return new string(chars);
    }

    private static string ToPascalCase(string value)
    {
        // 先頭が小文字なら大文字化、 既に PascalCase ならそのまま。
        // 'url' → 'Url', 'userName' → 'UserName', 'UserName' → 'UserName'
        if (char.IsUpper(value[0]))
        {
            return value;
        }
        var chars = value.ToCharArray();
        chars[0] = char.ToUpperInvariant(chars[0]);
        return new string(chars);
    }
}
