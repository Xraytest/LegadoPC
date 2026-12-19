using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LegadoPC.App.Services;
using LegadoPC.Core.Models;
using LegadoPC.Core.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LegadoPC.App.Views;

public partial class SourceEditWindow : Window
{
    private readonly BookSource? _original;
    private readonly bool _startTest;
    private readonly string _originalJson;
    private CancellationTokenSource? _testCts;
    public bool Saved { get; private set; }

    public SourceEditWindow(BookSource? source, bool startTest)
    {
        InitializeComponent();
        _original = source;
        _startTest = startTest;
        HeaderTitle.Text = source == null ? "新建书源" : "编辑书源";
        Title = source == null ? "新建书源" : $"编辑书源 · {source.bookSourceName}";
        _originalJson = source == null ? BuildTemplateJson() : ToEditableJson(source);
        JsonEditor.Text = _originalJson;
        UpdateInfoPreview();
        Loaded += (_, _) =>
        {
            if (_startTest) Test_Click(this, new RoutedEventArgs());
        };
        Closed += (_, _) => _testCts?.Cancel();
    }

    private static string BuildTemplateJson()
    {
        var template = new JObject
        {
            ["bookSourceUrl"] = "",
            ["bookSourceName"] = "",
            ["bookSourceGroup"] = "",
            ["bookSourceType"] = 0,
            ["enabled"] = true,
            ["enabledExplore"] = true,
            ["customOrder"] = 0,
            ["searchUrl"] = "",
            ["exploreUrl"] = "",
            ["header"] = "{\"User-Agent\":\"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36\"}",
            ["ruleSearch"] = new JObject
            {
                ["bookList"] = "", ["name"] = "", ["author"] = "", ["intro"] = "", ["kind"] = "",
                ["lastChapter"] = "", ["updateTime"] = "", ["bookUrl"] = "", ["coverUrl"] = "", ["wordCount"] = ""
            },
            ["ruleExplore"] = new JObject
            {
                ["bookList"] = "", ["name"] = "", ["author"] = "", ["intro"] = "", ["kind"] = "",
                ["lastChapter"] = "", ["updateTime"] = "", ["bookUrl"] = "", ["coverUrl"] = "", ["wordCount"] = ""
            },
            ["ruleBookInfo"] = new JObject
            {
                ["init"] = "", ["name"] = "", ["author"] = "", ["intro"] = "", ["kind"] = "", ["lastChapter"] = "",
                ["updateTime"] = "", ["coverUrl"] = "", ["tocUrl"] = "", ["wordCount"] = "", ["canReName"] = "", ["downloadUrls"] = ""
            },
            ["ruleToc"] = new JObject
            {
                ["preUpdateJs"] = "", ["chapterList"] = "", ["chapterName"] = "", ["chapterUrl"] = "",
                ["formatJs"] = "", ["isVolume"] = "", ["isVip"] = "", ["isPay"] = "", ["updateTime"] = "", ["nextTocUrl"] = ""
            },
            ["ruleContent"] = new JObject
            {
                ["content"] = "", ["title"] = "", ["nextContentUrl"] = "", ["webJs"] = "",
                ["sourceRegex"] = "", ["replaceRegex"] = "", ["imageStyle"] = "", ["imageDecode"] = "", ["payAction"] = ""
            }
        };
        return template.ToString(Formatting.Indented);
    }

    /// <summary>序列化为可编辑 JSON，并把字符串形态的规则字段展开为对象便于阅读。</summary>
    private static string ToEditableJson(BookSource source)
    {
        var jo = JObject.FromObject(source, JsonSerializer.Create(LegadoPC.Core.Models.Settings.DefaultSettings));
        foreach (var name in new[] { "ruleSearch", "ruleExplore", "ruleBookInfo", "ruleToc", "ruleContent" })
        {
            if (jo[name] is JValue v && v.Value is string s && s.TrimStart().StartsWith("{"))
            {
                try { jo[name] = JObject.Parse(s); } catch { }
            }
        }
        if (jo["header"] is JValue hv && hv.Value is string hs && hs.TrimStart().StartsWith("{"))
        {
            // 保持 header 为字符串（Legado 约定）
        }
        return jo.ToString(Formatting.Indented);
    }

