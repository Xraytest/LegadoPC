using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LegadoPC.App.Services;

namespace LegadoPC.Core.Tests;

/// <summary>
/// 沙箱 UI 宿主：在测试进程内的 STA 线程与离屏 WPF 可视化树上渲染/驱动界面，
/// 不创建可见窗口、不调用用户桌面、不模拟鼠标键盘输入。
/// </summary>
public static class HeadlessUi
{
    private static Dispatcher? _dispatcher;

    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "LegadoPC.App"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new Exception("找不到仓库根目录");
    }
    private static readonly object InitLock = new();

    public static Dispatcher Dispatcher
    {
        get
        {
            EnsureStarted();
            return _dispatcher!;
        }
    }

    private static void EnsureStarted()
    {
        if (_dispatcher != null) return;
        lock (InitLock)
        {
            if (_dispatcher != null) return;
            using var ready = new ManualResetEventSlim(false);
            Exception? error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var app = new LegadoPC.App.App();
                    app.InitializeComponent();
                    app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    _dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(_dispatcher));
                    ready.Set();
                    System.Windows.Threading.Dispatcher.Run();
                }
                catch (Exception ex)
                {
                    error = ex;
                    ready.Set();
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            ready.Wait();
            if (error != null) throw new Exception("无法初始化离屏 WPF 宿主：" + error);
        }
    }

    public static void Invoke(Action action)
    {
        if (Thread.CurrentThread == Dispatcher.Thread) { action(); return; }
        Dispatcher.Invoke(action);
    }

    public static T Invoke<T>(Func<T> func)
    {
        if (Thread.CurrentThread == Dispatcher.Thread) return func();
        return Dispatcher.Invoke(func);
    }

    /// <summary>在当前测试的 STA 线程上初始化应用服务与主题（供每个测试用例调用）。</summary>
    public static void StartEnv(string dataDir, string theme = "light")
    {
        Invoke(() =>
        {
            AppServices.Initialize(dataDir);
            ThemeManager.Apply(theme);
        });
    }

    public static void StopEnv()
    {
        Invoke(() =>
        {
            try { AppServices.Shutdown(); } catch { }
        });
    }

    /// <summary>处理 Dispatcher 队列指定时间，用于等待 async 回调（需在 STA 线程调用）。</summary>
    public static void Pump(int ms = 200)
    {
        if (Thread.CurrentThread != Dispatcher.Thread)
        {
            Invoke(() => Pump(ms));
            return;
        }
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(Math.Max(1, ms)) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    public static bool WaitUntil(Func<bool> condition, int timeoutMs = 8000, int stepMs = 80)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (condition()) return true;
            Pump(stepMs);
        }
        return condition();
    }

    /// <summary>仅对离屏元素执行一次 measure/arrange/updateLayout（不截图），供分页与状态断言。</summary>
    public static void Layout(FrameworkElement element, int width = 1180, int height = 780)
    {
        if (Thread.CurrentThread != Dispatcher.Thread)
        {
            Invoke(() => Layout(element, width, height));
            return;
        }
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        Pump(160);
        element.UpdateLayout();
    }

    /// <summary>把离屏元素布局并渲染为 PNG（在 STA 线程调用）。不创建任何窗口或 HWND。</summary>
    public static void Render(FrameworkElement element, string filePath, int width = 1180, int height = 780, double scale = 1.25, Brush? background = null)
    {
        if (Thread.CurrentThread != Dispatcher.Thread)
        {
            Invoke(() => Render(element, filePath, width, height, scale, background));
            return;
        }
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        Pump(280);
        element.UpdateLayout();
        var dpi = 96 * scale;
        var pxW = (int)Math.Ceiling(width * scale);
        var pxH = (int)Math.Ceiling(height * scale);
        var layer = new RenderTargetBitmap(pxW, pxH, dpi, dpi, PixelFormats.Pbgra32);
        layer.Render(element);
        RenderTargetBitmap final = layer;
        if (background != null)
        {
            final = new RenderTargetBitmap(pxW, pxH, dpi, dpi, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(background, null, new Rect(0, 0, width, height));
                dc.DrawImage(layer, new Rect(0, 0, width, height));
            }
            final.Render(dv);
        }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(final));
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        using var fs = File.Create(filePath);
        encoder.Save(fs);
    }
}
