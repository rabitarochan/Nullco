namespace Nullco.Models;

/// <summary>生成コードで型名を短く書くと、 別のものを指してしまう名前。 repository の class を解析するときに集める。</summary>
/// <param name="Members">class のメンバー (継承したものを含む)、 型引数、 method の引数。</param>
/// <param name="Types">同じ namespace の型と、 直下の namespace。</param>
/// <param name="ShadowedRoots"><c>System</c> と <c>Nullco</c> のうち、 外側の namespace に同じ名前があるもの。</param>
internal readonly record struct ReservedNames(
    EquatableArray<string> Members,
    EquatableArray<string> Types,
    EquatableArray<string> ShadowedRoots);
