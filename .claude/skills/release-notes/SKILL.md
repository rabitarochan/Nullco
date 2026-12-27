---
name: release-notes
description: Nullco の新しいバージョンを公開する準備をするとき、 リリースノートや CHANGELOG を書く、 直すときに使う。
---

# リリースノートの書き方

リリースごとに 2 つの文書を書く。 読む人が違うので、 同じ文章を使い回さない。

| 文書 | 読む人 | 内容 |
|---|---|---|
| `docs/release-notes/v<version>.md` | Nullco を使う人、 これから使う人 | 何ができるようになったか、 更新時に何をすればよいか。 GitHub Release の本文になる |
| `CHANGELOG.md` | 詳細を調べる人 | すべての変更を Keep a Changelog の形式で列挙する |

どちらも README と同じく英語で書く。

## 手順

1. 前のタグからの変更を調べる。 commit の題名だけで判断せず、 差分を読む。

   ```bash
   git log --oneline <前のタグ>..HEAD
   git diff <前のタグ> HEAD -- src README.md docs/site
   ```

2. 既存の利用者に影響する変更を探す。 次の点は必ず見る。
   - 公開 API の削除、 名前や引数の変更 (`src/Nullco.Abstractions`、 `src/Nullco/Attributes`)
   - 同じコードのまま、 結果や実行される SQL が変わるもの
   - 新しい診断 (`src/Nullco/AnalyzerReleases.Unshipped.md`)。 警告をエラー扱いにしている人はビルドが止まる
3. `CHANGELOG.md` の `[Unreleased]` の内容を `## [<version>] - <公開日>` に移し、 空の `[Unreleased]` を残す。 末尾にリンクを足す。
4. `AnalyzerReleases.Unshipped.md` に規則があれば、 `AnalyzerReleases.Shipped.md` の末尾に `## Release` を足して移す (番号はパッケージのバージョンとは別の通し番号)。
5. `docs/release-notes/v<version>.md` を下の構成で書く。
6. 載せたコードと更新手順を、 作ったパッケージで実際に動かす。

タグは、 利用者の了承を得てから打つ。 NuGet に公開したバージョンは差し替えられない。 公開の流れは `docs/releasing.md` にある。

## 構成

不要な節は省く。 修正だけのリリースなら、 冒頭と Fixes だけでよい。

1. **冒頭 (見出しなし)**: このリリースで何ができるようになったかを 2、 3 文で書く。 ここだけ読んで、 更新するかどうかを決められるようにする。 preview ならその旨も書く。
2. **Highlights**: 大きな変更を 2〜4 個。 それぞれ、 できることを先に書き、 短いコード例を付ける。
3. **Upgrading from <前のバージョン>**: 更新のコマンドと、 確認が必要な点。 影響を受ける人の条件、 前後の違い、 直し方を書く。 影響がなければ、 ないと書く。
4. **Fixes**: 利用者から見えた症状で書く。 誤った結果を返す不具合を直したときは先頭に置き、 更新を勧める。
5. **末尾**: CHANGELOG と issue へのリンク。

## 書き方

- 利用者ができることを主語にする。 内部の class 名、 設計の番号 (H-11 など)、 PR 番号は書かない。

  | 避ける | 書く |
  |---|---|
  | Moved tracing into `NullcoQueryScope` | The generated code is shorter and easier to review |
  | Fixed `BindByName` handling for ODP.NET | Oracle: values went to the wrong parameters when the argument order differed from the SQL |

- 細かな追加は Highlights に並べず、 CHANGELOG に任せる。
- 「高速になった」「大幅に改善」のような評価は、 測った数字があるときだけ書く。
- 未対応の点や注意点を隠さない。
- リンクは絶対 URL にし、 文書へのリンクには `main` ではなくそのバージョンのタグを使う。 GitHub Release の本文では相対リンクが切れる。
- 先頭に `# v0.2.0` のような見出しを書かない。 GitHub Release の題名と重なる。
- `docs/site` は日本語なので、 リンクするときは `(in Japanese)` と添える。

例: [v0.2.0-preview.1](../../../docs/release-notes/v0.2.0-preview.1.md)
