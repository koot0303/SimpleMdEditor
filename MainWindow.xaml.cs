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
    private string? _currentFilePath;
    private bool _isDirty;
    private bool _suppressTextChanged;
    private bool _isWebViewReady;
    private bool _isDarkMode;
    private int _fontSize = 15;
    private string _lineEnding = "CRLF";
    private readonly DispatcherTimer _previewTimer;
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SimpleMdEditor",
        "settings.json");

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
            _previewTimer.Stop();
            await UpdatePreviewAsync();
        };

        Loaded += async (_, _) =>
        {
            await InitializeWebViewAsync();
            if (!string.IsNullOrEmpty(initialFilePath) && File.Exists(initialFilePath))
            {
                LoadFile(initialFilePath);
            }
            else
            {
                UpdateTitle();
                UpdateStatusBar();
                await UpdatePreviewAsync();
            }
            EditorTextBox.Focus();
        };
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            // プログラムから開く等で起動しても書き込み権限エラーにならないよう LocalAppData にキャッシュを置く
            var userDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SimpleMdEditor",
                "WebView2");
            Directory.CreateDirectory(userDataFolder);

            var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
            await PreviewWebView.EnsureCoreWebView2Async(env);

            PreviewWebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            PreviewWebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;

            PreviewWebView.CoreWebView2.NavigationCompleted += async (_, _) =>
            {
                _isWebViewReady = true;
                await ApplyPreviewThemeAndFontAsync();
                await UpdatePreviewAsync();
            };

            // 外部リンククリック時は既定のブラウザで開く
            PreviewWebView.CoreWebView2.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                OpenExternalUrl(args.Uri);
            };
            PreviewWebView.CoreWebView2.NavigationStarting += (_, args) =>
            {
                if (args.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    args.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    args.Cancel = true;
                    OpenExternalUrl(args.Uri);
                }
            };

            var html = BuildEmbeddedPreviewHtml();
            PreviewWebView.NavigateToString(html);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"プレビューの初期化に失敗しました（WebView2 Runtime が必要です）。\n\n{ex.Message}",
                "SimpleMdEditor",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private static void OpenExternalUrl(string uri)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = uri,
                UseShellExecute = true
            });
        }
        catch
        {
            // ignore
        }
    }

    private static string BuildEmbeddedPreviewHtml()
    {
        var html = ReadEmbeddedResource("SimpleMdEditor.Assets.preview.html");
        var css = ReadEmbeddedResource("SimpleMdEditor.Assets.markdown.css");
        var markedJs = ReadEmbeddedResource("SimpleMdEditor.Assets.marked.min.js");

        return html
            .Replace("/*__CSS__*/", css)
            .Replace("/*__MARKED_JS__*/", markedJs);
    }

    private static string ReadEmbeddedResource(string resourceName)
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Resource not found: {resourceName}");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private async Task UpdatePreviewAsync()
    {
        if (!_isWebViewReady || PreviewWebView.CoreWebView2 == null) return;
        var jsonText = JsonSerializer.Serialize(EditorTextBox.Text);
        await PreviewWebView.CoreWebView2.ExecuteScriptAsync($"updateMarkdown({jsonText});");
    }

    private async Task ApplyPreviewThemeAndFontAsync()
    {
        if (!_isWebViewReady || PreviewWebView.CoreWebView2 == null) return;
        var darkFlag = _isDarkMode ? "true" : "false";
        await PreviewWebView.CoreWebView2.ExecuteScriptAsync($"setTheme({darkFlag}); setFontSize({_fontSize});");
    }

    #region File Operations

    private void NewDocument()
    {
        if (!ConfirmDiscardChanges()) return;

        _suppressTextChanged = true;
        EditorTextBox.Text = string.Empty;
        _suppressTextChanged = false;

        _currentFilePath = null;
        _isDirty = false;
        _lineEnding = "CRLF";

        UpdateTitle();
        UpdateStatusBar();
        _ = UpdatePreviewAsync();
    }

    private void OpenDocument()
    {
        if (!ConfirmDiscardChanges()) return;

        var dialog = new OpenFileDialog
        {
            Filter = "Markdown ファイル (*.md;*.markdown;*.txt)|*.md;*.markdown;*.txt|すべてのファイル (*.*)|*.*",
            Title = "開く"
        };

        if (dialog.ShowDialog(this) == true)
        {
            LoadFile(dialog.FileName);
        }
    }

    private void LoadFile(string path)
    {
        try
        {
            var content = File.ReadAllText(path, Encoding.UTF8);
            _lineEnding = content.Contains("\r\n") ? "CRLF" : (content.Contains('\n') ? "LF" : "CRLF");

            _suppressTextChanged = true;
            EditorTextBox.Text = content;
            _suppressTextChanged = false;

            _currentFilePath = Path.GetFullPath(path);
            _isDirty = false;

            UpdateTitle();
            UpdateStatusBar();
            _ = UpdatePreviewAsync();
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

        return WriteToFile(_currentFilePath);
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
            return WriteToFile(dialog.FileName);
        }

        return false;
    }

    private bool WriteToFile(string path)
    {
        try
        {
            var text = EditorTextBox.Text;
            // 改行コードをファイル元の形式に揃える
            if (_lineEnding == "LF")
            {
                text = text.Replace("\r\n", "\n");
            }
            else
            {
                text = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
            }

            File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            _currentFilePath = Path.GetFullPath(path);
            _isDirty = false;
            UpdateTitle();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"ファイルを保存できませんでした。\n\n{ex.Message}", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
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
        var caretIndex = Math.Clamp(EditorTextBox.CaretIndex, 0, text.Length);

        var line = 1;
        var lastLineStart = 0;
        for (int i = 0; i < caretIndex; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                lastLineStart = i + 1;
            }
        }
        var col = caretIndex - lastLineStart + 1;

        StatusCursorText.Text = $"{line} 行, {col} 列";
        StatusCharsText.Text = $"{text.Length} 文字";
        StatusLineEndingText.Text = _lineEnding;
        StatusEncodingText.Text = "UTF-8";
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
                if (ConfirmDiscardChanges())
                {
                    LoadFile(files[0]);
                }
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

    private void ApplyTheme()
    {
        if (_isDarkMode)
        {
            var bg = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E));
            var fg = new SolidColorBrush(Color.FromRgb(0xE6, 0xED, 0xF3));
            var barBg = new SolidColorBrush(Color.FromRgb(0x25, 0x25, 0x26));
            var border = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33));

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
            Resources["ScrollThumbBrush"] = new SolidColorBrush(Color.FromRgb(0x4A, 0x4A, 0x4A));
            Resources["ScrollThumbHoverBrush"] = new SolidColorBrush(Color.FromRgb(0x66, 0x66, 0x66));
        }
        else
        {
            var bg = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            var fg = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E));
            var barBg = new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3));
            var border = new SolidColorBrush(Color.FromRgb(0xE5, 0xE5, 0xE5));

            RootPanel.Background = bg;
            EditorTextBox.Background = bg;
            EditorTextBox.Foreground = fg;
            EditorTextBox.CaretBrush = fg;
            MainMenu.Background = new SolidColorBrush(Color.FromRgb(0xF9, 0xF9, 0xF9));
            MainMenu.Foreground = fg;
            MainMenu.BorderBrush = border;
            BottomStatusBar.Background = barBg;
            BottomStatusBar.Foreground = fg;
            BottomStatusBar.BorderBrush = border;
            PaneSplitter.Background = border;
            FindBar.Background = barBg;
            FindBar.BorderBrush = border;
            PreviewWebView.DefaultBackgroundColor = System.Drawing.Color.White;

            Resources["ScrollTrackBrush"] = new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3));
            Resources["ScrollThumbBrush"] = new SolidColorBrush(Color.FromRgb(0xC2, 0xC2, 0xC2));
            Resources["ScrollThumbHoverBrush"] = new SolidColorBrush(Color.FromRgb(0x9E, 0x9E, 0x9E));
        }

        ApplyTitleBarTheme();
        _ = ApplyPreviewThemeAndFontAsync();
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
        _ = ApplyPreviewThemeAndFontAsync();
        SaveSettings();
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
            File.WriteAllText(SettingsPath, json, Encoding.UTF8);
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
            EditorTextBox.Focus();
            EditorTextBox.Select(found, query.Length);
        }
    }

    private void FindPrev_Click(object sender, RoutedEventArgs e)
    {
        var query = FindTextBox.Text;
        if (string.IsNullOrEmpty(query)) return;

        var text = EditorTextBox.Text;
        var startIndex = Math.Max(0, EditorTextBox.SelectionStart - 1);
        var found = text.LastIndexOf(query, startIndex, StringComparison.OrdinalIgnoreCase);
        if (found < 0)
        {
            found = text.LastIndexOf(query, text.Length, StringComparison.OrdinalIgnoreCase);
        }

        if (found >= 0)
        {
            EditorTextBox.Focus();
            EditorTextBox.Select(found, query.Length);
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
