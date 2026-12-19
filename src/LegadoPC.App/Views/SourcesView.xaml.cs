using System.IO;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LegadoPC.App.Services;
using LegadoPC.Core.Models;
using LegadoPC.Core.Storage;
using Microsoft.Win32;

namespace LegadoPC.App.Views;

public partial class SourcesView : UserControl, INavigationAware
{
    public sealed class SourceVm : INotifyPropertyChanged
    {
        public BookSource Source { get; }
        public SourceVm(BookSource source) { Source = source; }
        public string Name => string.IsNullOrWhiteSpace(Source.bookSourceName) ? "未命名书源" : Source.bookSourceName;
        public string Url => Source.bookSourceUrl;
        public List<string> Groups => string.IsNullOrWhiteSpace(Source.bookSourceGroup)
            ? new List<string>()
            : Source.bookSourceGroup!.Split(new[] { ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        public string CommentLine
        {
            get
            {
                var parts = new List<string>();
                if (Groups.Count == 0) parts.Add("未分组");
                if (Source.bookSourceType != BookSourceType.Text) parts.Add(Source.bookSourceType switch { BookSourceType.Audio => "音频", BookSourceType.Image => "图片", BookSourceType.File => "文件", _ => "文本" });
                if (string.IsNullOrWhiteSpace(Source.searchUrl)) parts.Add("无搜索地址");
                if (string.IsNullOrWhiteSpace(Source.exploreUrl)) parts.Add("无发现地址");
                if (!string.IsNullOrWhiteSpace(Source.bookSourceComment))
                {
                    var c = Source.bookSourceComment!.Replace("\n", " ").Trim();
                    if (c.Length > 60) c = c[..60] + "…";
                    parts.Add(c);
                }
                return string.Join(" · ", parts);
            }
        }
        public bool Enabled => Source.enabled;
        public Visibility DisabledVisibility => Source.enabled ? Visibility.Collapsed : Visibility.Visible;
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Refresh()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }

    private readonly ObservableCollection<SourceVm> _shown = new();
    private bool _initializing = true;

    public SourcesView()
    {
        InitializeComponent();
        SourceItems.ItemsSource = _shown;
    }

    public void OnNavigatedTo() => Reload();

    public void Reload()
    {
        _initializing = true;
        var selectedGroup = (GroupFilterCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
        GroupFilterCombo.Items.Clear();
        GroupFilterCombo.Items.Add(new ComboBoxItem { Content = "全部分组", Tag = "all" });
        var groups = new SortedSet<string>(StringComparer.CurrentCulture);
        foreach (var s in AppServices.Store.Sources)
        {
            if (string.IsNullOrWhiteSpace(s.bookSourceGroup)) continue;
            foreach (var g in s.bookSourceGroup!.Split(new[] { ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) groups.Add(g);
        }
        foreach (var g in groups) GroupFilterCombo.Items.Add(new ComboBoxItem { Content = g, Tag = "g:" + g });
        GroupFilterCombo.Items.Add(new ComboBoxItem { Content = "未分组", Tag = "none" });
        var idx = 0;
        for (var i = 0; i < GroupFilterCombo.Items.Count; i++)
            if (GroupFilterCombo.Items[i] is ComboBoxItem it && (it.Tag as string) == selectedGroup) idx = i;
        GroupFilterCombo.SelectedIndex = idx;
        _initializing = false;
        ApplyFilters();
    }

    private void ApplyFilters()
    {
        var all = AppServices.Store.Sources.OrderBy(s => s.customOrder).ThenBy(s => s.bookSourceName, StringComparer.CurrentCulture).ToList();
        var keyword = FilterBox.Text?.Trim() ?? "";
        var group = (GroupFilterCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
        IEnumerable<BookSource> query = all;
        if (group == "none") query = query.Where(s => string.IsNullOrWhiteSpace(s.bookSourceGroup));
        else if (group.StartsWith("g:"))
        {
            var g = group[2..];
            query = query.Where(s => new SourceVm(s).Groups.Contains(g));
        }
        if (keyword.Length > 0)
        {
            query = query.Where(s =>
                (s.bookSourceName ?? "").Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                (s.bookSourceUrl ?? "").Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                (s.bookSourceGroup ?? "").Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                (s.bookSourceComment ?? "").Contains(keyword, StringComparison.OrdinalIgnoreCase));
        }
        _shown.Clear();
        foreach (var s in query) _shown.Add(new SourceVm(s));
        var enabled = all.Count(s => s.enabled);
        var explore = all.Count(s => s.enabled && s.enabledExplore && !string.IsNullOrWhiteSpace(s.exploreUrl));
        SubtitleText.Text = all.Count == 0
            ? "导入或新建书源后，即可搜索、发现网络书籍"
            : $"共 {all.Count} 个书源 · 已启用 {enabled} 个 · 可发现 {explore} 个 · {groupsCount(all)} 个分组";

        var hasAny = all.Count > 0;
        EmptyState.Visibility = hasAny ? Visibility.Collapsed : Visibility.Visible;
        FilterEmptyState.Visibility = hasAny && _shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = hasAny ? $"显示 {_shown.Count} / {all.Count}" : "";
    }

    private static int groupsCount(List<BookSource> all)
    {
        var set = new HashSet<string>();
        foreach (var s in all)
        {
            if (string.IsNullOrWhiteSpace(s.bookSourceGroup)) continue;
            foreach (var g in s.bookSourceGroup!.Split(new[] { ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) set.Add(g);
        }
        return set.Count;
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e) { if (IsLoaded) ApplyFilters(); }
    private void GroupFilter_Changed(object sender, SelectionChangedEventArgs e) { if (!_initializing && IsLoaded) ApplyFilters(); }

    private Window? OwnerWindow => Window.GetWindow(this);

    private void ToggleEnable_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is SourceVm vm)
        {
            vm.Source.enabled = !vm.Source.enabled;
            AppServices.Store.SaveSources();
            vm.Refresh();
            ApplyFilters();
            MainWindow.Instance?.Toast(vm.Source.enabled ? $"已启用：{vm.Name}" : $"已停用：{vm.Name}");
        }
    }

    private void Row_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is SourceVm vm)
        {
            if (e.ClickCount >= 2) OpenEditor(vm.Source, false);
        }
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is SourceVm vm) OpenEditor(vm.Source, false);
    }

    private void Test_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is SourceVm vm) OpenEditor(vm.Source, true);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not SourceVm vm) return;
        if (!UiUtil.Confirm(OwnerWindow, $"确定删除书源“{vm.Name}”吗？\n{vm.Url}\n已加入书架的该来源书籍不会被删除。", "删除书源")) return;
        AppServices.Store.RemoveSource(vm.Source.bookSourceUrl);
        Reload();
        MainWindow.Instance?.Toast($"已删除书源：{vm.Name}");
    }

