# Nullco v1 設計プラン

## Context

Nullco は、ADO.NET のデータアクセスコードを Incremental Source Generator (ISG) で生成する .NET ライブラリ。Spring Data に着想を得つつ、Refit や `[LoggerMessage]` のような「partial メソッド + 属性で宣言、Generator が実装を埋める」C# らしい設計とする。

現状リポジトリは Generator スケルトン (`src/Nullco/NullcoSourceGenerator.cs` が `NotImplementedException`) と sandbox プロジェクトだけ。本ドキュメントは v1 の最小動作仕様と実装ステップを定義する。

確定した設計方針:

- DB は `DbConnection` 汎用、方言は内蔵 Dialect を MSBuild プロパティ / 属性で切替
- v1 は `[NullcoQuery("SELECT ...")]` 属性のみ対応 ([NullcoQueryFile] / Stored / Query Derivation は将来)
- リポジトリ class のコンストラクタはユーザー責務。Nullco は `[NullcoConnection]` 属性 → 自動検出の順で `DbConnection` メンバーを使う
- 同期/非同期両対応、`CancellationToken` 引数・`DbTransaction?` 引数を検出して伝搬
- パラメータバインドはスカラー名前一致 / POCO プロパティ展開 / IN 句コレクション展開
- マッピング規約は PascalCase ↔ snake_case (デフォルト)、`[NullcoColumn]` / `[NullcoTable]` で上書き
- record positional / init プロパティ / 通常 ctor + プロパティ をすべてサポート
- 診断は厳しめ (型不一致やプレースホルダ不一致をコンパイルエラー化)
- 属性は `Nullco` プレフィックス。ターゲット TFM は .NET 8+
- v1 スコープ: `[NullcoQuery]` を中心に、最小動作セットをまず動かす

---

## A. プロジェクト構造

```
Nullco/
├── docs/
│   └── design/
│       └── nullco-v1.md                 本ドキュメント (設計書)
├── src/Nullco/                          (netstandard2.0, analyzers/dotnet/cs)
│   ├── NullcoSourceGenerator.cs         パイプライン配線のみ
│   ├── Attributes/
│   │   └── AttributeSource.cs           post-init で配布する属性ソース文字列
│   ├── Parsing/
│   │   ├── RepositoryParser.cs          INamedTypeSymbol → RepositoryModel
│   │   ├── QueryMethodParser.cs         IMethodSymbol → QueryMethodModel
│   │   ├── ReturnShapeAnalyzer.cs       戻り値型を Shape 種別に分類
│   │   ├── ParameterBinder.cs           SQL プレースホルダ ↔ 引数照合
│   │   ├── EntityShapeAnalyzer.cs       POCO/record/init の解析
│   │   └── ConnectionResolver.cs        DbConnection メンバー検出
│   ├── Models/                          equatable な record struct 群
│   │   ├── RepositoryModel.cs
│   │   ├── QueryMethodModel.cs
│   │   ├── EntityShapeModel.cs
│   │   ├── ParameterModel.cs
│   │   ├── ReturnShape.cs
│   │   ├── DiagnosticInfo.cs
│   │   ├── LocationInfo.cs
│   │   └── EquatableArray.cs            ISG キャッシュ維持に必須
│   ├── Emit/
│   │   ├── RepositoryEmitter.cs         class 単位の partial 生成
│   │   ├── MethodEmitter.cs             戻り値 Shape ごとの分岐
│   │   ├── ParameterBindingEmitter.cs
│   │   ├── ReaderMappingEmitter.cs
│   │   ├── SqlRewriter.cs               IN 句展開ほか
│   │   └── IndentedWriter.cs
│   ├── Dialects/
│   │   ├── IDialect.cs                  ParameterPrefix / QuoteIdentifier 等
│   │   ├── DefaultDialect.cs            v1 で実装
│   │   ├── SqlServerDialect.cs          v1 はスタブ
│   │   ├── PostgreSqlDialect.cs         v1 はスタブ
│   │   ├── MySqlDialect.cs              v1 はスタブ
│   │   ├── SqliteDialect.cs             v1 はスタブ
│   │   └── DialectRegistry.cs           名前/型 → Dialect 解決
│   ├── Diagnostics/
│   │   └── Diagnostics.cs               全 DiagnosticDescriptor の静的フィールド
│   ├── Naming/
│   │   └── NamingConvention.cs          PascalCase ↔ snake_case
│   └── build/
│       └── Nullco.props                 CompilerVisibleProperty 宣言を含む
├── sandbox/NullcoGeneratorSandbox/      既存。動作確認用
└── tests/
    ├── Nullco.Tests/                    net8.0, xUnit + Verify.SourceGenerators
    │   ├── GeneratorTestBase.cs
    │   ├── QueryGenerationTests.cs
    │   ├── DiagnosticsTests.cs
    │   ├── EntityMappingTests.cs
    │   ├── CacheStabilityTests.cs       キャッシュ崩壊検出
    │   └── Snapshots/                   .verified.cs ファイル
    └── Nullco.IntegrationTests/         net8.0, Microsoft.Data.Sqlite in-memory
```

