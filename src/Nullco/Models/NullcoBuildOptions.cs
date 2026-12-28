using Nullco.Naming;
using Nullco.Parsing;

namespace Nullco.Models;

internal readonly record struct NullcoBuildOptions(
    string? DefaultDialect,
    string? NamingConvention,
    bool ConfigureAwait = false,
    // v3.0 H-7: MetadataReferenceScanner (D-5) で発見された TypeHandler の (TargetType, HandlerType) ペア。
    // Generator pipeline で Combine 後に設定される。 emit 時に対象 TargetType の binding/reader を handler 経由に切替。
    EquatableArray<TypeHandlerInfo> TypeHandlers = default,
    // v3.2 PR#13: Custom NamingConvention 指定 (MSBuild NullcoNamingConvention=Custom:Ns.Type) の解析結果。
    // null なら built-in 5 種、 値があれば runtime SQL 構築化経路に切替。
    string? CustomNamingConventionTypeName = null,
    // v3.3 PR#17 H-11: 各 method の emit に ActivitySource / Metrics / (opt-in) ILogger 経路を組み込むかどうか。
    // default = true (= emit する)。 escape hatch として MSBuild NullcoEmitObservability=false で完全停止できる。
    bool EmitObservability = true,
    // v3.3 PR#17 H-11: Activity の <c>db.statement</c> タグに SQL を emit するかどうか。
    // default = true (= 含める)。 機密情報を含む SQL を tracer に露出したくない場合は MSBuild
    // NullcoEmitSqlInActivity=false で false にできる。 他の tag (db.system / db.operation 等) は影響を受けない。
    bool EmitSqlInActivity = true,
    // 生成先の C# が raw string literal ("""...""") を使えるか。 C# 10 以前では verbatim string で SQL を出力する。
    bool UseRawStrings = true,
    // 生成先の DbConnection / DbCommand / DbDataReader が IAsyncDisposable か。
    // netstandard2.0 と .NET Framework では違うため、 非同期メソッドでも await using を使えない。
    bool SupportsAsyncDispose = true)
{
    public static NullcoBuildOptions Empty => new(null, null);

    /// <summary>ADO.NET の接続、 command、 reader を破棄するための using 宣言の書き出し。</summary>
    public string UsingKeyword(bool isAsync) => isAsync && SupportsAsyncDispose ? "await using" : "using";

    public NamingConventionKind NamingConventionKind
        => Nullco.Naming.NamingConvention.Resolve(NamingConvention);

    public bool IsCustomNamingConvention => !string.IsNullOrEmpty(CustomNamingConventionTypeName);
}
