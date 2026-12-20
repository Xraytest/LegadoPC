using System.IO;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LegadoPC.App.Services;
using LegadoPC.Core.Models;
using LegadoPC.Core.Storage;
using LegadoPC.Core.Sync;
using LegadoPC.Core.Tts;
using Microsoft.Win32;

namespace LegadoPC.App.Views;

public partial class SettingsView : UserControl, INavigationAware
{
    private sealed record ReaderPreset(string Id, string Name, string Bg, string Fg);
    private static readonly ReaderPreset[] Presets =
    {
        new("paper", "纸墨", "#F6F1E4", "#2B2620"),
        new("white", "素白", "#FFFFFF", "#222222"),
        new("green", "护眼", "#CCE8CF", "#1F3324"),
        new("sepia", "羊皮", "#EFE3CC", "#3B2F22"),
        new("night", "夜间", "#16181C", "#C6CAD2"),
    };

    private bool _init = true;
    private bool _presetsBuilt;
    private List<TtsSourceVm> _ttsVms = new();
    private IAudioPlayback? _previewAudio;
    private CancellationTokenSource? _previewCts;
    private int _previewToken;
    private bool _previewing;
    private bool _syncSubscribed;
    private bool _syncBusy;
    private string? _syncOverrideText;

    public sealed class TtsSourceVm
    {
        public HttpTtsSource Source { get; init; } = null!;
        public long Id => Source.id;
        public string Name => Source.displayName;
        public string Summary => (Source.enabled ? "" : "[已停用] ") + Source.displaySummary + (string.IsNullOrWhiteSpace(Source.body) ? "" : " · 含请求体模板");
        public Visibility ActiveVisibility { get; set; } = Visibility.Collapsed;
    }

    public SettingsView()
    {
        InitializeComponent();
        Unloaded += (_, _) =>
        {
            StopTtsPreviewInternal(resetStatus: true);
            UnhookSyncEvents();
        };
    }

    public void OnNavigatedTo()
    {
        StopTtsPreviewInternal(resetStatus: true);
        LoadFromSettings();
        HookSyncEvents();
        UpdateSyncStatusUi();
    }

    // ------------------------------------------------------------------ 阅读进度实时同步

    private void HookSyncEvents()
    {
        if (_syncSubscribed) return;
        AppServices.Sync.StatusChanged += OnSyncStatusChanged;
        _syncSubscribed = true;
    }

    private void UnhookSyncEvents()
    {
        if (!_syncSubscribed) return;
        AppServices.Sync.StatusChanged -= OnSyncStatusChanged;
        _syncSubscribed = false;
    }

    private void OnSyncStatusChanged()
    {
        try { Dispatcher.BeginInvoke(new Action(() => UpdateSyncStatusUi())); } catch { }
    }

    private void UpdateSyncStatusUi(string? overrideText = null)
    {
        if (SyncStatusText == null) return;
        var svc = AppServices.Sync;
        if (overrideText != null) _syncOverrideText = overrideText;
        if (_syncOverrideText != null)
        {
            SyncStatusText.Text = _syncOverrideText;
        }
        else
        {
            var text = svc.StatusMessage;
            if (svc.LastSyncAtMs > 0)
                text += " · 最近同步 " + DateTimeOffset.FromUnixTimeMilliseconds(svc.LastSyncAtMs).ToLocalTime().ToString("HH:mm:ss");
            SyncStatusText.Text = text;
        }
        try
        {
            var devices = svc.Devices;
            if (devices.Count == 0)
            {
                SyncDevicesText.Text = "";
            }
            else
            {
                var parts = devices.Select(d =>
                {
                    var platform = d.platform == "android" ? "手机" : d.platform == "windows" ? "PC" : d.platform;
                    var seen = d.lastSeen > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(d.lastSeen).ToLocalTime().ToString("HH:mm") : "";
                    return $"{(d.name.Length > 0 ? d.name : d.id)}{(platform.Length > 0 ? "（" + platform + "）" : "")}{(seen.Length > 0 ? " · " + seen : "")}";
                });
                SyncDevicesText.Text = "已登记设备：" + string.Join(" ｜ ", parts);
            }
        }
        catch { SyncDevicesText.Text = ""; }
    }

    private void SaveSyncSettings()
    {
        var s = AppServices.Store.Settings;
        s.syncEnabled = SyncEnabledCheck.IsChecked == true;
        s.syncServerUrl = SyncUrlBox.Text.Trim();
        s.syncToken = SyncTokenBox.Password.Trim();
        s.syncDeviceName = SyncDeviceBox.Text.Trim();
        s.syncCertFingerprint = SyncFpBox.Text.Trim();
        AppServices.Store.SaveSettings();
        _syncOverrideText = null;
        AppServices.Sync.Restart();
        UpdateSyncStatusUi();
    }

