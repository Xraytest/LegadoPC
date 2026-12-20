using System.Windows;
using System.Windows.Threading;
using LegadoPC.App.Services;
using Microsoft.Win32;

namespace LegadoPC.App;

public partial class App : Application
{
    public static string[] StartupArgs { get; private set; } = Array.Empty<string>();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        StartupArgs = e.Args;
        string? dataDir = null;
        for (var i = 0; i < e.Args.Length; i++)
        {
            if (e.Args[i] == "--data-dir" && i + 1 < e.Args.Length) dataDir = e.Args[i + 1];
        }
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            try
            {
                var ex = args.ExceptionObject as Exception;
                System.IO.File.AppendAllText(System.IO.Path.Combine(AppServices.Store?.Root ?? System.IO.Path.GetTempPath(), "crash.log"),
                    $"[{DateTime.Now:O}] {ex}\n\n");
            }
            catch { }
        };

        try
        {
            AppServices.Initialize(dataDir);
            ThemeManager.Apply(AppServices.Store.Settings.theme);
            try { AppServices.StartSync(); } catch { }
            try
            {
                SystemEvents.UserPreferenceChanged += (_, args) =>
                {
                    if (args.Category == UserPreferenceCategory.General && AppServices.Store.Settings.theme == "system")
                    {
                        Dispatcher.BeginInvoke(() => ThemeManager.Apply("system"));
                    }
                };
            }
            catch { }
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show("启动失败：\n" + ex, "开源阅读", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            System.IO.File.AppendAllText(System.IO.Path.Combine(AppServices.Store.Root, "crash.log"), $"[{DateTime.Now:O}] {e.Exception}\n\n");
        }
        catch { }
        // 不弹窗打断用户；记录日志并由界面提示
        e.Handled = true;
        try
        {
            if (MainWindow is MainWindow mw) mw.ShowToast("操作出现异常，已记录日志：" + e.Exception.Message);
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppServices.Shutdown();
        base.OnExit(e);
    }
}
