# Getting Started

このページでは、 SQLite を用いた最小構成で Nullco リポジトリを 1 つ作る手順を示します。 5 分程度で動作確認まで到達できます。

## 1. プロジェクト作成

`dotnet new` テンプレートを使うのが最も手早い経路です。

```bash
dotnet new install Nullco.Template
dotnet new nullco-repo -n MyApp
cd MyApp
dotnet run
```

テンプレートには SQLite + Nullco を組み込み済みの `Program.cs` / `UserRepository.cs` / `User.cs` が含まれています。

## 2. 手動セットアップ

テンプレートを使わない場合は、 通常のコンソールアプリに以下の参照を追加します。

```bash
dotnet new console -n MyApp
cd MyApp
dotnet add package Nullco
dotnet add package Nullco.Abstractions
dotnet add package Microsoft.Data.Sqlite
```

`MyApp.csproj` の `<PropertyGroup>` に dialect 指定を追加します。

```xml
<PropertyGroup>
    <NullcoDialect>Sqlite</NullcoDialect>
</PropertyGroup>
```

## 3. レコード型を定義する

```csharp
namespace MyApp;

public sealed record User(int Id, string Name);
```

## 4. リポジトリを `partial class` で定義する

```csharp
using System.Data.Common;
using Nullco;

namespace MyApp;

public partial class UserRepository
{
    private readonly DbConnection _connection;
    public UserRepository(DbConnection connection) => _connection = connection;

    [NullcoQuery("INSERT INTO users (id, name) VALUES (@id, @name)")]
    public partial int Insert(int id, string name);

    [NullcoQuery("SELECT id, name FROM users WHERE id = @id")]
    public partial User? FindById(int id);
}
```

ビルドすると、 Source Generator が `partial` メソッドの本体を自動生成します。 ADO.NET の `DbCommand` を素直に組み立てる、 リフレクションなしのコードが emit されます。

## 5. 実行

```csharp
using Microsoft.Data.Sqlite;
using MyApp;

await using var connection = new SqliteConnection("Data Source=:memory:");
await connection.OpenAsync();

await using (var ddl = connection.CreateCommand())
{
    ddl.CommandText = "CREATE TABLE users (id INTEGER PRIMARY KEY, name TEXT NOT NULL);";
    await ddl.ExecuteNonQueryAsync();
}

var repo = new UserRepository(connection);
repo.Insert(1, "alice");
var user = repo.FindById(1);
Console.WriteLine($"Found: {user?.Name}");
```

`dotnet run` で `Found: alice` と表示されれば成功です。

## 次のステップ

- [API Reference](api/) で `[NullcoQuery]` / `[NullcoQueryFile]` / `[NullcoLogger]` などの属性一覧を確認
- `NullcoDialect` を `Postgres` / `SqlServer` / `MySql` / `Oracle` に切り替えて他 RDBMS で試す
- `NullcoEmitObservability=true` を設定して OpenTelemetry / Metrics を有効化