**配布アセンブリ**: v1 は `Nullco` 単体 NuGet のみ。属性 (`NullcoQueryAttribute` 等) は `RegisterPostInitializationOutput` でユーザーコンパイル単位に `internal` 注入 (Mediator や MapperGenerator と同じ方式) し、`Nullco.Abstractions` は作らない。実行時ヘルパが必要になれば v2 で分離。

---

## B. ISG パイプライン設計

`NullcoSourceGenerator.Initialize` の流れ:

```
1. RegisterPostInitializationOutput
     → "NullcoAttributes.g.cs" (NullcoQuery / NullcoConnection / NullcoColumn /
        NullcoTable / NullcoDialect の internal 属性を配布)

2. SyntaxProvider.ForAttributeWithMetadataName("Nullco.NullcoQueryAttribute", ...)
     predicate : MethodDeclarationSyntax かつ partial キーワードあり
     transform : QueryMethodParser.Parse(ctx, ct) → QueryMethodModel?
     .Where(static x => x is not null)

3. .Collect().SelectMany(...)
     ContainingTypeKey (= Namespace + TypeName + Arity の string) でグルーピング
     → ConnectionResolver / EntityShapeAnalyzer を回して RepositoryModel を構築

4. AnalyzerConfigOptionsProvider.Select(...)
     → NullcoBuildOptions(DefaultDialect, NamingConvention) を抽出

5. .Combine(options)

6. RegisterSourceOutput((spc, pair) => {
       repo.Diagnostics を ReportDiagnostic
       errors 無しなら DialectRegistry.Resolve → RepositoryEmitter.Emit → AddSource
   })
```

**キャッシュ維持のための鉄則**:

| 課題 | 対策 |
|---|---|
| ISymbol を中間モデルに保持するとキャッシュが壊滅する | 全部 `string` / `record struct` / `EquatableArray<T>` に正規化 |
| SyntaxNode も保持しない | `Location` は `(string FilePath, TextSpan Span)` の `LocationInfo` に変換 |
| Diagnostic はモデルに直接持たない | 軽量 `DiagnosticInfo` を持ち、出力直前に `Diagnostic.Create` する (Roslyn 公式パターン) |
| CompilationProvider の使い所 | 必要な `INamedTypeSymbol` lookup (`DbConnection`, `CancellationToken`) は transform 内で `ctx.SemanticModel.Compilation` を使い、Pipeline 後段で `Combine(CompilationProvider)` はしない (毎キーストロークで再計算されるため) |
| MSBuild プロパティ | `build/Nullco.props` に `<CompilerVisibleProperty Include="NullcoDialect"/>` `<CompilerVisibleProperty Include="NullcoNamingConvention"/>` を宣言して NuGet 同梱 |
| string 比較 | record の default は Ordinal。Equality contract を一貫させる |

---

## C. 中間モデル / 生成コードのイメージ

**中間モデル (抜粋)**:

