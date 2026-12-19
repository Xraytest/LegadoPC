using System.IO;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LegadoPC.App.Services;
using LegadoPC.Core.Models;
using LegadoPC.Core.Services;
using Microsoft.Win32;

namespace LegadoPC.App.Views;

public partial class BookshelfView : UserControl, INavigationAware
{
    private readonly ObservableCollection<BookCardVm> _display = new();
    private List<BookCardVm> _all = new();
    private string _group = "all";
    private bool _initializing = true;

    public BookshelfView()
    {
        InitializeComponent();
        GridItems.ItemsSource = _display;
        ListItems.ItemsSource = _display;
        _initializing = true;
        var s = AppServices.Store.Settings;
        SelectComboByTag(SortCombo, s.bookshelfSort);
        _initializing = false;
    }

    public void OnNavigatedTo() => Reload();
    public void OnActivated() => Reload();

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        for (var i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem it && (it.Tag as string) == tag)
            {
                combo.SelectedIndex = i;
                return;
            }
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    public void Reload()
    {
        var store = AppServices.Store;
        var books = store.Books.ToList();
        _all = books.Select(b => new BookCardVm(b)).ToList();
        foreach (var vm in _all) vm.LoadCoverAsync();
        ApplyGroupChips(books);
        ApplyViewMode();
        ApplyFilter();
        UpdateBanner(books);
        var local = books.Count(b => b.isLocal);
        var readSeconds = store.GetTotalReadingSeconds();
        SubtitleText.Text = books.Count == 0
            ? "还没有书籍，导入本地图书或添加书源开始阅读"
            : $"共 {books.Count} 本书 · 本地 {local} · 网络 {books.Count - local}" + (readSeconds > 0 ? $" · 累计阅读 {UiUtil.FormatDuration(readSeconds)}" : "");
    }

