using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using LegadoPC.App.Services;
using LegadoPC.Core.Models;
using LegadoPC.Core.Services;
using LegadoPC.Core.Storage;
using LegadoPC.Core.Sync;
using LegadoPC.Core.Tts;

namespace LegadoPC.App.Views;

public sealed class ChapterItemVm
{
    public ChapterItemVm(BookChapter chapter, bool cached)
    {
        Chapter = chapter;
        Cached = cached;
    }
    public BookChapter Chapter { get; }
    public bool Cached { get; }
    public string Title => Chapter.title;
    public string IndexText => (Chapter.index + 1).ToString(CultureInfo.InvariantCulture);
    public Visibility CachedVisibility => Cached ? Visibility.Visible : Visibility.Collapsed;
}

public partial class ReaderWindow : Window
{
    private static readonly Regex ImgRegex = new(@"<img\b[^>]*?src\s*=\s*[""']([^""']+)[""'][^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private sealed record ReaderPreset(string Id, string Name, string Bg, string Fg);

    private static readonly ReaderPreset[] Presets =
    {
        new("paper", "纸墨", "#F6F1E4", "#2B2620"),
        new("white", "素白", "#FFFFFF", "#222222"),
        new("green", "护眼", "#CCE8CF", "#1F3324"),
        new("sepia", "羊皮", "#EFE3CC", "#3B2F22"),
        new("night", "夜间", "#16181C", "#C6CAD2"),
    };

    private const double PaddingH = 44;
    private const double PaddingV = 28;

    private readonly Book _book;
    private readonly int _initialChapterArg;
    private List<BookChapter> _toc = new();
    private int _chapterIndex = -1;
    private ReadContentFormatter.FormatResult? _lastResult;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _imageCts;
    private readonly CancellationTokenSource _windowCts = new();
    private bool _loading;
    private bool _initializing = true;
    private bool _suppressSlider;
    private bool _suppressProgress;
    private bool _suppressChapterSelection;
    private bool _chapterFailed;
    private int _pendingRestorePermille;
    private int _restoreGeneration;
    private bool _restorePending;
    private int _restoreTries;
    private DispatcherTimer? _restoreTimer;
    private FlowDocument? _document;
    private ScrollViewer? _docScroll;
    private bool _scrollHooked;
    private DependencyPropertyDescriptor? _pageNoDescriptor;
    private DependencyPropertyDescriptor? _pageCountDescriptor;

    // 阅读页点击/菜单
    private Point _contentDownPoint;
    private bool _contentDownValid;
    private bool _menuSyncingTts;

    // 全屏
    private bool _fullscreen;
    private WindowState _savedState;
    private double _savedLeft, _savedTop, _savedWidth, _savedHeight;

    // 阅读时长
    private readonly DispatcherTimer _sessionTimer;
    private int _sessionSeconds;

    // 朗读（HTTP TTS）
    private TtsPlaybackController? _tts;
    private IAudioPlayback? _audioPlayback;
    private TtsProgress? _lastTtsProgress;
    private bool _ttsLoadingChapter;
    private TimeSpan _ttsSleep = TimeSpan.Zero;
    private static readonly TimeSpan[] TtsSleepOptions = { TimeSpan.Zero, TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(60) };
    internal sealed class DocParagraph
    {
        public Paragraph Paragraph = null!;
        public Run Run = null!;
        public string Text = "";
        public int Index;
    }
    private List<DocParagraph> _docParagraphs = new();
    private DocParagraph? _highlightedParagraph;
    private int _highlightStart;
    private int _highlightLength;
    private Brush _ttsHighlightBrush = Brushes.Transparent;

    // Toast
    private DispatcherTimer? _toastTimer;

    // 实时阅读进度同步（来自手机 / 其他设备）
    private long? _remoteApplyChapterTime;
    private string? _remoteApplyChapterTitle;
    private long? _restoreKeepsTime;

    internal ReaderWindow(Book book, int initialChapterArg)
    {
        InitializeComponent();
        _book = book;
        _initialChapterArg = initialChapterArg;
        Title = string.IsNullOrWhiteSpace(book.name) ? "阅读" : book.name;
        TopBookTitle.Text = book.name;
        ApplyReaderPalette();
        InitSettingsControls();
        _initializing = false;

        _pageNoDescriptor = DependencyPropertyDescriptor.FromProperty(FlowDocumentPageViewer.MasterPageNumberProperty, typeof(FlowDocumentPageViewer));
        _pageCountDescriptor = DependencyPropertyDescriptor.FromProperty(FlowDocumentPageViewer.PageCountProperty, typeof(FlowDocumentPageViewer));
        _pageNoDescriptor?.AddValueChanged(PageViewer, OnPagePropertyChanged);
        _pageCountDescriptor?.AddValueChanged(PageViewer, OnPagePropertyChanged);

        PreviewMouseWheel += OnPreviewMouseWheel;

        _sessionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _sessionTimer.Tick += (_, _) => { if (IsActive && !_chapterFailed) _sessionSeconds++; };
        _sessionTimer.Start();

        Loaded += (_, _) => { FocusReader(); };
        AppServices.Sync.RemoteProgressApplied += OnRemoteProgressApplied;
        Closed += (_, _) =>
        {
            AppServices.Sync.RemoteProgressApplied -= OnRemoteProgressApplied;
            _sessionTimer.Stop();
            DisposeTts();
            _loadCts?.Cancel();
            _imageCts?.Cancel();
            _windowCts.Cancel();
        };
    }

    public static void OpenBook(Book book, int chapterIndex = -1, Window? owner = null)
    {
        var win = new ReaderWindow(book, chapterIndex);
        if (owner != null && owner.IsVisible && !ReferenceEquals(owner, win)) win.Owner = owner;
        win.Show();
        _ = win.LoadInitialAsync();
    }

    private void FocusReader()
    {
        try { PageViewer.Focus(); } catch { }
    }

    // ------------------------------------------------------------------ 初始化加载

    internal async Task LoadInitialAsync()
    {
        _loading = true;
        LoadingText.Text = "正在加载目录…";
        LoadingOverlay.Visibility = Visibility.Visible;
        ErrorPanel.Visibility = Visibility.Collapsed;
        try
        {
            _toc = await AppServices.Library.GetTocAsync(_book);
            if (_toc.Count == 0) throw new InvalidOperationException("目录为空");
            BindChapterList();
            var idx = _initialChapterArg >= 0 ? _initialChapterArg : _book.durChapterIndex;
            idx = Math.Clamp(idx, 0, _toc.Count - 1);
            var restore = _initialChapterArg < 0 ? Math.Clamp(_book.durChapterPos, 0, 1000) : 0;
            _loading = false;
            LoadingOverlay.Visibility = Visibility.Collapsed;
            await LoadChapterAsync(idx, restore, initial: true);
        }
        catch (Exception ex)
        {
            _loading = false;
            ShowError("加载目录失败：\n" + ex.Message);
        }
        finally
        {
            _loading = false;
            LoadingOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void BindChapterList()
    {
        _suppressChapterSelection = true;
        var items = _toc.Select(c => new ChapterItemVm(c, AppServices.Library.IsChapterCached(_book, c.index))).ToList();
        ChapterList.ItemsSource = items;
        TocCountText.Text = $"共 {_toc.Count} 章";
        _suppressChapterSelection = false;
    }

    private void RefreshChapterListCacheIndicators()
    {
        _suppressChapterSelection = true;
        var items = _toc.Select(c => new ChapterItemVm(c, AppServices.Library.IsChapterCached(_book, c.index))).ToList();
        ChapterList.ItemsSource = items;
        SelectCurrentInList();
        _suppressChapterSelection = false;
    }

    private void SelectCurrentInList()
    {
        if (_chapterIndex < 0 || _chapterIndex >= ChapterList.Items.Count) return;
        var prev = _suppressChapterSelection;
        _suppressChapterSelection = true;
        ChapterList.SelectedIndex = _chapterIndex;
        _suppressChapterSelection = prev;
    }

    private void ShowError(string message)
    {
        _chapterFailed = true;
        ErrorText.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
        LoadingOverlay.Visibility = Visibility.Collapsed;
    }

    private void HideError()
    {
        _chapterFailed = false;
        ErrorPanel.Visibility = Visibility.Collapsed;
    }

    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        HideError();
        if (_toc.Count == 0) await LoadInitialAsync();
        else await LoadChapterAsync(Math.Max(0, _chapterIndex), Math.Max(0, _book.durChapterPos));
    }

    private async Task LoadChapterAsync(int index, int restorePermille, bool initial = false)
    {
        if (_toc.Count == 0) return;
        index = Math.Clamp(index, 0, _toc.Count - 1);
        _loadCts?.Cancel();
        _imageCts?.Cancel();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        _imageCts = new CancellationTokenSource();
        _loading = true;
        _pendingRestorePermille = Math.Clamp(restorePermille, 0, 1000);
        var remoteTime = _remoteApplyChapterTime;
        var remoteTitle = _remoteApplyChapterTitle;
        _remoteApplyChapterTime = null;
        _remoteApplyChapterTitle = null;
        _restoreKeepsTime = null;
        if (!initial) LoadingText.Text = "正在加载正文…";
        LoadingOverlay.Visibility = Visibility.Visible;
        ErrorPanel.Visibility = Visibility.Collapsed;
        try
        {
            var chapter = _toc[index];
            var result = await AppServices.Library.GetReadContentAsync(_book, chapter, _toc, cts.Token);
            if (cts.IsCancellationRequested) return;
            // 切换章节前保存上一章进度
            if (_chapterIndex >= 0 && _chapterIndex < _toc.Count && !initial && !remoteTime.HasValue) PersistCurrentProgressToBook();
            _chapterIndex = index;
            _lastResult = result;
            HideError();
            TopChapterTitle.Text = result.title;
            TopBookTitle.Text = _book.name;
            _book.durChapterIndex = index;
            _book.durChapterTitle = remoteTime.HasValue && !string.IsNullOrWhiteSpace(remoteTitle) ? remoteTitle! : result.title;
            _book.durChapterPos = _pendingRestorePermille;
            _book.durChapterTime = remoteTime ?? (initial ? _book.durChapterTime : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            if (remoteTime.HasValue) _restoreKeepsTime = remoteTime;
            else if (initial) _restoreKeepsTime = _book.durChapterTime;
            _book.totalChapterNum = _toc.Count;
            if (_book.isLocal)
            {
                _book.latestChapterTitle = _toc[^1].title;
                _book.latestChapterTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }
            _book.infoHtml = null;
            _book.tocHtml = null;
            SelectCurrentInList();
            UpdateChapterButtons();
            _highlightedParagraph = null;
            RebuildDocument(preservePermille: _pendingRestorePermille);
            if (!_ttsLoadingChapter && _lastTtsProgress?.Sentence != null && _tts != null && _tts.IsActive)
            {
                // 排版重建文档后重新标注当前朗读句
                ApplyTtsHighlight(_lastTtsProgress.Sentence);
            }
            _loading = false;
            LoadingOverlay.Visibility = Visibility.Collapsed;
            if (!initial || _ttsLoadingChapter) AppServices.Store.UpsertBook(_book);
            else AppServices.Store.UpsertBook(_book);
            if (!initial && !remoteTime.HasValue) NotifyLocalBookProgress();
            StartAutoCache();
        }
        catch (OperationCanceledException)
        {
            // 被新的加载取代
            return;
        }
        catch (Exception ex)
        {
            _loading = false;
            LoadingOverlay.Visibility = Visibility.Collapsed;
            ShowError($"加载章节失败：{_toc[Math.Clamp(index, 0, _toc.Count - 1)].title}\n{ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts)) _loading = false;
            if (!initial) LoadingOverlay.Visibility = Visibility.Collapsed;
            UpdateChapterButtons();
        }
    }

    private void PersistCurrentProgressToBook()
    {
        if (_toc.Count == 0 || _chapterIndex < 0 || _chapterIndex >= _toc.Count) return;
        var pct = _restorePending ? _pendingRestorePermille : ComputePercent();
        if (pct >= 0) _book.durChapterPos = pct;
        _book.durChapterIndex = _chapterIndex;
        _book.durChapterTitle = _lastResult?.title ?? _toc[_chapterIndex].title;
        _book.durChapterTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        NotifyLocalBookProgress();
    }

    private void UpdateChapterButtons()
    {
        PrevChapterButton.IsEnabled = _chapterIndex > 0;
        NextChapterButton.IsEnabled = _toc.Count > 0 && _chapterIndex < _toc.Count - 1;
    }

    private void StartAutoCache()
    {
        var s = AppServices.Store.Settings;
        if (!s.readerAutoCache || _book.isLocal || _toc.Count == 0) return;
        var count = Math.Clamp(s.readerCacheNextCount, 0, 20);
        if (count == 0) return;
        var start = _chapterIndex + 1;
        if (start >= _toc.Count) return;
        var toc = _toc;
        var book = _book;
        var token = _windowCts.Token;
        _ = Task.Run(async () =>
        {
            try { await AppServices.Library.CacheChaptersAsync(book, toc, start, count, token); }
            catch { }
        });
    }

    // ------------------------------------------------------------------ 主题调色

    private static Color ParseColor(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(hex.Trim());
            return c;
        }
        catch { return fallback; }
    }

    private static Color Blend(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb(255,
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    private static SolidColorBrush BrushOf(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private void SetRes(string key, Color c) => Resources[key] = BrushOf(c);

    public bool IsNightReadingTheme => _isDarkReader;
    private bool _isDarkReader;

    private void ApplyReaderPalette()
    {
        var s = AppServices.Store.Settings;
        var bg = ParseColor(s.readerBgColor, Color.FromRgb(0xF6, 0xF1, 0xE4));
        var fg = ParseColor(s.readerTextColor, Color.FromRgb(0x2B, 0x26, 0x20));
        var lum = (0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B) / 255.0;
        var dark = lum < 0.45;
        _isDarkReader = dark;
        var accent = dark ? Color.FromRgb(0xE0, 0x90, 0x6A) : Color.FromRgb(0xB5, 0x54, 0x2F);
        SetRes("BgWindow", bg);
        SetRes("BgSurface", dark ? Blend(bg, Colors.White, 0.07) : Blend(bg, Colors.White, 0.62));
        SetRes("BgSurfaceAlt", dark ? Blend(bg, Colors.White, 0.04) : Blend(bg, Colors.White, 0.30));
        SetRes("BgHover", dark ? Blend(bg, Colors.White, 0.12) : Blend(bg, fg, 0.08));
        SetRes("BgSelected", Blend(bg, accent, dark ? 0.24 : 0.16));
        SetRes("BorderSubtle", Blend(bg, fg, dark ? 0.16 : 0.14));
        SetRes("BorderStrong", Blend(bg, fg, dark ? 0.30 : 0.28));
        SetRes("TextPrimary", fg);
        SetRes("TextSecondary", Blend(bg, fg, 0.64));
        SetRes("TextTertiary", Blend(bg, fg, 0.42));
        SetRes("Accent", accent);
        SetRes("AccentHover", dark ? Blend(accent, Colors.White, 0.18) : Blend(accent, Colors.Black, 0.14));
        SetRes("AccentSoft", Blend(bg, accent, dark ? 0.22 : 0.15));
        SetRes("AccentText", dark ? Color.FromRgb(0x1F, 0x17, 0x12) : Colors.White);
        SetRes("Danger", dark ? Color.FromRgb(0xE0, 0x68, 0x5A) : Color.FromRgb(0xC0, 0x39, 0x2B));
        SetRes("DangerSoft", Blend(bg, Color.FromRgb(0xC0, 0x39, 0x2B), 0.16));
        SetRes("Success", dark ? Color.FromRgb(0x5F, 0xBF, 0x92) : Color.FromRgb(0x2E, 0x7D, 0x5B));
        _ttsHighlightBrush = BrushOf(Blend(bg, accent, dark ? 0.38 : 0.28));
    }

    private void RefreshFlowDocumentColors()
    {
        if (_document == null) return;
        _document.Foreground = (Brush)Resources["TextPrimary"];
    }

    // ------------------------------------------------------------------ 文档构建

    private (double lineHeight, double paraSpacing, double indent, bool bold) TypographyMetrics()
    {
        var s = AppServices.Store.Settings;
        var size = s.readerFontSize;
        var lineHeight = size * s.readerLineHeight;
        var paraSpacing = size * s.readerParagraphSpacing;
        var indent = string.IsNullOrEmpty(s.readerIndent) ? 0 : 2 * size;
        return (lineHeight, paraSpacing, indent, s.readerBold);
    }

    private FlowDocument BuildDocument(ReadContentFormatter.FormatResult result)
    {
        var s = AppServices.Store.Settings;
        var (lineHeight, paraSpacing, indent, bold) = TypographyMetrics();
        var fg = (Brush)Resources["TextPrimary"];
        var doc = new FlowDocument
        {
            FontFamily = new FontFamily(string.IsNullOrWhiteSpace(s.readerFontFamily) ? "Microsoft YaHei UI" : s.readerFontFamily),
            FontSize = s.readerFontSize,
            Foreground = fg,
            Background = Brushes.Transparent,
            PagePadding = new Thickness(PaddingH, PaddingV, PaddingH, PaddingV),
            TextAlignment = TextAlignment.Justify,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        };
        var isScroll = s.readerPageMode == "scroll";
        doc.ColumnWidth = isScroll ? 100000 : Math.Max(240, s.readerPageWidth);

        var paragraphs = result.paragraphs.Count > 0 ? result.paragraphs : new List<string> { "本章暂无正文内容。" };
        var imageQueue = new List<(Image img, string src)>();
        var docParagraphs = new List<DocParagraph>();
        foreach (var line in paragraphs)
        {
            var matches = ImgRegex.Matches(line);
            if (matches.Count == 0)
            {
                AddTextParagraph(doc, docParagraphs, line, lineHeight, paraSpacing, indent);
                continue;
            }
            var pos = 0;
            foreach (Match m in matches)
            {
                if (m.Index > pos)
                {
                    var text = line[pos..m.Index];
                    if (!string.IsNullOrWhiteSpace(text)) AddTextParagraph(doc, docParagraphs, text, lineHeight, paraSpacing, indent);
                }
                var src = m.Groups[1].Value;
                AddImageBlock(doc, src, imageQueue, paraSpacing);
                pos = m.Index + m.Length;
            }
            if (pos < line.Length)
            {
                var tail = line[pos..];
                if (!string.IsNullOrWhiteSpace(tail)) AddTextParagraph(doc, docParagraphs, tail, lineHeight, paraSpacing, indent);
            }
        }
        _docParagraphs = docParagraphs;
        _highlightedParagraph = null;

        var gen = ++_restoreGeneration;
        var imageToken = _imageCts?.Token ?? _windowCts.Token;
        foreach (var (img, src) in imageQueue)
        {
            _ = LoadImageAsync(img, src, imageToken);
        }
        return doc;
    }

    private static void AddTextParagraph(FlowDocument doc, List<DocParagraph> list, string text, double lineHeight, double paraSpacing, double indent)
    {
        var run = new Run(text);
        var p = new Paragraph
        {
            Margin = new Thickness(0, 0, 0, paraSpacing),
            TextIndent = indent,
            LineHeight = lineHeight,
        };
        p.Inlines.Add(run);
        doc.Blocks.Add(p);
        list.Add(new DocParagraph { Paragraph = p, Run = run, Text = text, Index = list.Count });
    }

    private static void AddImageBlock(FlowDocument doc, string src, List<(Image img, string src)> queue, double paraSpacing)
    {
        var img = new Image
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxHeight = 620,
            Visibility = Visibility.Collapsed
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var container = new BlockUIContainer(img)
        {
            Margin = new Thickness(0, 4, 0, Math.Max(8, paraSpacing)),
        };
        doc.Blocks.Add(container);
        queue.Add((img, src));
    }

    private async Task LoadImageAsync(Image img, string src, CancellationToken ct)
    {
        try
        {
            var bmp = await ImageLoader.LoadContentImageAsync(src, AppServices.Store, AppServices.Http).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (bmp != null)
                {
                    img.Source = bmp;
                    img.Visibility = Visibility.Visible;
                    if (img.Parent is FrameworkElement fe)
                    {
                        var maxW = Math.Max(200, AppServices.Store.Settings.readerPageWidth);
                        img.MaxWidth = maxW;
                    }
                }
            });
        }
        catch { }
    }

    private void RebuildDocument(int preservePermille)
    {
        if (_lastResult == null) return;
        _pendingRestorePermille = Math.Clamp(preservePermille, 0, 1000);
        var doc = BuildDocument(_lastResult);
        _document = doc;
        var s = AppServices.Store.Settings;
        var isScroll = s.readerPageMode == "scroll";
        if (isScroll)
        {
            PageViewer.Document = null;
            PageViewer.Visibility = Visibility.Collapsed;
            DocScrollViewer.Document = doc;
            DocScrollViewer.Width = s.readerPageWidth + PaddingH * 2;
            DocScrollViewer.Visibility = Visibility.Visible;
            PrevPageButton.IsEnabled = false;
            NextPageButton.IsEnabled = false;
        }
        else
        {
            DocScrollViewer.Document = null;
            DocScrollViewer.Visibility = Visibility.Collapsed;
            PageViewer.Width = s.readerPageWidth + PaddingH * 2;
            PageViewer.Document = doc;
            PageViewer.Visibility = Visibility.Visible;
            PrevPageButton.IsEnabled = true;
            NextPageButton.IsEnabled = true;
        }
        _document = doc;
        if (_lastTtsProgress?.Sentence is { } curSentence && _tts != null && _tts.IsActive)
        {
            ApplyTtsHighlight(curSentence);
        }
        ApplyPendingRestore();
    }

    private void ApplyPendingRestore()
    {
        var gen = ++_restoreGeneration;
        _pendingRestorePermille = Math.Clamp(_pendingRestorePermille, 0, 1000);
        _restorePending = true;
        _restoreTries = 0;
        _restoreTimer?.Stop();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(async () =>
        {
            await Task.Yield();
            if (gen != _restoreGeneration) return;
            TryApplyPendingRestore(gen);
        }));
        _restoreTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(70) };
        _restoreTimer.Tick += (_, _) =>
        {
            if (gen != _restoreGeneration)
            {
                _restoreTimer?.Stop();
                return;
            }
            _restoreTries++;
            TryApplyPendingRestore(gen);
            if (!_restorePending || _restoreTries > 30)
            {
                _restoreTimer?.Stop();
                if (_restorePending) CompletePendingRestore(gen);
            }
        };
        _restoreTimer.Start();
    }

    private void CancelPendingRestore()
    {
        if (!_restorePending && _restoreTimer == null) return;
        _restorePending = false;
        _restoreTimer?.Stop();
        _restoreTimer = null;
        _restoreGeneration++;
    }

    private void TryApplyPendingRestore(int gen)
    {
        if (gen != _restoreGeneration || _document == null || _loading) return;
        var s = AppServices.Store.Settings;
        var permille = Math.Clamp(_pendingRestorePermille, 0, 1000);
        var applied = false;
        _suppressProgress = true;
        try
        {
            if (s.readerPageMode == "scroll")
            {
                EnsureScrollHooked();
                if (_docScroll != null)
                {
                    var max = _docScroll.ScrollableHeight;
                    var target = max * permille / 1000.0;
                    if (max > 0.5 && Math.Abs(_docScroll.VerticalOffset - target) > 2)
                        _docScroll.ScrollToVerticalOffset(target);
                    if (max <= 0.5 && _restoreTries >= 3) applied = true;
                    else if (Math.Abs(_docScroll.VerticalOffset - target) <= 2) applied = true;
                }
            }
            else
            {
                PageViewer.UpdateLayout();
                var count = PageViewer.PageCount;
                if (count > 0)
                {
                    var target = 1 + (int)Math.Round(permille / 1000.0 * (count - 1));
                    target = Math.Clamp(target, 1, count);
                    if (PageViewer.MasterPageNumber != target) PageViewer.GoToPage(target);
                    if (PageViewer.MasterPageNumber == target && (count > 1 || permille == 0 || _restoreTries >= 8))
                        applied = true;
                }
            }
        }
        catch { }
        finally { _suppressProgress = false; }
        if (applied) CompletePendingRestore(gen);
    }

    private void CompletePendingRestore(int gen)
    {
        if (gen != _restoreGeneration) return;
        _restorePending = false;
        _restoreTimer?.Stop();
        _restoreTimer = null;
        _book.durChapterPos = ComputePercent();
        var keepTime = _restoreKeepsTime;
        _restoreKeepsTime = null;
        _book.durChapterTime = keepTime ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _pendingRestorePermille = _book.durChapterPos;
        UpdateProgressUi();
    }

    // ------------------------------------------------------------------ 进度与翻页

    private int ComputePercent()
    {
        if (_document == null) return Math.Clamp(_book.durChapterPos, 0, 1000);
        var s = AppServices.Store.Settings;
        if (s.readerPageMode == "scroll")
        {
            if (_docScroll == null) return _pendingRestorePermille;
            var max = _docScroll.ScrollableHeight;
            return max <= 0.5 ? 1000 : (int)Math.Round(Math.Clamp(_docScroll.VerticalOffset / max, 0, 1) * 1000);
        }
        var count = PageViewer.PageCount;
        var current = PageViewer.MasterPageNumber;
        if (count <= 1) return 0;
        var pageIndex = Math.Clamp(current - 1, 0, count - 1);
        return (int)Math.Round(pageIndex * 1000.0 / (count - 1));
    }

    private void UpdateProgressUi(int? forcedPermille = null)
    {
        var s = AppServices.Store.Settings;
        _suppressSlider = true;
        try
        {
            if (s.readerPageMode == "scroll")
            {
                var pct = forcedPermille ?? ComputePercent();
                ProgressSlider.Minimum = 0;
                ProgressSlider.Maximum = 1000;
                ProgressSlider.TickFrequency = 1;
                ProgressSlider.SmallChange = 25;
                ProgressSlider.LargeChange = 100;
                ProgressSlider.Value = Math.Clamp(pct, 0, 1000);
                ProgressText.Text = $"本章 {pct / 10.0:0}% · 第 {_chapterIndex + 1}/{_toc.Count} 章";
            }
            else
            {
                var count = Math.Max(0, PageViewer.PageCount);
                var current = count > 0 ? Math.Clamp(PageViewer.MasterPageNumber, 1, count) : 1;
                ProgressSlider.Minimum = 0;
                ProgressSlider.Maximum = Math.Max(1, count - 1);
                ProgressSlider.TickFrequency = 1;
                ProgressSlider.SmallChange = 1;
                ProgressSlider.LargeChange = 1;
                ProgressSlider.Value = Math.Clamp(current - 1, 0, (int)Math.Max(1, count - 1));
                var pct = count > 1 ? (current - 1) * 100.0 / (count - 1) : 100;
                ProgressText.Text = count > 0
                    ? $"第 {current}/{count} 页 · 本章 {pct:0}% · 第 {_chapterIndex + 1}/{_toc.Count} 章"
                    : "正在排版…";
            }
        }
        finally
        {
            _suppressSlider = false;
        }
    }

    private void OnPagePropertyChanged(object? sender, EventArgs e)
    {
        if (_suppressProgress || _loading || _document == null || _restorePending) return;
        if (AppServices.Store.Settings.readerPageMode != "page") return;
        var pct = ComputePercent();
        _book.durChapterPos = pct;
        _book.durChapterTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        UpdateProgressUi();
        NotifyLocalBookProgress();
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_suppressProgress || _loading || _document == null || _restorePending) return;
        if (AppServices.Store.Settings.readerPageMode != "scroll") return;
        var pct = ComputePercent();
        _book.durChapterPos = pct;
        _book.durChapterTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        UpdateProgressUi();
        NotifyLocalBookProgress();
    }

    private void EnsureScrollHooked()
    {
        if (DocScrollViewer.Visibility != Visibility.Visible) return;
        if (_docScroll == null)
        {
            _docScroll = UiUtil.FindVisualChildren<ScrollViewer>(DocScrollViewer).FirstOrDefault();
            if (_docScroll != null && !_scrollHooked)
            {
                _docScroll.ScrollChanged += OnScrollChanged;
                _scrollHooked = true;
            }
        }
    }

    private void ProgressSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSlider || _initializing || _loading || _document == null || _restorePending) return;
        var s = AppServices.Store.Settings;
        if (s.readerPageMode == "scroll")
        {
            EnsureScrollHooked();
            if (_docScroll == null) return;
            var pct = (int)Math.Clamp(e.NewValue, 0, 1000);
            _suppressProgress = true;
            _docScroll.ScrollToVerticalOffset(_docScroll.ScrollableHeight * pct / 1000.0);
            _suppressProgress = false;
            _book.durChapterPos = pct;
            _book.durChapterTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            UpdateProgressUi(pct);
            NotifyLocalBookProgress();
        }
        else
        {
            var target = 1 + (int)Math.Round(e.NewValue);
            if (target < 1 || target > PageViewer.PageCount) return;
            if (target == PageViewer.MasterPageNumber) return;
            _suppressProgress = true;
            PageViewer.GoToPage(target);
            _suppressProgress = false;
            var pct = ComputePercent();
            _book.durChapterPos = pct;
            _book.durChapterTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            UpdateProgressUi();
            NotifyLocalBookProgress();
        }
    }

    private void PrevPage_Click(object sender, RoutedEventArgs e) => PrevPage();
    private void NextPage_Click(object sender, RoutedEventArgs e) => NextPage();

    private async void PrevPage()
    {
        if (_loading || _document == null) return;
        CancelPendingRestore();
        var s = AppServices.Store.Settings;
        if (s.readerPageMode == "scroll")
        {
            EnsureScrollHooked();
            if (_docScroll != null)
            {
                var viewport = _docScroll.ViewportHeight > 1 ? _docScroll.ViewportHeight : 500;
                if (_docScroll.VerticalOffset <= 1 && _chapterIndex > 0)
                    await GoChapterAsync(_chapterIndex - 1, 1000);
                else
                    _docScroll.ScrollToVerticalOffset(Math.Max(0, _docScroll.VerticalOffset - viewport * 0.85));
            }
            return;
        }
        if (PageViewer.CanGoToPreviousPage)
        {
            PageViewer.PreviousPage();
        }
        else if (_chapterIndex > 0)
        {
            await GoChapterAsync(_chapterIndex - 1, 1000);
        }
        else
        {
            ReaderToast("已经是第一章");
        }
    }

    private async void NextPage()
    {
        if (_loading || _document == null) return;
        CancelPendingRestore();
        var s = AppServices.Store.Settings;
        if (s.readerPageMode == "scroll")
        {
            EnsureScrollHooked();
            if (_docScroll != null)
            {
                var viewport = _docScroll.ViewportHeight > 1 ? _docScroll.ViewportHeight : 500;
                var atEnd = _docScroll.ScrollableHeight <= 0.5 || _docScroll.VerticalOffset >= _docScroll.ScrollableHeight - 2;
                if (atEnd)
                {
                    if (_chapterIndex < _toc.Count - 1) await GoChapterAsync(_chapterIndex + 1, 0);
                    else ReaderToast("已经是最后一章");
                }
                else
                {
                    _docScroll.ScrollToVerticalOffset(Math.Min(_docScroll.ScrollableHeight, _docScroll.VerticalOffset + viewport * 0.85));
                }
            }
            return;
        }
        if (PageViewer.CanGoToNextPage)
        {
            PageViewer.NextPage();
        }
        else if (_chapterIndex < _toc.Count - 1)
        {
            await GoChapterAsync(_chapterIndex + 1, 0);
        }
        else
        {
            ReaderToast("已经是最后一章");
        }
    }

    private async Task GoChapterAsync(int index, int restorePermille)
    {
        if (index < 0 || index >= _toc.Count) return;
        var keepTts = _tts != null && _tts.IsActive;
        if (keepTts) { _tts!.Stop(); _lastTtsProgress = null; ClearTtsHighlight(); }
        PersistCurrentProgressToBook();
        AppServices.Store.UpsertBook(_book);
        await LoadChapterAsync(index, restorePermille);
        if (keepTts && !_chapterFailed) StartTtsAtPercent(restorePermille);
        FocusReader();
    }

    private async void PrevChapter_Click(object sender, RoutedEventArgs e)
    {
        if (_chapterIndex > 0) await GoChapterAsync(_chapterIndex - 1, 0);
        else ReaderToast("已经是第一章");
    }

    private async void NextChapter_Click(object sender, RoutedEventArgs e)
    {
        if (_chapterIndex < _toc.Count - 1) await GoChapterAsync(_chapterIndex + 1, 0);
        else ReaderToast("已经是最后一章");
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var s = AppServices.Store.Settings;
        if (s.readerPageMode != "page") return;
        if (e.Delta < 0) NextPage();
        else if (e.Delta > 0) PrevPage();
        e.Handled = true;
    }

    // ------------------------------------------------------------------ 顶栏/窗口

    private void TopBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && IsInteractive(d)) return;
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private static bool IsInteractive(DependencyObject d)
    {
        var cur = d;
        while (cur != null && cur is not Window)
        {
            if (cur is ButtonBase or TextBoxBase) return true;
            cur = cur is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(cur) : LogicalTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void ToggleMaximize()
    {
        if (_fullscreen) return;
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void WindowMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void WindowMaximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void Window_StateChanged(object sender, EventArgs e)
    {
        MaxIcon.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    private void WindowClose_Click(object sender, RoutedEventArgs e) => Close();

    private void CloseReader_Click(object sender, RoutedEventArgs e) => Close();

    private void TopBar_SizeChanged(object sender, SizeChangedEventArgs e) { }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var focused = Keyboard.FocusedElement;
        if (focused is TextBox)
        {
            if (e.Key == Key.Escape)
            {
                FocusReader();
                e.Handled = true;
            }
            return;
        }
        if (ReaderMenuOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape || e.Key == Key.M) { CloseReaderMenu(); e.Handled = true; }
            return;
        }
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        switch (e.Key)
        {
            case Key.M:
                if (!ctrl) { ToggleReaderMenu(); e.Handled = true; }
                break;
            case Key.Escape:
                if (_fullscreen) ToggleFullscreen();
                else if (TocPanel.Visibility == Visibility.Visible || SettingsPanel.Visibility == Visibility.Visible) CloseDrawers();
                else Close();
                e.Handled = true;
                break;
            case Key.F11:
                ToggleFullscreen();
                e.Handled = true;
                break;
            case Key.Left:
            case Key.PageUp:
                PrevPage();
                e.Handled = true;
                break;
            case Key.Right:
            case Key.PageDown:
                NextPage();
                e.Handled = true;
                break;
            case Key.Space:
                if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift) PrevPage(); else NextPage();
                e.Handled = true;
                break;
            case Key.Up:
                if (AppServices.Store.Settings.readerPageMode == "scroll")
                {
                    EnsureScrollHooked();
                    _docScroll?.ScrollToVerticalOffset(Math.Max(0, (_docScroll.VerticalOffset) - 90));
                }
                else if (_chapterIndex > 0) { _ = GoChapterAsync(_chapterIndex - 1, 0); }
                e.Handled = true;
                break;
            case Key.Down:
                if (AppServices.Store.Settings.readerPageMode == "scroll")
                {
                    EnsureScrollHooked();
                    if (_docScroll != null) _docScroll.ScrollToVerticalOffset(Math.Min(_docScroll.ScrollableHeight, _docScroll.VerticalOffset + 90));
                }
                else if (_chapterIndex < _toc.Count - 1) { _ = GoChapterAsync(_chapterIndex + 1, 0); }
                e.Handled = true;
                break;
            case Key.Home:
                if (AppServices.Store.Settings.readerPageMode == "scroll") { EnsureScrollHooked(); _docScroll?.ScrollToTop(); }
                else if (PageViewer.PageCount > 0) PageViewer.GoToPage(1);
                e.Handled = true;
                break;
            case Key.End:
                if (AppServices.Store.Settings.readerPageMode == "scroll") { EnsureScrollHooked(); _docScroll?.ScrollToBottom(); }
                else if (PageViewer.PageCount > 0) PageViewer.GoToPage(PageViewer.PageCount);
                e.Handled = true;
                break;
            case Key.OemPlus:
            case Key.Add:
                AdjustFontSize(+1);
                e.Handled = true;
                break;
            case Key.OemMinus:
            case Key.Subtract:
                AdjustFontSize(-1);
                e.Handled = true;
                break;
            case Key.B:
                if (!ctrl) ToggleBookmark();
                e.Handled = true;
                break;
            case Key.T:
                if (!ctrl) TtsToggle_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.OemOpenBrackets:
                if (_chapterIndex > 0) { _ = GoChapterAsync(_chapterIndex - 1, 0); }
                e.Handled = true;
                break;
            case Key.OemCloseBrackets:
                if (_chapterIndex < _toc.Count - 1) { _ = GoChapterAsync(_chapterIndex + 1, 0); }
                e.Handled = true;
                break;
        }
    }

    private void AdjustFontSize(int delta)
    {
        var s = AppServices.Store.Settings;
        var newSize = Math.Clamp(s.readerFontSize + delta, 14, 38);
        if (Math.Abs(newSize - s.readerFontSize) < 0.01) return;
        s.readerFontSize = newSize;
        AppServices.Store.SaveSettings();
        _initializing = true;
        FontSizeSlider.Value = newSize;
        FontSizeValue.Text = $"{newSize:0} px";
        _initializing = false;
        ApplyTypographyChange();
        ReaderToast($"字号 {newSize:0}");
    }

    // ------------------------------------------------------------------ 目录

    private void ToggleToc_Click(object sender, RoutedEventArgs e)
    {
        var open = TocPanel.Visibility != Visibility.Visible;
        CloseDrawers();
        if (open)
        {
            RefreshChapterListCacheIndicators();
            TocPanel.Visibility = Visibility.Visible;
            SelectCurrentInList();
            if (_chapterIndex >= 0 && _chapterIndex < ChapterList.Items.Count)
                ChapterList.ScrollIntoView(ChapterList.Items[_chapterIndex]);
        }
    }

    private void ToggleSettings_Click(object sender, RoutedEventArgs e)
    {
        var open = SettingsPanel.Visibility != Visibility.Visible;
        CloseDrawers();
        if (open)
        {
            UpdateSettingsUiFromSettings();
            SettingsPanel.Visibility = Visibility.Visible;
        }
    }

    private void CloseDrawers_Click(object sender, RoutedEventArgs e) => CloseDrawers();

    private void CloseDrawers()
    {
        TocPanel.Visibility = Visibility.Collapsed;
        SettingsPanel.Visibility = Visibility.Collapsed;
    }

    private void TocSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var keyword = TocSearchBox.Text?.Trim() ?? "";
        _suppressChapterSelection = true;
        IEnumerable<ChapterItemVm> src;
        if (keyword.Length == 0)
        {
            src = _toc.Select(c => new ChapterItemVm(c, AppServices.Library.IsChapterCached(_book, c.index)));
        }
        else
        {
            var numeric = int.TryParse(keyword, out var num);
            src = _toc.Where(c => c.title.Contains(keyword, StringComparison.OrdinalIgnoreCase) || (numeric && c.index + 1 == num))
                .Select(c => new ChapterItemVm(c, AppServices.Library.IsChapterCached(_book, c.index)));
        }
        ChapterList.ItemsSource = src.ToList();
        TocCountText.Text = keyword.Length == 0 ? $"共 {_toc.Count} 章" : $"匹配 {ChapterList.Items.Count} / {_toc.Count} 章";
        SelectCurrentInList();
        _suppressChapterSelection = false;
    }

    private async void ChapterList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressChapterSelection || _toc.Count == 0) return;
        if (ChapterList.SelectedItem is not ChapterItemVm vm) return;
        var target = vm.Chapter.index;
        if (target == _chapterIndex) return;
        CloseDrawers();
        await GoChapterAsync(target, 0);
    }

    // ------------------------------------------------------------------ 书签

    private void BookmarkToggle_Click(object sender, RoutedEventArgs e) => ToggleBookmark();

    private void ToggleBookmark_Handler()
    {
        if (_toc.Count == 0 || _chapterIndex < 0) return;
        var percent = ComputePercent();
        var existing = AppServices.Store.GetBookmarks(_book.bookUrl)
            .FirstOrDefault(b => b.chapterIndex == _chapterIndex && Math.Abs(b.position - percent) <= 25);
        if (existing != null)
        {
            AppServices.Store.RemoveBookmark(existing.id);
            ReaderToast("已移除本章书签");
            return;
        }
        var excerpt = _lastResult?.paragraphs.FirstOrDefault(p => !string.IsNullOrWhiteSpace(ImgRegex.Replace(p, ""))) ?? "";
        excerpt = ImgRegex.Replace(excerpt, "").Trim();
        if (excerpt.Length > 60) excerpt = excerpt[..60] + "…";
        AppServices.Store.AddBookmark(new Bookmark
        {
            bookUrl = _book.bookUrl,
            chapterIndex = _chapterIndex,
            chapterTitle = _lastResult?.title ?? _toc[_chapterIndex].title,
            position = percent,
            excerpt = excerpt
        });
        ReaderToast("已添加书签");
    }

    private void ToggleBookmark()
    {
        ToggleBookmark_Handler();
    }

    private void BookmarkList_Click(object sender, RoutedEventArgs e)
    {
        var win = new BookmarksWindow(_book) { Owner = this };
        win.JumpRequested += async (chapterIndex, position) =>
        {
            win.Close();
            CloseDrawers();
            await GoChapterAsync(chapterIndex, position);
        };
        win.ShowDialog();
    }

    // ------------------------------------------------------------------ 全屏

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private Rect GetMonitorRectDips()
    {
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var mon = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(mon, ref info))
            {
                var source = PresentationSource.FromVisual(this);
                var m = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
                var tl = m.Transform(new Point(info.rcMonitor.Left, info.rcMonitor.Top));
                var br = m.Transform(new Point(info.rcMonitor.Right, info.rcMonitor.Bottom));
                return new Rect(tl, br);
            }
        }
        catch { }
        return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
    }

    private void ToggleFullscreen_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void ToggleFullscreen()
    {
        if (!_fullscreen)
        {
            _savedState = WindowState;
            _savedLeft = Left; _savedTop = Top; _savedWidth = Width; _savedHeight = Height;
            _fullscreen = true;
            if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
            var r = GetMonitorRectDips();
            Left = r.Left; Top = r.Top; Width = r.Width; Height = r.Height;
            Topmost = true;
            FullscreenIcon.Text = "\uE73F";
        }
        else
        {
            _fullscreen = false;
            Topmost = false;
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
            Left = _savedLeft; Top = _savedTop; Width = _savedWidth; Height = _savedHeight;
            WindowState = _savedState;
            MaxIcon.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
            FullscreenIcon.Text = "\uE740";
        }
    }

    // ------------------------------------------------------------------ 设置面板

    private void InitSettingsControls()
    {
        FontCombo.Items.Clear();
        var fonts = Fonts.SystemFontFamilies.Select(f => f.Source).Distinct().OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase).ToList();
        foreach (var f in fonts) FontCombo.Items.Add(f);
        // 主题预设
        var s = AppServices.Store.Settings;
        ThemePresetPanel.Children.Clear();
        foreach (var p in Presets)
        {
            var bg = ParseColor(p.Bg, Colors.White);
            var rb = new RadioButton
            {
                Style = (Style)FindResource("Chip"),
                GroupName = "ReaderTheme",
                Tag = p.Id,
                Margin = new Thickness(0, 0, 7, 8),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = new SolidColorBrush(bg), BorderBrush = (Brush)FindResource("BorderStrong"), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 6, 0) },
                        new TextBlock { Text = p.Name, VerticalAlignment = VerticalAlignment.Center }
                    }
                }
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(rb, "ReaderTheme_" + p.Id);
            rb.Checked += ThemePreset_Checked;
            ThemePresetPanel.Children.Add(rb);
        }
        UpdateSettingsUiFromSettings();
    }

    private void UpdateSettingsUiFromSettings()
    {
        var s = AppServices.Store.Settings;
        _initializing = true;
        try
        {
            FontSizeSlider.Value = Math.Clamp(s.readerFontSize, FontSizeSlider.Minimum, FontSizeSlider.Maximum);
            LineHeightSlider.Value = Math.Clamp(s.readerLineHeight, LineHeightSlider.Minimum, LineHeightSlider.Maximum);
            ParaSpacingSlider.Value = Math.Clamp(s.readerParagraphSpacing, ParaSpacingSlider.Minimum, ParaSpacingSlider.Maximum);
            PageWidthSlider.Value = Math.Clamp(s.readerPageWidth, PageWidthSlider.Minimum, PageWidthSlider.Maximum);
            FontSizeValue.Text = $"{s.readerFontSize:0} px";
            LineHeightValue.Text = $"{s.readerLineHeight:0.00} 倍";
            ParaSpacingValue.Text = $"{s.readerParagraphSpacing:0.0} 字";
            PageWidthValue.Text = $"{s.readerPageWidth:0} px";
            IndentCheck.IsChecked = !string.IsNullOrEmpty(s.readerIndent);
            BoldCheck.IsChecked = s.readerBold;
            AutoCacheCheck.IsChecked = s.readerAutoCache;
            ShowStatusCheck.IsChecked = s.readerShowStatusBar;
            PageModeRadio.IsChecked = s.readerPageMode != "scroll";
            ScrollModeRadio.IsChecked = s.readerPageMode == "scroll";
            var fontIndex = FontCombo.Items.IndexOf(s.readerFontFamily);
            FontCombo.SelectedIndex = fontIndex >= 0 ? fontIndex : 0;
            ConvertCombo.SelectedIndex = Math.Clamp(s.chineseConvert, 0, 2);
            BgColorBox.Text = s.readerBgColor;
            FgColorBox.Text = s.readerTextColor;
            foreach (var child in ThemePresetPanel.Children.OfType<RadioButton>())
                child.IsChecked = (child.Tag as string) == s.readerTheme;

            // 朗读（HTTP TTS）
            TtsSourceCombo.Items.Clear();
            var ttsSources = AppServices.Store.HttpTtsSources.Where(x => x.enabled && !string.IsNullOrWhiteSpace(x.url))
                .OrderBy(x => x.customOrder).ThenBy(x => x.id).ToList();
            var selectedIndex = -1;
            for (var i = 0; i < ttsSources.Count; i++)
            {
                TtsSourceCombo.Items.Add(new ComboBoxItem { Content = ttsSources[i].displayName, Tag = ttsSources[i].id });
                if (ttsSources[i].id == s.ttsSourceId) selectedIndex = i;
            }
            if (ttsSources.Count == 0)
            {
                TtsSourceCombo.Items.Add(new ComboBoxItem { Content = "（未配置服务，请到 设置 → 朗读 添加）", Tag = 0L });
                selectedIndex = 0;
                TtsSourceHint.Text = "尚未配置 HTTP TTS 服务，点击朗读按钮会提示。";
            }
            else
            {
                if (selectedIndex < 0) selectedIndex = 0;
                TtsSourceHint.Text = $"共 {ttsSources.Count} 个可用服务 · 模板变量 {{speakText}} / {{speakSpeed}}";
            }
            TtsSourceCombo.SelectedIndex = selectedIndex;
            TtsRateSlider.Value = Math.Clamp(s.ttsRate, -5, 5);
            TtsRateValue.Text = FormatTtsRate(s.ttsRate);
            TtsVolumeSlider.Value = Math.Clamp(s.ttsVolume, 0, 100);
            TtsVolumeValue.Text = $"{s.ttsVolume}%";
            TtsPrefetchSlider.Value = Math.Clamp(s.ttsPrefetch, 0, 5);
            TtsPrefetchValue.Text = $"{s.ttsPrefetch} 句";
            TtsAutoNextCheck.IsChecked = s.ttsAutoNext;
            TtsHighlightCheck.IsChecked = s.ttsHighlight;
            TtsFollowCheck.IsChecked = s.ttsFollow;
        }
        catch { }
        finally { _initializing = false; }
    }

    private void ApplyTypographyChange()
    {
        if (_lastResult == null) return;
        var pct = _suppressProgress ? _pendingRestorePermille : ComputePercent();
        RefreshFlowDocumentColors();
        RebuildDocument(pct);
        ReaderToast("排版已更新");
    }

    private void ThemePreset_Checked(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        if (sender is not RadioButton rb || rb.Tag is not string id) return;
        var p = Presets.FirstOrDefault(x => x.Id == id);
        if (p == null) return;
        var s = AppServices.Store.Settings;
        s.readerTheme = p.Id;
        s.readerBgColor = p.Bg;
        s.readerTextColor = p.Fg;
        AppServices.Store.SaveSettings();
        ReapplyPaletteAndTypo();
    }

    private void ApplyCustomColors_Click(object sender, RoutedEventArgs e)
    {
        var bgText = BgColorBox.Text?.Trim() ?? "";
        var fgText = FgColorBox.Text?.Trim() ?? "";
        try
        {
            var bg = (Color)ColorConverter.ConvertFromString(bgText);
            var fg = (Color)ColorConverter.ConvertFromString(fgText);
            var s = AppServices.Store.Settings;
            s.readerTheme = "custom";
            s.readerBgColor = ToHex(bg);
            s.readerTextColor = ToHex(fg);
            AppServices.Store.SaveSettings();
            ReapplyPaletteAndTypo();
        }
        catch
        {
            ReaderToast("颜色格式无效，请输入如 #F6F1E4 的十六进制颜色");
        }
    }

    private void ReapplyPaletteAndTypo()
    {
        var pct = _suppressProgress ? _pendingRestorePermille : ComputePercent();
        ApplyReaderPalette();
        var s = AppServices.Store.Settings;
        _initializing = true;
        BgColorBox.Text = s.readerBgColor;
        FgColorBox.Text = s.readerTextColor;
        foreach (var child in ThemePresetPanel.Children.OfType<RadioButton>())
            child.IsChecked = (child.Tag as string) == s.readerTheme;
        _initializing = false;
        if (_lastResult == null)
        {
            UpdateProgressUi();
            return;
        }
        var doc = BuildDocument(_lastResult);
        _document = doc;
        var isScroll = s.readerPageMode == "scroll";
        if (isScroll) DocScrollViewer.Document = doc; else PageViewer.Document = doc;
        RebuildDocument(pct);
    }

    private void FontSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { }

    private void TypographySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing || !IsLoaded) return;
        var s = AppServices.Store.Settings;
        s.readerFontSize = FontSizeSlider.Value;
        s.readerLineHeight = LineHeightSlider.Value;
        s.readerParagraphSpacing = ParaSpacingSlider.Value;
        s.readerPageWidth = PageWidthSlider.Value;
        FontSizeValue.Text = $"{s.readerFontSize:0} px";
        LineHeightValue.Text = $"{s.readerLineHeight:0.00} 倍";
        ParaSpacingValue.Text = $"{s.readerParagraphSpacing:0.0} 字";
        PageWidthValue.Text = $"{s.readerPageWidth:0} px";
        AppServices.Store.SaveSettings();
        ApplyTypographyChange();
    }

    private void OptionCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_initializing || !IsLoaded) return;
        var s = AppServices.Store.Settings;
        s.readerIndent = IndentCheck.IsChecked == true ? "　　" : "";
        s.readerBold = BoldCheck.IsChecked == true;
        s.readerAutoCache = AutoCacheCheck.IsChecked == true;
        s.readerShowStatusBar = ShowStatusCheck.IsChecked == true;
        AppServices.Store.SaveSettings();
        ApplyTypographyChange();
    }

    private void PageMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_initializing || !IsLoaded) return;
        var mode = ScrollModeRadio.IsChecked == true ? "scroll" : "page";
        var s = AppServices.Store.Settings;
        if (s.readerPageMode == mode) return;
        var pct = ComputePercent();
        s.readerPageMode = mode;
        AppServices.Store.SaveSettings();
        RebuildDocument(pct);
        ReaderToast(mode == "scroll" ? "已切换为上下滚动" : "已切换为仿真翻页");
    }

    private void FontCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || !IsLoaded || FontCombo.SelectedItem is not string font) return;
        AppServices.Store.Settings.readerFontFamily = font;
        AppServices.Store.SaveSettings();
        ApplyTypographyChange();
    }

    private void ConvertCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || !IsLoaded || ConvertCombo.SelectedItem is not ComboBoxItem item) return;
        if (!int.TryParse(item.Tag as string, out var val)) return;
        if (AppServices.Store.Settings.chineseConvert == val) return;
        AppServices.Store.Settings.chineseConvert = val;
        AppServices.Store.SaveSettings();
        _ = ReloadCurrentChapterForConvertAsync();
    }

    private async Task ReloadCurrentChapterForConvertAsync()
    {
        if (_toc.Count == 0 || _chapterIndex < 0) return;
        var idx = _chapterIndex;
        var pct = ComputePercent();
        await LoadChapterAsync(idx, pct);
        ReaderToast(ConvertCombo.SelectedIndex switch { 1 => "已启用繁体转简体", 2 => "已启用简体转繁体", _ => "已关闭简繁转换" });
    }

    private void ResetReaderSettings_Click(object sender, RoutedEventArgs e)
    {
        var s = AppServices.Store.Settings;
        var d = new AppSettings();
        s.readerTheme = d.readerTheme;
        s.readerBgColor = d.readerBgColor;
        s.readerTextColor = d.readerTextColor;
        s.readerFontFamily = d.readerFontFamily;
        s.readerFontSize = d.readerFontSize;
        s.readerLineHeight = d.readerLineHeight;
        s.readerParagraphSpacing = d.readerParagraphSpacing;
        s.readerBold = d.readerBold;
        s.readerIndent = d.readerIndent;
        s.readerPageMode = d.readerPageMode;
        s.readerPageWidth = d.readerPageWidth;
        s.readerAutoCache = d.readerAutoCache;
        s.chineseConvert = d.chineseConvert;
        s.ttsRate = d.ttsRate;
        s.ttsVolume = d.ttsVolume;
        s.ttsAutoNext = d.ttsAutoNext;
        s.ttsHighlight = d.ttsHighlight;
        s.ttsFollow = d.ttsFollow;
        s.ttsPrefetch = d.ttsPrefetch;
        AppServices.Store.SaveSettings();
        _tts?.UpdateSpeed(CurrentSpeakSpeed());
        _tts?.UpdateVolume(s.ttsVolume);
        _tts?.UpdateAutoNext(s.ttsAutoNext);
        _tts?.UpdatePrefetch(s.ttsPrefetch);
        ApplyReaderPalette();
        UpdateSettingsUiFromSettings();
        ApplyTypographyChange();
        ReaderToast("已恢复默认阅读设置");
    }

    private void TtsSourceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || !IsLoaded || TtsSourceCombo.SelectedItem is not ComboBoxItem item) return;
        if (item.Tag is not long id || id == 0) return;
        var s = AppServices.Store.Settings;
        if (s.ttsSourceId == id) return;
        s.ttsSourceId = id;
        AppServices.Store.SaveSettings();
        if (_tts != null && _tts.IsActive)
        {
            var pct = ComputePercent();
            StopTts();
            StartTtsAtPercent(pct);
            ReaderToast("已切换朗读服务：" + item.Content);
        }
    }

    private void TtsRateSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing) return;
        var s = AppServices.Store.Settings;
        s.ttsRate = (int)Math.Round(TtsRateSlider.Value);
        TtsRateValue.Text = FormatTtsRate(s.ttsRate);
        AppServices.Store.SaveSettings();
        _tts?.UpdateSpeed(CurrentSpeakSpeed());
        if (IsLoaded) UpdateTtsUi();
    }

    private void TtsVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing) return;
        var s = AppServices.Store.Settings;
        s.ttsVolume = (int)Math.Round(TtsVolumeSlider.Value);
        TtsVolumeValue.Text = $"{s.ttsVolume}%";
        AppServices.Store.SaveSettings();
        _tts?.UpdateVolume(s.ttsVolume);
    }

    private void TtsPrefetchSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing) return;
        var s = AppServices.Store.Settings;
        s.ttsPrefetch = (int)Math.Round(TtsPrefetchSlider.Value);
        TtsPrefetchValue.Text = $"{s.ttsPrefetch} 句";
        AppServices.Store.SaveSettings();
        _tts?.UpdatePrefetch(s.ttsPrefetch);
    }

    private void TtsOption_Click(object sender, RoutedEventArgs e)
    {
        if (_initializing || !IsLoaded) return;
        var s = AppServices.Store.Settings;
        s.ttsAutoNext = TtsAutoNextCheck.IsChecked == true;
        s.ttsHighlight = TtsHighlightCheck.IsChecked == true;
        s.ttsFollow = TtsFollowCheck.IsChecked == true;
        AppServices.Store.SaveSettings();
        _tts?.UpdateAutoNext(s.ttsAutoNext);
        if (!s.ttsHighlight) ClearTtsHighlight();
        else if (_tts != null && _tts.IsActive && _lastTtsProgress?.Sentence is { } sentence) ApplyTtsHighlight(sentence);
    }

    // ------------------------------------------------------------------ 朗读（HTTP TTS 服务）

    private void EnsureTtsController()
    {
        if (_tts != null) return;
        _audioPlayback = AppServices.CreateAudioPlayback();
        _tts = new TtsPlaybackController(AppServices.Tts, _audioPlayback);
        _tts.ProgressChanged += OnTtsProgressChanged;
        _tts.StateChanged += OnTtsStateChanged;
        _tts.Notice += OnTtsNotice;
    }

    private void DisposeTts()
    {
        var c = _tts;
        _tts = null;
        if (c != null)
        {
            c.ProgressChanged -= OnTtsProgressChanged;
            c.StateChanged -= OnTtsStateChanged;
            c.Notice -= OnTtsNotice;
            try { c.Stop(); } catch { }
            try { c.Dispose(); } catch { }
        }
        _audioPlayback = null;
        _lastTtsProgress = null;
        ClearTtsHighlight();
    }

    private HttpTtsSource? ResolveTtsSource()
    {
        var enabled = AppServices.Store.HttpTtsSources.Where(x => x.enabled && !string.IsNullOrWhiteSpace(x.url)).OrderBy(x => x.customOrder).ThenBy(x => x.id).ToList();
        if (enabled.Count == 0) return null;
        var id = AppServices.Store.Settings.ttsSourceId;
        return enabled.FirstOrDefault(x => x.id == id) ?? enabled[0];
    }

    private static double CurrentSpeakSpeed() => 5 + Math.Clamp(AppServices.Store.Settings.ttsRate, -5, 5);

    private TtsPlaybackOptions BuildTtsOptions() => new()
    {
        Speed = CurrentSpeakSpeed(),
        Volume = Math.Clamp(AppServices.Store.Settings.ttsVolume, 0, 100),
        AutoNextChapter = AppServices.Store.Settings.ttsAutoNext,
        PrefetchCount = Math.Clamp(AppServices.Store.Settings.ttsPrefetch, 0, 5),
        SleepAfter = _ttsSleep,
        MaxRetries = 1
    };

    private TtsChapterQueue BuildTtsQueue(string chapterTitle)
    {
        return TtsTextSplitter.BuildChapter(_docParagraphs.Select(p => p.Text).ToList(), chapterTitle);
    }

    private int FindTtsStartSentence(TtsChapterQueue queue, int permille)
    {
        if (queue.Sentences.Count == 0) return 0;
        permille = Math.Clamp(permille, 0, 1000);
        if (permille <= 0) return 0;
        if (permille >= 1000) return queue.Sentences.Count - 1;
        long total = 0;
        foreach (var p in _docParagraphs) total += p.Text.Length + 1;
        if (total <= 0) return 0;
        var target = total * permille / 1000.0;
        long runningBase = 0;
        var paraStart = new Dictionary<int, long>();
        for (var i = 0; i < _docParagraphs.Count; i++) { paraStart[i] = runningBase; runningBase += _docParagraphs[i].Text.Length + 1; }
        for (var i = 0; i < queue.Sentences.Count; i++)
        {
            var s = queue.Sentences[i];
            var off = (paraStart.TryGetValue(s.ParagraphIndex, out var b) ? b : 0) + s.Start + s.Length / 2.0;
            if (off >= target) return i;
        }
        return queue.Sentences.Count - 1;
    }

    private void StartTtsAtPercent(int permille, bool announceErrors = true)
    {
        if (_docParagraphs.Count == 0 || _lastResult == null) { if (announceErrors) ReaderToast("正文尚未加载完成"); return; }
        var source = ResolveTtsSource();
        if (source == null)
        {
            if (announceErrors) ReaderToast("尚未配置 HTTP TTS 服务：请在“设置 → 朗读”中添加服务");
            return;
        }
        var queue = BuildTtsQueue(_lastResult.title);
        if (queue.Sentences.Count == 0) { if (announceErrors) ReaderToast("本章没有可朗读的文本"); return; }
        var start = FindTtsStartSentence(queue, permille);
        EnsureTtsController();
        _lastTtsProgress = null;
        ClearTtsHighlight();
        _tts!.Start(queue, start, source, BuildTtsOptions(), LoadNextChapterForTtsAsync);
        UpdateTtsUi();
    }

    private async Task<TtsChapterQueue?> LoadNextChapterForTtsAsync(CancellationToken ct)
    {
        if (_chapterIndex + 1 >= _toc.Count) return null;
        var next = _chapterIndex + 1;
        _ttsLoadingChapter = true;
        try
        {
            await LoadChapterAsync(next, 0);
            if (ct.IsCancellationRequested || _chapterFailed || _chapterIndex != next) return null;
            return BuildTtsQueue(_lastResult?.title ?? _toc[next].title);
        }
        finally { _ttsLoadingChapter = false; }
    }

    private void TtsToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_tts != null && _tts.IsActive)
        {
            _tts.TogglePause();
            UpdateTtsUi();
        }
        else
        {
            var pct = _lastResult == null ? 0 : ComputePercent();
            StartTtsAtPercent(pct);
        }
    }

    private void TtsPauseResume_Click(object sender, RoutedEventArgs e)
    {
        if (_tts == null || !_tts.IsActive) return;
        _tts.TogglePause();
        UpdateTtsUi();
    }

    private void TtsStop_Click(object sender, RoutedEventArgs e)
    {
        StopTts();
        ReaderToast("已停止朗读");
    }

    private void StopTts()
    {
        if (_tts == null) return;
        _tts.Stop();
        _lastTtsProgress = null;
        ClearTtsHighlight();
        UpdateTtsUi();
    }

    private void TtsPrevSentence_Click(object sender, RoutedEventArgs e)
    {
        if (_tts == null || !_tts.IsActive) return;
        _tts.Previous();
    }

    private void TtsNextSentence_Click(object sender, RoutedEventArgs e)
    {
        if (_tts == null || !_tts.IsActive) return;
        _tts.Next();
    }

    private async void TtsNextChapter_Click(object sender, RoutedEventArgs e)
    {
        if (_chapterIndex < _toc.Count - 1) await GoChapterAsync(_chapterIndex + 1, 0);
        else ReaderToast("已经是最后一章");
    }

    private void TtsSleep_Click(object sender, RoutedEventArgs e)
    {
        CycleTtsSleep();
        UpdateTtsUi();
    }

    private void CycleTtsSleep()
    {
        var idx = Array.IndexOf(TtsSleepOptions, _ttsSleep);
        if (idx < 0) idx = 0;
        _ttsSleep = TtsSleepOptions[(idx + 1) % TtsSleepOptions.Length];
        if (_tts != null && _tts.IsActive) _tts.SetSleep(_ttsSleep);
        if (_ttsSleep <= TimeSpan.Zero) ReaderToast("已关闭定时停止");
        else ReaderToast($"定时停止：{_ttsSleep.TotalMinutes:0} 分钟后停止朗读");
        UpdateReaderMenuTtsIfOpen();
    }

    private void ChangeTtsRate(int delta)
    {
        var s = AppServices.Store.Settings;
        var newRate = Math.Clamp(s.ttsRate + delta, -5, 5);
        if (newRate == s.ttsRate)
        {
            ReaderToast(newRate >= 5 ? "语速已达上限" : "语速已达下限");
            return;
        }
        s.ttsRate = newRate;
        AppServices.Store.SaveSettings();
        _tts?.UpdateSpeed(CurrentSpeakSpeed());
        _initializing = true;
        try
        {
            TtsRateSlider.Value = newRate;
            TtsRateValue.Text = FormatTtsRate(newRate);
        }
        catch { }
        _initializing = false;
        UpdateTtsUi();
        UpdateReaderMenuTtsIfOpen();
        ReaderToast($"语速：{FormatTtsRate(newRate)}（speakSpeed {CurrentSpeakSpeed():0.#}）");
    }

    private static string FormatTtsRate(int rate) => rate > 0 ? $"+{rate}" : rate.ToString(CultureInfo.InvariantCulture);

    private void TtsSpeedDown_Click(object sender, RoutedEventArgs e) => ChangeTtsRate(-1);
    private void TtsSpeedUp_Click(object sender, RoutedEventArgs e) => ChangeTtsRate(+1);

    private void OnTtsProgressChanged(TtsProgress p)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => OnTtsProgressChanged(p))); return; }
        _lastTtsProgress = p;
        if (p.Sentence != null)
        {
            if (AppServices.Store.Settings.ttsHighlight) ApplyTtsHighlight(p.Sentence);
            if (AppServices.Store.Settings.ttsFollow && (p.State == TtsPlaybackState.Buffering || p.State == TtsPlaybackState.Playing))
                FollowTtsSentence(p.Sentence);
        }
        UpdateTtsUi();
    }

    private void OnTtsStateChanged(TtsPlaybackState state)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => OnTtsStateChanged(state))); return; }
        if (state == TtsPlaybackState.Completed) ReaderToast("全书朗读完毕");
        if (state is TtsPlaybackState.Completed or TtsPlaybackState.Error or TtsPlaybackState.Idle)
        {
            _lastTtsProgress = null;
            ClearTtsHighlight();
        }
        UpdateTtsUi();
    }

    private void OnTtsNotice(string message)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => OnTtsNotice(message))); return; }
        ReaderToast(message);
    }

    private void UpdateTtsUi()
    {
        var active = _tts != null && _tts.IsActive;
        if (!active)
        {
            TtsBar.Visibility = Visibility.Collapsed;
            try { TtsButton.Foreground = (Brush)FindResource("TextSecondary"); } catch { }
            UpdateReaderMenuTtsIfOpen();
            return;
        }
        TtsBar.Visibility = Visibility.Visible;
        try { TtsButton.Foreground = (Brush)FindResource("Accent"); } catch { }
        var ctrl = _tts!;
        TtsPauseButton.Content = ctrl.IsPaused ? "继续" : "暂停";
        var prog = _lastTtsProgress;
        var sourceName = string.IsNullOrWhiteSpace(ctrl.ActiveSource?.displayName) ? "TTS 服务" : ctrl.ActiveSource!.displayName;
        string stateText;
        if (prog == null) stateText = "准备朗读…";
        else if (ctrl.IsPaused) stateText = $"已暂停 · 第 {prog.SentenceIndex + 1}/{prog.SentenceCount} 句";
        else if (prog.State == TtsPlaybackState.Buffering) stateText = $"缓冲中… 第 {prog.SentenceIndex + 1}/{prog.SentenceCount} 句";
        else stateText = $"正在朗读 第 {prog.SentenceIndex + 1}/{prog.SentenceCount} 句";
        TtsStatusText.Text = $"{stateText} · {sourceName}";
        TtsSpeedText.Text = $"语速 {FormatTtsRate(AppServices.Store.Settings.ttsRate)}";
        TtsSleepButton.Content = _ttsSleep <= TimeSpan.Zero ? "定时" : $"定时 {_ttsSleep.TotalMinutes:0}分";
        UpdateReaderMenuTtsIfOpen();
    }

    private void ApplyTtsHighlight(TtsSentence? sentence)
    {
        if (!AppServices.Store.Settings.ttsHighlight) { ClearTtsHighlight(); return; }
        if (sentence == null) { ClearTtsHighlight(); return; }
        if (sentence.ParagraphIndex < 0 || sentence.ParagraphIndex >= _docParagraphs.Count) { ClearTtsHighlight(); return; }
        var dp = _docParagraphs[sentence.ParagraphIndex];
        if (_highlightedParagraph != null && !ReferenceEquals(_highlightedParagraph, dp)) ClearHighlightParagraph(_highlightedParagraph);
        var text = dp.Text;
        var st = Math.Clamp(sentence.Start, 0, text.Length);
        var en = Math.Clamp(sentence.Start + sentence.Length, st, text.Length);
        if (en <= st) return;
        dp.Paragraph.Inlines.Clear();
        if (st > 0) dp.Paragraph.Inlines.Add(new Run(text[..st]));
        var hl = new Run(text[st..en]) { Background = _ttsHighlightBrush };
        dp.Paragraph.Inlines.Add(hl);
        if (en < text.Length) dp.Paragraph.Inlines.Add(new Run(text[en..]));
        dp.Run = hl;
        _highlightedParagraph = dp;
        _highlightStart = st;
        _highlightLength = en - st;
    }

    private static void ClearHighlightParagraph(DocParagraph dp)
    {
        dp.Paragraph.Inlines.Clear();
        var run = new Run(dp.Text);
        dp.Paragraph.Inlines.Add(run);
        dp.Run = run;
    }

    private void ClearTtsHighlight()
    {
        if (_highlightedParagraph != null)
        {
            ClearHighlightParagraph(_highlightedParagraph);
            _highlightedParagraph = null;
        }
        _highlightStart = 0;
        _highlightLength = 0;
    }

    private void FollowTtsSentence(TtsSentence sentence)
    {
        if (_restorePending || _loading || _document == null) return;
        if (sentence.ParagraphIndex < 0 || sentence.ParagraphIndex >= _docParagraphs.Count) return;
        long total = 0, offset = 0;
        for (var i = 0; i < _docParagraphs.Count; i++)
        {
            var len = _docParagraphs[i].Text.Length + 1;
            if (i < sentence.ParagraphIndex) offset += len;
            total += len;
        }
        offset += sentence.Start;
        var frac = total <= 0 ? 0 : Math.Clamp(offset / (double)total, 0, 1);
        var s = AppServices.Store.Settings;
        var followed = false;
        if (s.readerPageMode == "scroll")
        {
            EnsureScrollHooked();
            if (_docScroll != null && _docScroll.ScrollableHeight > 0.5)
            {
                var target = _docScroll.ScrollableHeight * frac;
                if (Math.Abs(_docScroll.VerticalOffset - target) > _docScroll.ViewportHeight * 0.55)
                {
                    _suppressProgress = true;
                    try { _docScroll.ScrollToVerticalOffset(target); } finally { _suppressProgress = false; }
                    followed = true;
                }
            }
        }
        else
        {
            PageViewer.UpdateLayout();
            var count = PageViewer.PageCount;
            if (count > 1)
            {
                var target = Math.Clamp(1 + (int)Math.Round(frac * (count - 1)), 1, count);
                if (PageViewer.MasterPageNumber != target && PageViewer.MasterPageNumber > 0)
                {
                    _suppressProgress = true;
                    try { PageViewer.GoToPage(target); } finally { _suppressProgress = false; }
                    followed = true;
                }
            }
        }
        if (followed && !_restorePending)
        {
            var pct = ComputePercent();
            _book.durChapterPos = pct;
            _book.durChapterTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            UpdateProgressUi();
            NotifyLocalBookProgress();
        }
    }

    // ------------------------------------------------------------------ 实时阅读进度同步（手机 ↔ PC）

    private void NotifyLocalBookProgress()
    {
        if (_book.durChapterTime <= 0) return;
        try { AppServices.Sync.NotifyLocalProgress(_book); } catch { }
    }

    private void OnRemoteProgressApplied(SyncProgressItem item, Book book)
    {
        if (item == null || book == null) return;
        if (!ReferenceEquals(book, _book) && book.bookUrl != _book.bookUrl) return;
        if (item.deviceId.Length > 0 && item.deviceId == AppServices.Sync.DeviceId) return;
        if (!Dispatcher.CheckAccess())
        {
            try { Dispatcher.BeginInvoke(new Action(() => OnRemoteProgressApplied(item, book))); } catch { }
            return;
        }
        if (_toc.Count == 0) return;
        var idx = Math.Clamp(item.chapterIndex, 0, _toc.Count - 1);
        var permille = Math.Clamp(item.chapterPos, 0, 1000);
        var from = string.IsNullOrWhiteSpace(item.deviceName) ? "其他设备" : item.deviceName.Trim();
        if (idx == _chapterIndex && !_loading)
        {
            ApplyRemotePermille(permille);
            _book.durChapterIndex = idx;
            if (!string.IsNullOrWhiteSpace(item.chapterTitle)) _book.durChapterTitle = item.chapterTitle;
            _book.durChapterPos = ComputePercent();
            _book.durChapterTime = item.chapterTime;
            if (_restorePending) _restoreKeepsTime = item.chapterTime;
            AppServices.Store.UpsertBook(_book);
            UpdateProgressUi();
            ReaderToast($"已同步来自「{from}」的阅读进度");
        }
        else
        {
            _remoteApplyChapterTime = item.chapterTime;
            _remoteApplyChapterTitle = item.chapterTitle;
            _ = ApplyRemoteChapterAsync(idx, permille, from);
        }
    }

    private async Task ApplyRemoteChapterAsync(int index, int permille, string from)
    {
        if (_tts != null && _tts.IsActive)
        {
            try { _tts.Stop(); } catch { }
            _lastTtsProgress = null;
            ClearTtsHighlight();
        }
        await LoadChapterAsync(index, permille);
        if (!_chapterFailed) ReaderToast($"已同步来自「{from}」的阅读进度");
    }

    private void ApplyRemotePermille(int permille)
    {
        permille = Math.Clamp(permille, 0, 1000);
        _pendingRestorePermille = permille;
        if (_restorePending)
        {
            _restoreTries = 0;
            ApplyPendingRestore();
            return;
        }
        if (_document == null) return;
        _suppressProgress = true;
        try
        {
            var s = AppServices.Store.Settings;
            if (s.readerPageMode == "scroll")
            {
                EnsureScrollHooked();
                if (_docScroll != null && _docScroll.ScrollableHeight > 0.5)
                    _docScroll.ScrollToVerticalOffset(_docScroll.ScrollableHeight * permille / 1000.0);
            }
            else
            {
                PageViewer.UpdateLayout();
                var count = PageViewer.PageCount;
                if (count > 1)
                {
                    var target = Math.Clamp(1 + (int)Math.Round(permille / 1000.0 * (count - 1)), 1, count);
                    if (PageViewer.MasterPageNumber != target) PageViewer.GoToPage(target);
                }
            }
        }
        catch { }
        finally { _suppressProgress = false; }
    }

    // ------------------------------------------------------------------ 阅读页点击切页与阅读菜单

    private static bool IsInteractiveElement(DependencyObject? d)
    {
        var guard = 0;
        while (d != null && guard++ < 256)
        {
            if (d is ButtonBase or TextBoxBase or ScrollBar or Thumb or Slider or ComboBox or ListBoxItem or MenuItem or RadioButton) return true;
            if (d is Visual or System.Windows.Media.Media3D.Visual3D) d = VisualTreeHelper.GetParent(d);
            else d = LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    private void ContentArea_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _contentDownValid = false;
        if (_loading || ErrorPanel.Visibility == Visibility.Visible || ReaderMenuOverlay.Visibility == Visibility.Visible) return;
        if (e.ClickCount > 1) return;
        if (IsInteractiveElement(e.OriginalSource as DependencyObject)) return;
        _contentDownPoint = e.GetPosition(ContentArea);
        _contentDownValid = true;
    }

    private void ContentArea_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_contentDownValid) return;
        _contentDownValid = false;
        if (_loading || ErrorPanel.Visibility == Visibility.Visible) return;
        if (IsInteractiveElement(e.OriginalSource as DependencyObject)) return;
        var pos = e.GetPosition(ContentArea);
        if (Math.Abs(pos.X - _contentDownPoint.X) > 8 || Math.Abs(pos.Y - _contentDownPoint.Y) > 8) return;
        HandleContentTap(pos.X, ContentArea.ActualWidth);
    }

    private void ContentArea_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_loading || ErrorPanel.Visibility == Visibility.Visible) return;
        if (IsInteractiveElement(e.OriginalSource as DependencyObject)) return;
        HandleContentRightClick();
        e.Handled = true;
    }

    /// <summary>单击正文区域：左/右侧翻页（滚动模式翻一屏），中部打开/关闭阅读菜单；抽屉打开时先收起抽屉。</summary>
    internal void HandleContentTap(double x, double width)
    {
        if (ReaderMenuOverlay.Visibility == Visibility.Visible) { CloseReaderMenu(); return; }
        if (TocPanel.Visibility == Visibility.Visible || SettingsPanel.Visibility == Visibility.Visible) { CloseDrawers(); return; }
        if (width <= 1) return;
        var ratio = x / width;
        var pageMode = AppServices.Store.Settings.readerPageMode != "scroll";
        if (ratio < 0.30)
        {
            if (pageMode) PrevPage(); else ScrollByViewport(-1);
        }
        else if (ratio > 0.70)
        {
            if (pageMode) NextPage(); else ScrollByViewport(1);
        }
        else
        {
            OpenReaderMenu();
        }
    }

    internal void HandleContentRightClick()
    {
        if (TocPanel.Visibility == Visibility.Visible || SettingsPanel.Visibility == Visibility.Visible) { CloseDrawers(); return; }
        if (ReaderMenuOverlay.Visibility == Visibility.Visible) CloseReaderMenu(); else OpenReaderMenu();
    }

    private void ScrollByViewport(int direction)
    {
        EnsureScrollHooked();
        if (_docScroll == null) return;
        var viewport = _docScroll.ViewportHeight > 1 ? _docScroll.ViewportHeight : 500;
        var step = viewport * 0.88;
        if (direction > 0)
        {
            if (_docScroll.ScrollableHeight <= 0.5 || _docScroll.VerticalOffset >= _docScroll.ScrollableHeight - 2)
            {
                NextPage();
                return;
            }
            _docScroll.ScrollToVerticalOffset(Math.Min(_docScroll.ScrollableHeight, _docScroll.VerticalOffset + step));
        }
        else
        {
            if (_docScroll.VerticalOffset <= 1)
            {
                PrevPage();
                return;
            }
            _docScroll.ScrollToVerticalOffset(Math.Max(0, _docScroll.VerticalOffset - step));
        }
    }

    private void UpdateReaderMenu()
    {
        var title = _lastResult?.title ?? TopChapterTitle.Text;
        MenuSubText.Text = $"{_book.name} · {title} · 第 {_chapterIndex + 1}/{Math.Max(1, _toc.Count)} 章 · 本章 {ComputePercent() / 10.0:0}%";
        var pct = ComputePercent();
        var hasBookmark = _toc.Count > 0 && _chapterIndex >= 0 &&
            AppServices.Store.GetBookmarks(_book.bookUrl).Any(b => b.chapterIndex == _chapterIndex && Math.Abs(b.position - pct) <= 25);
        MenuBookmarkText.Text = hasBookmark ? "移除书签" : "添加书签";
        var themeName = Presets.FirstOrDefault(p => p.Id == AppServices.Store.Settings.readerTheme)?.Name ?? "自定义";
        MenuThemeText.ToolTip = "当前：" + themeName;
        MenuThemeIcon.Text = _isDarkReader ? "\uE706" : "\uE708";
        UpdateReaderMenuTts();
    }

    private void PopulateMenuTtsSources()
    {
        _menuSyncingTts = true;
        try
        {
            var s = AppServices.Store.Settings;
            var sources = AppServices.Store.HttpTtsSources.Where(x => x.enabled && !string.IsNullOrWhiteSpace(x.url))
                .OrderBy(x => x.customOrder).ThenBy(x => x.id).ToList();
            MenuTtsSourceCombo.Items.Clear();
            if (sources.Count == 0)
            {
                MenuTtsSourceCombo.Items.Add(new ComboBoxItem { Content = "（未配置服务，请在 设置 → 朗读 添加）", Tag = 0L });
                MenuTtsSourceCombo.SelectedIndex = 0;
                MenuTtsSourceCombo.SelectedIndex = 0;
            }
            else
            {
                var active = ResolveTtsSource();
                var selected = 0;
                for (var i = 0; i < sources.Count; i++)
                {
                    MenuTtsSourceCombo.Items.Add(new ComboBoxItem { Content = sources[i].displayName, Tag = sources[i].id });
                    if (active != null && sources[i].id == active.id) selected = i;
                }
                MenuTtsSourceCombo.SelectedIndex = selected;
            }
        }
        finally { _menuSyncingTts = false; }
    }

    private void UpdateReaderMenuTtsIfOpen()
    {
        if (ReaderMenuOverlay != null && ReaderMenuOverlay.Visibility == Visibility.Visible) UpdateReaderMenuTts();
    }

    private void UpdateReaderMenuTts()
    {
        if (MenuTtsStatus == null) return;
        var ctrl = _tts;
        var active = ctrl != null && ctrl.IsActive;
        var sourceName = string.IsNullOrWhiteSpace(ctrl?.ActiveSource?.displayName) ? "TTS 服务" : ctrl!.ActiveSource!.displayName;
        var prog = _lastTtsProgress;
        string status;
        if (active)
        {
            var idx = prog == null ? "…" : $"第 {prog.SentenceIndex + 1}/{prog.SentenceCount} 句";
            if (ctrl!.IsPaused) status = $"已暂停 · {idx} · {sourceName}";
            else if (prog?.State == TtsPlaybackState.Buffering) status = $"缓冲中 · {idx} · {sourceName}";
            else status = $"正在朗读 · {idx} · {sourceName}";
            MenuTtsPlayButton.Content = ctrl.IsPaused ? "继续" : "暂停";
        }
        else
        {
            status = ctrl?.State switch
            {
                TtsPlaybackState.Completed => "朗读完成",
                TtsPlaybackState.Error => "朗读出错",
                _ => "未在朗读"
            };
            MenuTtsPlayButton.Content = "开始朗读";
        }
        MenuTtsStatus.Text = status;
        MenuTtsPrevButton.IsEnabled = active;
        MenuTtsNextButton.IsEnabled = active;
        MenuTtsStopButton.IsEnabled = active;
        MenuTtsSleepButton.Content = _ttsSleep <= TimeSpan.Zero ? "定时：关" : $"定时：{_ttsSleep.TotalMinutes:0}分";
        MenuTtsRateText.Text = $"语速 {FormatTtsRate(AppServices.Store.Settings.ttsRate)}（{CurrentSpeakSpeed():0.#}）";
    }

    private void OpenReaderMenu()
    {
        CloseDrawers();
        if (RootGrid.ActualHeight > 200) ReaderMenuCard.MaxHeight = Math.Max(300, RootGrid.ActualHeight - 96);
        PopulateMenuTtsSources();
        UpdateReaderMenu();
        ReaderMenuOverlay.Visibility = Visibility.Visible;
    }

    private void CloseReaderMenu()
    {
        if (ReaderMenuOverlay.Visibility != Visibility.Visible) return;
        ReaderMenuOverlay.Visibility = Visibility.Collapsed;
        FocusReader();
    }

    private void ToggleReaderMenu()
    {
        if (ReaderMenuOverlay.Visibility == Visibility.Visible) CloseReaderMenu(); else OpenReaderMenu();
    }

    private void ToggleMenu_Click(object sender, RoutedEventArgs e) => ToggleReaderMenu();
    private void CloseMenu_Click(object sender, RoutedEventArgs e) => CloseReaderMenu();

    private void ReaderMenuBackdrop_MouseDown(object sender, MouseButtonEventArgs e)
    {
        CloseReaderMenu();
        e.Handled = true;
    }

    private void ReaderMenuCard_MouseDown(object sender, MouseButtonEventArgs e)
    {
        // 点击菜单卡片内部不关闭菜单
        e.Handled = true;
    }

    private void MenuToc_Click(object sender, RoutedEventArgs e) { CloseReaderMenu(); ToggleToc_Click(sender, e); }
    private void MenuBookmarkList_Click(object sender, RoutedEventArgs e) { CloseReaderMenu(); BookmarkList_Click(sender, e); }
    private void MenuBookmarkToggle_Click(object sender, RoutedEventArgs e) { CloseReaderMenu(); ToggleBookmark(); }
    private void MenuSettings_Click(object sender, RoutedEventArgs e) { CloseReaderMenu(); ToggleSettings_Click(sender, e); }

    // ---- 阅读菜单：朗读控制区（保持菜单打开，便于连续操作） ----
    private void MenuTtsPlay_Click(object sender, RoutedEventArgs e)
    {
        if (_tts != null && _tts.IsActive) _tts.TogglePause();
        else StartTtsAtPercent(_lastResult == null ? 0 : ComputePercent());
        UpdateTtsUi();
        UpdateReaderMenuTts();
    }

    private void MenuTtsPrev_Click(object sender, RoutedEventArgs e)
    {
        if (_tts != null && _tts.IsActive) _tts.Previous();
        UpdateReaderMenuTts();
    }

    private void MenuTtsNext_Click(object sender, RoutedEventArgs e)
    {
        if (_tts != null && _tts.IsActive) _tts.Next();
        UpdateReaderMenuTts();
    }

    private void MenuTtsStop_Click(object sender, RoutedEventArgs e)
    {
        StopTts();
        UpdateReaderMenuTts();
    }

    private void MenuTtsSleep_Click(object sender, RoutedEventArgs e) => CycleTtsSleep();

    private void MenuTtsRateDown_Click(object sender, RoutedEventArgs e) => ChangeTtsRate(-1);
    private void MenuTtsRateUp_Click(object sender, RoutedEventArgs e) => ChangeTtsRate(+1);

    private void MenuTtsSourceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_menuSyncingTts) return;
        if (MenuTtsSourceCombo.SelectedItem is not ComboBoxItem item || item.Tag is not long id || id == 0) return;
        var s = AppServices.Store.Settings;
        if (s.ttsSourceId == id) { UpdateReaderMenuTts(); return; }
        s.ttsSourceId = id;
        AppServices.Store.SaveSettings();
        if (_tts != null && _tts.IsActive)
        {
            var pct = ComputePercent();
            StopTts();
            StartTtsAtPercent(pct, announceErrors: false);
        }
        UpdateReaderMenuTts();
        ReaderToast("已切换朗读服务：" + item.Content);
    }
    private void MenuFullscreen_Click(object sender, RoutedEventArgs e) { CloseReaderMenu(); ToggleFullscreen(); }
    private void MenuCloseReader_Click(object sender, RoutedEventArgs e) { CloseReaderMenu(); Close(); }

    private void MenuTheme_Click(object sender, RoutedEventArgs e)
    {
        CloseReaderMenu();
        CycleReaderTheme();
    }

    private void CycleReaderTheme()
    {
        var s = AppServices.Store.Settings;
        var idx = Array.FindIndex(Presets, p => p.Id == s.readerTheme);
        var next = Presets[idx < 0 ? 0 : (idx + 1) % Presets.Length];
        s.readerTheme = next.Id;
        s.readerBgColor = next.Bg;
        s.readerTextColor = next.Fg;
        AppServices.Store.SaveSettings();
        ReapplyPaletteAndTypo();
        ReaderToast($"已切换主题：{next.Name}");
    }

    private async void MenuPrevChapter_Click(object sender, RoutedEventArgs e)
    {
        CloseReaderMenu();
        if (_chapterIndex > 0) await GoChapterAsync(_chapterIndex - 1, 0);
        else ReaderToast("已经是第一章");
    }

    private async void MenuNextChapter_Click(object sender, RoutedEventArgs e)
    {
        CloseReaderMenu();
        if (_chapterIndex < _toc.Count - 1) await GoChapterAsync(_chapterIndex + 1, 0);
        else ReaderToast("已经是最后一章");
    }

    private async void MenuCache_Click(object sender, RoutedEventArgs e)
    {
        CloseReaderMenu();
        if (_book.isLocal) { ReaderToast("本地书籍无需缓存"); return; }
        if (_toc.Count == 0) { ReaderToast("目录为空，无法缓存"); return; }
        var configured = AppServices.Store.Settings.readerCacheNextCount;
        var count = Math.Clamp(configured <= 0 ? 3 : configured, 1, 20);
        var start = _chapterIndex + 1;
        if (start >= _toc.Count) { ReaderToast("已经是最后一章"); return; }
        var requestCount = Math.Min(count, _toc.Count - start);
        var toc = _toc;
        var book = _book;
        ReaderToast($"正在后台缓存后续 {requestCount} 章…");
        try
        {
            var done = await AppServices.Library.CacheChaptersAsync(book, toc, start, requestCount, _windowCts.Token);
            ReaderToast(done > 0 ? $"已缓存后续 {done} 章" : "后续章节均已缓存");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ReaderToast("缓存后续章节失败：" + ex.Message);
        }
    }

    // ------------------------------------------------------------------ 关闭与计时

    private void ReaderToast(string message)
    {
        ReaderToastText.Text = message;
        ReaderToastBar.Visibility = Visibility.Visible;
        ReaderToastBar.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        _toastTimer?.Stop();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer!.Stop();
            var fade = new System.Windows.Media.Animation.DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(240));
            fade.Completed += (_, _) => ReaderToastBar.Visibility = Visibility.Collapsed;
            ReaderToastBar.BeginAnimation(OpacityProperty, fade);
        };
        _toastTimer.Start();
    }

    private void Window_Activated(object? sender, EventArgs e)
    {
        // 恢复激活时的滚动监听
        if (AppServices.Store.Settings.readerPageMode == "scroll") EnsureScrollHooked();
    }

    private void Window_Deactivated(object? sender, EventArgs e) { }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        try
        {
            DisposeTts();
            if (_toc.Count > 0 && _chapterIndex >= 0)
            {
                PersistCurrentProgressToBook();
                AppServices.Store.UpsertBook(_book);
            }
            if (_sessionSeconds > 0)
            {
                AppServices.Store.AddReadingSession(new ReadingSession
                {
                    startAt = DateTimeOffset.UtcNow.AddSeconds(-_sessionSeconds).ToUnixTimeMilliseconds(),
                    endAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    seconds = _sessionSeconds,
                    bookUrl = _book.bookUrl,
                    bookName = _book.name,
                });
            }
        }
        catch { }
    }

    // ------------------------------------------------------------------ 沙箱测试入口（不依赖窗口显示）

    internal Grid RootForTest => RootGrid;
    internal string ChapterTitleForTest => TopChapterTitle.Text;
    internal string ProgressTextForTest => ProgressText.Text;
    internal int CurrentChapterIndexForTest => _chapterIndex;
    internal int CurrentPercentForTest => ComputePercent();
    internal int PageCountForTest => PageViewer.PageCount;
    internal int MasterPageForTest => PageViewer.MasterPageNumber;
    internal string LoadedTextForTest => string.Join("\n", _lastResult?.paragraphs ?? new List<string>());
    internal void TestNextPage() => NextPage();
    internal void TestPrevPage() => PrevPage();
    internal async Task TestNextChapterAsync() { if (_chapterIndex < _toc.Count - 1) await GoChapterAsync(_chapterIndex + 1, 0); }
    internal async Task TestGoChapterAsync(int index, int permille = 0) => await GoChapterAsync(index, permille);
    internal void TestToggleToc() => ToggleToc_Click(this, new RoutedEventArgs());
    internal void TestToggleSettings() => ToggleSettings_Click(this, new RoutedEventArgs());
    internal void TestCloseDrawers() => CloseDrawers();
    internal void TestToggleBookmark() => ToggleBookmark();
    internal void TestApplyThemePreset(string id) { var s = AppServices.Store.Settings; var p = Presets.FirstOrDefault(x => x.Id == id); if (p != null) { s.readerTheme = p.Id; s.readerBgColor = p.Bg; s.readerTextColor = p.Fg; AppServices.Store.SaveSettings(); ReapplyPaletteAndTypo(); } }
    internal void TestSetScrollMode(bool scroll) { AppServices.Store.Settings.readerPageMode = scroll ? "scroll" : "page"; AppServices.Store.SaveSettings(); RebuildDocument(ComputePercent()); }
    internal void TestSetFontSize(double size) { AppServices.Store.Settings.readerFontSize = size; AppServices.Store.SaveSettings(); ApplyTypographyChange(); }
    internal void TestCloseSimulate() => Window_Closing(this, new CancelEventArgs());

    // ---- HTTP TTS 测试入口 ----
    internal TtsPlaybackState TtsStateForTest => _tts?.State ?? TtsPlaybackState.Idle;
    internal bool TtsBarVisibleForTest => TtsBar.Visibility == Visibility.Visible;
    internal string TtsStatusForTest => TtsStatusText.Text;
    internal int TtsSentenceIndexForTest => _lastTtsProgress?.SentenceIndex ?? -1;
    internal int TtsSentenceCountForTest => _lastTtsProgress?.SentenceCount ?? 0;
    internal bool TtsPausedForTest => _tts?.IsPaused == true;
    internal string TtsHighlightedTextForTest =>
        _highlightedParagraph != null && _highlightStart >= 0 && _highlightStart + _highlightLength <= _highlightedParagraph.Text.Length
            ? _highlightedParagraph.Text.Substring(_highlightStart, _highlightLength) : "";
    internal DocParagraph? HighlightedParagraphForTest => _highlightedParagraph;
    internal int DocParagraphCountForTest => _docParagraphs.Count;
    internal void TestStartTts(int permille = 0) => StartTtsAtPercent(permille);
    internal void TestTtsTogglePause() { if (_tts != null && _tts.IsActive) { _tts.TogglePause(); UpdateTtsUi(); } }
    internal void TestTtsNextSentence() => _tts?.Next();
    internal void TestTtsPrevSentence() => _tts?.Previous();
    internal void TestTtsStop() => StopTts();
    internal void TestTtsSleepCycle() => TtsSleep_Click(this, new RoutedEventArgs());
    internal void TestTtsRate(int delta) => ChangeTtsRate(delta);
    internal string TtsSleepLabelForTest => TtsSleepButton.Content as string ?? "";
    internal string TtsSpeedLabelForTest => TtsSpeedText.Text;
    internal string ToastTextForTest => ReaderToastText.Text;
    internal int TtsSourceComboCountForTest => TtsSourceCombo.Items.Count;

    // ---- 阅读页点击/菜单 测试入口 ----
    internal bool MenuOpenForTest => ReaderMenuOverlay.Visibility == Visibility.Visible;
    internal string MenuSubTextForTest => MenuSubText.Text;
    internal string MenuTtsTextForTest => MenuTtsPlayButton.Content as string ?? "";
    internal string MenuTtsStatusForTest => MenuTtsStatus.Text;
    internal string MenuTtsSleepTextForTest => MenuTtsSleepButton.Content as string ?? "";
    internal string MenuTtsRateTextForTest => MenuTtsRateText.Text;
    internal int MenuTtsSourceCountForTest => MenuTtsSourceCombo.Items.Count;
    internal bool MenuTtsPrevEnabledForTest => MenuTtsPrevButton.IsEnabled;
    internal bool MenuTtsNextEnabledForTest => MenuTtsNextButton.IsEnabled;
    internal bool MenuTtsStopEnabledForTest => MenuTtsStopButton.IsEnabled;
    internal string MenuBookmarkTextForTest => MenuBookmarkText.Text;
    internal void TestApplyRemoteProgress(SyncProgressItem item) => OnRemoteProgressApplied(item, _book);
    internal long DurChapterTimeForTest => _book.durChapterTime;
    internal int DurChapterPosForTest => _book.durChapterPos;
    internal bool TocDrawerOpenForTest => TocPanel.Visibility == Visibility.Visible;
    internal bool SettingsDrawerOpenForTest => SettingsPanel.Visibility == Visibility.Visible;
    internal double ScrollOffsetForTest { get { EnsureScrollHooked(); return _docScroll?.VerticalOffset ?? 0; } }
    internal double ScrollableHeightForTest { get { EnsureScrollHooked(); return _docScroll?.ScrollableHeight ?? 0; } }
    internal void TestTapRatio(double ratio) => HandleContentTap(ratio * 1000.0, 1000.0);
    internal void TestRightClick() => HandleContentRightClick();
}
