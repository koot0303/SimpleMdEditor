# winget 登録・更新ガイド

`koot0303.SimpleMdEditor` を `microsoft/winget-pkgs` へ登録・更新するための手順です。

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
3. `microsoft/winget-pkgs` をフォークし、`manifests/k/koot0303/SimpleMdEditor/1.0.2/` 配下に `winget/*.yaml` の 4 ファイルを配置して Pull Request を作成します（または `wingetcreate submit winget` を使用）。

## 3. 2回目以降の自動更新（任意）

初回 PR が `microsoft/winget-pkgs` にマージされた後、リポジトリの Settings → Secrets and variables → Actions で以下を設定すると、タグ push 時に `winget-pkgs` への更新 PR が自動で作成されます。

- **Secret** `WINGET_TOKEN`: `public_repo` スコープを持つ GitHub Personal Access Token（classic）
- **Variable** `ENABLE_WINGET_RELEASER`: `true`