```csharp
internal readonly record struct RepositoryModel(
    string Namespace, string ClassName, string Accessibility,
    string ConnectionMemberName, string ConnectionMemberKind,
    string? DialectTypeName,
    EquatableArray<QueryMethodModel> Methods,
    EquatableArray<DiagnosticInfo> Diagnostics);

internal readonly record struct QueryMethodModel(
    string MethodName, string Sql,
    ReturnShape ReturnShape,            // Kind, ElementType, IsAsync, IsNullable, IsCollection
    EntityShapeModel? Entity,
    EquatableArray<ParameterModel> Parameters,
    string? CancellationTokenParamName,
    string? TransactionParamName,
    string? DialectTypeName,
    LocationInfo Location);

internal enum ParameterKind { Scalar, Poco, InClauseCollection, CancellationToken, Transaction }
internal enum EntityConstructionMode { PositionalRecord, InitProperties, CtorAndProps }
```

**生成例 — `Task<User?> FindByIdAsync(int id, CancellationToken ct)`**:

```csharp
public partial class UserRepository
{
    public async Task<User?> FindByIdAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT id, name, email FROM users WHERE id = @id";
        var pId = cmd.CreateParameter(); pId.ParameterName = "@id"; pId.Value = id; cmd.Parameters.Add(pId);
        if (_connection.State != ConnectionState.Open)
            await _connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var reader = await cmd.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;
        int o0 = reader.GetOrdinal("id"), o1 = reader.GetOrdinal("name"), o2 = reader.GetOrdinal("email");
        return new User(reader.GetInt32(o0), reader.GetString(o1), reader.IsDBNull(o2) ? null : reader.GetString(o2));
    }
}
```

**生成例 — `List<User> FindByIds(IEnumerable<int> ids, DbTransaction? tx)` (IN 句展開)**:

```csharp
public partial class UserRepository
{
    public List<User> FindByIds(IEnumerable<int> ids, DbTransaction? tx = null)
    {
        var __ids = ids as IReadOnlyList<int> ?? ids.ToList();
        var __sb = new StringBuilder("SELECT id, name FROM users WHERE id IN (");
        for (int i = 0; i < __ids.Count; i++) { if (i > 0) __sb.Append(','); __sb.Append("@ids_").Append(i); }
        __sb.Append(')');
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = __sb.ToString();
        if (tx is not null) cmd.Transaction = tx;
        for (int i = 0; i < __ids.Count; i++) {
            var p = cmd.CreateParameter(); p.ParameterName = "@ids_" + i; p.Value = __ids[i]; cmd.Parameters.Add(p);
        }
        if (_connection.State != ConnectionState.Open) _connection.Open();
        using var reader = cmd.ExecuteReader();
        var __result = new List<User>();
        int o0 = reader.GetOrdinal("id"), o1 = reader.GetOrdinal("name");
        while (reader.Read())
            __result.Add(new User(reader.GetInt32(o0), reader.GetString(o1)));
        return __result;
    }
}
```

---

## D. Diagnostic 一覧 (v1)

カテゴリは全て `"Nullco"`。

| ID | Severity | トリガ | メッセージ案 |
|---|---|---|---|
| NULL001 | Error | `[NullcoQuery]` メソッドが `partial` でない | "Method '{0}' must be declared 'partial' to be generated by Nullco." |
| NULL002 | Error | 包含 class が `partial` でない | "Class '{0}' must be declared 'partial' to host Nullco-generated methods." |
| NULL003 | Error | 接続メンバー未検出 / 複数曖昧 | "Cannot resolve DbConnection member in '{0}'. Found {1} candidates; annotate one with [NullcoConnection]." |
| NULL004 | Error | SQL プレースホルダに対応する引数なし | "SQL placeholder '@{0}' has no matching method parameter or POCO property." |
| NULL005 | Warning | メソッド引数が SQL で未使用 | "Parameter '{0}' is declared but not referenced in the SQL." |
| NULL006 | Error | 戻り値型がサポート外 | "Return type '{0}' is not supported by Nullco." |
| NULL007 | Error | `DbTransaction` 型引数が 2 個以上 | "Method '{0}' declares multiple DbTransaction parameters; at most one is allowed." |
| NULL008 | Error | エンティティのカラム解決失敗 | "Entity '{0}' cannot be materialized: no matching member for column '{1}'." |
| NULL009 | Error | `[NullcoQuery]` の SQL 文字列が空 | "NullcoQuery SQL must not be empty on '{0}'." |
| NULL010 | Error | `IEnumerable<T>` を IN 句以外で使用 | "Collection parameter '{0}' is only supported inside an IN(...) clause in v1." |
| NULL011 | Error | 指定 Dialect が見つからない | "Dialect '{0}' is not registered." |
| NULL012 | Warning | 戻り値が `int` だが SQL が SELECT に見える | "Method '{0}' returns int (ExecuteNonQuery rowcount) but SQL appears to be a SELECT." |

