using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace SimpleMdEditor;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        base.OnStartup(e);

        string? initialFile = null;
        if (e.Args.Length > 0 && !string.IsNullOrWhiteSpace(e.Args[0]))
        {
            try
            {
                var candidate = e.Args[0];
                if (File.Exists(candidate))
                {
                    initialFile = Path.GetFullPath(candidate);
                }
            }
            catch
            {
                // 無効なパス引数は無視して新規ドキュメントで起動する
            }
        }

        var mainWindow = new MainWindow(initialFile);
        mainWindow.Show();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            $"予期しないエラーが発生しました。\n\n{e.Exception.Message}",
            "SimpleMdEditor - エラー",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }
}
