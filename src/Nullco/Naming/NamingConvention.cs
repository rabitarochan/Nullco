using System.Text;

namespace Nullco.Naming;

internal static class NamingConvention
{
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
}