    private void ApplyGroupChips(List<Book> books)
    {
        var groups = new List<(string key, string label)> { ("all", "全部"), ("local", "本地"), ("online", "网络") };
        var tags = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var b in books)
        {
            if (string.IsNullOrWhiteSpace(b.customTag)) continue;
            foreach (var t in b.customTag.Split(new[] { ',', '，', ';', '；', '/', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                tags.Add(t);
        }
        foreach (var t in tags) groups.Add(("tag:" + t, t));
        if (!groups.Any(g => g.key == _group)) _group = "all";

        GroupChipsPanel.Children.Clear();
        var first = true;
        foreach (var (key, label) in groups)
        {
            var chip = new RadioButton
            {
                Content = label,
                GroupName = "ShelfGroup",
                Style = (Style)FindResource("Chip"),
                Tag = key,
                IsChecked = key == _group,
                IsTabStop = false
            };
            if (key == _group) first = false;
            chip.Checked += (s, _) =>
            {
                if (s is RadioButton rb && rb.Tag is string k)
                {
                    _group = k;
                    ApplyFilter();
                }
            };
            GroupChipsPanel.Children.Add(chip);
        }
        _ = first;
    }

    private void ApplyViewMode()
    {
        var mode = AppServices.Store.Settings.bookshelfViewMode;
        if (mode == "list")
        {
            GridItems.Visibility = Visibility.Collapsed;
            ListItems.Visibility = Visibility.Visible;
        }
        else
        {
            GridItems.Visibility = Visibility.Visible;
            ListItems.Visibility = Visibility.Collapsed;
        }
    }

    private void ApplyFilter()
    {
        var keyword = FilterBox.Text?.Trim() ?? "";
        IEnumerable<BookCardVm> query = _all;
        if (_group == "local") query = query.Where(v => v.Book.isLocal);
        else if (_group == "online") query = query.Where(v => !v.Book.isLocal);
        else if (_group.StartsWith("tag:"))
        {
            var tag = _group[4..];
            query = query.Where(v => !string.IsNullOrWhiteSpace(v.Book.customTag) &&
                v.Book.customTag!.Split(new[] { ',', '，', ';', '；', '/', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains(tag));
        }
        if (keyword.Length > 0)
        {
            query = query.Where(v =>
                v.Book.name.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                (v.Book.author ?? "").Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                (v.Book.latestChapterTitle ?? "").Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                (v.Book.customTag ?? "").Contains(keyword, StringComparison.OrdinalIgnoreCase));
        }
        var sort = AppServices.Store.Settings.bookshelfSort;
        IEnumerable<BookCardVm> sorted = (sort switch
        {
            "name" => query.OrderBy(v => v.Book.name, StringComparer.Create(System.Globalization.CultureInfo.CurrentUICulture, false)),
            "update" => query.OrderByDescending(v => v.Book.latestChapterTime),
            "added" => query.OrderByDescending(v => v.Book.lastCheckTime),
            "manual" => query.OrderBy(v => v.Book.order).ThenByDescending(v => v.Book.latestChapterTime),
            _ => query.OrderByDescending(v => v.Book.durChapterTime)
        });
        var final = sorted.OrderByDescending(v => v.Book.pinned).ToList();

        _display.Clear();
        foreach (var vm in final) _display.Add(vm);

        var hasBooks = AppServices.Store.Books.Count > 0;
        EmptyState.Visibility = hasBooks ? Visibility.Collapsed : Visibility.Visible;
        ContentScroll.Visibility = hasBooks ? Visibility.Visible : Visibility.Collapsed;
        FilterEmpty.Visibility = hasBooks && final.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateBanner(List<Book> books)
    {
        if (books.Count == 0)
        {
            ContinueBanner.Visibility = Visibility.Collapsed;
            return;
        }
        var book = books.Where(b => b.durChapterTime > 0).OrderByDescending(b => b.durChapterTime).FirstOrDefault()
                   ?? books.OrderByDescending(b => b.lastCheckTime).First();
        ContinueBanner.Visibility = Visibility.Visible;
        BannerTitle.Text = book.name;
        var chapter = string.IsNullOrEmpty(book.durChapterTitle) ? (book.latestChapterTitle ?? "尚未开始阅读") : book.durChapterTitle!;
        var progress = book.totalChapterNum > 0 ? $" · 第 {Math.Clamp(book.durChapterIndex + 1, 1, book.totalChapterNum)}/{book.totalChapterNum} 章" : "";
        BannerChapter.Text = (book.durChapterTime > 0 ? "读到：" : "推荐：") + chapter + progress + " · " + (book.isLocal ? "本地图书" : book.originName);
        BannerReadButton.Tag = book;
        BannerCoverText.Text = UiUtil.FirstChar(book.name);
        BannerCover.Source = null;
        var url = string.IsNullOrWhiteSpace(book.customCoverUrl) ? book.coverUrl : book.customCoverUrl;
        if (!string.IsNullOrWhiteSpace(url))
        {
            _ = Task.Run(async () =>
            {
                var img = await ImageLoader.LoadCoverAsync(url, AppServices.Store, AppServices.Http, 160);
                if (img != null) Dispatcher.BeginInvoke(() =>
                {
                    if ((BannerReadButton.Tag as Book)?.bookUrl == book.bookUrl) BannerCover.Source = img;
                });
            });
        }
    }

    // ------------------------------------------------------------------ 交互

    private static bool IsInsideButton(DependencyObject? source)
    {
        var d = source;
        while (d != null)
        {
            if (d is Button) return true;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    private void Card_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
        if (sender is FrameworkElement fe && fe.DataContext is BookCardVm vm)
        {
            if (e.ClickCount >= 2)
            {
                e.Handled = true;
                OpenReader(vm.Book);
            }
            else if (e.ClickCount == 1)
            {
                OpenDetail(vm.Book);
            }
        }
    }

    private void CardRead_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is BookCardVm vm) OpenReader(vm.Book);
    }

    private void Detail_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is BookCardVm vm) OpenDetail(vm.Book);
    }

    private void BannerRead_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is Book book) OpenReader(book);
    }

