# Getting Started

このページでは、 SQLite を用いた最小構成で Nullco リポジトリを 1 つ作る手順を示します。 5 分程度で動作確認まで到達できます。

## 1. プロジェクト作成

コンソールアプリを作り、 パッケージを追加します。 Nullco は preview 版なので、 `--prerelease` が必要です。

```bash
dotnet new console -n MyApp
cd MyApp
dotnet add package Nullco --prerelease
dotnet add package Nullco.Abstractions --prerelease
dotnet add package Microsoft.Data.Sqlite --version 10.0.8
```

## 2. dialect を指定する

`MyApp.csproj` の `<PropertyGroup>` に追加します。

```xml
<PropertyGroup>
    <NullcoDialect>Sqlite</NullcoDialect>
</PropertyGroup>
```

## 3. レコード型を定義する

`User.cs` を作ります。

```csharp
namespace MyApp;

public sealed record User(int Id, string Name);
```

## 4. リポジトリを `partial class` で定義する

`UserRepository.cs` を作ります。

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

`Program.cs` を次の内容に置き換えます。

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

- [SQL の中の C# の式](expressions.md) で、 `@(…)` と `{{if}}` の書き方を確認
- [API Reference](api/) で `[NullcoQuery]` / `[NullcoQueryFile]` / `[NullcoLogger]` などの属性一覧を確認
- `NullcoDialect` を `Postgres` / `SqlServer` / `MySql` / `Oracle` に切り替えて他 RDBMS で試す
- `NullcoEmitObservability=true` を設定して OpenTelemetry / Metrics を有効化
