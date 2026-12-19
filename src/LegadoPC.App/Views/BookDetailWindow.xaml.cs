using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LegadoPC.App.Services;
using LegadoPC.Core.Models;
using LegadoPC.Core.Services;

namespace LegadoPC.App.Views;

public partial class BookDetailWindow : Window
{
    private readonly Book _book;
    private bool _isPreview;
    private List<BookChapter> _toc = new();
    private List<ChapterItemVm> _filteredItems = new();
    private CancellationTokenSource? _cacheCts;
    private bool _cacheRunning;
    private bool _cacheDone;
    private int _cacheRunId;
    private bool _busy;

    public BookDetailWindow(Book book, bool isPreview = false)
    {
        InitializeComponent();
        _book = book;
        _isPreview = isPreview;
        ApplyModeUi();
        UpdateDetailsUi();
        Loaded += async (_, _) => await LoadOnOpenAsync();
    }

    private void ApplyModeUi()
    {
        Title = (_isPreview ? "查看详情 · " : "书籍详情 · ") + _book.name;
        if (_isPreview)
        {
            PrimaryButton.Content = "加入书架并阅读";
            UpdateButton.Content = "刷新详情";
            CacheButton.Visibility = Visibility.Collapsed;
            CacheProgress.Visibility = Visibility.Collapsed;
            GroupPanel.Visibility = Visibility.Collapsed;
            SwitchSourceButton.Visibility = Visibility.Collapsed;
            RemoveButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            PrimaryButton.Content = _book.durChapterTime > 0 ? "继续阅读" : "开始阅读";
        }
        var url = string.IsNullOrWhiteSpace(_book.customCoverUrl) ? _book.coverUrl : _book.customCoverUrl;
        if (!string.IsNullOrWhiteSpace(url))
        {
            _ = LoadCoverAsync(url);
        }
    }

    private async Task LoadCoverAsync(string url)
    {
        var img = await ImageLoader.LoadCoverAsync(url, AppServices.Store, AppServices.Http, 480);
        if (img != null) Dispatcher.Invoke(() => CoverImage.Source = img);
    }

    internal async Task LoadOnOpenAsync()
    {
        try
        {
            if (_isPreview)
            {
                StatusText.Text = "正在获取书籍详情…";
                var source = AppServices.Store.Sources.FirstOrDefault(s => s.bookSourceUrl == _book.origin);
                if (source == null)
                {
                    StatusText.Text = "书源不存在或已被删除";
                    return;
                }
                try
                {
                    await AppServices.Library.Web.GetBookInfoAsync(source, _book, false);
                    UpdateDetailsUi();
                    StatusText.Text = "正在获取目录…";
                    _toc = await AppServices.Library.Web.GetChapterListAsync(source, _book);
                    _book.totalChapterNum = _toc.Count;
                    RefreshChapterList();
                    UpdateDetailsUi();
                    StatusText.Text = $"共 {_toc.Count} 章 · 可加入书架";
                }
                catch (Exception ex)
                {
                    StatusText.Text = "获取详情失败：" + ex.Message;
                }
                return;
            }
            StatusText.Text = "正在加载目录…";
            _toc = await AppServices.Library.GetTocAsync(_book);
            RefreshChapterList();
            UpdateDetailsUi();
            StatusText.Text = $"共 {_toc.Count} 章";
        }
        catch (Exception ex)
        {
            StatusText.Text = "加载目录失败：" + ex.Message;
            UpdateDetailsUi();
        }
    }