---

## E. 実装ステップ

> **重要 (プロジェクト追加方針)**: 新規 `.csproj` / `.sln` / プロジェクト参照 / NuGet パッケージ追加は、ファイルを手書きせず必ず `dotnet` CLI コマンド (`dotnet new` / `dotnet sln add` / `dotnet add reference` / `dotnet add package`) を使う。手書きすると GUID 等がデフォルト値のまま残り IDE 挙動に支障が出る。既存ファイルの中身編集 (PropertyGroup 追加、CompileItem 追加など) は Edit で OK。

### E-0. 事前準備 (プロジェクト追加)

実装に入る前に、以下を `dotnet` CLI で実施する:

```
# テストプロジェクト (xUnit) を追加
dotnet new xunit -n Nullco.Tests -o tests/Nullco.Tests
dotnet sln Nullco.sln add tests/Nullco.Tests/Nullco.Tests.csproj
dotnet add tests/Nullco.Tests/Nullco.Tests.csproj reference src/Nullco/Nullco.csproj
dotnet add tests/Nullco.Tests package Verify.SourceGenerators
dotnet add tests/Nullco.Tests package Verify.Xunit
dotnet add tests/Nullco.Tests package Microsoft.CodeAnalysis.CSharp
dotnet add tests/Nullco.Tests package Basic.Reference.Assemblies.Net80

# 統合テストプロジェクト (SQLite in-memory)
dotnet new xunit -n Nullco.IntegrationTests -o tests/Nullco.IntegrationTests
dotnet sln Nullco.sln add tests/Nullco.IntegrationTests/Nullco.IntegrationTests.csproj
dotnet add tests/Nullco.IntegrationTests/Nullco.IntegrationTests.csproj reference src/Nullco/Nullco.csproj
dotnet add tests/Nullco.IntegrationTests package Microsoft.Data.Sqlite
```

その後、各 `.csproj` の `<TargetFramework>` や Analyzer 参照のオプション (`OutputItemType="Analyzer"`, `ReferenceOutputAssembly="false"`) などは Edit で調整する。

### 実装ステップ表

| # | ステップ | 触るファイル | 依存 |
|---|---|---|---|
| 1 | `Class1.cs` を削除し、post-init での属性配布基盤を作る。まず `[NullcoQuery(string sql)]` のみ定義 | `src/Nullco/Attributes/AttributeSource.cs`, `NullcoSourceGenerator.cs` | E-0 |
| 2 | 中間モデルと `EquatableArray<T>`, `DiagnosticInfo`, `LocationInfo` | `src/Nullco/Models/*.cs` | 1 |
| 3 | `ForAttributeWithMetadataName` で `QueryMethodModel` を収集する最小 pipeline (生成出力はまだ空文字列) | `NullcoSourceGenerator.cs`, `src/Nullco/Parsing/QueryMethodParser.cs` | 2 |
| 4 | `ConnectionResolver`, `ReturnShapeAnalyzer`, class グルーピング (`RepositoryParser`) | `src/Nullco/Parsing/*.cs` | 3 |
| 5 | `IndentedWriter`, `DefaultDialect`, `RepositoryEmitter`, `MethodEmitter` の最小版。**スカラー引数 + 単一 POCO 戻り (同期/非同期 2 ケース) だけ**動かす | `src/Nullco/Emit/*.cs`, `src/Nullco/Dialects/{IDialect,DefaultDialect,DialectRegistry}.cs` | 4 |
| 6 | sandbox に `UserRepository` サンプルを追加して目視確認 (`obj/.../GeneratedFiles/...`)。SQLite を試す場合は `dotnet add sandbox/NullcoGeneratorSandbox package Microsoft.Data.Sqlite` でパッケージ追加 | `sandbox/NullcoGeneratorSandbox/UserRepository.cs` (新規), `Program.cs` 更新 | 5 |
| 7 | コレクション戻り値 (`List<T>` / `IEnumerable<T>` / `IAsyncEnumerable<T>`)、`CancellationToken` / `DbTransaction` 検出、IN 句展開 | `Parsing/ParameterBinder.cs`, `Emit/{SqlRewriter,ReaderMappingEmitter,MethodEmitter}.cs` | 6 |
| 8 | スカラー戻り値 (`int` / プリミティブ / `void` / `Task`) と POCO パラメータ展開 | `Emit/MethodEmitter.cs`, `Parsing/ParameterBinder.cs` | 7 |
| 9 | 全 Diagnostic (NULL001–012) を `Diagnostics.cs` に集約。各 Parser から `DiagnosticInfo` を流す | `src/Nullco/Diagnostics/Diagnostics.cs` および各 Parser | 5–8 と並行 |
| 10 | `[NullcoTable]` / `[NullcoColumn]` / `NullcoNamingConvention` の MSBuild プロパティ対応。`build/Nullco.props` を pack 同梱 | `src/Nullco/Naming/NamingConvention.cs`, `src/Nullco/build/Nullco.props` (新規), `Nullco.csproj` | 5 |

