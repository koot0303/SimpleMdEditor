@echo off
chcp 65001 >nul
setlocal enabledelayedexpansion

cd /d "%~dp0.."

echo ==================================================
echo   SimpleMdEditor - winget-pkgs PR Submit Tool
echo ==================================================
echo.

REM Check wingetcreate
where wingetcreate >nul 2>&1
if errorlevel 1 (
    echo [WARN] Microsoft.WingetCreate がインストールされていません。
    set /p INSTALL_WC="winget で Microsoft.WingetCreate をインストールしますか? (Y/N): "
    if /i "!INSTALL_WC!"=="Y" (
        winget install --id Microsoft.WingetCreate --exact
        if errorlevel 1 (
            echo [ERROR] インストールに失敗しました。
            pause
            exit /b 1
        )
        echo.
        echo [INFO] インストールが完了しました。PATH 反映のため、このバッチを再度実行してください。
        pause
        exit /b 0
    ) else (
        echo 中止しました。
        pause
        exit /b 1
    )
)

echo 実行モードを選んでください:
echo   1: 初回登録 (winget\*.yaml に SHA256 を反映して wingetcreate submit)
echo   2: バージョン更新 (2回目以降: wingetcreate update --submit)
echo.
set /p MODE="モード (1 または 2): "

if not "!MODE!"=="1" if not "!MODE!"=="2" (
    echo [ERROR] 1 または 2 を入力してください。
    pause
    exit /b 1
)

echo.
set /p RAW_VER="リリースバージョンを入力してください (例: 1.0.2): "
if "!RAW_VER!"=="" (
    echo [ERROR] バージョンが入力されていません。
    pause
    exit /b 1
)

REM Strip leading "v" or "V" if entered
set "VER=!RAW_VER!"
if /i "!VER:~0,1!"=="v" set "VER=!VER:~1!"

set "PKG_ID=koot0303.SimpleMdEditor"
set "TAG=v!VER!"
set "INSTALLER_NAME=SimpleMdEditor-Setup-!TAG!.exe"
set "INSTALLER_URL=https://github.com/koot0303/SimpleMdEditor/releases/download/!TAG!/!INSTALLER_NAME!"
set "CHECKSUMS_URL=https://github.com/koot0303/SimpleMdEditor/releases/download/!TAG!/SHA256SUMS.txt"

echo.
echo 対象パッケージ : !PKG_ID!
echo バージョン     : !VER! (タグ: !TAG!)
echo インストーラURL: !INSTALLER_URL!
echo.

if "!MODE!"=="1" goto MODE_INITIAL
if "!MODE!"=="2" goto MODE_UPDATE

:MODE_INITIAL
echo [1/3] GitHub Release から SHA256SUMS.txt を取得して winget\*.yaml を更新します...
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$ErrorActionPreference = 'Stop';" ^
  "$ver = '!VER!'; $tag = '!TAG!'; $installerName = '!INSTALLER_NAME!'; $installerUrl = '!INSTALLER_URL!'; $checksumsUrl = '!CHECKSUMS_URL!';" ^
  "try { $sums = Invoke-RestMethod -Uri $checksumsUrl } catch { Write-Error ('SHA256SUMS.txt の取得に失敗しました。先に GitHub Release (' + $tag + ') が公開されているか確認してください。詳細: ' + $_.Exception.Message); exit 1 };" ^
  "$line = ($sums -split '\r?\n') | Where-Object { $_ -match [regex]::Escape($installerName) } | Select-Object -First 1;" ^
  "if (-not $line) { Write-Error ($installerName + ' のハッシュが SHA256SUMS.txt に見つかりません。'); exit 1 };" ^
  "$sha = ($line.Trim() -split '\s+')[0].ToUpperInvariant();" ^
  "if ($sha -notmatch '^[0-9A-F]{64}$') { Write-Error ('不正な SHA256 形式です: ' + $sha); exit 1 };" ^
  "Write-Host ('取得した SHA256: ' + $sha);" ^
  "$utf8NoBom = New-Object System.Text.UTF8Encoding($false);" ^
  "Get-ChildItem -Path 'winget' -Filter '*.yaml' | ForEach-Object {" ^
  "  $c = [System.IO.File]::ReadAllText($_.FullName, $utf8NoBom);" ^
  "  $c = [regex]::Replace($c, '(?m)^PackageVersion:\s*.*$', 'PackageVersion: ' + $ver);" ^
  "  $c = [regex]::Replace($c, '(?m)^(\s*InstallerUrl:\s*).*$', '${1}' + $installerUrl);" ^
  "  $c = [regex]::Replace($c, '(?m)^(\s*InstallerSha256:\s*).*$', '${1}' + $sha);" ^
  "  $c = [regex]::Replace($c, '(?m)^ReleaseNotesUrl:\s*.*$', 'ReleaseNotesUrl: https://github.com/koot0303/SimpleMdEditor/releases/tag/' + $tag);" ^
  "  [System.IO.File]::WriteAllText($_.FullName, $c, $utf8NoBom);" ^
  "};"
if errorlevel 1 (
    echo [ERROR] マニフェストの更新に失敗しました。
    pause
    exit /b 1
)

echo.
echo [2/3] winget validate でマニフェストを検証します...
winget validate --manifest winget
if errorlevel 1 (
    echo [ERROR] マニフェスト検証に失敗しました。winget\*.yaml を確認してください。
    pause
    exit /b 1
)

echo.
set /p CONFIRM="[3/3] microsoft/winget-pkgs へ初回 PR を提出しますか? (Y/N): "
if /i not "!CONFIRM!"=="Y" (
    echo PR 提出をキャンセルしました（winget\*.yaml の更新のみ完了しています）。
    pause
    exit /b 0
)

wingetcreate submit winget
if errorlevel 1 (
    echo [ERROR] wingetcreate submit に失敗しました。
    pause
    exit /b 1
)

echo.
echo [DONE] 初回 PR の提出が完了しました！
pause
exit /b 0

:MODE_UPDATE
echo 実行コマンド:
echo   wingetcreate update !PKG_ID! --version !VER! --urls !INSTALLER_URL! --submit
echo.
set /p CONFIRM="microsoft/winget-pkgs へ更新 PR を提出しますか? (Y/N): "
if /i not "!CONFIRM!"=="Y" (
    echo キャンセルしました。
    pause
    exit /b 0
)

wingetcreate update !PKG_ID! --version !VER! --urls !INSTALLER_URL! --submit
if errorlevel 1 (
    echo [ERROR] wingetcreate update に失敗しました。
    pause
    exit /b 1
)

echo.
echo [DONE] 更新 PR の提出が完了しました！
pause
exit /b 0
