using System;
using System.Collections.Generic;
using System.Linq;
using Nullco.Models;

namespace Nullco.Emit;

/// <summary>
/// 生成する method の local 変数名。 <c>locals["result"]</c> は普段は <c>result</c> を返し、
/// 引数や接続メンバーと重なるときだけ <c>__result</c> を返す。
/// </summary>
internal sealed class LocalNames(HashSet<string> reserved)
{
    public string this[string name] => reserved.Contains(name) ? "__" + name : name;

    public static LocalNames For(QueryMethodModel method, params string?[] members)
        => new(new HashSet<string>(
            method.SignatureParameters.Select(static p => p.Name)
                .Concat(method.Parameters.Select(static p => p.Name))
                .Concat(method.Expressions is { } expressions ? expressions.CapturedNames.Concat(expressions.Items.Select(static e => e.Name)) : [])
                .Concat(members.OfType<string>()),
            StringComparer.Ordinal));
}
