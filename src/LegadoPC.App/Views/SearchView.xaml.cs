using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LegadoPC.App.Services;
using LegadoPC.Core.Models;
using LegadoPC.Core.Services;

namespace LegadoPC.App.Views;

public partial class SearchView : UserControl, INavigationAware
{
    private readonly ObservableCollection<SearchResultVm> _results = new();
    private CancellationTokenSource? _cts;
    private bool _searching;

    public SearchView()
    {
        InitializeComponent();
        ResultItems.ItemsSource = _results;
    }

    public void OnNavigatedTo()
    {
        UpdateSubtitle();
        RefreshHistory();
        ResultScroll.ScrollToTop();
    }

    private void UpdateSubtitle()
    {
        var count = AppServices.Store.Sources.Count(s => s.enabled && !string.IsNullOrWhiteSpace(s.searchUrl));
        SubtitleText.Text = count > 0 ? $"将在 {count} 个已启用的书源中并行搜索，并自动合并同名结果" : "当前没有可用的搜索书源，请先在“书源”页导入并启用";
    }

    private void RefreshHistory()
    {
        HistoryPanel.Children.Clear();
        var words = AppServices.Store.SearchKeywords.Select(k => k.word).Where(w => !string.IsNullOrWhiteSpace(w)).Take(10).ToList();
        ClearHistoryButton.Visibility = words.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var w in words)
        {
            var btn = new Button
            {
                Style = (Style)FindResource("ChipButton"),
                Content = w,
                Margin = new Thickness(0, 0, 7, 6),
                Tag = w
            };
            btn.Click += (s, _) =>
            {
                if (s is FrameworkElement fe && fe.Tag is string word)
                {
                    SearchBox.Text = word;
                    StartSearch(word);
                }
            };
            HistoryPanel.Children.Add(btn);
        }
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        AppServices.Store.SearchKeywords.Clear();
        AppServices.Store.SaveSearchKeywords();
        RefreshHistory();
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            StartSearch(SearchBox.Text.Trim());
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _searching)
        {
            _cts?.Cancel();
        }
    }

    private void Search_Click(object sender, RoutedEventArgs e) => StartSearch(SearchBox.Text.Trim());
    private void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();
    private void GoSources_Click(object sender, RoutedEventArgs e) => MainWindow.Instance?.NavigateTo("sources");

    private void ShowState(string icon, string title, string text, bool showButton = false)
    {
        StateIcon.Text = icon;
        StateTitle.Text = title;
        StateText.Text = text;
        StateButton.Visibility = showButton ? Visibility.Visible : Visibility.Collapsed;
        CenterState.Visibility = Visibility.Visible;
    }

    internal int ResultCountForTest => _results.Count;

    internal Task SearchForTestAsync(string keyword)
    {
        SearchBox.Text = keyword;
        return RunSearchAsync(keyword);
    }

    private async void StartSearch(string keyword)
    {
        await RunSearchAsync(keyword);
    }

    private async Task RunSearchAsync(string keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return;
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        var ct = cts.Token;
        var sources = AppServices.Store.Sources.Where(s => s.enabled && !string.IsNullOrWhiteSpace(s.searchUrl)).ToList();
        if (sources.Count == 0)
        {
            UpdateSubtitle();
            ShowState("\uE721", "没有可用的搜索书源", "请先在“书源”页导入书源并保持启用状态，然后返回此页搜索。", showButton: true);
            return;
        }
        AppServices.Store.AddSearchKeyword(keyword);
        RefreshHistory();
        _results.Clear();
        CenterState.Visibility = Visibility.Collapsed;
        _searching = true;
        SearchButton.IsEnabled = false;
        CancelButton.Visibility = Visibility.Visible;
        SearchProgress.Visibility = Visibility.Visible;
        var total = sources.Count;
        var done = 0;
        var responded = 0;
        var failed = 0;
        StatusText.Text = $"正在搜索 {total} 个书源…";

        var progress = new Progress<(BookSource source, SearchSourceResult result)>(p =>
        {
            if (ct.IsCancellationRequested) return;
            done++;
            if (p.result.error != null) failed++;
            else if (!p.result.cancelled) responded++;
            MergeBooks(p.result.books);
            StatusText.Text = $"正在搜索 {done}/{total} 个书源 · 已响应 {responded} · 失败 {failed} · 已找到 {_results.Count} 本…";
        });

        try
        {
            var merged = await AppServices.Search.SearchAllAsync(sources, keyword, progress, ct);
            if (ct.IsCancellationRequested)
            {
                StatusText.Text = $"已取消搜索 · 已找到 {_results.Count} 本";
            }
            else
            {
                MergeBooks(merged.SelectMany(b => b.candidates.Count > 0 ? b.candidates : new List<SearchBook> { b }));
                ReorderResults(keyword);
                StatusText.Text = _results.Count > 0
                    ? $"搜索完成：共找到 {_results.Count} 本（已合并重复来源）· {responded}/{total} 个书源响应" + (failed > 0 ? $" · {failed} 个书源失败" : "")
                    : $"搜索完成：未找到“{keyword}”相关书籍（{total} 个书源，{failed} 个失败）";
                if (_results.Count == 0)
                {
                    ShowState("\uE721", $"未找到“{keyword}”", failed == total
                        ? "所有书源均搜索失败，请检查网络连接或书源配置。"
                        : "可以尝试更换关键词，或在“书源”页测试书源是否可用。");
                }
            }
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = $"已取消搜索 · 已找到 {_results.Count} 本";
        }
        catch (Exception ex)
        {
            StatusText.Text = "搜索出错：" + ex.Message;
        }
        finally
        {
            _searching = false;
            SearchButton.IsEnabled = true;
            CancelButton.Visibility = Visibility.Collapsed;
            SearchProgress.Visibility = Visibility.Collapsed;
            UpdateSubtitle();
        }
    }

    private void MergeBooks(IEnumerable<SearchBook> books)
    {
        foreach (var b in books)
        {
            if (string.IsNullOrWhiteSpace(b.name)) continue;
            var vm = _results.FirstOrDefault(r => r.ActiveBook != null && r.ActiveBook.name == b.name && r.ActiveBook.author == b.author);
            if (vm == null)
            {
                var newVm = new SearchResultVm();
                newVm.SetCandidates(new[] { b }, b);
                _results.Add(newVm);
            }
            else
            {
                if (vm.Candidates.Any(c => c.Book.origin == b.origin && c.Book.bookUrl == b.bookUrl)) continue;
                var cv = new CandidateVm(b, false);
                vm.Candidates.Add(cv);
                vm.RefreshShelfState();
            }
        }
        ReorderResults(SearchBox.Text?.Trim() ?? "");
    }

    private void ReorderResults(string keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return;
        int Rank(SearchResultVm r)
        {
            var b = r.ActiveBook;
            if (b == null) return 3;
            if (b.name == keyword || b.author == keyword) return 0;
            if (b.name.Contains(keyword, StringComparison.OrdinalIgnoreCase) || b.author.Contains(keyword, StringComparison.OrdinalIgnoreCase)) return 1;
            return 2;
        }
        var sorted = _results
            .OrderBy(Rank)
            .ThenByDescending(r => r.Candidates.Count)
            .ThenBy(r => r.ActiveBook?.name, StringComparer.CurrentCulture)
            .ToList();
        for (var i = 0; i < sorted.Count; i++)
        {
            var idx = _results.IndexOf(sorted[i]);
            if (idx != i) _results.Move(idx, i);
        }
    }

    internal List<SearchResultVm> ResultsForTest => _results.ToList();

    private void PickCandidate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is CandidateVm cv)
        {
            var vm = _results.FirstOrDefault(r => r.Candidates.Contains(cv));
            vm?.Select(cv);
            vm?.RefreshShelfState();
        }
    }

    private void AddToShelf_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not SearchResultVm vm || vm.ActiveBook == null) return;
        var sb = vm.ActiveBook;
        if (AppServices.Store.GetBook(sb.bookUrl) != null)
        {
            MainWindow.Instance?.Toast("该书已在书架中");
            return;
        }
        var book = AppServices.Library.AddFromSearchBook(sb);
        book.latestChapterTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        AppServices.Library.Store.UpsertBook(book);
        vm.RefreshShelfState();
        MainWindow.Instance?.Toast($"已将《{sb.name}》加入书架");
    }

    private void Detail_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is SearchResultVm vm && vm.ActiveBook != null)
        {
            OpenPreview(vm.ActiveBook);
        }
    }

    private void OpenPreview(SearchBook sb)
    {
        var book = new Book
        {
            bookUrl = sb.bookUrl,
            name = sb.name,
            author = sb.author,
            kind = sb.kind,
            coverUrl = sb.coverUrl,
            intro = sb.intro,
            latestChapterTitle = sb.latestChapterTitle,
            origin = sb.origin,
            originName = sb.originName,
            originOrder = sb.originOrder,
            type = sb.type,
            infoHtml = sb.infoHtml,
            lastCheckTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            latestChapterTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
        var win = new BookDetailWindow(book, isPreview: true) { Owner = Window.GetWindow(this) };
        win.ShowDialog();
        foreach (var r in _results) r.RefreshShelfState();
    }
}
