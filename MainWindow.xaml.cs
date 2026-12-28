using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace SimpleMdEditor;

public partial class MainWindow : Window
{
    private const string AppAssetsHost = "appassets.simplemdeditor";
    private const string LocalFilesHost = "localfiles.simplemdeditor";
    private const long LargeFileWarningBytes = 10 * 1024 * 1024; // 10 MB
    private const int LargeTextDebounceThreshold = 200_000; // 200K chars

    private string? _currentFilePath;
    private DateTime? _lastLoadedWriteTimeUtc;
    private Encoding _currentEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private string _encodingName = "UTF-8";
    private bool _isDirty;
    private bool _suppressTextChanged;
    private bool _isWebViewReady;
    private bool _isClosing;
    private bool _isOpeningFile;
    private bool _isDarkMode;
    private int _fontSize = 15;
    private string _lineEnding = "CRLF";
    private string? _mappedLocalFolder;
    private int _localFolderGeneration = 1;
    private readonly DispatcherTimer _previewTimer;
    private readonly DispatcherTimer _settingsSaveTimer;

    private static readonly string AppDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SimpleMdEditor");
    private static readonly string SettingsPath = Path.Combine(AppDataDir, "settings.json");
    private static readonly string EmptyMappingDir = Path.Combine(AppDataDir, "Empty");
    private static readonly string AppAssetsDir = Path.Combine(AppDataDir, "AppAssets");

    // ビルドインコマンド（XAML KeyBinding 用）
    public ICommand NewCommand { get; }
    public ICommand OpenCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand SaveAsCommand { get; }
    public ICommand FindCommand { get; }
    public ICommand TogglePreviewCommand { get; }
    public ICommand ZoomInCommand { get; }
    public ICommand ZoomOutCommand { get; }
    public ICommand ZoomResetCommand { get; }

    public MainWindow(string? initialFilePath = null)
    {
        NewCommand = new RelayCommand(NewDocument);
        OpenCommand = new RelayCommand(OpenDocument);
        SaveCommand = new RelayCommand(() => SaveDocument());
        SaveAsCommand = new RelayCommand(() => SaveDocumentAs());
        FindCommand = new RelayCommand(ShowFindBar);
        TogglePreviewCommand = new RelayCommand(() =>
        {
            MenuTogglePreview.IsChecked = !MenuTogglePreview.IsChecked;
            ApplyPreviewVisibility();
            SaveSettings();
        });
        ZoomInCommand = new RelayCommand(() => ChangeFontSize(1));
        ZoomOutCommand = new RelayCommand(() => ChangeFontSize(-1));
        ZoomResetCommand = new RelayCommand(() => SetFontSize(15));

        DataContext = this;
        InitializeComponent();
        LoadSettings();
        SourceInitialized += (_, _) => ApplyTitleBarTheme();

        _previewTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _previewTimer.Tick += async (_, _) =>
        {
            try
            {
                _previewTimer.Stop();
                await SafeUpdatePreviewAsync();
            }
            catch
            {
                // ignore transient preview errors
            }
        };

        _settingsSaveTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(300)
        };
        _settingsSaveTimer.Tick += (_, _) =>
        {
            _settingsSaveTimer.Stop();
            SaveSettings();
        };

        Closed += (_, _) =>
        {
            try { PreviewWebView.Dispose(); } catch { /* ignore */ }
        };

        Loaded += async (_, _) =>
        {
            try
            {
                // 先に初期ファイルを読み込んでエディタ表示を高速化する
                if (!string.IsNullOrEmpty(initialFilePath) &&
                    File.Exists(initialFilePath) &&
                    ValidateFileBeforeOpen(initialFilePath))
                {
                    LoadFile(initialFilePath);
                }
                else
                {
                    UpdateTitle();
                    UpdateStatusBar();
                }
                EditorTextBox.Focus();

                await InitializeWebViewAsync();
            }
            catch (Exception ex)
            {
                if (!_isClosing)
                {
                    MessageBox.Show(
                        $"初期化中にエラーが発生しました。\n\n{ex.Message}",
                        "SimpleMdEditor",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            }
        };
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            if (_isClosing) return;

            var userDataFolder = Path.Combine(AppDataDir, "WebView2");
            Directory.CreateDirectory(userDataFolder);
            Directory.CreateDirectory(EmptyMappingDir);
            Directory.CreateDirectory(AppAssetsDir);

            var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
            if (_isClosing) return;

            await PreviewWebView.EnsureCoreWebView2Async(env);
            if (_isClosing || PreviewWebView.CoreWebView2 == null) return;

            PreviewWebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            PreviewWebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            PreviewWebView.CoreWebView2.Settings.AreDevToolsEnabled = false;
            PreviewWebView.CoreWebView2.Settings.AreHostObjectsAllowed = false;
            PreviewWebView.CoreWebView2.Settings.IsWebMessageEnabled = false;

            // 埋め込みアセットを個別ファイルとしてローカルアセット用仮想ホスト経由で配信する
            DeployAppAssets();
            PreviewWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                AppAssetsHost,
                AppAssetsDir,
                CoreWebView2HostResourceAccessKind.Allow);

            UpdateLocalFilesMapping();

            PreviewWebView.CoreWebView2.NavigationCompleted += async (_, _) =>
            {
                try
                {
                    if (_isClosing) return;
                    _isWebViewReady = true;
                    await SafeUpdateAssetVersionAsync();
                    await SafeApplyPreviewThemeAndFontAsync();
                    await SafeUpdatePreviewAsync();
                }
                catch
                {
                    // ignore transient navigation errors
                }
            };

            // 外部リンククリック時は許可スキームのみ既定のアプリで開く
            PreviewWebView.CoreWebView2.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                OpenExternalUrl(args.Uri);
            };