    private Border MakeChip(string text, bool accent = false)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 3, 9, 3),
            Margin = new Thickness(0, 0, 7, 6),
            Background = (Brush)FindResource(accent ? "AccentSoft" : "BgSurfaceAlt"),
            BorderBrush = (Brush)FindResource("BorderSubtle"),
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                Foreground = (Brush)FindResource(accent ? "Accent" : "TextSecondary")
            }
        };
        return border;
    }

    private void UpdateDetailsUi()
    {
        NameText.Text = string.IsNullOrWhiteSpace(_book.name) ? "未命名" : _book.name;
        CoverFallbackText.Text = UiUtil.FirstChar(_book.name);
        AuthorText.Text = string.IsNullOrWhiteSpace(_book.author) ? "未知作者" : _book.author;
        Title = (_isPreview ? "查看详情 · " : "书籍详情 · ") + NameText.Text;

        ChipsPanel.Children.Clear();
        if (!string.IsNullOrWhiteSpace(_book.kind))
        {
            foreach (var k in _book.kind!.Split(new[] { ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(4))
                ChipsPanel.Children.Add(MakeChip(k));
        }
        if (!string.IsNullOrWhiteSpace(_book.customTag))
            ChipsPanel.Children.Add(MakeChip("分组：" + _book.customTag!.Trim(), true));
        ChipsPanel.Children.Add(MakeChip(_book.isLocal ? "本地图书" : (_book.originName ?? "网络图书"), true));

        var chapterCount = _toc.Count > 0 ? _toc.Count : _book.totalChapterNum;
        StatChapters.Text = chapterCount > 0 ? chapterCount.ToString(CultureInfo.InvariantCulture) : "—";
        StatWords.Text = string.IsNullOrWhiteSpace(_book.wordCount) ? "—" : _book.wordCount!;
        StatProgress.Text = chapterCount > 0 ? $"{Math.Clamp(_book.durChapterIndex + 1, 1, chapterCount)}/{chapterCount}" : "未开始";
        StatUpdated.Text = _book.latestChapterTime > 0 ? UiUtil.RelativeTime(_book.latestChapterTime) : "—";
        if (StatUpdated.Text.Length == 0) StatUpdated.Text = "—";

        IntroText.Text = string.IsNullOrWhiteSpace(_book.intro) ? "暂无简介。" : _book.intro!;
        InfoLatest.Text = string.IsNullOrWhiteSpace(_book.latestChapterTitle) ? "—" : _book.latestChapterTitle!;
        InfoSource.Text = _book.isLocal ? "本地图书" : $"{_book.originName}（{_book.origin}）";
        InfoKind.Text = string.IsNullOrWhiteSpace(_book.kind) ? (string.IsNullOrWhiteSpace(_book.customTag) ? "—" : _book.customTag!) : _book.kind!;
        InfoUrl.Text = _book.isLocal ? "本地图书无需网络地址" : _book.bookUrl;
        InfoFile.Text = _book.isLocal ? LocalBookService.GetLocalPath(_book) : "—";
        InfoCharset.Text = _book.isLocal ? (string.IsNullOrWhiteSpace(_book.charset) ? "自动识别" : _book.charset!) : "—";
        InfoCheck.Text = _book.lastCheckTime > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(_book.lastCheckTime).LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "—";
        if (!TagBox.IsKeyboardFocused) TagBox.Text = _book.customTag ?? "";
        CacheButton.IsEnabled = !_book.isLocal && _toc.Count > 0 && !_cacheRunning;
        if (!_cacheRunning) CacheButton.Content = _book.isLocal ? "本地书籍无需缓存" : "缓存全部章节";
        if (!_isPreview) PrimaryButton.Content = _book.durChapterTime > 0 ? "继续阅读" : "开始阅读";
    }

    internal string StatusForTest => StatusText.Text;
    internal List<ChapterItemVm> FilteredChaptersForTest => _filteredItems;
    internal Task RefreshDetailsForTestAsync() { Update_Click(this, new RoutedEventArgs()); return Task.CompletedTask; }

    private void RefreshChapterList()
    {
        var keyword = TocSearchBox.Text?.Trim() ?? "";
        IEnumerable<BookChapter> src = _toc;
        if (keyword.Length > 0)
        {
            var numeric = int.TryParse(keyword, out var num);
            src = src.Where(c => c.title.Contains(keyword, StringComparison.OrdinalIgnoreCase) || (numeric && c.index + 1 == num));
        }
        _filteredItems = src.Select(c => new ChapterItemVm(c, AppServices.Library.IsChapterCached(_book, c.index))).ToList();
        ChapterList.ItemsSource = _filteredItems;
        var listsVisible = _filteredItems.Count > 0;
        ChapterList.Visibility = listsVisible ? Visibility.Visible : Visibility.Collapsed;
        TocEmptyText.Visibility = listsVisible ? Visibility.Collapsed : Visibility.Visible;
        TocEmptyText.Text = _toc.Count == 0 ? "暂无目录，点击左侧“更新详情与目录”获取。" : "没有匹配的章节";
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        var intro = IntroTab.IsChecked == true;
        IntroPanel.Visibility = intro ? Visibility.Visible : Visibility.Collapsed;
        TocPanel.Visibility = intro ? Visibility.Collapsed : Visibility.Visible;
        TocSearchBox.Visibility = intro ? Visibility.Collapsed : Visibility.Visible;
        if (!intro) RefreshChapterList();
    }

    private void TocSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) RefreshChapterList();
    }

    private void ChapterList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ChapterList.SelectedItem is ChapterItemVm vm)
        {
            OpenReaderAt(vm.Chapter.index);
        }
    }

    private bool EnsureOnShelf()
    {
        if (AppServices.Store.GetBook(_book.bookUrl) != null)
        {
            _isPreview = false;
            return true;
        }
        if (string.IsNullOrWhiteSpace(_book.name))
        {
            StatusText.Text = "书籍信息尚未加载完成，无法加入书架";
            return false;
        }
        if (string.IsNullOrEmpty(_book.originName))
        {
            var src = AppServices.Store.Sources.FirstOrDefault(s => s.bookSourceUrl == _book.origin);
            _book.originName = src?.bookSourceName ?? "";
        }
        _book.lastCheckTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _book.latestChapterTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (_toc.Count > 0) _book.totalChapterNum = _toc.Count;
        AppServices.Store.UpsertBook(_book);
        _isPreview = false;
        return true;
    }

    private void Primary_Click(object sender, RoutedEventArgs e) => OpenReaderAt(-1);

    private void OpenReaderAt(int chapterIndex)
    {
        if (_isPreview && !EnsureOnShelf()) return;
        if (AppServices.Store.GetBook(_book.bookUrl) == null)
        {
            _book.lastCheckTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            AppServices.Store.UpsertBook(_book);
        }
        var owner = Owner;
        Close();
        ReaderWindow.OpenBook(_book, chapterIndex, owner);
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        UpdateButton.IsEnabled = false;
        try
        {
            if (_book.isLocal)
            {
                StatusText.Text = "正在重新扫描本地文件…";
                await Task.Run(() => AppServices.Library.Local.RefreshBook(_book));
                _toc = await AppServices.Library.GetTocAsync(_book, forceRefresh: true);
                StatusText.Text = $"已重新扫描 · 共 {_toc.Count} 章";
            }
            else
            {
                StatusText.Text = "正在更新详情与目录…";
                await AppServices.Library.RefreshBookInfoAsync(_book, false);
                _toc = await AppServices.Library.GetTocAsync(_book, forceRefresh: true);
                StatusText.Text = $"已更新 · 共 {_toc.Count} 章" + (string.IsNullOrWhiteSpace(_book.latestChapterTitle) ? "" : $" · 最新：{_book.latestChapterTitle}");
                UpdateDetailsUi();
                RefreshChapterList();
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "更新失败：" + ex.Message;
        }
        finally
        {
            _busy = false;
            UpdateButton.IsEnabled = true;
            UpdateDetailsUi();
            RefreshChapterList();
        }
    }

    private async void Cache_Click(object sender, RoutedEventArgs e) => await RunCacheAllAsync();

    internal async Task RunCacheAllAsync()
    {
        if (_book.isLocal) return;
        if (_cacheRunning)
        {
            _cacheCts?.Cancel();
            return;
        }
        if (_toc.Count == 0)
        {
            StatusText.Text = "目录为空，无法缓存";
            return;
        }
        _cacheRunning = true;
        _cacheDone = false;
        var runId = ++_cacheRunId;
        _cacheCts = new CancellationTokenSource();
        CacheButton.Content = "停止缓存";
        CacheProgress.Visibility = Visibility.Visible;
        CacheProgress.Maximum = Math.Max(1, _toc.Count);
        CacheProgress.Value = 0;
        var total = _toc.Count;
        var ok = 0;
        try
        {
            StatusText.Text = $"正在缓存 0 / {total} 章…";
            ok = await AppServices.Library.CacheChaptersAsync(_book, _toc, 0, total, _cacheCts.Token, done =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (!_cacheRunning || _cacheDone || runId != _cacheRunId) return;
                    CacheProgress.Value = done;
                    StatusText.Text = $"正在缓存 {done} / {total} 章…";
                });
            });
            _cacheDone = true;
            StatusText.Text = _cacheCts.IsCancellationRequested
                ? $"已停止缓存 · 已缓存 {AppServices.Store.GetCachedChapterIndices(_book.bookUrl).Count} / {total} 章"
                : $"缓存完成 · 已缓存 {AppServices.Store.GetCachedChapterIndices(_book.bookUrl).Count} / {total} 章";
        }
        catch (OperationCanceledException)
        {
            _cacheDone = true;
            StatusText.Text = $"已停止缓存 · 已缓存 {AppServices.Store.GetCachedChapterIndices(_book.bookUrl).Count} / {total} 章";
        }
        catch (Exception ex)
        {
            _cacheDone = true;
            StatusText.Text = "缓存失败：" + ex.Message;
        }
        finally
        {
            _cacheRunning = false;
            _cacheCts?.Dispose();
            _cacheCts = null;
            CacheButton.Content = "缓存全部章节";
            RefreshChapterList();
            UpdateDetailsUi();
        }
    }

    private async void SwitchSource_Click(object sender, RoutedEventArgs e)
    {
        if (_book.isLocal) return;
        var win = new SourceSwitchWindow(_book) { Owner = this };
        win.ShowDialog();
        if (win.Switched)
        {
            try
            {
                StatusText.Text = "已切换书源，正在加载新目录…";
                _toc = await AppServices.Library.GetTocAsync(_book, forceRefresh: false);
                UpdateDetailsUi();
                RefreshChapterList();
                StatusText.Text = $"已切换到 {_book.originName} · 共 {_toc.Count} 章";
                var url = string.IsNullOrWhiteSpace(_book.customCoverUrl) ? _book.coverUrl : _book.customCoverUrl;
                if (!string.IsNullOrWhiteSpace(url)) _ = LoadCoverAsync(url);
            }
            catch (Exception ex)
            {
                StatusText.Text = "切换后加载目录失败：" + ex.Message;
            }
        }
    }

    private void SaveTag_Click(object sender, RoutedEventArgs e)
    {
        if (_isPreview && AppServices.Store.GetBook(_book.bookUrl) == null)
        {
            StatusText.Text = "请先加入书架再设置分组";
            return;
        }
        var text = TagBox.Text?.Trim();
        _book.customTag = string.IsNullOrEmpty(text) ? null : text;
        AppServices.Store.UpsertBook(_book);
        StatusText.Text = string.IsNullOrEmpty(text) ? "已清空分组" : $"分组已保存：{text}";
        UpdateDetailsUi();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (!UiUtil.Confirm(this, $"确定要从书架移除《{_book.name}》吗？\n" +
                                  (_book.isLocal ? "仅移除书架记录，不会删除本地文件。" : "已缓存的章节将一并清理。"), "移除书籍")) return;
        AppServices.Library.RemoveFromShelf(_book);
        Close();
    }
}
