using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using LegadoPC.App.Services;
using LegadoPC.Core.Models;

namespace LegadoPC.App.Views;

public interface INavigationAware
{
    void OnNavigatedTo();
    void OnActivated() { }
}

public static class UiUtil
{
    public static string RelativeTime(long unixMs)
    {
        if (unixMs <= 0) return "";
        try
        {
            var dt = DateTimeOffset.FromUnixTimeMilliseconds(unixMs).LocalDateTime;
            var span = DateTime.Now - dt;
            if (span.TotalSeconds < 60) return "刚刚";
            if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes} 分钟前";
            if (span.TotalHours < 24) return $"{(int)span.TotalHours} 小时前";
            if (span.TotalDays < 30) return $"{(int)span.TotalDays} 天前";
            return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        catch { return ""; }
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / 1024.0 / 1024.0:0.##} MB";
        return $"{bytes / 1024.0 / 1024.0 / 1024.0:0.##} GB";
    }

    public static string FormatDuration(long seconds)
    {
        if (seconds < 60) return $"{seconds} 秒";
        if (seconds < 3600) return $"{seconds / 60} 分钟";
        return $"{seconds / 3600} 小时 {seconds % 3600 / 60} 分钟";
    }

    public static string FirstChar(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "书";
        var s = text.Trim();
        return char.IsSurrogatePair(s, 0) ? s[..2] : s[..1];
    }

    public static void ShowInfo(Window? owner, string message, string title = "开源阅读")
    {
        if (owner != null) MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Information);
        else MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    public static bool Confirm(Window? owner, string message, string title = "请确认")
    {
        var r = owner != null
            ? MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question)
            : MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question);
        return r == MessageBoxResult.Yes;
    }

    public static IEnumerable<T> FindVisualChildren<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root == null) yield break;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var grand in FindVisualChildren<T>(child)) yield return grand;
        }
    }
}

/// <summary>书架卡片视图模型。</summary>
public sealed class BookCardVm : INotifyPropertyChanged
{
    public Book Book { get; }
    public BookCardVm(Book book) { Book = book; }

