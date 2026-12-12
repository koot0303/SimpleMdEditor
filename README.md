# <img src="docs/icon.png" width="32" align="absmiddle" alt="SimpleMdEditor" /> SimpleMdEditor（シンプルな Markdown エディタ）

Windows メモ帳風のシンプルな操作感と、WebView2 によるリアルタイムプレビューを備えたデスクトップ Markdown エディタです。

| ダークモード | ライトモード |
| :---: | :---: |
| ![ダークモード](docs/screenshot-dark.jpg) | ![ライトモード](docs/screenshot-light.jpg) |

- **機能・仕様**
  - **2 ペイン編集 ＋ リアルタイムプレビュー**: 左ペインにエディタ、右ペインに GitHub 風プレビュー（GFM・単一改行反映対応、120ms デバウンス更新）。`Ctrl+Shift+P` でプレビュー表示を切替可能
  - **ファイル操作・改行コード維持**: 新規・開く・上書き保存・名前を付けて保存、ドラッグ＆ドロップ、コマンドライン引数（ファイル関連付け起動）対応。元の改行コード（`CRLF` / `LF`）を維持し、UTF-8（BOM なし）で保存
  - **ダークモード完全対応**: エディタ・メニュー・ステータスバー・カスタムスクロールバー・プレビュー CSS・Windows タイトルバー（DWM API）を一括切替
  - **編集・表示ユーティリティ**: インライン検索バー（`Ctrl+F`、前後循環検索）、文字サイズ変更（`Ctrl++` / `Ctrl+-` / `Ctrl+0`、10〜32px）、右端折り返し、ステータスバー（行・列・文字数・改行コード・エンコーディング表示）
  - **設定永続化・単一 EXE 配布**: テーマ・文字サイズ・表示設定を `%LocalAppData%\SimpleMdEditor\settings.json` に自動保存。HTML / CSS / `marked.min.js` を埋め込んだ単一実行ファイルとしてオフライン動作

---
## 導入方法

- **動作環境**: Windows 10 / 11（[Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) が必要。Windows 11 には標準搭載）
- **インストール不要で利用する**
  1. 本リポジトリ直下の `SimpleMdEditor.exe` をダウンロード（またはリポジトリをクローン）し、任意のフォルダに配置
  2. `SimpleMdEditor.exe` をダブルクリックして起動（.NET ランタイム同梱の単一 EXE のためセットアップ不要）
- **`.md` ファイルに関連付ける（任意）**
  - `.md` ファイルを右クリック →「プログラムから開く」→「別のアプリを選択」→ `SimpleMdEditor.exe` を選んで「常に使う」を設定すると、ダブルクリックで直接開けます

---
## システム構成

### 技術スタック

| レイヤー | 採用技術 | 役割 |
| --- | --- | --- |
| ランタイム / 言語 | .NET 8 (`net8.0-windows`) / C# | Windows デスクトップアプリ実行、ファイル I/O、DWM API 連携 |
| UI フレームワーク | WPF | メモ帳風 UI、ショートカットキー、分割ペイン、カスタムスクロールバー |
| プレビュー表示 | Microsoft.Web.WebView2 (`1.0.2903.40`) | ローカル HTML の描画、外部リンクの既定ブラウザ起動 |
| Markdown パーサ | marked (`v15.0.12`, 埋め込み) | GFM (`gfm: true`, `breaks: true`) に準拠した HTML 変換 |
| 設定永続化 | ローカル JSON (`%LocalAppData%\SimpleMdEditor\settings.json`) | ダークモード・フォントサイズ・表示設定の保存と復元 |
| 配布形式 | `PublishSingleFile` (自己展開・圧縮) | アセット・ネイティブライブラリを含めた単一 EXE 出力 |

---
## 開発コマンド

```powershell
dotnet restore                                                          # 依存パッケージの復元
dotnet build                                                            # デバッグビルド
dotnet run                                                              # アプリを起動
dotnet run -- .\test.md                                                 # Markdown ファイルを指定して起動
dotnet publish -c Release -r win-x64 --self-contained true -o .\publish # 単一 EXE を publish/ に出力
```
