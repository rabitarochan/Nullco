# リリース手順

`v` で始まるタグを push すると、GitHub Actions ([release.yml](../.github/workflows/release.yml)) が単体テスト、DB の統合テスト、ビルド、NuGet への公開、GitHub Release の作成まで行う。

パッケージのバージョンは、タグ名から `v` を除いた値になる。バージョンを書き換えるコミットは要らない。

先に、リリースノート `docs/release-notes/v<version>.md` と `CHANGELOG.md` を `main` に入れておく。書き方は [release-notes スキル](../.claude/skills/release-notes/SKILL.md)にまとめてある。リリースノートはそのまま GitHub Release の本文になる。

```bash
git switch main && git pull
git tag v0.2.0-preview.1
git push origin v0.2.0-preview.1
```

GitHub の Releases 画面で新しいタグを作って公開しても同じように動く。

- タグは `vMAJOR.MINOR.PATCH` か `vMAJOR.MINOR.PATCH-PRERELEASE` の形にする。`v0.2.0.1` や `v01.2.0` のように形が違うものは、ビルドの前にエラーで止まる。
- タグと同じ名前のリリースノートが無いときも、ビルドの前にエラーで止まる。
- `-` を含むバージョンはプレリリースになる。
- テスト ([tests.yml](../.github/workflows/tests.yml)) が 1 件でも失敗したら公開されない。統合テストは SQLite、PostgreSQL、MySQL、SQL Server、Oracle の実物で動かし、スキップされたテストがあっても失敗にする。同じテストは PR と `main` への push でも動く。
- NuGet に公開したバージョンは上書きも削除もできない (一覧から隠すことだけできる)。直すときは次のバージョンのタグを打つ。

## 公開せずに試す

Actions の Release で「Run workflow」を選び、ブランチを指定する。テスト、パッケージの作成、nuget.org へのサインインまで行い、公開はしない。できたパッケージは実行結果の Artifacts から取得できる。

## 必要な設定

nuget.org の [Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing) を使う。API キーは保存しないので、期限切れで公開が止まることはない。

nuget.org の Trusted Publishing の画面で、次の内容のポリシーを登録しておく。

| 項目 | 値 |
|---|---|
| Repository Owner | `rabitarochan` |
| Repository | `Nullco` |
| Workflow File | `release.yml` |
| Environment | 空欄 |

`release.yml` のファイル名を変えるときは、ポリシーも直す。
