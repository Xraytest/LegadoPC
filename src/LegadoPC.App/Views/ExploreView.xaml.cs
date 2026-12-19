using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LegadoPC.App.Services;
using LegadoPC.Core.Models;
using LegadoPC.Core.Services;

namespace LegadoPC.App.Views;

public partial class ExploreView : UserControl, INavigationAware
{
    private sealed class SourceVm
    {
        public BookSource Source { get; init; } = null!;
        public string Name => Source.bookSourceName;
        public string Group => string.IsNullOrWhiteSpace(Source.bookSourceGroup) ? "未分组" : Source.bookSourceGroup!;
    }

    private List<BookSource> _sources = new();
    private BookSource? _source;
    private List<ExploreKind> _kinds = new();
    private ExploreKind? _kind;
    private int _page = 1;
    private bool _suppressSelection;
    private CancellationTokenSource? _cts;
    private bool _initializedOnce;

    public ExploreView()
    {
        InitializeComponent();
    }

    internal int ResultCountForTest => (ResultItems.ItemsSource as System.Collections.ICollection)?.Count ?? 0;
    internal int KindCountForTest => _kinds.Count;
    internal string ExploreStatusForTest => CenterState.Visibility == Visibility.Visible ? StateTitle.Text + "：" + StateText.Text : "";

    public void OnNavigatedTo() => ReloadSources();

    private void ReloadSources()
    {
        var keepUrl = _source?.bookSourceUrl;
        _sources = AppServices.Store.Sources.Where(s => s.enabled && s.enabledExplore && !string.IsNullOrWhiteSpace(s.exploreUrl)).ToList();
        _suppressSelection = true;
        SourceList.ItemsSource = _sources.Select(s => new SourceVm { Source = s }).ToList();
        SourceCountText.Text = _sources.Count > 0 ? $"共 {_sources.Count} 个可发现书源" : "暂无可用书源";
        _suppressSelection = false;

        if (_sources.Count == 0)
        {
            _source = null;
            _kinds.Clear();
            KindChipsPanel.Children.Clear();
            ResultItems.ItemsSource = null;
            SelectedSourceText.Text = "发现";
            SelectedSubText.Text = "";
            SubtitleText.Text = "按书源分类浏览书籍";
            ShowCenterState("\uE774", "没有可用于发现的书源", "导入书源并启用“发现”后，即可在此按分类浏览书籍。", showButton: true);
            LoadingBar.Visibility = Visibility.Collapsed;
            return;
        }
        var idx = _sources.FindIndex(s => s.bookSourceUrl == keepUrl);
        if (idx < 0) idx = 0;
        _suppressSelection = true;
        SourceList.SelectedIndex = idx;
        _suppressSelection = false;
        var selected = _sources[idx];
        SubtitleText.Text = $"共 {_sources.Count} 个可发现书源 · 选择书源与分类开始浏览";
        if (!_initializedOnce || _source?.bookSourceUrl != selected.bookSourceUrl)
        {
            _initializedOnce = true;
            _source = selected;
            _ = LoadKindsAsync(selected);
        }
        else
        {
            _source = selected;
        }
    }

