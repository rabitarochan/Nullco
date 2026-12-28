namespace Nullco.Models;

/// <summary>生成する partial 宣言を、 repository の宣言に合わせるための情報。</summary>
/// <param name="Keyword"><c>class</c> か <c>record</c>。</param>
/// <param name="TypeParameters">型引数の並び (<c>&lt;T&gt;</c>)。 generic でなければ空。</param>
/// <param name="OuterDeclarations">外側の型の宣言。 外側から順に並ぶ。</param>
/// <param name="QualifiedName">外側の型を含む、 namespace の中で重ならない名前。</param>
internal readonly record struct RepositoryTypeShape(
    string Keyword,
    string TypeParameters,
    EquatableArray<string> OuterDeclarations,
    string QualifiedName);