ステップ 5 まで完了で「動くもの」になる。

---

## F. 検証 (Verification)

| レイヤ | 手段 | 補足 |
|---|---|---|
| スナップショット (核) | `tests/Nullco.Tests` で xUnit + `Verify.SourceGenerators` + `Verify.Xunit` | 入力 C# 文字列 → `CSharpGeneratorDriver` → `driver.GetRunResult()` を `.verified.cs` と diff |
| Diagnostic 専用 | 入力 → `driver.GetRunResult().Diagnostics` を assert | NULL001–012 ごとに 1 ケース、ID と Location スパン検証 |
| キャッシュ健全性 | 同一入力 2 回 `RunGeneratorsAndUpdateCompilation` → `TrackIncrementalGeneratorSteps` を有効化し `Reason == Cached` を検証 | ISymbol 混入による IDE 体験崩壊を早期検知 |
| sandbox 統合 | 既存 `sandbox/NullcoGeneratorSandbox` (EmitCompilerGeneratedFiles=true) | `obj/Debug/net8.0/GeneratedFiles/...` を目視 / git diff レビュー |
| end-to-end DB | `tests/Nullco.IntegrationTests` で **Microsoft.Data.Sqlite in-memory** | v1 は Default Dialect 検証用。Testcontainers は v2 で導入 |

`CSharpGeneratorDriver` のセットアップは `GeneratorTestBase` に集約。net8.0 BCL 参照は `Basic.Reference.Assemblies.Net80` パッケージで解決。

**end-to-end 手順 (最小)**:

1. `dotnet build` で Generator + sandbox がエラー無くビルド
2. `sandbox/NullcoGeneratorSandbox/obj/Debug/net8.0/GeneratedFiles/Nullco/Nullco.NullcoSourceGenerator/UserRepository.g.cs` が出力されている
3. sandbox の `Program.cs` で SQLite in-memory を開き、`UserRepository` 経由で INSERT / SELECT が実行できる
4. `dotnet test tests/Nullco.Tests` がパス、スナップショット差分なし

---

## G. 既知のリスク / 保留事項