    public string BookUrl => Book.bookUrl;
    public string Title => string.IsNullOrWhiteSpace(Book.name) ? "未命名" : Book.name;
    public string AuthorLine
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Book.author)) return Book.author;
            return Book.isLocal ? "本地图书" : (string.IsNullOrWhiteSpace(Book.originName) ? "网络图书" : Book.originName);
        }
    }
    public string Latest => string.IsNullOrWhiteSpace(Book.latestChapterTitle) ? "暂无章节信息" : "最新：" + Book.latestChapterTitle;
    public string CurrentChapter => string.IsNullOrEmpty(Book.durChapterTitle)
        ? (string.IsNullOrWhiteSpace(Book.latestChapterTitle) ? "尚未开始阅读" : Book.latestChapterTitle)
        : Book.durChapterTitle;
    public string ProgressText
    {
        get
        {
            if (Book.totalChapterNum > 0)
            {
                var cur = Math.Clamp(Book.durChapterIndex + 1, 1, Book.totalChapterNum);
                return $"已读 {cur}/{Book.totalChapterNum} 章";
            }
            return Book.isLocal ? "本地书籍" : "目录未加载";
        }
    }
    public double ProgressPercent => Book.totalChapterNum > 0
        ? Math.Clamp((Book.durChapterIndex + 1) * 100.0 / Book.totalChapterNum, 0, 100)
        : 0;
    public string ProgressBarVisibility => ProgressPercent > 0 ? "Visible" : "Collapsed";
    public string TagLine
    {
        get
        {
            var parts = new List<string>();
            if (Book.isLocal) parts.Add("本地");
            if (!string.IsNullOrWhiteSpace(Book.customTag)) parts.Add(Book.customTag!.Trim());
            if (!string.IsNullOrWhiteSpace(Book.kind)) parts.Add(Book.kind!);
            return string.Join(" · ", parts);
        }
    }
    public Visibility PinnedVisibility => Book.pinned ? Visibility.Visible : Visibility.Collapsed;
    public string PinMenuText => Book.pinned ? "取消置顶" : "置顶";
    public string LastReadText => Book.durChapterTime > 0 ? "上次阅读 " + UiUtil.RelativeTime(Book.durChapterTime) : "尚未阅读";
    public string CoverText => UiUtil.FirstChar(Book.name);

    private ImageSource? _cover;
    public ImageSource? Cover
    {
        get => _cover;
        set
        {
            _cover = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasCover));
            OnPropertyChanged(nameof(CoverVisibility));
            OnPropertyChanged(nameof(CoverTextVisibility));
        }
    }
    public bool HasCover => _cover != null;
    public Visibility CoverVisibility => _cover != null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CoverTextVisibility => _cover == null ? Visibility.Visible : Visibility.Collapsed;

    public async void LoadCoverAsync()
    {
        try
        {
            var url = string.IsNullOrWhiteSpace(Book.customCoverUrl) ? Book.coverUrl : Book.customCoverUrl;
            if (string.IsNullOrWhiteSpace(url)) return;
            var img = await ImageLoader.LoadCoverAsync(url, AppServices.Store, AppServices.Http, 360).ConfigureAwait(true);
            if (img != null) Cover = img;
        }
        catch { }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>搜索/发现结果条目。</summary>
public sealed class CandidateVm : INotifyPropertyChanged
{
    public SearchBook Book { get; }
    public string SourceName => string.IsNullOrWhiteSpace(Book.originName) ? "未知来源" : Book.originName;
    private bool _isActive;
    public bool IsActive
    {
        get => _isActive;
        set { _isActive = value; OnPropertyChanged(); OnPropertyChanged(nameof(ActiveBorder)); OnPropertyChanged(nameof(ActiveForeground)); }
    }
    public Brush ActiveBorder => IsActive ? ThemeManager.Brush("Accent") : ThemeManager.Brush("BorderSubtle");
    public Brush ActiveForeground => IsActive ? ThemeManager.Brush("Accent") : ThemeManager.Brush("TextSecondary");
    public CandidateVm(SearchBook book, bool active) { Book = book; _isActive = active; }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class SearchResultVm : INotifyPropertyChanged
{
    public ObservableCollection<CandidateVm> Candidates { get; } = new();
    private CandidateVm? _active;
    public CandidateVm? Active
    {
        get => _active;
        private set
        {
            _active = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(AuthorLine));
            OnPropertyChanged(nameof(KindLine));
            OnPropertyChanged(nameof(Intro));
            OnPropertyChanged(nameof(LatestLine));
            OnPropertyChanged(nameof(SourceLine));
            OnPropertyChanged(nameof(WordCountLine));
        }
    }
    public SearchBook? ActiveBook => _active?.Book;
    public string Title => _active?.Book.name ?? "";
    public string AuthorLine => string.IsNullOrWhiteSpace(_active?.Book.author) ? "未知作者" : _active!.Book.author;
    public string KindLine => string.IsNullOrWhiteSpace(_active?.Book.kind) ? "" : _active!.Book.kind!;
    public string Intro => string.IsNullOrWhiteSpace(_active?.Book.intro) ? "" : _active!.Book.intro!;
    public string LatestLine => string.IsNullOrWhiteSpace(_active?.Book.latestChapterTitle) ? "" : "最新：" + _active!.Book.latestChapterTitle;
    public string SourceLine => _active == null ? "" : _active.SourceName;
    public string WordCountLine => string.IsNullOrWhiteSpace(_active?.Book.wordCount) ? "" : _active!.Book.wordCount!;
    public string CoverText => UiUtil.FirstChar(Title);
    public string AddButtonText => ActiveBook != null && AppServices.Store.GetBook(ActiveBook.bookUrl) != null ? "已在书架" : "加入书架";
    public bool CanAddToShelf => ActiveBook != null && AppServices.Store.GetBook(ActiveBook.bookUrl) == null;
    public void RefreshShelfState()
    {
        OnPropertyChanged(nameof(AddButtonText));
        OnPropertyChanged(nameof(CanAddToShelf));
    }

    private ImageSource? _cover;
    public ImageSource? Cover
    {
        get => _cover;
        set { _cover = value; OnPropertyChanged(); OnPropertyChanged(nameof(CoverVisibility)); OnPropertyChanged(nameof(CoverTextVisibility)); }
    }
    public Visibility CoverVisibility => _cover != null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CoverTextVisibility => _cover == null ? Visibility.Visible : Visibility.Collapsed;

    public void SetCandidates(IEnumerable<SearchBook> books, SearchBook? active = null)
    {
        Candidates.Clear();
        foreach (var b in books) Candidates.Add(new CandidateVm(b, false));
        _active = null;
        var pick = Candidates.FirstOrDefault(c => ReferenceEquals(c.Book, active)) ?? Candidates.FirstOrDefault();
        if (pick != null) Select(pick);
    }

    public void Select(CandidateVm vm)
    {
        foreach (var c in Candidates) c.IsActive = ReferenceEquals(c, vm);
        _active = vm;
        OnPropertyChanged(nameof(Active));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(AuthorLine));
        OnPropertyChanged(nameof(KindLine));
        OnPropertyChanged(nameof(Intro));
        OnPropertyChanged(nameof(LatestLine));
        OnPropertyChanged(nameof(SourceLine));
        OnPropertyChanged(nameof(ActiveBook));
        OnPropertyChanged(nameof(AddButtonText));
        OnPropertyChanged(nameof(CanAddToShelf));
        OnPropertyChanged(nameof(CoverText));
        _cover = null;
        OnPropertyChanged(nameof(Cover));
        OnPropertyChanged(nameof(CoverVisibility));
        OnPropertyChanged(nameof(CoverTextVisibility));
        LoadCover();
    }

    public async void LoadCover()
    {
        var url = ActiveBook?.coverUrl;
        if (string.IsNullOrWhiteSpace(url)) return;
        var img = await ImageLoader.LoadCoverAsync(url, AppServices.Store, AppServices.Http, 400).ConfigureAwait(true);
        if (img != null && ActiveBook?.coverUrl == url) Cover = img;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
