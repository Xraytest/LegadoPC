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

    // 全屏
    private bool _fullscreen;
    private WindowState _savedState;
    private double _savedLeft, _savedTop, _savedWidth, _savedHeight;

    // 阅读时长
    private readonly DispatcherTimer _sessionTimer;
    private int _sessionSeconds;

    // TTS
    private bool _ttsActive;
    private bool _ttsPaused;
    private bool _ttsAutoNext;
    private List<string> _ttsQueue = new();
    private int _ttsParaIndex;

    // Toast
    private DispatcherTimer? _toastTimer;

    private static Action? _ttsHandler;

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

        _ttsHandler = OnTtsCompleted;
        AppServices.Tts.SpeakCompleted += _ttsHandler;
        PreviewMouseWheel += OnPreviewMouseWheel;

        _sessionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _sessionTimer.Tick += (_, _) => { if (IsActive && !_chapterFailed) _sessionSeconds++; };
        _sessionTimer.Start();

        Loaded += (_, _) => { FocusReader(); };
        Closed += (_, _) =>
        {
            _sessionTimer.Stop();
            if (_ttsHandler != null) AppServices.Tts.SpeakCompleted -= _ttsHandler;
            _loadCts?.Cancel();
            _imageCts?.Cancel();
            _windowCts.Cancel();
            StopTtsInternal();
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
        if (!initial) LoadingText.Text = "正在加载正文…";
        LoadingOverlay.Visibility = Visibility.Visible;
        ErrorPanel.Visibility = Visibility.Collapsed;
        try
        {
            var chapter = _toc[index];
            var result = await AppServices.Library.GetReadContentAsync(_book, chapter, _toc, cts.Token);
            if (cts.IsCancellationRequested) return;
            // 切换章节前保存上一章进度
            if (_chapterIndex >= 0 && _chapterIndex < _toc.Count && !initial) PersistCurrentProgressToBook();
            _chapterIndex = index;
            _lastResult = result;
            HideError();
            TopChapterTitle.Text = result.title;
            TopBookTitle.Text = _book.name;
            _book.durChapterIndex = index;
            _book.durChapterTitle = result.title;
            _book.durChapterPos = _pendingRestorePermille;
            _book.durChapterTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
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
            RebuildDocument(preservePermille: _pendingRestorePermille);
            _loading = false;
            LoadingOverlay.Visibility = Visibility.Collapsed;
            if (!initial && !_ttsAutoNext) AppServices.Store.UpsertBook(_book);
            else if (initial) AppServices.Store.UpsertBook(_book);
            StartAutoCache();
            if (_ttsActive)
            {
                _ttsAutoNext = false;
                StartTtsFromPercent(_pendingRestorePermille);
            }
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
            if (_ttsActive) StopTtsInternal();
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
        foreach (var line in paragraphs)
        {
            var matches = ImgRegex.Matches(line);
            if (matches.Count == 0)
            {
                AddTextParagraph(doc, line, lineHeight, paraSpacing, indent);
                continue;
            }
            var pos = 0;
            foreach (Match m in matches)
            {
                if (m.Index > pos)
                {
                    var text = line[pos..m.Index];
                    if (!string.IsNullOrWhiteSpace(text)) AddTextParagraph(doc, text, lineHeight, paraSpacing, indent);
                }
                var src = m.Groups[1].Value;
                AddImageBlock(doc, src, imageQueue, paraSpacing);
                pos = m.Index + m.Length;
            }
            if (pos < line.Length)
            {
                var tail = line[pos..];
                if (!string.IsNullOrWhiteSpace(tail)) AddTextParagraph(doc, tail, lineHeight, paraSpacing, indent);
            }
        }

        var gen = ++_restoreGeneration;
        var imageToken = _imageCts?.Token ?? _windowCts.Token;
        foreach (var (img, src) in imageQueue)
        {
            _ = LoadImageAsync(img, src, imageToken);
        }
        return doc;
    }

    private static void AddTextParagraph(FlowDocument doc, string text, double lineHeight, double paraSpacing, double indent)
    {
        var p = new Paragraph
        {
            Margin = new Thickness(0, 0, 0, paraSpacing),
            TextIndent = indent,
            LineHeight = lineHeight,
        };
        p.Inlines.Add(new Run(text));
        doc.Blocks.Add(p);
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
            ClickZones.Visibility = Visibility.Collapsed;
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
            ClickZones.Visibility = Visibility.Visible;
            PrevPageButton.IsEnabled = true;
            NextPageButton.IsEnabled = true;
        }
        _document = doc;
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
        _book.durChapterTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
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
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_suppressProgress || _loading || _document == null || _restorePending) return;
        if (AppServices.Store.Settings.readerPageMode != "scroll") return;
        var pct = ComputePercent();
        _book.durChapterPos = pct;
        _book.durChapterTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        UpdateProgressUi();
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
            UpdateProgressUi(pct);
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
            UpdateProgressUi();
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
        PersistCurrentProgressToBook();
        AppServices.Store.UpsertBook(_book);
        await LoadChapterAsync(index, restorePermille);
        FocusReader();
    }

    private async void PrevChapter_Click(object sender, RoutedEventArgs e)
    {
        if (_chapterIndex > 0) { StopTtsIfNeededForManualNav(); await GoChapterAsync(_chapterIndex - 1, 0); }
        else ReaderToast("已经是第一章");
    }

    private async void NextChapter_Click(object sender, RoutedEventArgs e)
    {
        if (_chapterIndex < _toc.Count - 1) { StopTtsIfNeededForManualNav(); await GoChapterAsync(_chapterIndex + 1, 0); }
        else ReaderToast("已经是最后一章");
    }

    private void StopTtsIfNeededForManualNav()
    {
        if (_ttsActive) StopTtsInternal();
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
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        switch (e.Key)
        {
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
                if (_chapterIndex > 0) { StopTtsIfNeededForManualNav(); _ = GoChapterAsync(_chapterIndex - 1, 0); }
                e.Handled = true;
                break;
            case Key.OemCloseBrackets:
                if (_chapterIndex < _toc.Count - 1) { StopTtsIfNeededForManualNav(); _ = GoChapterAsync(_chapterIndex + 1, 0); }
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
        StopTtsIfNeededForManualNav();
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
            StopTtsIfNeededForManualNav();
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
        AppServices.Store.SaveSettings();
        ApplyReaderPalette();
        UpdateSettingsUiFromSettings();
        ApplyTypographyChange();
        ReaderToast("已恢复默认阅读设置");
    }

    // ------------------------------------------------------------------ TTS

    private static string StripImg(string text) => ImgRegex.Replace(text, "").Trim();

    private void TtsToggle_Click(object sender, RoutedEventArgs e)
    {
        if (!AppServices.Tts.IsAvailable)
        {
            ReaderToast("当前系统未安装可用的语音合成引擎");
            return;
        }
        if (_ttsActive)
        {
            if (AppServices.Tts.IsPaused)
            {
                AppServices.Tts.Resume();
                _ttsPaused = false;
            }
            else
            {
                AppServices.Tts.Pause();
                _ttsPaused = true;
            }
            UpdateTtsUi();
        }
        else
        {
            if (_lastResult == null)
            {
                ReaderToast("正文尚未加载完成");
                return;
            }
            StartTtsFromPercent(ComputePercent());
        }
    }

    private void StartTtsFromPercent(int permille)
    {
        if (_lastResult == null) return;
        var paras = _lastResult.paragraphs.Select(StripImg).Where(p => p.Length > 0).ToList();
        if (paras.Count == 0)
        {
            ReaderToast("本章没有可朗读的内容");
            return;
        }
        var start = (int)Math.Floor(paras.Count * Math.Clamp(permille, 0, 1000) / 1000.0);
        start = Math.Clamp(start, 0, Math.Max(0, paras.Count - 1));
        _ttsQueue = paras;
        _ttsParaIndex = start;
        _ttsActive = true;
        _ttsPaused = false;
        var s = AppServices.Store.Settings;
        AppServices.Tts.Configure(s.ttsVoice, s.ttsRate, s.ttsVolume);
        TtsBar.Visibility = Visibility.Visible;
        UpdateTtsUi();
        SpeakNextTts();
    }

    private void SpeakNextTts()
    {
        if (!_ttsActive) return;
        while (_ttsParaIndex < _ttsQueue.Count)
        {
            var text = _ttsQueue[_ttsParaIndex++];
            if (string.IsNullOrWhiteSpace(text)) continue;
            if (text.Length > 800) text = text[..800];
            AppServices.Tts.Speak(text);
            return;
        }
        // 本章朗读完毕 → 自动下一章
        if (_chapterIndex < _toc.Count - 1)
        {
            _ttsAutoNext = true;
            _ = Dispatcher.InvokeAsync(async () =>
            {
                if (!_ttsActive) return;
                await GoChapterAsync(_chapterIndex + 1, 0);
            });
        }
        else
        {
            _ = Dispatcher.InvokeAsync(() =>
            {
                ReaderToast("全书朗读完毕");
                StopTtsInternal();
            });
        }
    }

    private void OnTtsCompleted()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_ttsActive && !_ttsPaused) SpeakNextTts();
        }));
    }

    private void UpdateTtsUi()
    {
        if (!_ttsActive)
        {
            TtsBar.Visibility = Visibility.Collapsed;
            TtsButton.Foreground = (Brush)FindResource("TextSecondary");
            return;
        }
        TtsBar.Visibility = Visibility.Visible;
        TtsStatusText.Text = _ttsPaused ? "已暂停" : "正在朗读";
        TtsPauseButton.Content = _ttsPaused ? "继续" : "暂停";
        TtsButton.Foreground = (Brush)FindResource("Accent");
    }

    private void TtsPauseResume_Click(object sender, RoutedEventArgs e)
    {
        if (!_ttsActive) return;
        if (_ttsPaused) { AppServices.Tts.Resume(); _ttsPaused = false; }
        else { AppServices.Tts.Pause(); _ttsPaused = true; }
        UpdateTtsUi();
    }

    private void TtsStop_Click(object sender, RoutedEventArgs e) => StopTtsInternal();

    private async void TtsNextChapter_Click(object sender, RoutedEventArgs e)
    {
        if (!_ttsActive) return;
        TtsBar.Visibility = Visibility.Collapsed;
        if (_chapterIndex < _toc.Count - 1)
        {
            _ttsAutoNext = true;
            await GoChapterAsync(_chapterIndex + 1, 0);
        }
        else
        {
            ReaderToast("已经是最后一章");
            StopTtsInternal();
        }
    }

    private void StopTtsInternal()
    {
        _ttsActive = false;
        _ttsPaused = false;
        _ttsAutoNext = false;
        _ttsQueue = new();
        try { AppServices.Tts.Stop(); } catch { }
        try
        {
            TtsBar.Visibility = Visibility.Collapsed;
            TtsButton.Foreground = (Brush)FindResource("TextSecondary");
        }
        catch { }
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
            StopTtsInternal();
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
}
