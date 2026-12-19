using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LegadoPC.App.Services;
using LegadoPC.Core.Models;
using LegadoPC.Core.Rule;

namespace LegadoPC.App.Views;

public partial class RssView : UserControl, INavigationAware
{
    private const string AllKey = "__all__";

    public sealed class RssSourceVm : INotifyPropertyChanged
    {
        public RssSource? Source { get; init; }
        public string Key => Source?.rssSourceUrl ?? AllKey;
        public string Name { get; init; } = "";
        public string SubText { get; set; } = "";
        public int Unread { get; set; }
        public string UnreadText => Unread > 99 ? "99+" : Unread.ToString(CultureInfo.InvariantCulture);
        public Visibility UnreadVisibility => Unread > 0 ? Visibility.Visible : Visibility.Collapsed;
        public FontWeight NameWeight => Source == null ? FontWeights.SemiBold : FontWeights.Normal;
        public void Refresh()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed class ArticleVm : INotifyPropertyChanged
    {
        public RssArticle Article { get; init; } = null!;
        public string SourceName { get; init; } = "";
        public string Title => string.IsNullOrWhiteSpace(Article.title) ? "（无标题）" : Article.title;
        public string TimeText { get; init; } = "";
        public Visibility UnreadVisibility => Article.read ? Visibility.Collapsed : Visibility.Visible;
        public Visibility StarVisibility => Article.star ? Visibility.Visible : Visibility.Collapsed;
        public FontWeight TitleWeight => Article.read ? FontWeights.Normal : FontWeights.SemiBold;
        public void Refresh()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private List<RssSourceVm> _sourceVms = new();
    private string _selectedKey = AllKey;
    private bool _suppressSourceSelection;
    private bool _suppressArticleSelection;
    private ArticleVm? _currentArticleVm;
    private string _filter = "all";
    private bool _refreshing;

    public RssView()
    {
        InitializeComponent();
    }

    public void OnNavigatedTo()
    {
        ReloadSources(_selectedKey);
        RefreshArticlesList();
        UpdateSubtitle();
    }

    private void UpdateSubtitle()
    {
        var srcCount = AppServices.Store.RssSources.Count;
        var articles = AppServices.Store.RssArticles;
        var unread = articles.Count(a => !a.read);
        SubtitleText.Text = srcCount == 0
            ? "添加 RSS / Atom 订阅源，在桌面端集中阅读更新"
            : $"{srcCount} 个订阅源 · {articles.Count} 篇文章 · {unread} 篇未读";
    }

    private void ReloadSources(string? selectKey = null)
    {
        var key = selectKey ?? _selectedKey;
        var sources = AppServices.Store.RssSources.OrderBy(s => s.customOrder).ToList();
        var articles = AppServices.Store.RssArticles;
        _sourceVms = new List<RssSourceVm>();
        var allUnread = articles.Count(a => !a.read);
        var allVm = new RssSourceVm { Source = null, Name = "全部订阅", SubText = $"{sources.Count} 个订阅源", Unread = allUnread };
        _sourceVms.Add(allVm);
        foreach (var s in sources)
        {
            _sourceVms.Add(new RssSourceVm
            {
                Source = s,
                Name = string.IsNullOrWhiteSpace(s.rssSourceName) ? s.rssSourceUrl : s.rssSourceName,
                SubText = s.rssSourceUrl,
                Unread = articles.Count(a => a.rssSourceUrl == s.rssSourceUrl && !a.read)
            });
        }
        _suppressSourceSelection = true;
        SourceList.ItemsSource = _sourceVms;
        var match = _sourceVms.FirstOrDefault(v => v.Key == key) ?? allVm;
        _selectedKey = match.Key;
        SourceList.SelectedItem = match;
        _suppressSourceSelection = false;
    }

    private void RefreshUnreadBadges()
    {
        var articles = AppServices.Store.RssArticles;
        foreach (var vm in _sourceVms)
        {
            vm.Unread = vm.Source == null ? articles.Count(a => !a.read) : articles.Count(a => a.rssSourceUrl == vm.Source.rssSourceUrl && !a.read);
            vm.Refresh();
        }
        UpdateSubtitle();
    }

    private void SourceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSourceSelection) return;
        if (SourceList.SelectedItem is RssSourceVm vm)
        {
            _selectedKey = vm.Key;
            RefreshArticlesList();
        }
    }