| 項目 | 内容 | 扱い |
|---|---|---|
| キャッシュ無効化 | ISymbol / SyntaxNode が model に紛れ込むと IDE 体験が壊滅 | ステップ 2 で `EquatableArray<T>` 経由を徹底 + キャッシュテストで担保 |
| SQL パーサ簡易性 | v1 は `@name` の正規表現抽出のみ。文字列リテラル内 `@` や `::` (PG キャスト) で誤検出する可能性 | v2 で簡易トークナイザに昇格 |
| IN 句書き換え | `string.Replace` だと同名プレースホルダ誤爆 | プレースホルダ位置を Span で持つ |
| enum / DateOnly / Guid マッピング | v1 はプリミティブ + string のみ | v2 で `IValueConverter` 拡張点を追加 |
| 複数 partial 宣言 | 同一クラスが複数ファイルに分割されている場合の挙動 | `INamedTypeSymbol.GetMembers()` で対応可。テスト追加 |
| Nullable コンテキスト無効プロジェクト | `IsNullable` 判定がブレる | 既定は `NullableAnnotation` 信頼、無効時のフォールバックをドキュメント化 |
| Dialect satellite NuGet | `.props` だけ持つ NuGet は `Microsoft.Build.NoTargets` か `IsPackable` 調整が必要 | v1 は本体内蔵のみ。v2 で別パッケージ化 |
| 生成コードの `ConfigureAwait(false)` | ライブラリ的には付けるべきだが、生成先はアプリ層 | v1 は付ける方針。切替は v2 |
| `T` (非 nullable) で 0 件ヒット時 | 例外 (Single 相当) か | v1 は `InvalidOperationException` 送出。ドキュメント明記 |
| `EnforceExtendedAnalyzerRules` 有効 | `ImmutableArray` 強制など制約 | model 設計で順守 |

---

## H. Future Work (MVP から除外した項目)

設計対話の中で「将来やりたいが v1 では除外」と決めた項目。優先順位は仮置きで、v2 以降で再評価する。

### H-1. SQL 指定方式の拡充
- **`[NullcoQueryFile("Queries/FindUser.sql")]`**: 外部 `.sql` ファイル参照 (MyBatis 風)。SQL ハイライト/フォーマッタとの親和性が高い。`AdditionalFiles` 経由で読み込む
- **`[NullcoStoredProcedure("sp_GetUser")]`**: ストアドプロシージャ呼び出し。`CommandType.StoredProcedure` で発行、`OUT` パラメータ対応も検討
- **Query Derivation (`FindByEmail` / `CountByStatus` 風メソッド名推論)**: Spring Data 風。テーブル/エンティティ関連付けやパーサ設計が必要なので一段重い

### H-2. 戻り値型の拡充
- **`(IReadOnlyList<T> Items, int TotalCount)` Tuple / `Page<T>` 型**: ページング結果
- **`IAsyncEnumerable<T>` の追加最適化**: バッファサイズや `WithCancellation` の伝播調整

### H-3. 動的 SQL
- **動的 WHERE 句 (`{{if condition}} ... {{/if}}`)**: MyBatis `<if>` 相当。NULL 引数で句をスキップ。テンプレート構文と DSL 設計が必要
- **動的 ORDER BY / LIMIT**: ページング用パラメータ展開

### H-4. トランザクションのスコープ API
- **`await using var scope = repo.BeginTransactionAsync();`** : `AsyncLocal<DbTransaction?>` で複数メソッド呼び出しを自動参加。複数リポジトリ間の共有方法も含めて設計
- v1 の引数受け取り方式との共存

### H-5. Dialect 拡張パターンの進化
- **パターン 2: AdditionalFiles 経由**: `Nullco.Dialect.Foo` パッケージが SQL テンプレート JSON/YAML を同梱、Generator が読み込んで生成に反映
- **パターン 4: MetadataReference 探索**: Dialect 提供側を C# の型 + 属性で書け、Generator が `Compilation.References` から発見
- **satellite NuGet `Nullco.Dialect.PostgreSQL` / `Nullco.Dialect.SqlServer` 等の分離**: v1 は本体内蔵だが、本格的な外部拡張に進化

### H-6. Dialect 実装の充実
- **`SqlServerDialect`** : `OFFSET FETCH` / `TOP` / TVP / SqlBulkCopy
- **`PostgreSqlDialect`** : 配列型 (`text[]` ↔ `string[]`)、JSONB、`RETURNING`、COPY
- **`MySqlDialect`** : `LIMIT/OFFSET`、`?` プレースホルダ
- **`SqliteDialect`** : 型アフィニティ対応

### H-7. ランタイム拡張ポイント
- **`INullcoDialect` / `INullcoTypeHandler<T>` の DI 注入**: コンパイル時拡張への補完。実行時に差し替えたいユーザー向け
- カスタム型 (NodaTime `Instant`、`Vogen` Value Object など) のマッピング拡張