    private void SourceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection) return;
        if (SourceList.SelectedItem is SourceVm vm)
        {
            _source = vm.Source;
            _ = LoadKindsAsync(vm.Source);
        }
    }

    private void SetLoading(string? text)
    {
        LoadingText.Text = text ?? "";
        LoadingBar.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowCenterState(string icon, string title, string text, bool showButton = false)
    {
        StateIcon.Text = icon;
        StateTitle.Text = title;
        StateText.Text = text;
        StateButton.Visibility = showButton ? Visibility.Visible : Visibility.Collapsed;
        CenterState.Visibility = Visibility.Visible;
    }

    private void HideCenterState() => CenterState.Visibility = Visibility.Collapsed;

    private async Task LoadKindsAsync(BookSource source)
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        SelectedSourceText.Text = source.bookSourceName;
        SelectedSubText.Text = string.IsNullOrWhiteSpace(source.bookSourceGroup) ? source.bookSourceUrl : $"{source.bookSourceGroup} · {source.bookSourceUrl}";
        KindChipsPanel.Children.Clear();
        ResultItems.ItemsSource = null;
        SetLoading("正在加载分类…");
        try
        {
            var kinds = await Task.Run(() => AppServices.Library.Web.GetExploreKinds(source), ct);
            if (ct.IsCancellationRequested) return;
            _kinds = kinds.Where(k => !string.IsNullOrWhiteSpace(k.url)).ToList();
            SetLoading(null);
            if (_kinds.Count == 0)
            {
                SelectedSubText.Text = source.bookSourceGroup ?? "";
                ShowCenterState("\uE774", "该书源未配置可用的发现地址", "可以在“书源”页编辑书源并填写 exploreUrl。", showButton: true);
                return;
            }
            BuildKindChips();
            _kind = _kinds[0];
            SelectChip(_kind);
            await LoadPageAsync(_kind, 1);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            SetLoading(null);
            ShowCenterState("\uE783", "加载分类失败", ex.Message);
        }
    }

    private void BuildKindChips()
    {
        KindChipsPanel.Children.Clear();
        foreach (var kind in _kinds)
        {
            var chip = new RadioButton
            {
                Style = (Style)FindResource("Chip"),
                GroupName = "ExploreKind",
                Content = string.IsNullOrWhiteSpace(kind.title) ? "未命名" : kind.title.Trim(),
                Tag = kind,
                IsTabStop = false
            };
            chip.Checked += (s, args) =>
            {
                if (s is RadioButton rb && rb.Tag is ExploreKind k && !ReferenceEquals(k, _kind))
                {
                    _kind = k;
                    _ = LoadPageAsync(k, 1);
                }
            };
            KindChipsPanel.Children.Add(chip);
        }
    }

    private void SelectChip(ExploreKind kind)
    {
        foreach (var rb in KindChipsPanel.Children.OfType<RadioButton>())
        {
            if (ReferenceEquals(rb.Tag, kind)) { rb.IsChecked = true; break; }
        }
    }

    private async Task LoadPageAsync(ExploreKind kind, int page)
    {
        if (_source == null || string.IsNullOrWhiteSpace(kind.url)) return;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var source = _source;
        _kind = kind;
        SetLoading($"正在加载「{kind.title}」第 {page} 页…");
        HideCenterState();
        try
        {
            var result = await AppServices.Library.Web.ExploreBookAsync(source, kind.url!, page, ct);
            if (ct.IsCancellationRequested) return;
            SetLoading(null);
            if (result.error != null)
            {
                ShowCenterState("\uE783", "加载失败", result.error);
                return;
            }
            _page = page;
            var vms = new List<SearchResultVm>();
            foreach (var b in result.books)
            {
                var vm = new SearchResultVm();
                vm.SetCandidates(new[] { b });
                vms.Add(vm);
            }
            ResultItems.ItemsSource = vms;
            PageText.Text = $"第 {page} 页 · {result.books.Count} 本";
            PrevPageButton.IsEnabled = page > 1;
            NextPageButton.IsEnabled = result.books.Count > 0;
            ResultScroll.ScrollToTop();
            if (result.books.Count == 0)
                ShowCenterState("\uE774", "这个分类暂时没有内容", "可以切换到其他分类，或点击右上角刷新。");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            SetLoading(null);
            ShowCenterState("\uE783", "加载失败", ex.Message);
        }
    }

    private void Result_MouseDown(object sender, MouseButtonEventArgs e)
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
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        _initializedOnce = false;
        ReloadSources();
        if (_source != null && _kind != null) await LoadPageAsync(_kind, 1);
    }

    private async void PrevPage_Click(object sender, RoutedEventArgs e)
    {
        if (_kind == null || _page <= 1) return;
        await LoadPageAsync(_kind, _page - 1);
    }

    private async void NextPage_Click(object sender, RoutedEventArgs e)
    {
        if (_kind == null) return;
        await LoadPageAsync(_kind, _page + 1);
    }

    private void GoSources_Click(object sender, RoutedEventArgs e) => MainWindow.Instance?.NavigateTo("sources");
}