    private void SyncOption_Click(object sender, RoutedEventArgs e) => SaveSyncSettings();

    private void SyncSave_Click(object sender, RoutedEventArgs e) => SaveSyncSettings();

    private async void SyncTest_Click(object sender, RoutedEventArgs e)
    {
        SaveSyncSettings();
        if (_syncBusy) return;
        _syncBusy = true;
        var s = AppServices.Store.Settings;
        SyncTestButton.IsEnabled = false;
        UpdateSyncStatusUi("正在测试连接…");
        try
        {
            var msg = await ProgressSyncService.TestConnectionAsync(s.syncServerUrl, s.syncToken, s.syncCertFingerprint);
            UpdateSyncStatusUi(msg);
        }
        catch (Exception ex)
        {
            UpdateSyncStatusUi("连接失败：" + ex.Message);
        }
        finally
        {
            _syncBusy = false;
            SyncTestButton.IsEnabled = true;
        }
    }

    private async void SyncNow_Click(object sender, RoutedEventArgs e)
    {
        SaveSyncSettings();
        if (_syncBusy) return;
        _syncBusy = true;
        SyncNowButton.IsEnabled = false;
        try
        {
            var msg = await AppServices.Sync.ManualSyncAsync();
            UpdateSyncStatusUi(msg);
        }
        catch (Exception ex)
        {
            UpdateSyncStatusUi("同步失败：" + ex.Message);
        }
        finally
        {
            _syncBusy = false;
            SyncNowButton.IsEnabled = true;
        }
    }

    /// <summary>沙箱测试入口：直接驱动同步设置保存 / 立即同步 / 测试连接。</summary>
    internal void TestSaveSyncSettings() => SaveSyncSettings();
    internal Task<string> TestManualSyncAsync() => AppServices.Sync.ManualSyncAsync();
    internal string SyncStatusForTest => SyncStatusText.Text;
    internal string SyncDevicesForTest => SyncDevicesText.Text;
    internal void TestRefreshSyncStatus() => UpdateSyncStatusUi();

    private static Color ParseColor(string? hex, Color fallback)
    {
        try { if (!string.IsNullOrWhiteSpace(hex)) return (Color)ColorConverter.ConvertFromString(hex.Trim()); }
        catch { }
        return fallback;
    }

    private void BuildPresets()
    {
        if (_presetsBuilt) return;
        _presetsBuilt = true;
        ThemePresetPanel.Children.Clear();
        foreach (var p in Presets)
        {
            var bg = ParseColor(p.Bg, Colors.White);
            var chip = new RadioButton
            {
                Style = (Style)FindResource("Chip"),
                GroupName = "SettingsReaderTheme",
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
            System.Windows.Automation.AutomationProperties.SetAutomationId(chip, "SettingsTheme_" + p.Id);
            chip.Checked += (_, _) =>
            {
                if (_init) return;
                var s = AppServices.Store.Settings;
                s.readerTheme = p.Id;
                s.readerBgColor = p.Bg;
                s.readerTextColor = p.Fg;
                AppServices.Store.SaveSettings();
                BgColorBox.Text = p.Bg;
                FgColorBox.Text = p.Fg;
                UpdatePreview();
            };
            ThemePresetPanel.Children.Add(chip);
        }
    }

    private static void SelectComboByTag(ComboBox combo, string? tag)
    {
        for (var i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem it && (it.Tag as string) == tag)
            {
                combo.SelectedIndex = i;
                return;
            }
        }
    }