    private void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _filter = FilterUnread.IsChecked == true ? "unread" : FilterStar.IsChecked == true ? "star" : "all";
        RefreshArticlesList();
    }

    private static DateTime? ParseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var dt)) return dt;
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var dto)) return dto.LocalDateTime;
        return null;
    }

    private void RefreshArticlesList()
    {
        var sources = AppServices.Store.RssSources;
        var names = sources.ToDictionary(s => s.rssSourceUrl, s => string.IsNullOrWhiteSpace(s.rssSourceName) ? s.rssSourceUrl : s.rssSourceName);
        IEnumerable<RssArticle> query = AppServices.Store.RssArticles;
        if (_selectedKey != AllKey) query = query.Where(a => a.rssSourceUrl == _selectedKey);
        if (_filter == "unread") query = query.Where(a => !a.read);
        else if (_filter == "star") query = query.Where(a => a.star);
        var list = query
            .Select(a => (article: a, time: ParseDate(a.pubDate) ?? DateTimeOffset.FromUnixTimeMilliseconds(a.createdAt).LocalDateTime))
            .OrderByDescending(x => x.time)
            .Select(x => new ArticleVm
            {
                Article = x.article,
                SourceName = names.TryGetValue(x.article.rssSourceUrl, out var n) ? n : x.article.rssSourceUrl,
                TimeText = UiUtil.RelativeTime(new DateTimeOffset(x.time).ToUnixTimeMilliseconds())
            })
            .ToList();
        _suppressArticleSelection = true;
        ArticleList.ItemsSource = list;
        _suppressArticleSelection = false;
        ArticleCountText.Text = $"{list.Count} 篇";

        if (AppServices.Store.RssSources.Count == 0)
        {
            ShowArticleEmpty("还没有订阅源", "添加 RSS / Atom 订阅地址，刷新后即可在此阅读文章。", showAdd: true);
        }
        else if (list.Count == 0 && _filter != "all")
        {
            ShowArticleEmpty(_filter == "unread" ? "没有未读文章" : "还没有收藏的文章", _filter == "unread" ? "所有文章都已读完。" : "阅读文章时点击“收藏”即可保存到这里。", showAdd: false);
        }
        else if (_currentArticleVm == null && ArticlePane.Visibility != Visibility.Visible)
        {
            ShowArticleEmpty("选择一篇文章开始阅读", "点击中间列表中的文章即可在此阅读全文。", showAdd: false);
        }
    }

    private void ShowArticleEmpty(string title, string text, bool showAdd)
    {
        ArticlePane.Visibility = Visibility.Collapsed;
        ArticleEmpty.Visibility = Visibility.Visible;
        ArticleEmptyTitle.Text = title;
        ArticleEmptyText.Text = text;
        ArticleEmptyButton.Visibility = showAdd ? Visibility.Visible : Visibility.Collapsed;
    }

    internal string ArticleTextForTest => ArticleContent.Text;
    internal string ArticleTitleForTest => ArticleTitle.Text;
    internal int ArticleCountForTest => (ArticleList.ItemsSource as System.Collections.ICollection)?.Count ?? 0;

    internal void SelectFirstArticleForTest()
    {
        if (ArticleList.Items.Count > 0) ArticleList.SelectedIndex = 0;
    }

    private void ArticleList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressArticleSelection) return;
        if (ArticleList.SelectedItem is ArticleVm vm)
        {
            _currentArticleVm = vm;
            ShowArticle(vm);
            if (!vm.Article.read)
            {
                vm.Article.read = true;
                AppServices.Store.SaveRss();
                vm.Refresh();
                RefreshUnreadBadges();
                // 未读筛选下保持当前阅读
            }
        }
    }

    private void ShowArticle(ArticleVm vm)
    {
        var a = vm.Article;
        ArticlePane.Visibility = Visibility.Visible;
        ArticleEmpty.Visibility = Visibility.Collapsed;
        ArticleTitle.Text = vm.Title;
        var meta = new List<string>();
        if (!string.IsNullOrWhiteSpace(vm.SourceName)) meta.Add(vm.SourceName);
        if (!string.IsNullOrWhiteSpace(a.author)) meta.Add(a.author);
        if (!string.IsNullOrWhiteSpace(a.pubDate)) meta.Add(a.pubDate!);
        ArticleMeta.Text = string.Join(" · ", meta);
        var html = !string.IsNullOrWhiteSpace(a.content) ? a.content : a.description;
        var text = HtmlFormatter.Format(html ?? "");
        ArticleContent.Text = string.IsNullOrWhiteSpace(text) ? "（该订阅源未提供正文内容，可点击“打开原文”查看。）" : text.Trim();
        OpenLinkButton.Visibility = !string.IsNullOrWhiteSpace(a.link) && (a.link!.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || a.link.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            ? Visibility.Visible : Visibility.Collapsed;
        StarButton.Content = a.star ? "取消收藏" : "收藏";
        ArticleScroll.ScrollToTop();
    }

    private void ToggleStar_Click(object sender, RoutedEventArgs e)
    {
        if (_currentArticleVm == null) return;
        var a = _currentArticleVm.Article;
        a.star = !a.star;
        AppServices.Store.SaveRss();
        _currentArticleVm.Refresh();
        StarButton.Content = a.star ? "取消收藏" : "收藏";
        if (_filter == "star") RefreshArticlesList();
        MainWindow.Instance?.Toast(a.star ? "已收藏" : "已取消收藏");
    }

    private void OpenLink_Click(object sender, RoutedEventArgs e)
    {
        var link = _currentArticleVm?.Article.link;
        if (string.IsNullOrWhiteSpace(link)) return;
        try
        {
            Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MainWindow.Instance?.Toast("无法打开链接：" + ex.Message);
        }
    }

    private async void AddSource_Click(object sender, RoutedEventArgs e)
    {
        var url = TextInputDialog.Prompt(Window.GetWindow(this), "添加订阅", "输入 RSS / Atom 订阅地址（http/https）：", "", "https://example.com/feed.xml");
        if (string.IsNullOrWhiteSpace(url)) return;
        url = url.Trim();
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            UiUtil.ShowInfo(Window.GetWindow(this), "请输入以 http:// 或 https:// 开头的订阅地址。");
            return;
        }
        if (AppServices.Store.RssSources.Any(s => s.rssSourceUrl == url))
        {
            UiUtil.ShowInfo(Window.GetWindow(this), "该订阅地址已存在。");
            return;
        }
        var defaultName = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "订阅源";
        var name = TextInputDialog.Prompt(Window.GetWindow(this), "订阅名称", "为这个订阅起个名字：", defaultName, "订阅名称");
        if (name == null) return;
        var source = new RssSource { rssSourceUrl = url, rssSourceName = string.IsNullOrWhiteSpace(name) ? defaultName : name.Trim(), enabled = true };
        AppServices.Store.RssSources.Add(source);
        AppServices.Store.SaveRss();
        MainWindow.Instance?.Toast("正在获取订阅内容…");
        var (added, error) = await AppServices.Rss.FetchAsync(source);
        ReloadSources(url);
        RefreshArticlesList();
        UpdateSubtitle();
        if (error != null)
            UiUtil.ShowInfo(Window.GetWindow(this), $"已添加订阅源，但获取内容失败：{error}\n\n请检查订阅地址是否正确，或稍后点击“刷新全部”重试。", "添加订阅");
        else
            MainWindow.Instance?.Toast($"已添加订阅源并获取 {added} 篇文章");
    }

    private void DeleteSource_Click(object sender, RoutedEventArgs e)
    {
        if (SourceList.SelectedItem is not RssSourceVm vm || vm.Source == null)
        {
            MainWindow.Instance?.Toast("请先选择一个具体的订阅源");
            return;
        }
        if (!UiUtil.Confirm(Window.GetWindow(this), $"确定删除订阅源“{vm.Name}”吗？\n该订阅下已抓取的文章也会一并删除。", "删除订阅源")) return;
        var url = vm.Source.rssSourceUrl;
        AppServices.Store.RssSources.RemoveAll(s => s.rssSourceUrl == url);
        AppServices.Store.RssArticles.RemoveAll(a => a.rssSourceUrl == url);
        AppServices.Store.SaveRss();
        _selectedKey = AllKey;
        _currentArticleVm = null;
        ReloadSources(AllKey);
        RefreshArticlesList();
        UpdateSubtitle();
        ShowArticleEmpty("还没有选择文章", "点击中间列表中的文章即可在此阅读全文。", false);
        MainWindow.Instance?.Toast("已删除订阅源");
    }

    private async void RefreshAll_Click(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        var sources = AppServices.Store.RssSources.Where(s => s.enabled).ToList();
        if (sources.Count == 0)
        {
            MainWindow.Instance?.Toast("还没有订阅源，请先添加订阅");
            return;
        }
        _refreshing = true;
        RefreshButton.IsEnabled = false;
        RefreshButton.Content = "刷新中…";
        MainWindow.Instance?.Toast($"正在刷新 {sources.Count} 个订阅源…");
        var added = 0;
        var failed = 0;
        var lastError = "";
        var gate = new object();
        using var sem = new SemaphoreSlim(4, 4);
        var tasks = sources.Select(async s =>
        {
            await sem.WaitAsync();
            try
            {
                var (a, err) = await AppServices.Rss.FetchAsync(s);
                lock (gate)
                {
                    added += a;
                    if (err != null) { failed++; lastError = err; }
                }
            }
            catch (Exception ex)
            {
                lock (gate) { failed++; lastError = ex.Message; }
            }
            finally { sem.Release(); }
        }).ToList();
        await Task.WhenAll(tasks);
        ReloadSources();
        RefreshArticlesList();
        UpdateSubtitle();
        RefreshButton.IsEnabled = true;
        RefreshButton.Content = null;
        RefreshButton.Content = BuildRefreshContent();
        _refreshing = false;
        MainWindow.Instance?.Toast(failed == 0
            ? $"刷新完成：新增 {added} 篇文章"
            : $"刷新完成：新增 {added} 篇，{failed} 个订阅源失败" + (lastError.Length > 0 ? $"（{lastError}）" : ""));
    }

    private static StackPanel BuildRefreshContent()
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = "\uE72C", FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        sp.Children.Add(new TextBlock { Text = "刷新全部", VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }
}