    private void MenuRead_Click(object sender, RoutedEventArgs e) => WithMenuVm(sender, vm => OpenReader(vm.Book));
    private void MenuDetail_Click(object sender, RoutedEventArgs e) => WithMenuVm(sender, vm => OpenDetail(vm.Book));
    private void MenuPin_Click(object sender, RoutedEventArgs e) => WithMenuVm(sender, vm =>
    {
        vm.Book.pinned = !vm.Book.pinned;
        AppServices.Store.UpsertBook(vm.Book);
        Reload();
        MainWindow.Instance?.Toast(vm.Book.pinned ? "已置顶" : "已取消置顶");
    });
    private void MenuRemove_Click(object sender, RoutedEventArgs e) => WithMenuVm(sender, vm =>
    {
        var owner = Window.GetWindow(this);
        if (!UiUtil.Confirm(owner, $"确定要从书架移除《{vm.Book.name}》吗？\n" +
                                   (vm.Book.isLocal ? "仅移除书架记录，不会删除本地文件。" : "已缓存的章节将一并清理。"), "移除书籍")) return;
        AppServices.Library.RemoveFromShelf(vm.Book);
        Reload();
        MainWindow.Instance?.Toast("已从书架移除");
    });

    private static void WithMenuVm(object sender, Action<BookCardVm> action)
    {
        if (sender is MenuItem mi && mi.DataContext is BookCardVm vm) action(vm);
    }

    private void OpenReader(Book book)
    {
        try
        {
            ReaderWindow.OpenBook(book, -1, Window.GetWindow(this));
        }
        catch (Exception ex)
        {
            MainWindow.Instance?.Toast("打开阅读失败：" + ex.Message);
        }
    }

    private void OpenDetail(Book book)
    {
        var win = new BookDetailWindow(book) { Owner = Window.GetWindow(this) };
        win.ShowDialog();
        Reload();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        Reload();
        MainWindow.Instance?.Toast("书架已刷新");
    }

    private void GoSources_Click(object sender, RoutedEventArgs e) => MainWindow.Instance?.NavigateTo("sources");
    private void GoSearch_Click(object sender, RoutedEventArgs e) => MainWindow.Instance?.NavigateTo("search");

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) ApplyFilter();
    }

    private void SortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || SortCombo.SelectedItem is not ComboBoxItem item) return;
        var tag = item.Tag as string ?? "recent";
        AppServices.Store.Settings.bookshelfSort = tag;
        AppServices.Store.SaveSettings();
        ApplyFilter();
    }

    private void ViewMode_Click(object sender, RoutedEventArgs e)
    {
        var mode = (sender as FrameworkElement)?.Tag as string ?? "grid";
        AppServices.Store.Settings.bookshelfViewMode = mode;
        AppServices.Store.SaveSettings();
        ApplyViewMode();
    }

    // ------------------------------------------------------------------ 导入

    private async void ImportLocal_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "导入本地书籍",
            Filter = "电子书 (*.txt;*.epub)|*.txt;*.epub|文本文件 (*.txt)|*.txt|EPUB (*.epub)|*.epub|所有文件 (*.*)|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        await ImportPathsAsync(dlg.FileNames);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var paths = (string[])e.Data.GetData(DataFormats.FileDrop);
        var files = new List<string>();
        foreach (var p in paths)
        {
            if (Directory.Exists(p))
            {
                try { files.AddRange(Directory.EnumerateFiles(p, "*.*", SearchOption.TopDirectoryOnly).Where(LocalBookService.IsSupported)); }
                catch { }
            }
            else if (File.Exists(p)) files.Add(p);
        }
        await ImportPathsAsync(files);
    }

    private async Task ImportPathsAsync(IEnumerable<string> paths)
    {
        var list = paths.Where(LocalBookService.IsSupported).Distinct().ToList();
        if (list.Count == 0)
        {
            MainWindow.Instance?.Toast("未找到可导入的 TXT / EPUB 文件");
            return;
        }
        var ok = 0;
        var errors = new List<string>();
        foreach (var path in list)
        {
            try
            {
                var book = await Task.Run(() => AppServices.Library.Local.ImportFile(path));
                if (book != null) ok++;
            }
            catch (Exception ex)
            {
                errors.Add($"{System.IO.Path.GetFileName(path)}：{ex.Message}");
            }
        }
        Reload();
        if (errors.Count > 0)
        {
            UiUtil.ShowInfo(Window.GetWindow(this), $"成功导入 {ok} 本，失败 {errors.Count} 本：\n\n" + string.Join("\n", errors.Take(8)), "导入结果");
        }
        else
        {
            MainWindow.Instance?.Toast($"已导入 {ok} 本本地书籍");
        }
    }
}