    private void OpenEditor(BookSource? source, bool startTest)
    {
        var win = new SourceEditWindow(source, startTest) { Owner = OwnerWindow };
        win.ShowDialog();
        if (win.Saved) Reload();
    }

    private void New_Click(object sender, RoutedEventArgs e) => OpenEditor(null, false);

    private async void ImportFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "导入书源",
            Filter = "书源文件 (*.json;*.txt)|*.json;*.txt|所有文件 (*.*)|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog(OwnerWindow) != true) return;
        foreach (var file in dlg.FileNames)
        {
            try
            {
                var text = await File.ReadAllTextAsync(file);
                ImportText(text, System.IO.Path.GetFileName(file));
            }
            catch (Exception ex)
            {
                UiUtil.ShowInfo(OwnerWindow, $"读取文件失败：{ex.Message}");
            }
        }
    }

    private void ImportClipboard_Click(object sender, RoutedEventArgs e)
    {
        string text;
        try { text = Clipboard.GetText(); }
        catch (Exception ex) { UiUtil.ShowInfo(OwnerWindow, "读取剪贴板失败：" + ex.Message); return; }
        if (string.IsNullOrWhiteSpace(text))
        {
            UiUtil.ShowInfo(OwnerWindow, "剪贴板为空，请先复制书源 JSON 文本。");
            return;
        }
        ImportText(text, "剪贴板");
    }

    private async void ImportUrl_Click(object sender, RoutedEventArgs e)
    {
        var url = TextInputDialog.Prompt(OwnerWindow, "从网址导入书源", "输入包含书源 JSON 的网址（http/https）：", "", "https://example.com/sources.json");
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            UiUtil.ShowInfo(OwnerWindow, "请输入以 http:// 或 https:// 开头的网址。");
            return;
        }
        MainWindow.Instance?.Toast("正在下载书源…");
        try
        {
            var res = await AppServices.Http.FetchAsync(new LegadoPC.Core.Http.FetchRequest
            {
                url = url.Trim(),
                timeoutMs = 30000,
                headers = { ["Accept"] = "application/json, text/plain, */*" }
            });
            if (res.error != null)
            {
                UiUtil.ShowInfo(OwnerWindow, "下载失败：" + res.error);
                return;
            }
            if (res.statusCode >= 400)
            {
                UiUtil.ShowInfo(OwnerWindow, $"下载失败：HTTP {res.statusCode}");
                return;
            }
            if (string.IsNullOrWhiteSpace(res.body))
            {
                UiUtil.ShowInfo(OwnerWindow, "下载内容为空。");
                return;
            }
            ImportText(res.body, "网址");
        }
        catch (Exception ex)
        {
            UiUtil.ShowInfo(OwnerWindow, "下载失败：" + ex.Message);
        }
    }

    internal void ImportTextForTest(string text, string origin) => ImportText(text, origin);

    private void ImportText(string text, string origin)
    {
        var list = DataStore.ParseSourcesJson(text, out var errors);
        if (list.Count == 0)
        {
            UiUtil.ShowInfo(OwnerWindow, $"未能从{origin}解析出书源。" + (errors.Count > 0 ? "\n\n" + string.Join("\n", errors.Take(8)) : "\n请确认内容为 Legado 书源 JSON（单个对象或数组）。"), "导入书源");
            return;
        }
        var added = 0;
        var updated = 0;
        foreach (var s in list)
        {
            s.lastUpdateTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var existing = AppServices.Store.Sources.FirstOrDefault(x => x.bookSourceUrl == s.bookSourceUrl);
            if (existing != null)
            {
                AppServices.Store.Sources[AppServices.Store.Sources.IndexOf(existing)] = s;
                updated++;
            }
            else
            {
                AppServices.Store.Sources.Add(s);
                added++;
            }
        }
        AppServices.Store.SaveSources();
        Reload();
        var msg = $"从{origin}导入 {list.Count} 个书源：新增 {added} 个，更新 {updated} 个";
        if (errors.Count > 0) msg += $"，另有 {errors.Count} 条解析失败";
        MainWindow.Instance?.Toast(msg);
        if (errors.Count > 0)
            UiUtil.ShowInfo(OwnerWindow, msg + "：\n\n" + string.Join("\n", errors.Take(10)), "导入结果");
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "导出书源",
            Filter = "JSON 文件 (*.json)|*.json",
            FileName = "书源.json"
        };
        if (dlg.ShowDialog(OwnerWindow) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, DataStore.SourcesToJson(AppServices.Store.Sources), new System.Text.UTF8Encoding(false));
            MainWindow.Instance?.Toast($"已导出 {AppServices.Store.Sources.Count} 个书源");
        }
        catch (Exception ex)
        {
            UiUtil.ShowInfo(OwnerWindow, "导出失败：" + ex.Message);
        }
    }

    private void RuleHelp_Click(object sender, RoutedEventArgs e)
    {
        new RuleHelpWindow { Owner = OwnerWindow }.ShowDialog();
    }
}
