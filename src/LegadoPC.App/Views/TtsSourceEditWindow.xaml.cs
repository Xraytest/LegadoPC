using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LegadoPC.App.Services;
using LegadoPC.Core.Models;
using LegadoPC.Core.Tts;
using LegadoPC.Core.Utils;

namespace LegadoPC.App.Views;

public partial class TtsSourceEditWindow : Window
{
    private readonly HttpTtsSource? _original;
    public bool Saved { get; private set; }

    public TtsSourceEditWindow(HttpTtsSource? source)
    {
        InitializeComponent();
        _original = source;
        HeaderTitle.Text = source == null ? "添加 TTS 服务" : "编辑 TTS 服务";
        Title = source == null ? "添加 TTS 服务" : "编辑 TTS 服务 · " + source.displayName;
        if (source != null)
        {
            NameBox.Text = source.name;
            UrlBox.Text = source.url;
            HeaderBox.Text = source.header ?? "";
            BodyBox.Text = source.body ?? "";
            ContentTypeBox.Text = source.contentType ?? "";
            TimeoutBox.Text = Math.Clamp(source.timeoutSeconds <= 0 ? 30 : source.timeoutSeconds, 3, 300).ToString(CultureInfo.InvariantCulture);
            EnabledCheck.IsChecked = source.enabled;
            SelectMethod(source.method);
        }
        else
        {
            EnabledCheck.IsChecked = true;
            TimeoutBox.Text = "30";
            SelectMethod("GET");
        }
    }

    private void SelectMethod(string? method)
    {
        var m = string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase) ? "POST" : "GET";
        for (var i = 0; i < MethodCombo.Items.Count; i++)
        {
            if (MethodCombo.Items[i] is ComboBoxItem it && (it.Tag as string) == m)
            {
                MethodCombo.SelectedIndex = i;
                break;
            }
        }
        if (MethodCombo.SelectedIndex < 0) MethodCombo.SelectedIndex = 0;
        UpdateBodyVisibility();
    }

    private string SelectedMethod => (MethodCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "GET";

    private void MethodCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateBodyVisibility();

    private void UpdateBodyVisibility()
    {
        if (BodyPanel != null)
            BodyPanel.Opacity = SelectedMethod == "POST" ? 1.0 : 0.55;
    }

    private void ExampleGet_Click(object sender, RoutedEventArgs e)
    {
        SelectMethod("GET");
        if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = "示例 HTTP TTS（GET）";
        UrlBox.Text = "https://tts.example.com/speech?text={{encodeURIComponent(speakText)}}&speed={{speakSpeed}}";
        ErrorText.Text = "";
    }

    private void ExamplePost_Click(object sender, RoutedEventArgs e)
    {
        SelectMethod("POST");
        if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = "示例 HTTP TTS（POST JSON）";
        UrlBox.Text = "https://tts.example.com/v1/audio/speech";
        BodyBox.Text = "{\n  \"text\": {{JSON.stringify(speakText)}},\n  \"speed\": {{speakSpeed}},\n  \"format\": \"mp3\"\n}";
        ErrorText.Text = "";
    }

    private bool TryBuild(out HttpTtsSource source, out string error)
    {
        source = null!;
        error = "";
        var url = UrlBox.Text?.Trim() ?? "";
        if (url.Length == 0)
        {
            error = "服务地址（URL 模板）不能为空";
            return false;
        }
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            error = "服务地址必须以 http:// 或 https:// 开头";
            return false;
        }
        if (!int.TryParse(TimeoutBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var timeout) || timeout < 3 || timeout > 300)
        {
            error = "超时时间需为 3 ~ 300 之间的整数（秒）";
            return false;
        }
        var header = HeaderBox.Text?.Trim() ?? "";
        if (header.Length > 0)
        {
            try
            {
                var parsed = HttpTtsRequestBuilder.ParseHeaders(header);
                if (parsed.Count == 0)
                {
                    error = "请求头格式无效：请填写 JSON 对象（如 {\"Authorization\":\"Bearer xxx\"}）或每行 Key: Value";
                    return false;
                }
            }
            catch (Exception ex)
            {
                error = "请求头解析失败：" + ex.Message;
                return false;
            }
        }
        var ctRegex = ContentTypeBox.Text?.Trim() ?? "";
        if (ctRegex.Length > 0)
        {
            try { _ = new System.Text.RegularExpressions.Regex(ctRegex); }
            catch (Exception ex)
            {
                error = "内容类型校验正则无效：" + ex.Message;
                return false;
            }
        }
        var name = NameBox.Text?.Trim() ?? "";
        if (name.Length == 0) name = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;
        source = new HttpTtsSource
        {
            id = _original?.id ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            name = name,
            url = url,
            method = SelectedMethod,
            body = string.IsNullOrWhiteSpace(BodyBox.Text) ? null : BodyBox.Text.Trim(),
            header = header.Length == 0 ? null : header,
            contentType = ctRegex.Length == 0 ? null : ctRegex,
            timeoutSeconds = timeout,
            enabled = EnabledCheck.IsChecked == true,
            customOrder = _original?.customOrder ?? 0,
            concurrentRate = _original?.concurrentRate,
            loginUrl = _original?.loginUrl,
            loginUi = _original?.loginUi,
            jsLib = _original?.jsLib,
            enabledCookieJar = _original?.enabledCookieJar,
            loginCheckJs = _original?.loginCheckJs,
            lastUpdateTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        return true;
    }

    private void Test_Click(object sender, RoutedEventArgs e) => _ = RunTestAsync();

    internal Task RunTestForTestAsync() => RunTestAsync();

    private async Task RunTestAsync()
    {
        if (!TryBuild(out var source, out var error))
        {
            ErrorText.Text = error;
            TestResultText.Text = "无法测试：" + error;
            return;
        }
        ErrorText.Text = "";
        TestButton.IsEnabled = false;
        TestButton.Content = "测试中…";
        TestResultText.Text = "正在向 TTS 服务发起请求…";
        try
        {
            var text = string.IsNullOrWhiteSpace(TestTextBox.Text) ? "你好，这是一段 HTTP TTS 服务的测试朗读文本。" : TestTextBox.Text.Trim();
            var speed = 5 + Math.Clamp(AppServices.Store.Settings.ttsRate, -5, 5);
            var result = await AppServices.Tts.ProbeAsync(source, text, speed, CancellationToken.None);
            if (result.success)
            {
                TestResultText.Text = $"测试成功：耗时 {result.elapsedMs} ms · Content-Type {result.contentType ?? "未知"} · {UiUtil.FormatSize(result.bytes)} · 格式 {result.extension?.ToUpperInvariant()}（已在朗读缓存中）";
            }
            else
            {
                TestResultText.Text = $"测试失败（{result.elapsedMs} ms）：{result.error}";
            }
        }
        catch (Exception ex)
        {
            TestResultText.Text = "测试出错：" + ex.Message;
        }
        finally
        {
            TestButton.IsEnabled = true;
            TestButton.Content = "测试服务";
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (SaveInternal())
        {
            DialogResult = true;
            Close();
        }
    }

    internal bool SaveForTest() => SaveInternal();

    internal bool SaveInternal()
    {
        if (!TryBuild(out var source, out var error))
        {
            ErrorText.Text = error;
            return false;
        }
        AppServices.Store.UpsertTtsSource(source);
        Saved = true;
        return true;
    }
}