            PreviewWebView.CoreWebView2.NavigationStarting += (_, args) =>
            {
                if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri))
                {
                    args.Cancel = true;
                    return;
                }

                // 初回プレビュー HTML のロードのみ許可
                if (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
                    uri.Host.Equals(AppAssetsHost, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                // WebView2 ペインへのファイルドロップ（file:/// 遷移）を捕捉してエディタで開く
                if (uri.IsFile && File.Exists(uri.LocalPath))
                {
                    args.Cancel = true;
                    var droppedPath = uri.LocalPath;
                    _ = Dispatcher.InvokeAsync(() => HandleDroppedFile(droppedPath));
                    return;
                }

                // 仮想ホスト（相対パスリンク）の場合は同一フォルダ内のファイルならエディタで開く
                if (uri.Host.Equals(LocalFilesHost, StringComparison.OrdinalIgnoreCase))
                {
                    args.Cancel = true;
                    var relativePath = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'))
                        .Replace('/', Path.DirectorySeparatorChar);
                    if (!string.IsNullOrEmpty(relativePath) && !string.IsNullOrEmpty(_currentFilePath))
                    {
                        var baseDir = Path.GetDirectoryName(_currentFilePath);
                        if (!string.IsNullOrEmpty(baseDir))
                        {
                            var fullBaseDir = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                            var candidate = Path.GetFullPath(Path.Combine(baseDir, relativePath));
                            if (candidate.StartsWith(fullBaseDir, StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
                            {
                                _ = Dispatcher.InvokeAsync(() => HandleDroppedFile(candidate));
                            }
                        }
                    }
                    return;
                }

                // その他のナビゲーションはすべてキャンセルし、安全なスキームのみ外部ブラウザで開く
                args.Cancel = true;
                OpenExternalUrl(args.Uri);
            };

            PreviewWebView.CoreWebView2.Navigate($"https://{AppAssetsHost}/index.html");
        }
        catch (Exception ex)
        {
            if (_isClosing) return;
            MessageBox.Show(
                $"プレビューの初期化に失敗しました（WebView2 Runtime が必要です）。\n\n{ex.Message}",
                "SimpleMdEditor",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void UpdateLocalFilesMapping()
    {
        if (_isClosing || PreviewWebView.CoreWebView2 == null) return;

        try
        {
            var folder = !string.IsNullOrEmpty(_currentFilePath)
                ? Path.GetDirectoryName(_currentFilePath)
                : null;

            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                Directory.CreateDirectory(EmptyMappingDir);
                folder = EmptyMappingDir;
            }

            if (!string.Equals(_mappedLocalFolder, folder, StringComparison.OrdinalIgnoreCase))
            {
                _mappedLocalFolder = folder;
                _localFolderGeneration++;
            }

            PreviewWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                LocalFilesHost,
                folder,
                CoreWebView2HostResourceAccessKind.Allow);
            _ = SafeUpdateAssetVersionAsync();
        }
        catch
        {
            // ignore mapping errors
        }
    }

    private static void OpenExternalUrl(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) return;

        var scheme = parsed.Scheme.ToLowerInvariant();
        if (scheme is not ("http" or "https" or "mailto"))
        {
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = parsed.AbsoluteUri,
                UseShellExecute = true
            });
        }
        catch
        {
            // ignore
        }
    }

    private static void DeployAppAssets()
    {
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        WriteFileAtomicallyIfChanged(
            Path.Combine(AppAssetsDir, "index.html"),
            ReadEmbeddedResource("SimpleMdEditor.Assets.preview.html"),
            utf8NoBom);
        WriteFileAtomicallyIfChanged(
            Path.Combine(AppAssetsDir, "markdown.css"),
            ReadEmbeddedResource("SimpleMdEditor.Assets.markdown.css"),
            utf8NoBom);
        WriteFileAtomicallyIfChanged(
            Path.Combine(AppAssetsDir, "marked.min.js"),
            ReadEmbeddedResource("SimpleMdEditor.Assets.marked.min.js"),
            utf8NoBom);
    }

    private static void WriteFileAtomicallyIfChanged(string path, string content, Encoding encoding)
    {
        try
        {
            if (File.Exists(path))
            {
                var existing = File.ReadAllText(path, encoding);
                if (string.Equals(existing, content, StringComparison.Ordinal))
                {
                    return;
                }
            }
        }
        catch
        {
            // 読み取り失敗時はアトミック書き込みへフォールバック
        }

        string? tempPath = null;
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
                tempPath = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
                File.WriteAllText(tempPath, content, encoding);

                if (File.Exists(path))
                {
                    File.Replace(tempPath, path, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tempPath, path);
                }
                tempPath = null;
            }
        }
        catch (IOException) when (File.Exists(path))
        {
            // 複数インスタンス同時起動時に別プロセスが先に配置完了した場合は継続
        }
        finally
        {
            if (tempPath != null && File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* ignore */ }
            }
        }
    }

    private static string ReadEmbeddedResource(string resourceName)
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Resource not found: {resourceName}");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private async Task SafeUpdateAssetVersionAsync()
    {
        if (_isClosing || !_isWebViewReady || PreviewWebView.CoreWebView2 == null) return;
        try
        {
            await PreviewWebView.CoreWebView2.ExecuteScriptAsync($"setAssetVersion({_localFolderGeneration});");
        }
        catch
        {
            // ignore transient script errors
        }
    }

    private async Task SafeUpdatePreviewAsync()
    {
        if (_isClosing || !_isWebViewReady || !MenuTogglePreview.IsChecked || PreviewWebView.CoreWebView2 == null) return;
        try
        {
            var jsonText = JsonSerializer.Serialize(EditorTextBox.Text);
            await PreviewWebView.CoreWebView2.ExecuteScriptAsync($"updateMarkdown({jsonText});");
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or COMException)
        {
            // ウィンドウ終了中・WebView2 破棄中の例外は無視
        }
        catch
        {
            // ignore transient script errors
        }
    }

    private async Task SafeApplyPreviewThemeAndFontAsync()
    {
        if (_isClosing || !_isWebViewReady || PreviewWebView.CoreWebView2 == null) return;
        try
        {
            var darkFlag = _isDarkMode ? "true" : "false";
            await PreviewWebView.CoreWebView2.ExecuteScriptAsync($"setTheme({darkFlag}); setFontSize({_fontSize});");
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or COMException)
        {
            // ウィンドウ終了中・WebView2 破棄中の例外は無視
        }
        catch
        {
            // ignore transient script errors
        }
    }

    #region File Operations

    private void ResetEditorText(string content)
    {
        _previewTimer.Stop();
        _suppressTextChanged = true;
        EditorTextBox.IsUndoEnabled = false;
        EditorTextBox.Text = content;
        EditorTextBox.IsUndoEnabled = true;
        _suppressTextChanged = false;
    }

    private void NewDocument()
    {
        if (_isOpeningFile) return;
        _isOpeningFile = true;
        try
        {
            if (!ConfirmDiscardChanges()) return;

            ResetEditorText(string.Empty);

            _currentFilePath = null;
            _lastLoadedWriteTimeUtc = null;
            _currentEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            _encodingName = "UTF-8";
            _isDirty = false;
            _lineEnding = "CRLF";

            UpdateLocalFilesMapping();
            UpdateTitle();
            UpdateStatusBar();
            _ = SafeUpdatePreviewAsync();
        }
        finally
        {
            _isOpeningFile = false;
        }
    }

    private void OpenDocument()
    {
        if (_isOpeningFile) return;
        _isOpeningFile = true;
        try
        {
            if (!ConfirmDiscardChanges()) return;

            var dialog = new OpenFileDialog
            {
                Filter = "Markdown ファイル (*.md;*.markdown;*.txt)|*.md;*.markdown;*.txt|すべてのファイル (*.*)|*.*",
                Title = "開く"
            };

            if (dialog.ShowDialog(this) == true)
            {
                if (ValidateFileBeforeOpen(dialog.FileName))
                {
                    LoadFile(dialog.FileName);
                }
            }
        }
        finally
        {
            _isOpeningFile = false;
        }
    }

    private bool ValidateFileBeforeOpen(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return false;

            if (info.Length > LargeFileWarningBytes)
            {
                var sizeMb = info.Length / (1024.0 * 1024.0);
                var result = MessageBox.Show(
                    $"このファイルはサイズが大きい（{sizeMb:F1} MB）ため、動作が重くなる可能性があります。\n開きますか？",
                    "SimpleMdEditor",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (result != MessageBoxResult.Yes) return false;
            }

            // 先頭 8KB を確認し、UTF-16 BOM 以外で NUL バイトを含む場合はバイナリとして警告
            var probeLen = (int)Math.Min(info.Length, 8192);
            if (probeLen > 0)
            {
                var probe = new byte[probeLen];
                using var fs = File.OpenRead(path);
                var read = fs.Read(probe, 0, probeLen);
                bool hasUtf16Bom = read >= 2 &&
                    ((probe[0] == 0xFF && probe[1] == 0xFE) || (probe[0] == 0xFE && probe[1] == 0xFF));

                if (!hasUtf16Bom)
                {
                    for (int i = 0; i < read; i++)
                    {
                        if (probe[i] == 0x00)
                        {
                            var result = MessageBox.Show(
                                "バイナリファイルの可能性があります。\nテキストとして開きますか？",
                                "SimpleMdEditor",
                                MessageBoxButton.YesNo,
                                MessageBoxImage.Warning);
                            return result == MessageBoxResult.Yes;
                        }
                    }
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"ファイルを確認できませんでした。\n\n{ex.Message}", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private static (Encoding Encoding, string Name, string Content, bool HadInvalidBytes) DecodeWithEncodingDetection(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            var enc = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
            return (enc, "UTF-8 (BOM)", enc.GetString(bytes, 3, bytes.Length - 3), false);
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            var enc = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
            return (enc, "UTF-16 LE", enc.GetString(bytes, 2, bytes.Length - 2), false);
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            var enc = new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
            return (enc, "UTF-16 BE", enc.GetString(bytes, 2, bytes.Length - 2), false);
        }

        // BOM なし UTF-8 として厳格検証し、成功時はデコード結果をそのまま再利用する
        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        try
        {
            var utf8Content = strictUtf8.GetString(bytes);
            return (new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), "UTF-8", utf8Content, false);
        }
        catch (DecoderFallbackException)
        {
            // UTF-8 でない場合は Shift_JIS (CP932) を厳格検証する
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var strictSjis = Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            try
            {
                var sjisContent = strictSjis.GetString(bytes);
                return (Encoding.GetEncoding(932), "Shift_JIS", sjisContent, false);
            }
            catch (DecoderFallbackException)
            {
                // Shift_JIS としても不正な場合は誤って Shift_JIS 化しないよう UTF-8（置換文字あり）で開く
                var fallbackUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
                return (fallbackUtf8, "UTF-8", fallbackUtf8.GetString(bytes), true);
            }
        }
    }

    private void LoadFile(string path)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            var bytes = File.ReadAllBytes(fullPath);
            var (encoding, encodingName, content, hadInvalidBytes) = DecodeWithEncodingDetection(bytes);

            if (hadInvalidBytes)
            {
                MessageBox.Show(
                    "文字コードを自動判別できない不正なバイト列が含まれていたため、UTF-8 として開きました。\nそのまま上書き保存すると文字が置き換わる可能性があります。",
                    "SimpleMdEditor - 文字コード警告",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }

            _lineEnding = content.Contains("\r\n") ? "CRLF" : ((content.Contains('\n') || content.Contains('\r')) ? "LF" : "CRLF");
            _currentEncoding = encoding;
            _encodingName = encodingName;
            _lastLoadedWriteTimeUtc = File.GetLastWriteTimeUtc(fullPath);

            ResetEditorText(content);

            _currentFilePath = fullPath;
            _isDirty = false;

            UpdateLocalFilesMapping();
            UpdateTitle();
            UpdateStatusBar();
            _ = SafeUpdatePreviewAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"ファイルを開けませんでした。\n\n{ex.Message}", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private bool SaveDocument()
    {
        if (string.IsNullOrEmpty(_currentFilePath))
        {
            return SaveDocumentAs();
        }

        return WriteToFile(_currentFilePath, checkExternalModification: true);
    }

    private bool SaveDocumentAs()
    {
        var dialog = new SaveFileDialog
        {
            Filter = "Markdown ファイル (*.md)|*.md|テキスト ファイル (*.txt)|*.txt|すべてのファイル (*.*)|*.*",
            DefaultExt = ".md",
            FileName = string.IsNullOrEmpty(_currentFilePath) ? "無題.md" : Path.GetFileName(_currentFilePath),
            Title = "名前を付けて保存"
        };

        if (dialog.ShowDialog(this) == true)
        {
            return WriteToFile(dialog.FileName, checkExternalModification: false);
        }

        return false;
    }

    private bool WriteToFile(string path, bool checkExternalModification)
    {
        string? tempPath = null;
        try
        {
            var fullPath = Path.GetFullPath(path);

            // 外部でファイルが変更・削除されていないか確認
            if (checkExternalModification && _lastLoadedWriteTimeUtc.HasValue)
            {
                if (!File.Exists(fullPath))
                {
                    var confirmCreate = MessageBox.Show(
                        "このファイルは外部のプログラムによって削除または移動されています。\n新しく作成して保存しますか？",
                        "SimpleMdEditor",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);
                    if (confirmCreate != MessageBoxResult.Yes)
                    {
                        return false;
                    }
                }
                else
                {
                    var currentWriteUtc = File.GetLastWriteTimeUtc(fullPath);
                    if (currentWriteUtc != _lastLoadedWriteTimeUtc.Value)
                    {
                        var confirm = MessageBox.Show(
                            "このファイルは外部のプログラムによって変更されています。\n上書き保存しますか？",
                            "SimpleMdEditor",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Warning);
                        if (confirm != MessageBoxResult.Yes)
                        {
                            return false;
                        }
                    }
                }
            }

            var text = EditorTextBox.Text;
            // 単独 \r も含めて改行コードをファイル元の形式に揃える
            text = text.Replace("\r\n", "\n").Replace("\r", "\n");
            if (_lineEnding != "LF")
            {
                text = text.Replace("\n", "\r\n");
            }

            // シンボリックリンクの場合はリンク自体ではなくリンク先ファイルを置換する
            var writeTargetPath = fullPath;
            if (File.Exists(fullPath))
            {
                var linkTarget = new FileInfo(fullPath).ResolveLinkTarget(returnFinalTarget: true);
                if (linkTarget != null)
                {
                    writeTargetPath = linkTarget.FullName;
                }
            }

            // 同一ディレクトリに一時ファイルを書き出してからアトミック置換する
            var dir = Path.GetDirectoryName(writeTargetPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
                tempPath = Path.Combine(dir, $".{Path.GetFileName(writeTargetPath)}.{Guid.NewGuid():N}.tmp");
                File.WriteAllText(tempPath, text, _currentEncoding);

                if (File.Exists(writeTargetPath))
                {
                    File.Replace(tempPath, writeTargetPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tempPath, writeTargetPath);
                }
                tempPath = null;
            }
            else
            {
                File.WriteAllText(writeTargetPath, text, _currentEncoding);
            }

            _currentFilePath = fullPath;
            _lastLoadedWriteTimeUtc = File.GetLastWriteTimeUtc(fullPath);
            _isDirty = false;
            UpdateLocalFilesMapping();
            UpdateTitle();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"ファイルを保存できませんでした。\n\n{ex.Message}", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally
        {
            if (tempPath != null && File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* ignore */ }
            }
        }
    }

    private bool ConfirmDiscardChanges()
    {
        if (!_isDirty) return true;

        var name = string.IsNullOrEmpty(_currentFilePath) ? "無題.md" : Path.GetFileName(_currentFilePath);
        var result = MessageBox.Show(
            $"{name} への変更内容を保存しますか？",
            "SimpleMdEditor",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);

        return result switch
        {
            MessageBoxResult.Yes => SaveDocument(),
            MessageBoxResult.No => true,
            _ => false
        };
    }

    private void HandleDroppedFile(string path)
    {
        if (_isOpeningFile) return;
        _isOpeningFile = true;
        try
        {
            if (!File.Exists(path)) return;
            if (!ValidateFileBeforeOpen(path)) return;
            if (!ConfirmDiscardChanges()) return;
            LoadFile(path);
        }
        finally
        {
            _isOpeningFile = false;
        }
    }

    #endregion

    #region UI & Events

    private void UpdateTitle()
    {
        var name = string.IsNullOrEmpty(_currentFilePath) ? "無題.md" : Path.GetFileName(_currentFilePath);
        var dirtyMark = _isDirty ? "*" : "";
        Title = $"{name}{dirtyMark} - SimpleMdEditor";
    }

    private void UpdateStatusBar()
    {
        var text = EditorTextBox.Text;
        var textLength = text.Length;
        var caretIndex = Math.Clamp(EditorTextBox.CaretIndex, 0, textLength);

        // 折り返し ON 時も正確な論理行・列になるよう SIMD 最適化された Span で \n を数える
        var beforeCaret = text.AsSpan(0, caretIndex);
        var line = beforeCaret.Count('\n') + 1;
        var lastNewLine = beforeCaret.LastIndexOf('\n');
        var col = caretIndex - lastNewLine;

        StatusCursorText.Text = $"{line} 行, {col} 列";
        StatusCharsText.Text = $"{textLength} 文字";
        StatusLineEndingText.Text = _lineEnding;
        StatusEncodingText.Text = _encodingName;
    }

    private void EditorTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressTextChanged) return;

        if (!_isDirty)
        {
            _isDirty = true;
            UpdateTitle();
        }

        UpdateStatusBar();
        _previewTimer.Stop();
        _previewTimer.Interval = EditorTextBox.Text.Length > LargeTextDebounceThreshold
            ? TimeSpan.FromMilliseconds(500)
            : TimeSpan.FromMilliseconds(120);
        _previewTimer.Start();
    }

    private void EditorTextBox_SelectionChanged(object sender, RoutedEventArgs e)
    {
        UpdateStatusBar();
    }

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files.Length > 0 && File.Exists(files[0]))
            {
                HandleDroppedFile(files[0]);
            }
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!ConfirmDiscardChanges())
        {
            e.Cancel = true;
            return;
        }

        _isClosing = true;
        _previewTimer.Stop();
        _settingsSaveTimer.Stop();
        SaveSettings();
    }

    #endregion

    #region Menu Handlers

    private void MenuNew_Click(object sender, RoutedEventArgs e) => NewDocument();
    private void MenuOpen_Click(object sender, RoutedEventArgs e) => OpenDocument();
    private void MenuSave_Click(object sender, RoutedEventArgs e) => SaveDocument();
    private void MenuSaveAs_Click(object sender, RoutedEventArgs e) => SaveDocumentAs();
    private void MenuExit_Click(object sender, RoutedEventArgs e) => Close();

    private void MenuUndo_Click(object sender, RoutedEventArgs e) => EditorTextBox.Undo();
    private void MenuRedo_Click(object sender, RoutedEventArgs e) => EditorTextBox.Redo();
    private void MenuCut_Click(object sender, RoutedEventArgs e) => EditorTextBox.Cut();
    private void MenuCopy_Click(object sender, RoutedEventArgs e) => EditorTextBox.Copy();
    private void MenuPaste_Click(object sender, RoutedEventArgs e) => EditorTextBox.Paste();
    private void MenuFind_Click(object sender, RoutedEventArgs e) => ShowFindBar();
    private void MenuSelectAll_Click(object sender, RoutedEventArgs e) => EditorTextBox.SelectAll();

    private void MenuTogglePreview_Click(object sender, RoutedEventArgs e)
    {
        ApplyPreviewVisibility();
        SaveSettings();
    }

    private void ApplyPreviewVisibility()
    {
        if (MenuTogglePreview.IsChecked)
        {
            SplitterColumn.Width = new GridLength(4);
            PreviewColumn.Width = new GridLength(1, GridUnitType.Star);
            PreviewColumn.MinWidth = 180;
            PaneSplitter.Visibility = Visibility.Visible;
            PreviewWebView.Visibility = Visibility.Visible;
            _ = SafeUpdatePreviewAsync();
        }
        else
        {
            SplitterColumn.Width = new GridLength(0);
            PreviewColumn.MinWidth = 0;
            PreviewColumn.Width = new GridLength(0);
            PaneSplitter.Visibility = Visibility.Collapsed;
            PreviewWebView.Visibility = Visibility.Collapsed;
        }
    }

    private void MenuWordWrap_Click(object sender, RoutedEventArgs e)
    {
        EditorTextBox.TextWrapping = MenuWordWrap.IsChecked ? TextWrapping.Wrap : TextWrapping.NoWrap;
        SaveSettings();
    }

    private void MenuDarkMode_Click(object sender, RoutedEventArgs e)
    {
        _isDarkMode = MenuDarkMode.IsChecked;
        ApplyTheme();
        SaveSettings();
    }

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private void ApplyTheme()
    {
        if (_isDarkMode)
        {
            var bg = CreateFrozenBrush(0x1E, 0x1E, 0x1E);
            var fg = CreateFrozenBrush(0xE6, 0xED, 0xF3);
            var mutedFg = CreateFrozenBrush(0x9A, 0xA4, 0xB0);
            var barBg = CreateFrozenBrush(0x25, 0x25, 0x26);
            var border = CreateFrozenBrush(0x33, 0x33, 0x33);
            var hoverBg = CreateFrozenBrush(0x3A, 0x3A, 0x3C);
            var controlBg = CreateFrozenBrush(0x2D, 0x2D, 0x30);
            var controlBorder = CreateFrozenBrush(0x4A, 0x4A, 0x4D);

            RootPanel.Background = bg;
            EditorTextBox.Background = bg;
            EditorTextBox.Foreground = fg;
            EditorTextBox.CaretBrush = fg;
            MainMenu.Background = barBg;
            MainMenu.Foreground = fg;
            MainMenu.BorderBrush = border;
            BottomStatusBar.Background = barBg;
            BottomStatusBar.Foreground = fg;
            BottomStatusBar.BorderBrush = border;
            PaneSplitter.Background = border;
            FindBar.Background = barBg;
            FindBar.BorderBrush = border;
            PreviewWebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x1E, 0x1E, 0x1E);

            Resources["ScrollTrackBrush"] = bg;
            Resources["ScrollThumbBrush"] = CreateFrozenBrush(0x4A, 0x4A, 0x4A);
            Resources["ScrollThumbHoverBrush"] = CreateFrozenBrush(0x66, 0x66, 0x66);

            Resources["MenuPopupBgBrush"] = barBg;
            Resources["MenuPopupBorderBrush"] = controlBorder;
            Resources["MenuHoverBgBrush"] = hoverBg;
            Resources["MenuFgBrush"] = fg;
            Resources["MenuMutedFgBrush"] = mutedFg;
            Resources["MenuSeparatorBrush"] = border;

            Resources["ControlBgBrush"] = controlBg;
            Resources["ControlFgBrush"] = fg;
            Resources["ControlBorderBrush"] = controlBorder;
            Resources["ControlHoverBgBrush"] = hoverBg;
        }
        else
        {
            var bg = CreateFrozenBrush(0xFF, 0xFF, 0xFF);
            var fg = CreateFrozenBrush(0x1E, 0x1E, 0x1E);
            var mutedFg = CreateFrozenBrush(0x66, 0x66, 0x66);
            var barBg = CreateFrozenBrush(0xF3, 0xF3, 0xF3);
            var border = CreateFrozenBrush(0xE5, 0xE5, 0xE5);
            var hoverBg = CreateFrozenBrush(0xE6, 0xE6, 0xE6);
            var controlBorder = CreateFrozenBrush(0xCC, 0xCC, 0xCC);

            RootPanel.Background = bg;
            EditorTextBox.Background = bg;
            EditorTextBox.Foreground = fg;
            EditorTextBox.CaretBrush = fg;
            MainMenu.Background = CreateFrozenBrush(0xF9, 0xF9, 0xF9);
            MainMenu.Foreground = fg;
            MainMenu.BorderBrush = border;
            BottomStatusBar.Background = barBg;
            BottomStatusBar.Foreground = fg;
            BottomStatusBar.BorderBrush = border;
            PaneSplitter.Background = border;
            FindBar.Background = barBg;
            FindBar.BorderBrush = border;
            PreviewWebView.DefaultBackgroundColor = System.Drawing.Color.White;

            Resources["ScrollTrackBrush"] = barBg;
            Resources["ScrollThumbBrush"] = CreateFrozenBrush(0xC2, 0xC2, 0xC2);
            Resources["ScrollThumbHoverBrush"] = CreateFrozenBrush(0x9E, 0x9E, 0x9E);

            Resources["MenuPopupBgBrush"] = bg;
            Resources["MenuPopupBorderBrush"] = CreateFrozenBrush(0xD6, 0xD6, 0xD6);
            Resources["MenuHoverBgBrush"] = hoverBg;
            Resources["MenuFgBrush"] = fg;
            Resources["MenuMutedFgBrush"] = mutedFg;
            Resources["MenuSeparatorBrush"] = CreateFrozenBrush(0xE0, 0xE0, 0xE0);

            Resources["ControlBgBrush"] = bg;
            Resources["ControlFgBrush"] = fg;
            Resources["ControlBorderBrush"] = controlBorder;
            Resources["ControlHoverBgBrush"] = hoverBg;
        }

        ApplyTitleBarTheme();
        _ = SafeApplyPreviewThemeAndFontAsync();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private void ApplyTitleBarTheme()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        int useImmersiveDarkMode = _isDarkMode ? 1 : 0;
        const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;

        if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useImmersiveDarkMode, sizeof(int)) != 0)
        {
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref useImmersiveDarkMode, sizeof(int));
        }
    }

    private void MenuZoomIn_Click(object sender, RoutedEventArgs e) => ChangeFontSize(1);
    private void MenuZoomOut_Click(object sender, RoutedEventArgs e) => ChangeFontSize(-1);
    private void MenuZoomReset_Click(object sender, RoutedEventArgs e) => SetFontSize(15);

    private void ChangeFontSize(int delta)
    {
        SetFontSize(Math.Clamp(_fontSize + delta, 10, 32));
    }

    private void SetFontSize(int size)
    {
        _fontSize = size;
        EditorTextBox.FontSize = _fontSize;
        _ = SafeApplyPreviewThemeAndFontAsync();
        ScheduleSaveSettings();
    }

    private void ScheduleSaveSettings()
    {
        _settingsSaveTimer.Stop();
        _settingsSaveTimer.Start();
    }

    private void MenuStatusBar_Click(object sender, RoutedEventArgs e)
    {
        BottomStatusBar.Visibility = MenuStatusBar.IsChecked ? Visibility.Visible : Visibility.Collapsed;
        SaveSettings();
    }

    private void LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                ApplyTheme();
                return;
            }

            var json = File.ReadAllText(SettingsPath, Encoding.UTF8);
            var settings = JsonSerializer.Deserialize<AppSettings>(json);
            if (settings == null)
            {
                ApplyTheme();
                return;
            }

            _isDarkMode = settings.IsDarkMode;
            _fontSize = Math.Clamp(settings.FontSize, 10, 32);

            MenuDarkMode.IsChecked = _isDarkMode;
            MenuWordWrap.IsChecked = settings.WordWrap;
            MenuTogglePreview.IsChecked = settings.ShowPreview;
            MenuStatusBar.IsChecked = settings.ShowStatusBar;

            EditorTextBox.FontSize = _fontSize;
            EditorTextBox.TextWrapping = settings.WordWrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
            BottomStatusBar.Visibility = settings.ShowStatusBar ? Visibility.Visible : Visibility.Collapsed;

            ApplyPreviewVisibility();
            ApplyTheme();
        }
        catch
        {
            ApplyTheme();
        }
    }

    private void SaveSettings()
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var settings = new AppSettings
            {
                IsDarkMode = _isDarkMode,
                FontSize = _fontSize,
                WordWrap = MenuWordWrap.IsChecked,
                ShowPreview = MenuTogglePreview.IsChecked,
                ShowStatusBar = MenuStatusBar.IsChecked
            };

            var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            WriteFileAtomicallyIfChanged(SettingsPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch
        {
            // ignore settings write errors
        }
    }

    private sealed class AppSettings
    {
        public bool IsDarkMode { get; set; }
        public int FontSize { get; set; } = 15;
        public bool WordWrap { get; set; } = true;
        public bool ShowPreview { get; set; } = true;
        public bool ShowStatusBar { get; set; } = true;
    }

    #endregion

    #region Find Bar

    private void ShowFindBar()
    {
        FindBar.Visibility = Visibility.Visible;
        if (!string.IsNullOrEmpty(EditorTextBox.SelectedText) && !EditorTextBox.SelectedText.Contains('\n'))
        {
            FindTextBox.Text = EditorTextBox.SelectedText;
        }
        FindTextBox.Focus();
        FindTextBox.SelectAll();
    }

    private void FindClose_Click(object sender, RoutedEventArgs e)
    {
        FindBar.Visibility = Visibility.Collapsed;
        EditorTextBox.Focus();
    }

    private void FindTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                FindPrev_Click(sender, e);
            else
                FindNext_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            FindClose_Click(sender, e);
            e.Handled = true;
        }
    }

    private void SelectSearchMatch(int index, int length)
    {
        EditorTextBox.Select(index, length);
        var line = EditorTextBox.GetLineIndexFromCharacterIndex(index);
        if (line >= 0)
        {
            EditorTextBox.ScrollToLine(line);
        }
        // Enter 連打で次々検索できるようフォーカスは検索ボックスに残す
        FindTextBox.Focus();
    }

    private void FindNext_Click(object sender, RoutedEventArgs e)
    {
        var query = FindTextBox.Text;
        if (string.IsNullOrEmpty(query)) return;

        var text = EditorTextBox.Text;
        var startIndex = EditorTextBox.SelectionStart + EditorTextBox.SelectionLength;
        var found = text.IndexOf(query, startIndex, StringComparison.OrdinalIgnoreCase);
        if (found < 0 && startIndex > 0)
        {
            found = text.IndexOf(query, 0, StringComparison.OrdinalIgnoreCase);
        }

        if (found >= 0)
        {
            SelectSearchMatch(found, query.Length);
        }
    }

    private void FindPrev_Click(object sender, RoutedEventArgs e)
    {
        var query = FindTextBox.Text;
        if (string.IsNullOrEmpty(query)) return;

        var text = EditorTextBox.Text;
        if (text.Length == 0) return;

        var startIndex = EditorTextBox.SelectionStart > 0 ? EditorTextBox.SelectionStart - 1 : text.Length - 1;
        var found = text.LastIndexOf(query, startIndex, StringComparison.OrdinalIgnoreCase);
        if (found < 0)
        {
            found = text.LastIndexOf(query, text.Length - 1, StringComparison.OrdinalIgnoreCase);
        }

        if (found >= 0)
        {
            SelectSearchMatch(found, query.Length);
        }
    }

    #endregion
}

public sealed class RelayCommand : ICommand
{
    private readonly Action _execute;

    public RelayCommand(Action execute) => _execute = execute;

    public event EventHandler? CanExecuteChanged
    {
        add { }
        remove { }
    }

    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => _execute();
}
