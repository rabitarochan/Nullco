# Nullco DocFX site

DocFX で生成する Nullco のドキュメントサイト構成です。 設計書群 (`docs/design/`, `docs/adr/`) とは別ディレクトリで管理しています。

## ローカル プレビュー

DocFX CLI (v2.x 以降) をインストールしておきます。

```bash
dotnet tool install -g docfx
```

`docs/site/` ディレクトリで以下を実行すると、 API メタデータ生成 + サイトビルド + ローカル HTTP サーバ起動までを一度に行います。

```bash
cd docs/site
docfx docfx.json --serve
```

`http://localhost:8080` をブラウザで開いて確認します。

## 出力ディレクトリ

- `_site/` - ビルド済み HTML (gitignore 対象)
- `api/` - `metadata` ステップで生成される YAML (gitignore 対象)
- `obj/` - DocFX の中間ファイル (gitignore 対象)

これらは Nullco リポジトリには commit しません。 CI 経由でビルド & 公開する想定です。