### H-8. マッピングの拡充
- **enum**: `int` / `string` 双方への保存/読み出し
- **`DateOnly` / `TimeOnly` / `Guid` / `DateTimeOffset`**: 型ハンドラ
- **JOIN 結果のネスト/結合マッピング**: 親エンティティに子コレクションを詰めるパターン
- **命名規約のバリエーション**: PascalCase そのまま / camelCase / UpperSnake / カスタム関数

### H-9. インターフェース生成
- **`[NullcoGenerateInterface]` 属性** : partial class に対する `IXxxRepository` を自動生成。DI / モック作成を楽にする
- ユーザーが手で `IUserRepository` を定義した場合、partial class に `: IUserRepository` を生成側で付与

### H-10. 接続注入の選択肢拡充
- **`Func<DbConnection>` / `IDbConnectionFactory`** : メソッド呼び出しごとに接続を作って `await using` でクローズ。コネクションプール前提の場合は有効
- 複数接続 (`[NullcoConnection("read")]` / `[NullcoConnection("write")]`) の名前付き解決

### H-11. 観測性
- **`ActivitySource` (OpenTelemetry) を生成コードに埋め込み**: SQL / 経過時間 / 行数を tag に
- **`ILogger` 連携**: `[NullcoLogger]` プロパティで受け、`LoggerMessage` ベースの高速ロギング
- メトリクス (`System.Diagnostics.Metrics`) で QPS / latency

### H-12. パッケージ分割
- **`Nullco.Abstractions`** : 実行時ヘルパや拡張点インターフェースが増えたら分離
- **satellite NuGet (Dialect)** : H-5 と連動

### H-13. ターゲット拡大
- **.NET Standard 2.0 ターゲット**: 生成コード側を `netstandard2.0` でも動かす。`IAsyncEnumerable` / `await using` のフォールバックが必要
- **.NET Framework 4.8 サポート**: 需要があれば

### H-14. 生成コード品質オプション
- **`ConfigureAwait(false)` の MSBuild 切替** (`<NullcoConfigureAwait>false</NullcoConfigureAwait>`)
- **`InternalsVisibleTo` を活用した internal リポジトリ生成**
- **Source-generated `JsonSerializerContext` 風の事前 OrdinalIndex 計算** (現状は `GetOrdinal` をメソッド呼び出し時に解決)

### H-15. テスト拡充
- **Testcontainers での実 DB 統合テスト**: PostgreSQL / SQL Server / MySQL の Dialect 検証
- **ベンチマーク** (`BenchmarkDotNet`): Dapper / EF Core / 手書き ADO.NET との比較

### H-16. ドキュメント / ツーリング
- **DocFX による API ドキュメント生成**
- **`dotnet new` テンプレート** : `dotnet new nullco-repo` で雛形を生成
- **Roslyn Analyzer / CodeFix** : `[NullcoQuery]` 追加時に `partial` 修飾子を自動付与する CodeFix など

---

## Critical Files

- [src/Nullco/NullcoSourceGenerator.cs](../../src/Nullco/NullcoSourceGenerator.cs) — パイプライン配線 (ステップ 1, 3)
- [src/Nullco/Nullco.csproj](../../src/Nullco/Nullco.csproj) — `build/Nullco.props` を pack に追加 (ステップ 10)
- src/Nullco/Attributes/AttributeSource.cs (新規) — 属性の post-init 配布 (ステップ 1)
- src/Nullco/Models/EquatableArray.cs (新規) — キャッシュ維持の要 (ステップ 2)
- src/Nullco/Parsing/QueryMethodParser.cs (新規) — シンボル → モデル変換の中核 (ステップ 3, 7, 8)
- src/Nullco/Emit/RepositoryEmitter.cs (新規) — class 単位の partial 生成 (ステップ 5–8)
- src/Nullco/Diagnostics/Diagnostics.cs (新規) — Diagnostic 集約 (ステップ 9)
- src/Nullco/build/Nullco.props (新規) — `<CompilerVisibleProperty>` 宣言 (ステップ 10)
- sandbox/NullcoGeneratorSandbox/UserRepository.cs (新規) — 動作確認 (ステップ 6)
- tests/Nullco.Tests/ (新規プロジェクト) — Verify.SourceGenerators ベースのテスト
