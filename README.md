# <img src="docs/icon.png" width="32" align="absmiddle" alt="SimpleMdEditor" /> SimpleMdEditor（シンプルな Markdown エディタ）

Windows メモ帳風のシンプルな操作感と、WebView2 によるリアルタイムプレビューを備えたデスクトップ Markdown エディタです。

| ダークモード | ライトモード |
| :---: | :---: |
| ![ダークモード](docs/screenshot-dark.jpg) | ![ライトモード](docs/screenshot-light.jpg) |

- **機能・仕様**
  - **2 ペイン編集 ＋ リアルタイムプレビュー**: 左ペインにエディタ、右ペインに GitHub 風プレビュー（GFM・単一改行反映・相対パス画像表示・HTML サニタイズ対応、120ms デバウンス更新）。`Ctrl+Shift+P` でプレビュー表示を切替可能
  - **安全なファイル操作・文字コード／改行コード維持**: 新規・開く・保存・名前を付けて保存、エディタ／プレビュー両ペインへのドラッグ＆ドロップ、コマンドライン引数（ファイル関連付け起動）対応。UTF-8（BOM 有/無）・UTF-16・Shift_JIS および改行コード（`CRLF` / `LF`）を自動判別・保持し、一時ファイル経由のアトミック置換と外部変更検知で安全に保存
  - **ダークモード完全対応**: エディタ・メニューバー・ドロップダウンメニュー・検索バー・ステータスバー・カスタムスクロールバー・プレビュー CSS・Windows タイトルバー（DWM API）を一括切替
  - **編集・表示ユーティリティ**: インライン検索バー（`Ctrl+F`、フォーカス維持で `Enter` / `Shift+Enter` 連続検索）、文字サイズ変更（`Ctrl++` / `Ctrl+-` / `Ctrl+0`、US/JIS 両配列対応、10〜32px）、右端折り返し、ステータスバー（行・列・文字数・改行コード・エンコーディング表示）
  - **設定永続化・単一 EXE 配布**: テーマ・文字サイズ・表示設定を `%LocalAppData%\SimpleMdEditor\settings.json` に自動保存。HTML / CSS / `marked.min.js` を埋め込んだ単一実行ファイルとしてオフライン動作

---
## 導入方法

- **動作環境**: Windows 10 / 11（[Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) が必要。Windows 11 には標準搭載）
- **winget でインストールする**（登録後）
  ```powershell
  winget install koot0303.SimpleMdEditor
  ```
- **インストーラで導入する**
  1. [GitHub Releases](https://github.com/koot0303/SimpleMdEditor/releases) から `SimpleMdEditor-Setup-vX.Y.Z.exe` をダウンロードして実行
  2. スタートメニュー登録、「プログラムから開く」への `.md` / `.markdown` 登録、アンインストーラが自動で設定されます（既定のアプリへの関連付けやデスクトップアイコン作成はインストール時に選択可能）
- **インストール不要（単一 EXE）で利用する**
  1. [GitHub Releases](https://github.com/koot0303/SimpleMdEditor/releases) から `SimpleMdEditor.exe` をダウンロード（またはソースから `dotnet publish` で生成）し、任意のフォルダに配置
  2. `SimpleMdEditor.exe` をダブルクリックして起動（.NET ランタイム同梱の単一 EXE のためセットアップ不要）
- **`.md` ファイルに関連付ける（任意）**
  - インストーラ利用時は、インストール時のチェックボックスまたは `.md` ファイル右クリック →「プログラムから開く」から設定できます
  - 単一 EXE 利用時は、`.md` ファイルを右クリック →「プログラムから開く」→「別のアプリを選択」→ `SimpleMdEditor.exe` を選んで「常に使う」を設定すると、ダブルクリックで直接開けます

---
## システム構成

### 技術スタック

| レイヤー | 採用技術 | 役割 |
| --- | --- | --- |
| ランタイム / 言語 | .NET 8 (`net8.0-windows`) / C# | Windows デスクトップアプリ実行、ファイル I/O、DWM API 連携 |
| UI フレームワーク | WPF | メモ帳風 UI、ショートカットキー、分割ペイン、カスタムスクロールバー |
| プレビュー表示 | Microsoft.Web.WebView2 (`1.0.2903.40`) | 仮想ホスト経由のローカル HTML・相対画像描画、外部リンク起動 |
| Markdown パーサ | marked (`v15.0.12`, 埋め込み) + DOM サニタイザ | GFM (`gfm: true`, `breaks: true`) 変換および危険タグ・属性の除去 |
| 設定永続化 | ローカル JSON (`%LocalAppData%\SimpleMdEditor\settings.json`) | ダークモード・フォントサイズ・表示設定の保存と復元 |

---
## 開発コマンド

```powershell
dotnet restore                                  # 依存パッケージの復元
dotnet build                                    # デバッグビルド
dotnet run                                      # アプリを起動
dotnet run -- .\README.md                       # Markdown ファイルを指定して起動
dotnet publish -p:PublishProfile=win-x64        # 単一 EXE を publish/ に出力
```

---
## ライセンス

[MIT License](LICENSE)（同梱ライブラリ `marked` v15.0.12 も MIT License）