    private bool TryParseSource(out BookSource? source, out string error)
    {
        source = null;
        error = "";
        var text = JsonEditor.Text?.Trim() ?? "";
        if (text.Length == 0)
        {
            error = "内容不能为空";
            return false;
        }
        try
        {
            var token = JToken.Parse(text);
            if (token is not JObject jo)
            {
                error = "书源必须是一个 JSON 对象（{ ... }），而非数组或其他类型";
                return false;
            }
            var serializer = JsonSerializer.Create(LegadoPC.Core.Models.Settings.DefaultSettings);
            source = jo.ToObject<BookSource>(serializer);
            if (source == null)
            {
                error = "无法解析为书源对象";
                return false;
            }
            if (string.IsNullOrWhiteSpace(source.bookSourceUrl))
            {
                error = "bookSourceUrl 不能为空";
                return false;
            }
            if (string.IsNullOrWhiteSpace(source.bookSourceName))
            {
                source.bookSourceName = source.bookSourceUrl.Trim();
            }
            source.bookSourceUrl = source.bookSourceUrl.Trim();
            return true;
        }
        catch (JsonException ex)
        {
            error = "JSON 语法错误：" + ex.Message;
            return false;
        }
        catch (Exception ex)
        {
            error = "解析失败：" + ex.Message;
            return false;
        }
    }

    private void UpdateInfoPreview()
    {
        if (!TryParseSource(out var src, out var err) || src == null)
        {
            InfoName.Text = "尚未解析出有效书源";
            InfoGroup.Text = "";
            InfoUrl.Text = "";
            InfoRules.Text = "";
            return;
        }
        InfoName.Text = $"名称：{src.bookSourceName}";
        InfoGroup.Text = $"分组：{(string.IsNullOrWhiteSpace(src.bookSourceGroup) ? "未分组" : src.bookSourceGroup)} · 类型：{(src.bookSourceType == 0 ? "文本" : src.bookSourceType.ToString())}";
        InfoUrl.Text = $"地址：{src.bookSourceUrl}";
        var rules = new List<string>();
        if (src.ruleSearch?.bookList != null) rules.Add("搜索");
        if (src.exploreUrl != null && src.ruleExplore?.bookList != null) rules.Add("发现");
        if (src.ruleBookInfo?.name != null) rules.Add("详情");
        if (src.ruleToc?.chapterList != null) rules.Add("目录");
        if (src.ruleContent?.content != null) rules.Add("正文");
        InfoRules.Text = "已配置规则：" + (rules.Count > 0 ? string.Join("、", rules) : "无");
    }

