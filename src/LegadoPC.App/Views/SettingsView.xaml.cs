using System.IO;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LegadoPC.App.Services;
using LegadoPC.Core.Models;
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

    public SettingsView()
    {
        InitializeComponent();
    }

    public void OnNavigatedTo()
    {
        LoadFromSettings();
    }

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

            VoiceCombo.Items.Clear();
            VoiceCombo.Items.Add(new ComboBoxItem { Content = "系统默认语音", Tag = "" });
            var voices = AppServices.Tts.GetVoices();
            foreach (var v in voices) VoiceCombo.Items.Add(new ComboBoxItem { Content = v, Tag = v });
            SelectComboByTag(VoiceCombo, s.ttsVoice ?? "");
            if (VoiceCombo.SelectedIndex < 0) VoiceCombo.SelectedIndex = 0;
            RateSlider.Value = Math.Clamp(s.ttsRate, -10, 10);
            VolumeSlider.Value = Math.Clamp(s.ttsVolume, 0, 100);
            RateValue.Text = s.ttsRate > 0 ? $"+{s.ttsRate}" : s.ttsRate.ToString(CultureInfo.InvariantCulture);
            VolumeValue.Text = $"{s.ttsVolume}%";
            VoiceHint.Text = AppServices.Tts.IsAvailable
                ? (voices.Count > 0 ? $"已检测到 {voices.Count} 个系统语音。朗读时可在阅读界面顶部点击朗读按钮或按 T 键。" : "系统未安装语音包，请到 Windows 设置 → 时间和语言 → 语音 中添加语音。")
                : "当前系统不支持语音合成（System.Speech 不可用）。";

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
        s.ttsRate = (int)Math.Round(RateSlider.Value);
        s.ttsVolume = (int)Math.Round(VolumeSlider.Value);
        FontSizeValue.Text = $"{s.readerFontSize:0} px";
        LineHeightValue.Text = $"{s.readerLineHeight:0.00} 倍";
        ParaSpacingValue.Text = $"{s.readerParagraphSpacing:0.0} 字";
        PageWidthValue.Text = $"{s.readerPageWidth:0} px";
        CacheCountValue.Text = $"{s.readerCacheNextCount} 章";
        ThreadsValue.Text = $"{s.searchThreads} 个";
        RateValue.Text = s.ttsRate > 0 ? $"+{s.ttsRate}" : s.ttsRate.ToString(CultureInfo.InvariantCulture);
        VolumeValue.Text = $"{s.ttsVolume}%";
        AppServices.Store.SaveSettings();
        AppServices.Tts.Configure(s.ttsVoice, s.ttsRate, s.ttsVolume);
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

    private void VoiceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_init || VoiceCombo.SelectedItem is not ComboBoxItem item) return;
        var s = AppServices.Store.Settings;
        s.ttsVoice = string.IsNullOrEmpty(item.Tag as string) ? null : item.Tag as string;
        AppServices.Store.SaveSettings();
        AppServices.Tts.Configure(s.ttsVoice, s.ttsRate, s.ttsVolume);
    }

    private void TestVoice_Click(object sender, RoutedEventArgs e)
    {
        if (!AppServices.Tts.IsAvailable)
        {
            MainWindow.Instance?.Toast("当前系统不支持语音合成");
            return;
        }
        var s = AppServices.Store.Settings;
        AppServices.Tts.Configure(s.ttsVoice, s.ttsRate, s.ttsVolume);
        AppServices.Tts.Speak("你好，欢迎使用开源阅读。");
        MainWindow.Instance?.Toast("正在试听朗读效果…");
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
        var text = "阅读界面快捷键：\n\n" +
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