    private void LoadFromSettings()
    {
        _init = true;
        try
        {
            var s = AppServices.Store.Settings;
            BuildPresets();
            SelectComboByTag(ThemeCombo, s.theme);
            foreach (var rb in ThemePresetPanel.Children.OfType<RadioButton>())
                rb.IsChecked = (rb.Tag as string) == s.readerTheme;
            BgColorBox.Text = s.readerBgColor;
            FgColorBox.Text = s.readerTextColor;

            FontCombo.Items.Clear();
            foreach (var f in Fonts.SystemFontFamilies.Select(f => f.Source).Distinct().OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase))
                FontCombo.Items.Add(f);
            var fi = FontCombo.Items.IndexOf(s.readerFontFamily);
            FontCombo.SelectedIndex = fi >= 0 ? fi : 0;

            FontSizeSlider.Value = Math.Clamp(s.readerFontSize, FontSizeSlider.Minimum, FontSizeSlider.Maximum);
            LineHeightSlider.Value = Math.Clamp(s.readerLineHeight, LineHeightSlider.Minimum, LineHeightSlider.Maximum);
            ParaSpacingSlider.Value = Math.Clamp(s.readerParagraphSpacing, ParaSpacingSlider.Minimum, ParaSpacingSlider.Maximum);
            PageWidthSlider.Value = Math.Clamp(s.readerPageWidth, PageWidthSlider.Minimum, PageWidthSlider.Maximum);
            CacheCountSlider.Value = Math.Clamp(s.readerCacheNextCount, CacheCountSlider.Minimum, CacheCountSlider.Maximum);
            FontSizeValue.Text = $"{s.readerFontSize:0} px";
            LineHeightValue.Text = $"{s.readerLineHeight:0.00} 倍";
            ParaSpacingValue.Text = $"{s.readerParagraphSpacing:0.0} 字";
            PageWidthValue.Text = $"{s.readerPageWidth:0} px";
            CacheCountValue.Text = $"{s.readerCacheNextCount} 章";
            IndentCheck.IsChecked = !string.IsNullOrEmpty(s.readerIndent);
            BoldCheck.IsChecked = s.readerBold;
            AutoCacheCheck.IsChecked = s.readerAutoCache;
            PageModeRadio.IsChecked = s.readerPageMode != "scroll";
            ScrollModeRadio.IsChecked = s.readerPageMode == "scroll";
            ConvertCombo.SelectedIndex = Math.Clamp(s.chineseConvert, 0, 2);

            UaBox.Text = s.userAgent;
            TimeoutBox.Text = s.timeoutSeconds.ToString(CultureInfo.InvariantCulture);
            ProxyBox.Text = s.proxy ?? "";
            ThreadsSlider.Value = Math.Clamp(s.searchThreads, 1, 16);
            ThreadsValue.Text = $"{Math.Clamp(s.searchThreads, 1, 16)} 个";

            RateSlider.Value = Math.Clamp(s.ttsRate, -5, 5);
            VolumeSlider.Value = Math.Clamp(s.ttsVolume, 0, 100);
            PrefetchSlider.Value = Math.Clamp(s.ttsPrefetch, 0, 5);
            RateValue.Text = FormatTtsRate(s.ttsRate);
            VolumeValue.Text = $"{s.ttsVolume}%";
            PrefetchValue.Text = $"{s.ttsPrefetch} 句";
            TtsAutoNextCheck.IsChecked = s.ttsAutoNext;
            TtsHighlightCheck.IsChecked = s.ttsHighlight;
            TtsFollowCheck.IsChecked = s.ttsFollow;
            TtsPreviewStatus.Text = "";
            RefreshTtsList(s.ttsSourceId);

            SyncEnabledCheck.IsChecked = s.syncEnabled;
            SyncUrlBox.Text = s.syncServerUrl;
            SyncTokenBox.Password = s.syncToken ?? "";
            SyncDeviceBox.Text = s.syncDeviceName ?? "";
            SyncFpBox.Text = s.syncCertFingerprint ?? "";

            LoadDataStats();
            VersionText.Text = $"版本 {AppServices.Version} · .NET {Environment.Version} · Windows 原生 WPF 应用";
        }
        catch { }
        finally
        {
            _init = false;
            UpdatePreview();
        }
    }

    private void LoadDataStats()
    {
        var store = AppServices.Store;
        DataPathBox.Text = store.Root;
        var chapters = 0;
        try
        {
            var dir = System.IO.Path.Combine(store.Root, "chapters");
            if (Directory.Exists(dir)) chapters = Directory.EnumerateFiles(dir, "*.txt", SearchOption.AllDirectories).Count();
        }
        catch { }
        DataStatsText.Text = $"书架 {store.Books.Count} 本 · 书源 {store.Sources.Count} 个 · 替换规则 {store.ReplaceRules.Count} 条 · 书签 {store.Bookmarks.Count} 个 · 订阅 {store.RssSources.Count} 个 · 累计阅读 {UiUtil.FormatDuration(store.GetTotalReadingSeconds())}";
        CacheSizeText.Text = $"缓存占用：{UiUtil.FormatSize(store.GetCacheSizeBytes())}（章节缓存 {chapters} 个文件）· 数据目录：{store.Root}";
        var (ttsFiles, ttsBytes) = AppServices.Tts.GetCacheStats();
        var ttsEnabled = store.HttpTtsSources.Count(x => x.enabled && !string.IsNullOrWhiteSpace(x.url));
        if (TtsCacheText != null)
            TtsCacheText.Text = $"朗读缓存：{ttsFiles} 个音频片段，{UiUtil.FormatSize(ttsBytes)} · 已配置 TTS 服务 {store.HttpTtsSources.Count} 个（可用 {ttsEnabled} 个）";
    }

    private static string FormatTtsRate(int rate) => rate > 0 ? $"+{rate}" : rate.ToString(CultureInfo.InvariantCulture);

    private HttpTtsSource? ResolveActiveTtsSource()
    {
        var store = AppServices.Store;
        var enabled = store.HttpTtsSources.Where(x => x.enabled && !string.IsNullOrWhiteSpace(x.url)).OrderBy(x => x.customOrder).ThenBy(x => x.id).ToList();
        if (enabled.Count == 0) return null;
        var id = store.Settings.ttsSourceId;
        return enabled.FirstOrDefault(x => x.id == id) ?? enabled[0];
    }

    internal int TtsCountForTest => _ttsVms.Count;
    internal string TtsPreviewStatusForTest => TtsPreviewStatus.Text;
    internal string TtsHintForTest => TtsHint.Text;

    private void RefreshTtsList(long? preferId = null)
    {
        var oldInit = _init;
        _init = true;
        try
        {
            var store = AppServices.Store;
            var active = ResolveActiveTtsSource();
            var activeId = active?.id ?? 0;
            var list = store.HttpTtsSources.OrderBy(x => x.customOrder).ThenBy(x => x.id).ToList();
            _ttsVms = list.Select(src => new TtsSourceVm { Source = src, ActiveVisibility = src.id == activeId ? Visibility.Visible : Visibility.Collapsed }).ToList();
            TtsSourceList.ItemsSource = _ttsVms;
            var pick = _ttsVms.FirstOrDefault(v => v.Id == (preferId ?? activeId)) ?? _ttsVms.FirstOrDefault();
            TtsSourceList.SelectedItem = pick;
            if (pick == null && _ttsVms.Count > 0) TtsSourceList.SelectedIndex = 0;
            UpdateTtsHint();
            TtsPreviewStopButton.Visibility = _previewing ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _init = oldInit; }
    }

    private void UpdateTtsHint()
    {
        var store = AppServices.Store;
        if (_ttsVms.Count == 0)
        {
            TtsHint.Text = "还没有 TTS 服务：点击“添加服务”，填写返回音频流的地址模板，例如 https://tts.example.com/speech?text={{encodeURIComponent(speakText)}}&speed={{speakSpeed}} 。服务返回 MP3 或 WAV 音频流即可，响应不能是 JSON/纯文本错误。";
            return;
        }
        var active = ResolveActiveTtsSource();
        var enabled = store.HttpTtsSources.Count(x => x.enabled && !string.IsNullOrWhiteSpace(x.url));
        TtsHint.Text = $"共 {store.HttpTtsSources.Count} 个服务（可用 {enabled} 个）· 当前：{active?.displayName ?? "无可用服务"} · 阅读时点击顶部朗读按钮或按 T 键开始朗读。";
    }

    private void UpdateActiveBadges(long activeId)
    {
        foreach (var vm in _ttsVms) vm.ActiveVisibility = vm.Id == activeId ? Visibility.Visible : Visibility.Collapsed;
        try { TtsSourceList.Items.Refresh(); } catch { }
        UpdateTtsHint();
    }

    private void TtsSourceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_init) return;
        if (TtsSourceList.SelectedItem is not TtsSourceVm vm) return;
        var s = AppServices.Store.Settings;
        if (!vm.Source.enabled || string.IsNullOrWhiteSpace(vm.Source.url))
        {
            TtsPreviewStatus.Text = "该服务已停用或地址为空，无法设为当前服务";
            return;
        }
        if (s.ttsSourceId != vm.Id)
        {
            s.ttsSourceId = vm.Id;
            AppServices.Store.SaveSettings();
        }
        UpdateActiveBadges(vm.Id);
        TtsPreviewStatus.Text = $"当前服务：{vm.Name}";
    }

    private void UpdatePreview()
    {
        var s = AppServices.Store.Settings;
        var bg = ParseColor(s.readerBgColor, Color.FromRgb(0xF6, 0xF1, 0xE4));
        var fg = ParseColor(s.readerTextColor, Color.FromRgb(0x2B, 0x26, 0x20));
        PreviewBorder.Background = new SolidColorBrush(bg);
        PreviewTitle.Foreground = new SolidColorBrush(fg);
        PreviewText.Foreground = new SolidColorBrush(fg);
        var family = string.IsNullOrWhiteSpace(s.readerFontFamily) ? "Microsoft YaHei UI" : s.readerFontFamily;
        PreviewTitle.FontFamily = new FontFamily(family);
        PreviewText.FontFamily = new FontFamily(family);
        PreviewTitle.FontSize = Math.Max(14, s.readerFontSize + 2);
        PreviewText.FontSize = s.readerFontSize;
        PreviewText.LineHeight = s.readerFontSize * s.readerLineHeight;
        PreviewText.FontWeight = s.readerBold ? FontWeights.SemiBold : FontWeights.Normal;
        foreach (var tb in UiUtil.FindVisualChildren<TextBlock>(PreviewBorder))
        {
            if (tb != PreviewTitle && tb != PreviewText)
            {
                tb.Foreground = new SolidColorBrush(Color.FromArgb(150, fg.R, fg.G, fg.B));
                tb.FontFamily = new FontFamily(family);
            }
        }
    }

    // ------------------------------------------------------------------ 事件

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_init || ThemeCombo.SelectedItem is not ComboBoxItem item) return;
        var theme = item.Tag as string ?? "system";
        AppServices.Store.Settings.theme = theme;
        AppServices.Store.SaveSettings();
        ThemeManager.Apply(theme);
        MainWindow.Instance?.RefreshThemeIndicator();
        MainWindow.Instance?.Toast("主题已更新");
    }

    private void ApplyColors_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var bg = (Color)ColorConverter.ConvertFromString(BgColorBox.Text.Trim());
            var fg = (Color)ColorConverter.ConvertFromString(FgColorBox.Text.Trim());
            var s = AppServices.Store.Settings;
            s.readerTheme = "custom";
            s.readerBgColor = $"#{bg.R:X2}{bg.G:X2}{bg.B:X2}";
            s.readerTextColor = $"#{fg.R:X2}{fg.G:X2}{fg.B:X2}";
            AppServices.Store.SaveSettings();
            foreach (var rb in ThemePresetPanel.Children.OfType<RadioButton>()) rb.IsChecked = false;
            UpdatePreview();
            MainWindow.Instance?.Toast("阅读配色已保存，将在下次打开阅读界面时生效");
        }
        catch
        {
            MainWindow.Instance?.Toast("颜色格式无效，请输入 #RRGGBB 十六进制颜色");
        }
    }

    private void FontCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_init || FontCombo.SelectedItem is not string font) return;
        AppServices.Store.Settings.readerFontFamily = font;
        AppServices.Store.SaveSettings();
        UpdatePreview();
    }

    private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_init || !IsLoaded) return;
        var s = AppServices.Store.Settings;
        s.readerFontSize = FontSizeSlider.Value;
        s.readerLineHeight = LineHeightSlider.Value;
        s.readerParagraphSpacing = ParaSpacingSlider.Value;
        s.readerPageWidth = PageWidthSlider.Value;
        s.readerCacheNextCount = (int)Math.Round(CacheCountSlider.Value);
        s.searchThreads = (int)Math.Round(ThreadsSlider.Value);
        FontSizeValue.Text = $"{s.readerFontSize:0} px";
        LineHeightValue.Text = $"{s.readerLineHeight:0.00} 倍";
        ParaSpacingValue.Text = $"{s.readerParagraphSpacing:0.0} 字";
        PageWidthValue.Text = $"{s.readerPageWidth:0} px";
        CacheCountValue.Text = $"{s.readerCacheNextCount} 章";
        ThreadsValue.Text = $"{s.searchThreads} 个";
        AppServices.Store.SaveSettings();
        UpdatePreview();
    }

    private void Option_Click(object sender, RoutedEventArgs e)
    {
        if (_init || !IsLoaded) return;
        var s = AppServices.Store.Settings;
        s.readerIndent = IndentCheck.IsChecked == true ? "　　" : "";
        s.readerBold = BoldCheck.IsChecked == true;
        s.readerAutoCache = AutoCacheCheck.IsChecked == true;
        AppServices.Store.SaveSettings();
        UpdatePreview();
    }

    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        if (_init || !IsLoaded) return;
        AppServices.Store.Settings.readerPageMode = ScrollModeRadio.IsChecked == true ? "scroll" : "page";
        AppServices.Store.SaveSettings();
    }

    private void ConvertCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_init || ConvertCombo.SelectedItem is not ComboBoxItem item) return;
        if (!int.TryParse(item.Tag as string, out var val)) return;
        AppServices.Store.Settings.chineseConvert = val;
        AppServices.Store.SaveSettings();
    }

    private void ApplyNetwork_Click(object sender, RoutedEventArgs e)
    {
        var s = AppServices.Store.Settings;
        var ua = UaBox.Text.Trim();
        if (ua.Length == 0)
        {
            MainWindow.Instance?.Toast("User-Agent 不能为空");
            return;
        }
        if (!int.TryParse(TimeoutBox.Text.Trim(), out var timeout) || timeout < 5 || timeout > 300)
        {
            MainWindow.Instance?.Toast("请求超时需为 5 ~ 300 之间的整数（秒）");
            return;
        }
        var proxy = ProxyBox.Text.Trim();
        if (proxy.Length > 0)
        {
            if (!Uri.TryCreate(proxy, UriKind.Absolute, out var pu) || (pu.Scheme != "http" && pu.Scheme != "https" && pu.Scheme != "socks5"))
            {
                MainWindow.Instance?.Toast("代理地址格式无效，例如 http://127.0.0.1:7890");
                return;
            }
        }
        s.userAgent = ua;
        s.timeoutSeconds = timeout;
        s.proxy = proxy.Length == 0 ? null : proxy;
        s.searchThreads = (int)Math.Round(ThreadsSlider.Value);
        AppServices.Store.SaveSettings();
        AppServices.ApplyNetworkSettings();
        MainWindow.Instance?.Toast("网络设置已保存并应用" + (proxy.Length > 0 ? "（代理修改将在重启应用后生效）" : ""));
    }

    private void TtsSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_init || !IsLoaded) return;
        var s = AppServices.Store.Settings;
        s.ttsRate = (int)Math.Round(RateSlider.Value);
        s.ttsVolume = (int)Math.Round(VolumeSlider.Value);
        s.ttsPrefetch = (int)Math.Round(PrefetchSlider.Value);
        RateValue.Text = FormatTtsRate(s.ttsRate);
        VolumeValue.Text = $"{s.ttsVolume}%";
        PrefetchValue.Text = $"{s.ttsPrefetch} 句";
        AppServices.Store.SaveSettings();
    }

    private void TtsOption_Click(object sender, RoutedEventArgs e)
    {
        if (_init || !IsLoaded) return;
        var s = AppServices.Store.Settings;
        s.ttsAutoNext = TtsAutoNextCheck.IsChecked == true;
        s.ttsHighlight = TtsHighlightCheck.IsChecked == true;
        s.ttsFollow = TtsFollowCheck.IsChecked == true;
        AppServices.Store.SaveSettings();
    }

    private void AddTtsSource_Click(object sender, RoutedEventArgs e)
    {
        var win = new TtsSourceEditWindow(null) { Owner = Window.GetWindow(this) };
        win.ShowDialog();
        if (win.Saved)
        {
            LoadFromSettings();
            LoadDataStats();
            MainWindow.Instance?.Toast("已添加 TTS 服务");
        }
    }

    private void EditTtsSource_Click(object sender, RoutedEventArgs e)
    {
        if (TtsSourceList.SelectedItem is not TtsSourceVm vm)
        {
            MainWindow.Instance?.Toast("请先在列表中选择要编辑的 TTS 服务");
            return;
        }
        var win = new TtsSourceEditWindow(vm.Source) { Owner = Window.GetWindow(this) };
        win.ShowDialog();
        if (win.Saved)
        {
            LoadFromSettings();
            LoadDataStats();
            MainWindow.Instance?.Toast("TTS 服务已保存");
        }
    }

    private void DeleteTtsSource_Click(object sender, RoutedEventArgs e)
    {
        if (TtsSourceList.SelectedItem is not TtsSourceVm vm)
        {
            MainWindow.Instance?.Toast("请先在列表中选择要删除的 TTS 服务");
            return;
        }
        if (!UiUtil.Confirm(Window.GetWindow(this), $"确定删除 TTS 服务“{vm.Name}”吗？\n{vm.Source.url}", "删除 TTS 服务")) return;
        AppServices.Store.RemoveTtsSource(vm.Id);
        if (AppServices.Store.Settings.ttsSourceId == vm.Id)
        {
            AppServices.Store.Settings.ttsSourceId = 0;
            AppServices.Store.SaveSettings();
        }
        LoadFromSettings();
        LoadDataStats();
        MainWindow.Instance?.Toast("已删除 TTS 服务");
    }

    private void ImportTtsSources_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "导入 TTS 服务",
            Filter = "TTS 服务 JSON (*.json;*.txt)|*.json;*.txt|所有文件 (*.*)|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        var allErrors = new List<string>();
        var added = 0;
        var updated = 0;
        foreach (var file in dlg.FileNames)
        {
            try
            {
                var list = ParseTtsImport(File.ReadAllText(file), allErrors);
                foreach (var src in list)
                {
                    if (AppServices.Store.HttpTtsSources.Any(x => x.id == src.id)) updated++;
                    else added++;
                    AppServices.Store.UpsertTtsSource(src);
                }
            }
            catch (Exception ex) { allErrors.Add(System.IO.Path.GetFileName(file) + "：" + ex.Message); }
        }
        LoadFromSettings();
        LoadDataStats();
        MainWindow.Instance?.Toast($"导入 TTS 服务：新增 {added}，更新 {updated}" + (allErrors.Count > 0 ? $"，{allErrors.Count} 条失败" : ""));
        if (allErrors.Count > 0)
            UiUtil.ShowInfo(Window.GetWindow(this), "部分内容解析失败：\n\n" + string.Join("\n", allErrors.Take(8)), "导入 TTS 服务");
    }

    private static List<HttpTtsSource> ParseTtsImport(string text, List<string> errors)
    {
        var list = DataStore.ParseTtsSourcesJson(text, out var errs);
        errors.AddRange(errs);
        return list;
    }

    private void ExportTtsSources_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Title = "导出 TTS 服务", Filter = "JSON 文件 (*.json)|*.json", FileName = "TTS服务.json" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, DataStore.TtsSourcesToJson(AppServices.Store.HttpTtsSources), new System.Text.UTF8Encoding(false));
            MainWindow.Instance?.Toast($"已导出 {AppServices.Store.HttpTtsSources.Count} 个 TTS 服务");
        }
        catch (Exception ex) { UiUtil.ShowInfo(Window.GetWindow(this), "导出失败：" + ex.Message); }
    }

    private void StopTtsPreviewInternal(bool resetStatus)
    {
        _previewCts?.Cancel();
        _previewCts = null;
        _previewToken++;
        _previewing = false;
        try { _previewAudio?.Stop(); } catch { }
        if (TtsPreviewStopButton != null) TtsPreviewStopButton.Visibility = Visibility.Collapsed;
        if (TtsPreviewButton != null) TtsPreviewButton.IsEnabled = true;
        if (resetStatus && TtsPreviewStatus != null) TtsPreviewStatus.Text = "";
    }

    private void EnsurePreviewAudio()
    {
        if (_previewAudio != null) return;
        _previewAudio = AppServices.CreateAudioPlayback();
        _previewAudio.PlaybackEnded += token =>
        {
            if (token != _previewToken) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _previewing = false;
                TtsPreviewStatus.Text = "试听完成";
                TtsPreviewStopButton.Visibility = Visibility.Collapsed;
            }));
        };
        _previewAudio.PlaybackFailed += (token, message) =>
        {
            if (token != _previewToken) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _previewing = false;
                TtsPreviewStatus.Text = "播放失败：" + message;
                TtsPreviewStopButton.Visibility = Visibility.Collapsed;
                MainWindow.Instance?.Toast("试听播放失败：" + message);
            }));
        };
    }

    private void TestTts_Click(object sender, RoutedEventArgs e) => _ = RunTtsPreviewAsync();

    internal Task RunTtsPreviewForTestAsync() => RunTtsPreviewAsync();

    private async Task RunTtsPreviewAsync()
    {
        var source = ResolveActiveTtsSource();
        if (source == null)
        {
            TtsPreviewStatus.Text = "没有可用的 TTS 服务，请先添加并启用服务。";
            MainWindow.Instance?.Toast("请先添加可用的 TTS 服务");
            return;
        }
        StopTtsPreviewInternal(resetStatus: false);
        var cts = new CancellationTokenSource();
        _previewCts = cts;
        var ct = cts.Token;
        TtsPreviewButton.IsEnabled = false;
        TtsPreviewStopButton.Visibility = Visibility.Visible;
        TtsPreviewStatus.Text = $"正在请求“{source.displayName}”…";
        try
        {
            var s = AppServices.Store.Settings;
            var speed = 5 + Math.Clamp(s.ttsRate, -5, 5);
            var path = await AppServices.Tts.GetAudioFileAsync(source, "你好，这是一段在线朗读服务的试听文本。", speed, ct);
            if (ct.IsCancellationRequested) return;
            EnsurePreviewAudio();
            var token = ++_previewToken;
            _previewing = true;
            TtsPreviewStatus.Text = $"已获取音频（{new FileInfo(path).Length / 1024.0:0.0} KB），正在播放…";
            TtsPreviewStopButton.IsEnabled = true;
            await _previewAudio!.PlayFileAsync(path, s.ttsVolume, token, ct);
        }
        catch (OperationCanceledException)
        {
            TtsPreviewStatus.Text = "已取消试听";
        }
        catch (Exception ex)
        {
            TtsPreviewStatus.Text = "试听失败：" + ex.Message;
            MainWindow.Instance?.Toast("试听失败：" + ex.Message);
            TtsPreviewStopButton.Visibility = Visibility.Collapsed;
        }
        finally
        {
            TtsPreviewButton.IsEnabled = true;
            if (!_previewing) TtsPreviewStopButton.Visibility = Visibility.Collapsed;
        }
    }

    private void StopTtsPreview_Click(object sender, RoutedEventArgs e)
    {
        StopTtsPreviewInternal(resetStatus: false);
        TtsPreviewStatus.Text = "已停止试听";
    }

    private void ClearTtsCache_Click(object sender, RoutedEventArgs e)
    {
        if (!UiUtil.Confirm(Window.GetWindow(this), "确定清理全部朗读音频缓存吗？之后朗读会重新请求 TTS 服务。", "清理朗读缓存")) return;
        AppServices.Tts.ClearCache();
        LoadDataStats();
        MainWindow.Instance?.Toast("朗读缓存已清理");
    }

    private void OpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + AppServices.Store.Root + "\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MainWindow.Instance?.Toast("无法打开数据目录：" + ex.Message);
        }
    }

    private void ClearChapters_Click(object sender, RoutedEventArgs e)
    {
        if (!UiUtil.Confirm(Window.GetWindow(this), "确定清理全部章节缓存吗？\n已下载/缓存的网络章节需要重新联网获取，阅读进度不受影响。", "清理章节缓存")) return;
        AppServices.Store.ClearChapterCache();
        LoadDataStats();
        MainWindow.Instance?.Toast("章节缓存已清理");
    }

    private void ClearCovers_Click(object sender, RoutedEventArgs e)
    {
        if (!UiUtil.Confirm(Window.GetWindow(this), "确定清理封面与正文图片缓存吗？\n之后浏览时会重新下载。", "清理图片缓存")) return;
        AppServices.Store.ClearCoverCache();
        LoadDataStats();
        MainWindow.Instance?.Toast("封面与图片缓存已清理");
    }

    private void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        if (!UiUtil.Confirm(Window.GetWindow(this), "确定清理全部缓存吗？（章节缓存、封面/图片缓存）", "清理全部缓存")) return;
        AppServices.Store.ClearAllCaches();
        LoadDataStats();
        MainWindow.Instance?.Toast("全部缓存已清理");
    }

    private void ExportBackup_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "导出备份",
            Filter = "备份文件 (*.zip)|*.zip",
            FileName = $"LegadoPC-备份-{DateTime.Now:yyyyMMdd-HHmm}.zip"
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            AppServices.Backup.Export(dlg.FileName);
            var size = new System.IO.FileInfo(dlg.FileName).Length;
            UiUtil.ShowInfo(Window.GetWindow(this), $"备份已导出：\n{dlg.FileName}\n\n大小：{UiUtil.FormatSize(size)}\n包含书籍、书源、替换规则、书签、订阅、设置与封面。", "导出备份");
        }
        catch (Exception ex)
        {
            UiUtil.ShowInfo(Window.GetWindow(this), "导出备份失败：" + ex.Message);
        }
    }

    private void ImportBackup_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "恢复备份", Filter = "备份文件 (*.zip)|*.zip|所有文件 (*.*)|*.*" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        if (!UiUtil.Confirm(Window.GetWindow(this), "恢复备份将把备份中的书籍、书源、替换规则、书签、订阅与设置合并到当前数据（相同项以备份为准）。\n是否继续？", "恢复备份")) return;
        try
        {
            var summary = AppServices.Backup.Import(dlg.FileName);
            ThemeManager.Apply(AppServices.Store.Settings.theme);
            MainWindow.Instance?.RefreshThemeIndicator();
            AppServices.ApplyNetworkSettings();
            LoadFromSettings();
            UiUtil.ShowInfo(Window.GetWindow(this), $"恢复完成：\n书籍 {summary.books} 本 · 书源 {summary.sources} 个 · 替换规则 {summary.replaceRules} 条 · 书签 {summary.bookmarks} 个 · 订阅源 {summary.rssSources} 个 · 文章 {summary.rssArticles} 篇 · 封面 {summary.covers} 张", "恢复备份");
        }
        catch (Exception ex)
        {
            UiUtil.ShowInfo(Window.GetWindow(this), "恢复备份失败：" + ex.Message);
        }
    }

    private void RuleHelp_Click(object sender, RoutedEventArgs e)
    {
        new RuleHelpWindow { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private void Shortcuts_Click(object sender, RoutedEventArgs e)
    {
        var text = "阅读界面鼠标操作：\n\n" +
                   "单击正文左侧 / 右侧　　上一页 / 下一页（滚动模式下翻一屏）\n" +
                   "单击正文中部　　　　　打开 / 关闭阅读菜单\n" +
                   "右键正文　　　　　　　打开 / 关闭阅读菜单\n" +
                   "顶部 ⋯ 按钮　　　　　 打开 / 关闭阅读菜单\n\n" +
                   "阅读界面快捷键：\n\n" +
                   "M　　　　　　　　 打开 / 关闭阅读菜单\n" +
                   "← / PageUp　　　　上一页\n" +
                   "→ / PageDown / 空格　下一页（Shift+空格 上一页）\n" +
                   "↑ / ↓　　　　　　 翻页模式：上一章 / 下一章；滚动模式：上下滚动\n" +
                   "Home / End　　　　章首 / 章末\n" +
                   "[ / ]　　　　　　 上一章 / 下一章\n" +
                   "+ / -　　　　　　 放大 / 缩小字号\n" +
                   "B　　　　　　　　 添加 / 移除本章书签\n" +
                   "T　　　　　　　　 开始 / 暂停朗读\n" +
                   "F11　　　　　　　 切换全屏\n" +
                   "Esc　　　　　　　 关闭面板 / 退出全屏 / 返回书架\n\n" +
                   "在主界面中可使用左侧导航在书架、发现、搜索、订阅、书源、替换净化与设置之间切换。";
        UiUtil.ShowInfo(Window.GetWindow(this), text, "快捷键说明");
    }
}
