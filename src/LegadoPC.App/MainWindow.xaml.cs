using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using LegadoPC.App.Services;
using LegadoPC.App.Views;

namespace LegadoPC.App;

public partial class MainWindow : Window
{
    public static MainWindow? Instance { get; private set; }
    private readonly Dictionary<string, UserControl> _views = new();
    private string _current = "";
    private DispatcherTimer? _toastTimer;
    private readonly string[] _tabs = { "bookshelf", "explore", "search", "rss", "sources", "replace", "settings" };

    public MainWindow()
    {
        InitializeComponent();
        Instance = this;
        RestoreWindow();
        Loaded += OnLoaded;
        Closing += OnClosing;
        Activated += (_, _) => { if (_current.Length > 0 && _views.TryGetValue(_current, out var v) && v is INavigationAware nav) nav.OnActivated(); };
        AppServices.Sync.RemoteProgressApplied += OnSyncRemoteApplied;
        Closed += (_, _) => AppServices.Sync.RemoteProgressApplied -= OnSyncRemoteApplied;
    }

    private void OnSyncRemoteApplied(LegadoPC.Core.Sync.SyncProgressItem item, LegadoPC.Core.Models.Book book)
    {
        if (!Dispatcher.CheckAccess())
        {
            try { Dispatcher.BeginInvoke(new Action(() => OnSyncRemoteApplied(item, book))); } catch { }
            return;
        }
        if (_current == "bookshelf" && _views.TryGetValue("bookshelf", out var v) && v is BookshelfView bv) bv.Reload();
        var from = string.IsNullOrWhiteSpace(item.deviceName) ? "其他设备" : item.deviceName.Trim();
        Toast($"《{book.name}》阅读进度已同步（来自 {from}）");
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateThemeButton();
        var last = AppServices.Store.Settings.lastTab;
        if (!_tabs.Contains(last)) last = "bookshelf";
        // 找到对应导航按钮并选中（会触发 Checked → ShowView）
        var target = FindNavButton(last);
        if (target != null)
        {
            target.IsChecked = true;
            if (ContentHost.Content == null) ShowView(last);
        }
        else ShowView(last);
    }

    private RadioButton? FindNavButton(string tag)
    {
        return FindRadio(this, tag);
    }

    private static RadioButton? FindRadio(DependencyObject root, string tag)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is RadioButton rb && (rb.Tag as string) == tag) return rb;
            if (child is DependencyObject d)
            {
                var found = FindRadio(d, tag);
                if (found != null) return found;
            }
        }
        return null;
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (ContentHost == null) return;
        if (sender is RadioButton rb && rb.Tag is string key) ShowView(key);
    }

    public void NavigateTo(string key)
    {
        if (!_tabs.Contains(key)) key = "bookshelf";
        var rb = FindNavButton(key);
        if (rb != null)
        {
            if (rb.IsChecked == true) ShowView(key);
            else rb.IsChecked = true;
        }
        else ShowView(key);
    }

    private void ShowView(string key)
    {
        if (_current == key && ContentHost.Content is UserControl existing && _views.ContainsKey(key))
        {
            if (existing is INavigationAware nav0) nav0.OnNavigatedTo();
            return;
        }
        if (!_views.TryGetValue(key, out var view))
        {
            view = key switch
            {
                "bookshelf" => new BookshelfView(),
                "explore" => new ExploreView(),
                "search" => new SearchView(),
                "rss" => new RssView(),
                "sources" => new SourcesView(),
                "replace" => new ReplaceRulesView(),
                "settings" => new SettingsView(),
                _ => new BookshelfView()
            };
            _views[key] = view;
        }
        _current = key;
        ContentHost.Content = view;
        if (view is INavigationAware nav) nav.OnNavigatedTo();
        var settings = AppServices.Store.Settings;
        if (settings.lastTab != key)
        {
            settings.lastTab = key;
            AppServices.Store.SaveSettings();
        }
    }

    private void UpdateThemeButton()
    {
        var dark = ThemeManager.IsDark;
        ThemeToggleIcon.Text = dark ? "\uE706" : "\uE708";
        ThemeToggleText.Text = dark ? "浅色模式" : "深色模式";
    }

    private void ThemeToggle_Click(object sender, RoutedEventArgs e)
    {
        var settings = AppServices.Store.Settings;
        settings.theme = ThemeManager.IsDark ? "light" : "dark";
        AppServices.Store.SaveSettings();
        ThemeManager.Apply(settings.theme);
        UpdateThemeButton();
        Toast(settings.theme == "dark" ? "已切换到深色模式" : "已切换到浅色模式");
    }

    public void ShowToast(string message) => Toast(message);

    public void RefreshThemeIndicator() => UpdateThemeButton();

    /// <summary>沙箱 UI 测试入口：当前显示的视图与根元素（不依赖窗口显示）。</summary>
    internal UserControl? CurrentViewForTest => _current.Length > 0 && _views.TryGetValue(_current, out var v) ? v : null;
    internal FrameworkElement RootForTest => (FrameworkElement)Content;

    public void Toast(string message)
    {
        ToastText.Text = message;
        ToastBorder.Visibility = Visibility.Visible;
        ToastBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        _toastTimer?.Stop();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer!.Stop();
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(260));
            fade.Completed += (_, _) => ToastBorder.Visibility = Visibility.Collapsed;
            ToastBorder.BeginAnimation(OpacityProperty, fade);
        };
        _toastTimer.Start();
    }

    private void RestoreWindow()
    {
        var s = AppServices.Store.Settings;
        var wa = SystemParameters.WorkArea;
        var targetW = s.windowWidth >= MinWidth && s.windowWidth <= 6000 ? s.windowWidth : Width;
        var targetH = s.windowHeight >= MinHeight && s.windowHeight <= 4000 ? s.windowHeight : Height;
        Width = Math.Max(MinWidth, Math.Min(targetW, wa.Width - 16));
        Height = Math.Max(MinHeight, Math.Min(targetH, wa.Height - 16));
        WindowStartupLocation = WindowStartupLocation.Manual;
        var left = wa.Left + (wa.Width - Width) / 2;
        var top = wa.Top + (wa.Height - Height) / 2;
        if (!double.IsNaN(s.windowLeft) && !double.IsNaN(s.windowTop))
        {
            left = Math.Clamp(s.windowLeft, wa.Left - 40, wa.Left + wa.Width - 200);
            top = Math.Clamp(s.windowTop, wa.Top - 10, wa.Top + wa.Height - 150);
        }
        Left = left;
        Top = top;
        if (s.windowMaximized) WindowState = WindowState.Maximized;
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var s = AppServices.Store.Settings;
        s.windowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            s.windowWidth = Width;
            s.windowHeight = Height;
            s.windowLeft = Left;
            s.windowTop = Top;
        }
        AppServices.Store.SaveSettings();
        // 关闭所有附属窗口
        foreach (var w in Application.Current.Windows.Cast<Window>().Where(w => w != this && w.Owner == this).ToList())
        {
            try { w.Close(); } catch { }
        }
    }
}