    private void JsonEditor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        ErrorText.Text = "";
    }

    private void Format_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var token = JToken.Parse(JsonEditor.Text);
            if (token is JObject jo)
            {
                foreach (var name in new[] { "ruleSearch", "ruleExplore", "ruleBookInfo", "ruleToc", "ruleContent" })
                    if (jo[name] is JValue v && v.Value is string s && s.TrimStart().StartsWith("{"))
                    {
                        try { jo[name] = JObject.Parse(s); } catch { }
                    }
                JsonEditor.Text = jo.ToString(Formatting.Indented);
            }
            else
            {
                JsonEditor.Text = token.ToString(Formatting.Indented);
            }
            ErrorText.Text = "";
            UpdateInfoPreview();
        }
        catch (Exception ex)
        {
            ErrorText.Text = "无法格式化：JSON 语法错误 — " + ex.Message;
        }
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        JsonEditor.Text = _originalJson;
        ErrorText.Text = "";
        UpdateInfoPreview();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(JsonEditor.Text);
            ErrorText.Text = "";
            MainWindow.Instance?.Toast("已复制书源 JSON");
        }
        catch { }
    }

    private void RuleHelp_Click(object sender, RoutedEventArgs e)
    {
        new RuleHelpWindow { Owner = this }.ShowDialog();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (SaveSourceInternal()) { DialogResult = true; Close(); }
    }

    internal bool SaveSourceInternal()
    {
        if (!TryParseSource(out var src, out var error) || src == null)
        {
            ErrorText.Text = error;
            return false;
        }
        if (_original == null || !string.Equals(_original.bookSourceUrl, src.bookSourceUrl, StringComparison.Ordinal))
        {
            var existing = AppServices.Store.Sources.FirstOrDefault(s => s.bookSourceUrl == src.bookSourceUrl && s != _original);
            if (existing != null)
            {
                if (!UiUtil.Confirm(this, $"已存在相同地址的书源“{existing.bookSourceName}”，是否覆盖？", "覆盖书源")) return false;
                AppServices.Store.Sources.Remove(existing);
            }
        }
        src.lastUpdateTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        AppServices.Store.UpsertSource(src);
        Saved = true;
        return true;
    }

    private void TestKeyword_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Test_Click(sender, e);
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        await RunTestAsync();
    }

    internal async Task RunTestAsync()
    {
        if (!TryParseSource(out var src, out var error) || src == null)
        {
            ErrorText.Text = error;
            TestStatus.Text = "请先修正 JSON：" + error;
            return;
        }
        ErrorText.Text = "";
        UpdateInfoPreview();
        _testCts?.Cancel();
        _testCts = new CancellationTokenSource();
        var ct = _testCts.Token;
        var keyword = string.IsNullOrWhiteSpace(TestKeywordBox.Text) ? "我的" : TestKeywordBox.Text.Trim();
        TestButton.IsEnabled = false;
        TestButton.Content = "测试中…";
        TestStatus.Text = $"正在测试“{src.bookSourceName}”（关键词：{keyword}）…";
        TestStepsPanel.Children.Clear();
        try
        {
            var result = await AppServices.Tester.TestAsync(src, keyword, ct);
            if (ct.IsCancellationRequested) return;
            RenderSteps(result);
            var passed = result.steps.Count(s => s.success);
            TestStatus.Text = result.success
                ? $"全部通过（{passed}/{result.steps.Count}）：书源工作正常。"
                : $"测试完成：{passed}/{result.steps.Count} 步通过" + (result.steps.FirstOrDefault(s => !s.success) is { } bad ? $"，失败步骤：{bad.name} — {bad.message}" : "");
        }
        catch (OperationCanceledException)
        {
            TestStatus.Text = "测试已取消";
        }
        catch (Exception ex)
        {
            TestStatus.Text = "测试出错：" + ex.Message;
        }
        finally
        {
            TestButton.IsEnabled = true;
            TestButton.Content = "开始测试";
        }
    }

    private void RenderSteps(SourceTestResult result)
    {
        TestStepsPanel.Children.Clear();
        foreach (var step in result.steps)
        {
            var border = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 7),
                Background = (Brush)FindResource("BgSurfaceAlt"),
                BorderBrush = (Brush)FindResource("BorderSubtle"),
                BorderThickness = new Thickness(1)
            };
            var panel = new StackPanel();
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = new TextBlock
            {
                Text = step.success ? "\uE73E" : "\uE711",
                FontFamily = (FontFamily)FindResource("IconFont"),
                FontSize = 12,
                Foreground = (Brush)FindResource(step.success ? "Success" : "Danger"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0)
            };
            var name = new TextBlock
            {
                Text = step.name,
                FontWeight = FontWeights.SemiBold,
                FontSize = 12.5,
                Foreground = (Brush)FindResource("TextPrimary"),
                VerticalAlignment = VerticalAlignment.Center
            };
            var time = new TextBlock
            {
                Text = step.elapsedMs > 0 ? $"{step.elapsedMs} ms" : "",
                FontSize = 11,
                Foreground = (Brush)FindResource("TextTertiary"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(icon, 0); Grid.SetColumn(name, 1); Grid.SetColumn(time, 2);
            head.Children.Add(icon); head.Children.Add(name); head.Children.Add(time);
            panel.Children.Add(head);
            var msg = new TextBlock
            {
                Text = step.message,
                FontSize = 11.5,
                Foreground = (Brush)FindResource("TextSecondary"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(19, 4, 0, 0)
            };
            panel.Children.Add(msg);
            border.Child = panel;
            TestStepsPanel.Children.Add(border);
        }
    }
}
