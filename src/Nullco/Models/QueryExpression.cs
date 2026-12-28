namespace Nullco.Models;

/// <summary>SQL の <c>@(…)</c> か、 <c>{{if …}}</c> の条件に書かれた C# の式。 生成コードでは <see cref="Name"/> の local 変数に入れて使う。</summary>
/// <param name="Name">local 変数の名前。 値の式では SQL の parameter 名を兼ねる。</param>
/// <param name="Code">生成コードに書く式。 型名は <c>global::</c> 付き、 メンバーは <c>this.</c> 付きに直してある。</param>
/// <param name="Text">SQL に書かれたままの式。</param>
/// <param name="IsCondition"><c>{{if …}}</c> の条件か。</param>
internal readonly record struct QueryExpression(string Name, string Code, string Text, bool IsCondition);

/// <summary>そのままでは parameter にできない型の式。 <c>INullcoTypeHandler</c> の一覧が揃ってから、 誤りかどうかを決める。</summary>
internal readonly record struct ExpressionTypeRequirement(string Text, string TypeFullName, LocationInfo? Location);

/// <param name="Items">書かれている順の式。</param>
/// <param name="ParameterNames"><c>@(…)</c> の値を渡す parameter の名前。 引数をそのまま書いた場合の引数名も含む。</param>
/// <param name="CapturedNames">式の中に現れ、 生成コードの local 変数と重なってはいけない名前。</param>
/// <param name="TypeNames">式が参照する型の完全名 (<c>global::</c> は付かない)。</param>
/// <param name="TypeRequirements">型 handler が要る式。</param>
internal readonly record struct QueryExpressionSet(
    EquatableArray<QueryExpression> Items,
    EquatableArray<string> ParameterNames,
    EquatableArray<string> CapturedNames,
    EquatableArray<string> TypeNames,
    EquatableArray<ExpressionTypeRequirement> TypeRequirements);
