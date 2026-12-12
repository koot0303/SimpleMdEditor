using System.IO;
using System.Text;
using System.Windows;

namespace SimpleMdEditor;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        base.OnStartup(e);

        string? initialFile = null;
        if (e.Args.Length > 0 && !string.IsNullOrWhiteSpace(e.Args[0]))
        {
            var candidate = e.Args[0];
            if (File.Exists(candidate))
            {
                initialFile = Path.GetFullPath(candidate);
            }
        }

        var mainWindow = new MainWindow(initialFile);
        mainWindow.Show();
    }
}
