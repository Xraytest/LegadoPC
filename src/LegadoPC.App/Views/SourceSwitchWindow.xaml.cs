using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LegadoPC.App.Services;
using LegadoPC.Core.Models;

namespace LegadoPC.App.Views;

public partial class SourceSwitchWindow : Window
{
    private readonly Book _book;
    private CancellationTokenSource? _cts;
    private List<CandidateVm> _results = new();

    public bool Switched { get; private set; }

    public sealed class CandidateVm
    {
        public SearchBook Candidate { get; init; } = null!;
        public string Name => Candidate.name;
        public string SourceName => Candidate.originName;
        public string SubLine => $"{Candidate.author}{(string.IsNullOrWhiteSpace(Candidate.latestChapterTitle) ? "" : " · 最新：" + Candidate.latestChapterTitle)}";
        public string BookUrl => Candidate.bookUrl;
        public string ActionText { get; init; } = "切换到此源";
        public bool CanSwitch { get; init; } = true;
        public Visibility MatchVisibility { get; init; } = Visibility.Collapsed;
    }

    public SourceSwitchWindow(Book book)
    {
        InitializeComponent();
        _book = book;
        BookText.Text = $"当前来源：{book.originName} · 《{book.name}》 {book.author}";
        KeywordBox.Text = string.IsNullOrWhiteSpace(book.author) ? book.name : $"{book.name} {book.author}";
        Loaded += (_, _) => StartSearch();
    }

