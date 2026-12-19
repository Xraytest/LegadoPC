using System.IO;
using System.Text;
using System.Windows;
using LegadoPC.App;
using LegadoPC.App.Services;
using LegadoPC.App.Views;
using LegadoPC.Core.Models;
using LegadoPC.Core.Tts;
using Xunit.Abstractions;

namespace LegadoPC.Core.Tests;

/// <summary>HTTP TTS 离屏 UI 测试：朗读控制条、高亮、自动续章、设置页管理、编辑/测试/试听（不触碰桌面/音频设备）。</summary>
[Collection("UI")]
public class HeadlessTtsUiTests
{
    private readonly ITestOutputHelper _out;
    public HeadlessTtsUiTests(ITestOutputHelper output) { _out = output; }

    public sealed class FakeHeadlessAudio : IAudioPlayback
    {
        public bool AutoEnd;
        public readonly List<string> Played = new();
        public readonly List<double> Volumes = new();
        public int PauseCount, ResumeCount, StopCount;
        public int CurrentToken;
        public event Action<int>? PlaybackEnded;
        public event Action<int, string>? PlaybackFailed;

        public Task PlayFileAsync(string filePath, double volume, int token, CancellationToken ct)
        {
            lock (Played) { Played.Add(filePath); Volumes.Add(volume); }
            CurrentToken = token;
            if (AutoEnd) PlaybackEnded?.Invoke(token);
            return Task.CompletedTask;
        }

        public void CompleteCurrent() => PlaybackEnded?.Invoke(CurrentToken);
        public void FailCurrent(string message) => PlaybackFailed?.Invoke(CurrentToken, message);
        public void Pause() => Interlocked.Increment(ref PauseCount);
        public void Resume() => Interlocked.Increment(ref ResumeCount);
        public void Stop() => Interlocked.Increment(ref StopCount);
        public void SetVolume(double volume) => Volumes.Add(volume);
        public void Dispose() { }
    }

    private static string NewDir(string name) => Path.Combine(Path.GetTempPath(), "legadopc-headless", name + "-" + Guid.NewGuid().ToString("N"));

