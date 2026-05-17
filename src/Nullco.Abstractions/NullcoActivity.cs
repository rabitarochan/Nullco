namespace Nullco.Abstractions;

/// <summary>
/// v3.3 PR#17 H-11: 生成された Repository 経路から共通で使う ActivitySource。
/// 生成コードは <c>NullcoActivity.Source.StartActivity("ClassName.MethodName")</c> 形式で
/// 各 method 呼び出しの単位の Activity を作成する。 OpenTelemetry の <c>AddSource("Nullco")</c>
/// で購読できる。 emit 仕様の詳細は <c>docs/design/nullco-v3.md</c> H-11 参照。
/// </summary>
public static class NullcoActivity
{
    /// <summary>
    /// 生成 Repository が共通で使う ActivitySource 名 ("Nullco")。
    /// </summary>
    public const string SourceName = "Nullco";

    /// <summary>
    /// 生成コードが参照する単一の ActivitySource インスタンス。
    /// </summary>
    public static readonly global::System.Diagnostics.ActivitySource Source = new(SourceName);
}