    private void KeywordBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) StartSearch();
    }

    private void Search_Click(object sender, RoutedEventArgs e) => _ = StartSearchAsync();
    private void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();
    private void StartSearch() => _ = StartSearchAsync();
    internal int ResultCountForTest => _results.Count;
    internal string StatusForTest => StatusText.Text;
    internal List<CandidateVm> ResultsForTest => _results.OrderByDescending(r => r.Candidate.name == _book.name).ThenBy(r => r.SourceName).ToList();

    internal async Task StartSearchAsync()
    {
        var keyword = KeywordBox.Text?.Trim() ?? "";
        if (keyword.Length == 0)
        {
            StatusText.Text = "请输入书名或作者";
            return;
        }
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var sources = AppServices.Store.Sources.Where(s => s.enabled).ToList();
        if (sources.Count == 0)
        {
            StatusText.Text = "没有启用的书源，请先在“书源”页导入并启用书源。";
            return;
        }
        SearchButton.IsEnabled = false;
        CancelButton.Visibility = Visibility.Visible;
        _results.Clear();
        ResultList.ItemsSource = null;
        var total = sources.Count;
        var done = 0;
        var found = 0;
        var gate = new object();
        StatusText.Text = $"正在搜索 {total} 个书源…";
        try
        {
            await AppServices.Search.SearchAllAsync(sources, keyword, new Progress<(BookSource, Core.Services.SearchSourceResult)>(p =>
            {
                lock (gate)
                {
                    done++;
                    if (p.Item2.books.Count > 0)
                    {
                        foreach (var b in p.Item2.books)
                        {
                            if (!IsRelevant(b, keyword)) continue;
                            lock (_results)
                            {
                                if (_results.Any(r => r.Candidate.origin == b.origin && r.Candidate.bookUrl == b.bookUrl)) continue;
                                var sameOrigin = b.origin == _book.origin && b.bookUrl == _book.bookUrl;
                                _results.Add(new CandidateVm
                                {
                                    Candidate = b,
                                    ActionText = sameOrigin ? "当前来源" : "切换到此源",
                                    CanSwitch = !sameOrigin,
                                    MatchVisibility = b.name == _book.name ? Visibility.Visible : Visibility.Collapsed
                                });
                                found++;
                            }
                        }
                    }
                    Dispatcher.BeginInvoke(() =>
                    {
                        StatusText.Text = $"正在搜索 {done}/{total} 个书源 · 已找到 {found} 个候选来源…";
                        ResultList.ItemsSource = null;
                        ResultList.ItemsSource = _results.OrderByDescending(r => r.Candidate.name == _book.name).ThenBy(r => r.SourceName).ToList();
                    });
                }
            }), ct);
            if (ct.IsCancellationRequested)
            {
                StatusText.Text = $"已取消搜索 · 找到 {found} 个候选来源";
            }
            else
            {
                ResultList.ItemsSource = _results.OrderByDescending(r => r.Candidate.name == _book.name).ThenBy(r => r.SourceName).ToList();
                StatusText.Text = found > 0 ? $"搜索完成：找到 {found} 个候选来源，共搜索 {total} 个书源" : $"搜索完成：未找到《{_book.name}》的其他来源（已搜索 {total} 个书源）";
            }
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = $"已取消搜索 · 找到 {found} 个候选来源";
        }
        finally
        {
            SearchButton.IsEnabled = true;
            CancelButton.Visibility = Visibility.Collapsed;
        }
    }

    private bool IsRelevant(SearchBook b, string keyword)
    {
        if (b.name == _book.name) return true;
        if (b.name.Contains(_book.name, StringComparison.OrdinalIgnoreCase) || _book.name.Contains(b.name, StringComparison.OrdinalIgnoreCase)) return true;
        if (!string.IsNullOrWhiteSpace(_book.author) && !string.IsNullOrWhiteSpace(b.author) && b.author == _book.author) return true;
        if (!string.IsNullOrWhiteSpace(keyword) && keyword.Contains(_book.name, StringComparison.OrdinalIgnoreCase) && b.name.Length > 0) return true;
        return false;
    }

    private async void Switch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is CandidateVm vm) await SwitchToAsync(vm, needConfirm: true);
    }

    internal async Task<bool> SwitchToAsync(CandidateVm vm, bool needConfirm)
    {
        if (!vm.CanSwitch) return false;
        if (needConfirm && !UiUtil.Confirm(this, $"确定将《{_book.name}》切换到来源“{vm.SourceName}”吗？\n切换后将重新获取详情与目录，阅读进度会重置。", "切换书源")) return false;
        SearchButton.IsEnabled = false;
        CancelButton.Visibility = Visibility.Collapsed;
        _cts?.Cancel();
        StatusText.Text = $"正在切换到 {vm.SourceName} 并加载目录…";
        var snapshot = new Book
        {
            bookUrl = _book.bookUrl, origin = _book.origin, originName = _book.originName, originOrder = _book.originOrder,
            type = _book.type, totalChapterNum = _book.totalChapterNum, latestChapterTitle = _book.latestChapterTitle,
            durChapterIndex = _book.durChapterIndex, durChapterPos = _book.durChapterPos, durChapterTitle = _book.durChapterTitle,
            name = _book.name, author = _book.author, coverUrl = _book.coverUrl, intro = _book.intro, kind = _book.kind
        };
        try
        {
            AppServices.Library.SwitchSource(_book, vm.Candidate);
            await AppServices.Library.RefreshBookInfoAsync(_book, false);
            var toc = await AppServices.Library.GetTocAsync(_book, forceRefresh: true);
            Switched = true;
            StatusText.Text = $"已切换到 {_book.originName} · 共 {toc.Count} 章";
            if (needConfirm) Close();
            return true;
        }
        catch (Exception ex)
        {
            // 失败回滚
            _book.bookUrl = snapshot.bookUrl;
            _book.origin = snapshot.origin;
            _book.originName = snapshot.originName;
            _book.originOrder = snapshot.originOrder;
            _book.type = snapshot.type;
            _book.totalChapterNum = snapshot.totalChapterNum;
            _book.latestChapterTitle = snapshot.latestChapterTitle;
            _book.durChapterIndex = snapshot.durChapterIndex;
            _book.durChapterPos = snapshot.durChapterPos;
            _book.durChapterTitle = snapshot.durChapterTitle;
            _book.name = snapshot.name;
            _book.author = snapshot.author;
            _book.coverUrl = snapshot.coverUrl;
            _book.intro = snapshot.intro;
            _book.kind = snapshot.kind;
            AppServices.Store.UpsertBook(_book);
            StatusText.Text = "切换失败，已恢复原书源：" + ex.Message;
            SearchButton.IsEnabled = true;
            return false;
        }
    }
}
