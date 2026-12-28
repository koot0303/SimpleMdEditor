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

## 2. 初回登録（microsoft/winget-pkgs への PR）

1. 公開された GitHub Release の `SHA256SUMS.txt` から `SimpleMdEditor-Setup-v1.0.2.exe` の SHA256 ハッシュを確認し、`winget/koot0303.SimpleMdEditor.installer.yaml` の `InstallerSha256`（2か所）を置き換えます。
2. マニフェストの構文を検証します。
   ```powershell
   winget validate --manifest winget
   ```
3. Microsoft 公式の `wingetcreate` を導入して PR を提出します（または `microsoft/winget-pkgs` をフォークして `manifests/k/koot0303/SimpleMdEditor/1.0.2/` 配下に `winget/*.yaml` の 4 ファイルを配置して PR を作成）。
   ```powershell
   winget install Microsoft.WingetCreate
   wingetcreate submit winget
   ```

## 3. 2回目以降のバージョン更新

新しいバージョンのタグを push して GitHub Release が公開された後、ローカルから以下のコマンドを実行するだけで `microsoft/winget-pkgs` への更新 PR が作成されます。

```powershell
wingetcreate update koot0303.SimpleMdEditor --version 1.0.3 --urls https://github.com/koot0303/SimpleMdEditor/releases/download/v1.0.3/SimpleMdEditor-Setup-v1.0.3.exe --submit
```
