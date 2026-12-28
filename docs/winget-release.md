# winget 登録・更新ガイド

`koot0303.SimpleMdEditor` を `microsoft/winget-pkgs` へ登録・更新するための手順です。
PAT を GitHub Actions に置かず、ローカルから Microsoft 公式の `wingetcreate` で更新する安全な構成にしています。

## 1. リリースの公開

`main` ブランチへマージ後、バージョンのタグ（例: `v1.0.2`）を作成して push すると、GitHub Actions（`.github/workflows/release.yml`）が自動で以下を実行します。

1. 単一 EXE（`SimpleMdEditor.exe`）のビルド
2. Inno Setup インストーラ（`SimpleMdEditor-Setup-v1.0.2.exe`）のビルド
3. `SHA256SUMS.txt` の生成
4. GitHub Release の作成および上記ファイルの添付

```powershell
git tag v1.0.2
git push origin v1.0.2
```

## 2. 初回登録・2回目以降の更新（スクリプト利用）

GitHub Release が公開された後、リポジトリ内の [`scripts/submit-winget.bat`](../scripts/submit-winget.bat) をダブルクリック（またはコマンドラインから実行）するだけで、`microsoft/winget-pkgs` への PR 提出を行えます。

- **モード 1（初回登録）**: GitHub Release の `SHA256SUMS.txt` からハッシュを自動取得 → `winget/*.yaml` 更新 → `winget validate` 検証 → `wingetcreate submit winget`
- **モード 2（2回目以降の更新）**: `wingetcreate update koot0303.SimpleMdEditor --version <VER> --urls <URL> --submit`

> 初回のみブラウザで GitHub ログイン（OAuth 認証）が求められます。スクリプト内に PAT などの秘密情報は一切含まれません。

### 手動コマンドで行う場合

```powershell
# 初回のみ: wingetcreate の導入と検証・提出
winget install --id Microsoft.WingetCreate --exact
winget validate --manifest winget
wingetcreate submit winget

# 2回目以降の更新
wingetcreate update koot0303.SimpleMdEditor --version 1.0.3 --urls https://github.com/koot0303/SimpleMdEditor/releases/download/v1.0.3/SimpleMdEditor-Setup-v1.0.3.exe --submit
```