    private static string ShotDir
    {
        get
        {
            var dir = Path.Combine(HeadlessUi.RepoRoot(), "scratch", "_tmp", "headless-shots");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static void WaitTask(Task task, int timeoutMs = 15000)
    {
        Assert.True(HeadlessUi.WaitUntil(() => task.IsCompleted, timeoutMs), "异步任务超时未完成");
        HeadlessUi.Pump(60);
        if (task.IsFaulted) throw task.Exception!.GetBaseException();
    }

    private static T WaitTask<T>(Task<T> task, int timeoutMs = 15000)
    {
        WaitTask(task, timeoutMs);
        return task.GetAwaiter().GetResult();
    }

    private static void InvokeMenu(object target, string method)
    {
        var mi = target.GetType().GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                 ?? throw new Exception("找不到菜单处理方法：" + method);
        mi.Invoke(target, new object?[] { target, new RoutedEventArgs() });
    }

    [Fact]
    public void Tts_Reader_Headless_FullLifecycle_AndSettingsManagement()
    {
        var dir = NewDir("tts-reader");
        Directory.CreateDirectory(dir);
        var txt = Path.Combine(dir, "朗读测试书.txt");
        File.WriteAllText(txt, "第一章 启程\n第一句短文本。第二句短文本！第三句短文本？\n第二章 继续\n后续第一句。后续第二句！\n", new UTF8Encoding(false));
        using var fixture = new TestServer(TestFixtures.Handle);
        var baseUrl = fixture.BaseUrl;

        // 预置一个指向测试服务器的 HTTP TTS 服务
        var seedStore = new LedadoCoreStore(dir);
        seedStore.Seed(baseUrl);

        var fake = new FakeHeadlessAudio();
        HeadlessUi.StartEnv(dir, "light");
        try
        {
            HeadlessUi.Invoke(() =>
            {
                AppServices.AudioPlaybackFactory = () => fake;
                var book = AppServices.Library.Local.ImportFile(txt);
                var win = new ReaderWindow(book, -1);
                WaitTask(win.LoadInitialAsync(), 15000);
                HeadlessUi.Layout(win.RootForTest, 1180, 780);
                HeadlessUi.Pump(600);
                Assert.Equal("第一章 启程", win.ChapterTitleForTest);
                Assert.True(win.TtsSourceComboCountForTest >= 1, "阅读器设置抽屉应填充 TTS 服务列表");

                // 开始朗读：首句播放 + 后续预取
                var ttsBefore = fixture.Requests.Count(r => r.Path == "/tts/get");
                win.TestStartTts(0);
                Assert.True(HeadlessUi.WaitUntil(() => fake.Played.Count == 1, 8000), "应开始播放第一句");
                HeadlessUi.Pump(250);
                Assert.True(win.TtsBarVisibleForTest);
                Assert.Equal(TtsPlaybackState.Playing, win.TtsStateForTest);
                Assert.Equal(0, win.TtsSentenceIndexForTest);
                Assert.Equal(3, win.TtsSentenceCountForTest);
                Assert.Equal("第一句短文本。", win.TtsHighlightedTextForTest);
                Assert.Contains("正在朗读", win.TtsStatusForTest);
                Assert.Contains("测试TTS服务", win.TtsStatusForTest);
                Assert.Equal(80, fake.Volumes[0]);
                var reqs = fixture.Requests.Skip(ttsBefore).Where(r => r.Path == "/tts/get").ToList();
                Assert.Contains(reqs, r => r.Query["text"] == "第一句短文本。" && r.Query["speed"] == "5");
                Assert.True(HeadlessUi.WaitUntil(() =>
                {
                    var all = fixture.Requests.Where(r => r.Path == "/tts/get").ToList();
                    return all.Any(r => r.Query["text"] == "第二句短文本！") && all.Any(r => r.Query["text"] == "第三句短文本？");
                }, 6000), "应预取后续句子");
                HeadlessUi.Render(win.RootForTest, Path.Combine(ShotDir, "t01_reader_tts_playing.png"), 1180, 780, 1.0, null);
                // 阅读设置抽屉中的朗读分组（滚动到底部查看）
                win.TestToggleSettings();
                HeadlessUi.Pump(250);
                win.SettingsDrawerScroll.ScrollToEnd();
                HeadlessUi.Pump(350);
                HeadlessUi.Render(win.RootForTest, Path.Combine(ShotDir, "t05_reader_settings_tts.png"), 1180, 780, 1.0, null);
                win.TestCloseDrawers();
                HeadlessUi.Pump(150);

                // 暂停 / 继续
                win.TestTtsTogglePause();
                HeadlessUi.Pump(200);
                Assert.True(win.TtsPausedForTest);
                Assert.Equal(TtsPlaybackState.Paused, win.TtsStateForTest);
                Assert.Contains("已暂停", win.TtsStatusForTest);
                Assert.True(fake.PauseCount >= 1);
                HeadlessUi.Render(win.RootForTest, Path.Combine(ShotDir, "t02_reader_tts_paused.png"), 1180, 780, 1.0, null);
                win.TestTtsTogglePause();
                HeadlessUi.Pump(200);
                Assert.False(win.TtsPausedForTest);
                Assert.Equal(TtsPlaybackState.Playing, win.TtsStateForTest);
                Assert.True(fake.ResumeCount >= 1);

                // 下一句 / 上一句
                win.TestTtsNextSentence();
                Assert.True(HeadlessUi.WaitUntil(() => fake.Played.Count == 2, 8000), "下一句应开始播放");
                HeadlessUi.Pump(200);
                Assert.Equal(1, win.TtsSentenceIndexForTest);
                Assert.Equal("第二句短文本！", win.TtsHighlightedTextForTest);
                win.TestTtsPrevSentence();
                Assert.True(HeadlessUi.WaitUntil(() => fake.Played.Count == 3, 8000), "上一句应重新播放");
                HeadlessUi.Pump(200);
                Assert.Equal(0, win.TtsSentenceIndexForTest);
                Assert.Equal("第一句短文本。", win.TtsHighlightedTextForTest);

                // 语速调整：下一句按新 speakSpeed=6 请求 TTS 服务
                win.TestTtsRate(+1);
                HeadlessUi.Pump(150);
                Assert.Equal(1, AppServices.Store.Settings.ttsRate);
                Assert.Equal("语速 +1", win.TtsSpeedLabelForTest);
                var playedBefore = fake.Played.Count;
                win.TestTtsNextSentence();
                Assert.True(HeadlessUi.WaitUntil(() => fake.Played.Count == playedBefore + 1, 8000));
                HeadlessUi.Pump(200);
                Assert.True(HeadlessUi.WaitUntil(() => fixture.Requests.Any(r => r.Path == "/tts/get" && r.Query["speed"] == "6" && r.Query["text"] == "第二句短文本！"), 5000),
                    "调整语速后应以 speakSpeed=6 重新请求该句");

                // 定时停止循环：关 → 15 → 30 → 60 → 关
                win.TestTtsSleepCycle();
                HeadlessUi.Pump(80);
                Assert.Equal("定时 15分", win.TtsSleepLabelForTest);
                win.TestTtsSleepCycle();
                HeadlessUi.Pump(80);
                Assert.Equal("定时 30分", win.TtsSleepLabelForTest);
                win.TestTtsSleepCycle();
                HeadlessUi.Pump(80);
                Assert.Equal("定时 60分", win.TtsSleepLabelForTest);
                win.TestTtsSleepCycle();
                HeadlessUi.Pump(80);
                Assert.Equal("定时", win.TtsSleepLabelForTest);

                // 停止
                win.TestTtsStop();
                HeadlessUi.Pump(200);
                Assert.False(win.TtsBarVisibleForTest);
                Assert.Equal(TtsPlaybackState.Idle, win.TtsStateForTest);
                Assert.Equal("", win.TtsHighlightedTextForTest);

                // 自动续读下一章
                var played0 = fake.Played.Count;
                win.TestStartTts(0);
                Assert.True(HeadlessUi.WaitUntil(() => fake.Played.Count == played0 + 1, 8000));
                HeadlessUi.Pump(200);
                Assert.Equal(0, win.TtsSentenceIndexForTest);
                Assert.Equal("第一章 启程", win.ChapterTitleForTest);
                for (var i = 0; i < 3; i++)
                {
                    fake.CompleteCurrent();
                    HeadlessUi.Pump(260);
                }
                Assert.True(HeadlessUi.WaitUntil(() => win.ChapterTitleForTest == "第二章 继续" && win.TtsStateForTest == TtsPlaybackState.Playing, 12000),
                    $"应自动续读下一章：title={win.ChapterTitleForTest} state={win.TtsStateForTest} status={win.TtsStatusForTest} toast={win.ToastTextForTest}");
                HeadlessUi.Pump(300);
                Assert.Equal(0, win.TtsSentenceIndexForTest);
                Assert.Equal(2, win.TtsSentenceCountForTest);
                Assert.Equal("后续第一句。", win.TtsHighlightedTextForTest);
                Assert.True(HeadlessUi.WaitUntil(() => fixture.Requests.Any(r => r.Path == "/tts/get" && r.Query["text"] == "后续第一句。"), 5000));
                HeadlessUi.Render(win.RootForTest, Path.Combine(ShotDir, "t03_reader_tts_chapter2.png"), 1180, 780, 1.0, null);

                // ---------- 阅读菜单内的 TTS 控制区 ----------
                win.TestTapRatio(0.5);
                HeadlessUi.Pump(220);
                Assert.True(win.MenuOpenForTest, "中部点击应打开阅读菜单");
                Assert.Contains("正在朗读", win.MenuTtsStatusForTest);
                Assert.Contains("测试TTS服务", win.MenuTtsStatusForTest);
                Assert.Contains("第 1/2 句", win.MenuTtsStatusForTest);
                Assert.Equal("暂停", win.MenuTtsTextForTest);
                Assert.True(win.MenuTtsPrevEnabledForTest && win.MenuTtsNextEnabledForTest && win.MenuTtsStopEnabledForTest);
                Assert.True(win.MenuTtsSourceCountForTest >= 1);
                Assert.Contains("语速 +1", win.MenuTtsRateTextForTest);
                Assert.Contains("6", win.MenuTtsRateTextForTest);
                Assert.Equal("定时：关", win.MenuTtsSleepTextForTest);
                HeadlessUi.Layout(win.RootForTest, 1180, 780);
                HeadlessUi.Pump(250);
                HeadlessUi.Render(win.RootForTest, Path.Combine(ShotDir, "t06_reader_menu_tts_playing.png"), 1180, 780, 1.0, null);

                // 菜单：暂停 / 继续（朗读条与菜单状态同步）
                InvokeMenu(win, "MenuTtsPlay_Click");
                HeadlessUi.Pump(200);
                Assert.True(win.TtsPausedForTest);
                Assert.Contains("已暂停", win.MenuTtsStatusForTest);
                Assert.Equal("继续", win.MenuTtsTextForTest);
                InvokeMenu(win, "MenuTtsPlay_Click");
                HeadlessUi.Pump(200);
                Assert.False(win.TtsPausedForTest);
                Assert.Contains("正在朗读", win.MenuTtsStatusForTest);
                Assert.Equal("暂停", win.MenuTtsTextForTest);

                // 菜单：下一句 / 上一句（高亮与句进度联动）
                var playedMenu = fake.Played.Count;
                InvokeMenu(win, "MenuTtsNext_Click");
                Assert.True(HeadlessUi.WaitUntil(() => fake.Played.Count == playedMenu + 1, 8000), "菜单下一句应开始播放下一句");
                HeadlessUi.Pump(220);
                Assert.Equal(1, win.TtsSentenceIndexForTest);
                Assert.Contains("第 2/2 句", win.MenuTtsStatusForTest);
                Assert.Equal("后续第二句！", win.TtsHighlightedTextForTest);
                InvokeMenu(win, "MenuTtsPrev_Click");
                Assert.True(HeadlessUi.WaitUntil(() => fake.Played.Count == playedMenu + 2, 8000), "菜单上一句应重新播放上一句");
                HeadlessUi.Pump(220);
                Assert.Equal(0, win.TtsSentenceIndexForTest);
                Assert.Contains("第 1/2 句", win.MenuTtsStatusForTest);
                Assert.Equal("后续第一句。", win.TtsHighlightedTextForTest);

                // 菜单：语速 −/+（0 ↔ +1）
                InvokeMenu(win, "MenuTtsRateDown_Click");
                HeadlessUi.Pump(150);
                Assert.Equal(0, AppServices.Store.Settings.ttsRate);
                Assert.Contains("语速 0", win.MenuTtsRateTextForTest);
                Assert.Contains("5", win.MenuTtsRateTextForTest);
                InvokeMenu(win, "MenuTtsRateUp_Click");
                HeadlessUi.Pump(150);
                Assert.Equal(1, AppServices.Store.Settings.ttsRate);
                Assert.Contains("语速 +1", win.MenuTtsRateTextForTest);
                Assert.Contains("6", win.MenuTtsRateTextForTest);

                // 菜单：定时循环 15 → 30 → 60 → 关
                InvokeMenu(win, "MenuTtsSleep_Click");
                HeadlessUi.Pump(90);
                Assert.Equal("定时：15分", win.MenuTtsSleepTextForTest);
                InvokeMenu(win, "MenuTtsSleep_Click");
                HeadlessUi.Pump(90);
                Assert.Equal("定时：30分", win.MenuTtsSleepTextForTest);
                InvokeMenu(win, "MenuTtsSleep_Click");
                HeadlessUi.Pump(90);
                Assert.Equal("定时：60分", win.MenuTtsSleepTextForTest);
                InvokeMenu(win, "MenuTtsSleep_Click");
                HeadlessUi.Pump(90);
                Assert.Equal("定时：关", win.MenuTtsSleepTextForTest);

                // 关闭菜单后朗读继续
                InvokeMenu(win, "CloseMenu_Click");
                HeadlessUi.Pump(150);
                Assert.False(win.MenuOpenForTest);
                Assert.Equal(TtsPlaybackState.Playing, win.TtsStateForTest);

                // 夜间主题下重绘后仍保持朗读与高亮
                win.TestApplyThemePreset("night");
                HeadlessUi.Pump(700);
                Assert.Equal(TtsPlaybackState.Playing, win.TtsStateForTest);
                Assert.Equal("后续第一句。", win.TtsHighlightedTextForTest);
                HeadlessUi.Render(win.RootForTest, Path.Combine(ShotDir, "t04_reader_tts_night.png"), 1180, 780, 1.0, null);

                // 最后一句播完 → 全书完成
                fake.CompleteCurrent();
                HeadlessUi.Pump(300);
                Assert.Equal(1, win.TtsSentenceIndexForTest);
                Assert.Equal("后续第二句！", win.TtsHighlightedTextForTest);
                fake.CompleteCurrent();
                Assert.True(HeadlessUi.WaitUntil(() => win.TtsStateForTest == TtsPlaybackState.Completed, 8000),
                    $"读完最后一句应完成：state={win.TtsStateForTest} title={win.ChapterTitleForTest}");
                HeadlessUi.Pump(300);
                Assert.False(win.TtsBarVisibleForTest);
                Assert.Equal("", win.TtsHighlightedTextForTest);
                Assert.Contains("全书朗读完毕", win.ToastTextForTest);

                // 菜单：朗读完成状态 → 菜单内开始朗读 → 菜单内停止
                win.TestTapRatio(0.5);
                HeadlessUi.Pump(200);
                Assert.True(win.MenuOpenForTest);
                Assert.Equal("朗读完成", win.MenuTtsStatusForTest);
                Assert.Equal("开始朗读", win.MenuTtsTextForTest);
                Assert.False(win.MenuTtsPrevEnabledForTest);
                var playedRestart = fake.Played.Count;
                InvokeMenu(win, "MenuTtsPlay_Click");
                Assert.True(HeadlessUi.WaitUntil(() => fake.Played.Count == playedRestart + 1, 10000), "菜单内开始朗读应播放音频：" + win.MenuTtsStatusForTest + " / " + win.ToastTextForTest);
                HeadlessUi.Pump(250);
                Assert.Contains("正在朗读", win.MenuTtsStatusForTest);
                Assert.Equal("暂停", win.MenuTtsTextForTest);
                Assert.True(win.MenuTtsStopEnabledForTest);
                InvokeMenu(win, "MenuTtsStop_Click");
                HeadlessUi.Pump(250);
                Assert.Equal("未在朗读", win.MenuTtsStatusForTest);
                Assert.Equal("开始朗读", win.MenuTtsTextForTest);
                Assert.False(win.TtsBarVisibleForTest);
                Assert.Equal("", win.TtsHighlightedTextForTest);
                InvokeMenu(win, "CloseMenu_Click");
                HeadlessUi.Pump(150);
                Assert.False(win.MenuOpenForTest);
                win.TestCloseSimulate();

                // ---------- 设置页：TTS 服务管理 / 编辑测试 / 试听 ----------
                var mw = new MainWindow();
                mw.NavigateTo("settings");
                HeadlessUi.Pump(400);
                var sv = Assert.IsType<SettingsView>(mw.CurrentViewForTest);
                Assert.Equal(1, sv.TtsCountForTest);
                Assert.Contains("测试TTS服务", sv.TtsHintForTest);
                sv.SettingsScroll.ScrollToVerticalOffset(560);
                HeadlessUi.Pump(400);
                HeadlessUi.Render(mw.RootForTest, Path.Combine(ShotDir, "t10_settings_tts.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));

                // 添加服务窗口：填写 → 测试（真实请求测试服务器）→ 保存
                var editor = new TtsSourceEditWindow(null);
                editor.NameBox.Text = "对话框 TTS";
                editor.UrlBox.Text = baseUrl + "/tts/get?text={{encodeURIComponent(speakText)}}&speed={{speakSpeed}}";
                editor.TimeoutBox.Text = "10";
                editor.TestTextBox.Text = "编辑器测试文本";
                WaitTask(editor.RunTestForTestAsync(), 15000);
                Assert.Contains("测试成功", editor.TestResultText.Text);
                Assert.Contains("WAV", editor.TestResultText.Text.ToUpperInvariant());
                Assert.Contains(fixture.Requests, r => r.Path == "/tts/get" && r.Query["text"] == "编辑器测试文本");
                HeadlessUi.Render((FrameworkElement)editor.Content, Path.Combine(ShotDir, "t11_tts_source_editor.png"), 780, 800, 1.0, ThemeManager.Brush("BgWindow"));
                Assert.True(editor.SaveForTest());
                Assert.Equal(2, AppServices.Store.HttpTtsSources.Count);

                // 设置页刷新并选择新服务
                sv.OnNavigatedTo();
                HeadlessUi.Pump(200);
                Assert.Equal(2, sv.TtsCountForTest);
                var target = sv.TtsSourceList.Items.Cast<SettingsView.TtsSourceVm>().First(v => v.Name == "对话框 TTS");
                sv.TtsSourceList.SelectedItem = target;
                HeadlessUi.Pump(200);
                Assert.Equal(target.Id, AppServices.Store.Settings.ttsSourceId);
                var playedBeforePreview = fake.Played.Count;
                var previewTask = sv.RunTtsPreviewForTestAsync();
                Assert.True(HeadlessUi.WaitUntil(() => fake.Played.Count == playedBeforePreview + 1, 10000), "试听应请求并开始播放音频：" + sv.TtsPreviewStatusForTest);
                HeadlessUi.Pump(200);
                Assert.Contains("正在播放", sv.TtsPreviewStatusForTest);
                Assert.Contains(fixture.Requests, r => r.Path == "/tts/get" && r.Query["text"] == "你好，这是一段在线朗读服务的试听文本。" && r.Query["speed"] == "6");
                fake.CompleteCurrent();
                Assert.True(HeadlessUi.WaitUntil(() => sv.TtsPreviewStatusForTest.Contains("试听完成"), 5000).Equals(true));
                WaitTask(previewTask, 5000);

                // 缓存统计（朗读缓存目录已写入 WAV）
                var (files, bytes) = AppServices.Tts.GetCacheStats();
                Assert.True(files >= 2 && bytes > 0, $"朗读缓存应有内容：files={files} bytes={bytes}");
            });
        }
        finally
        {
            HeadlessUi.Invoke(() => AppServices.AudioPlaybackFactory = null);
            HeadlessUi.StopEnv();
        }
    }

    [Fact]
    public void Tts_Reader_NoService_ShowsHint()
    {
        var dir = NewDir("tts-none");
        Directory.CreateDirectory(dir);
        var txt = Path.Combine(dir, "无服务.txt");
        File.WriteAllText(txt, "第一章 开始\n第一句。第二句。\n", new UTF8Encoding(false));
        try
        {
            HeadlessUi.StartEnv(dir, "light");
            HeadlessUi.Invoke(() =>
            {
                var book = AppServices.Library.Local.ImportFile(txt);
                var win = new ReaderWindow(book, -1);
                WaitTask(win.LoadInitialAsync(), 15000);
                HeadlessUi.Layout(win.RootForTest, 1180, 780);
                HeadlessUi.Pump(500);
                win.TestStartTts(0);
                HeadlessUi.Pump(200);
                Assert.Contains("尚未配置 HTTP TTS 服务", win.ToastTextForTest);
                Assert.False(win.TtsBarVisibleForTest);
                Assert.Equal(TtsPlaybackState.Idle, win.TtsStateForTest);
                win.TestCloseSimulate();
            });
        }
        finally
        {
            HeadlessUi.StopEnv();
        }
    }

    /// <summary>在测试线程为指定数据目录准备 TTS 服务与偏好设置。</summary>
    private sealed class LedadoCoreStore
    {
        private readonly string _dir;
        public LedadoCoreStore(string dir) { _dir = dir; }

        public void Seed(string baseUrl)
        {
            var store = new LegadoPC.Core.Storage.DataStore(_dir);
            store.UpsertTtsSource(new HttpTtsSource
            {
                id = 1001,
                name = "测试TTS服务",
                url = baseUrl + "/tts/get?text={{speakText}}&speed={{speakSpeed}}",
                method = "GET",
                enabled = true,
                timeoutSeconds = 10
            });
            store.Settings.ttsSourceId = 1001;
            store.Settings.ttsRate = 0;
            store.Settings.ttsVolume = 80;
            store.Settings.ttsAutoNext = true;
            store.Settings.ttsHighlight = true;
            store.Settings.ttsFollow = true;
            store.Settings.ttsPrefetch = 2;
            store.SaveSettings();
        }
    }
}
