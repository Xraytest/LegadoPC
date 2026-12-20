using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using LegadoPC.App;
using LegadoPC.App.Services;
using LegadoPC.App.Views;
using LegadoPC.Core.Models;
using LegadoPC.Core.Storage;
using LegadoPC.Core.Sync;
using Xunit;
using Xunit.Abstractions;

namespace LegadoPC.Core.Tests;

/// <summary>实时阅读进度同步的离屏 UI 测试：设置页同步区、阅读器实时接收远端进度并应用、本机翻页自动上传（不触碰桌面）。</summary>
[Collection("UI")]
public class HeadlessSyncUiTests
{
    private readonly ITestOutputHelper _out;
    public HeadlessSyncUiTests(ITestOutputHelper output) { _out = output; }

    private const string Token = "sync-ui-token-7";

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

    private static string ShotPath(string name) => Path.Combine(ShotDir, name);

    private static string MakeChapter(string title, int paragraphs)
    {
        var sb = new StringBuilder();
        sb.Append(title).Append('\n');
        for (var i = 0; i < paragraphs; i++)
            sb.Append($"这是{title}的第{i + 1}段正文。夜色像一块浸了墨的绒布，星光落在船舷上，船员们正在整理补给，远处的灯塔忽明忽暗，风从舷窗灌进来，带着海水的咸味与远方的消息。\n");
        return sb.ToString();
    }

    private static void WaitTask(Task task, int timeoutMs = 15000)
    {
        Assert.True(HeadlessUi.WaitUntil(() => task.IsCompleted, timeoutMs), "异步任务超时未完成");
        HeadlessUi.Pump(60);
        if (task.IsFaulted) throw task.Exception!.GetBaseException();
    }

    private static T WaitTask<T>(Task<T> task, int timeoutMs = 15000)
    {
        Assert.True(HeadlessUi.WaitUntil(() => task.IsCompleted, timeoutMs), "异步任务超时未完成");
        HeadlessUi.Pump(60);
        if (task.IsFaulted) throw task.Exception!.GetBaseException();
        return task.GetAwaiter().GetResult();
    }

    private static void InvokeHandler(object target, string method)
    {
        var mi = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)
                 ?? throw new Exception("找不到处理方法：" + method);
        mi.Invoke(target, new object?[] { target, new RoutedEventArgs() });
    }

    [ServerFact]
    public void Sync_SettingsView_Headless_SaveTestAndManualSync()
    {
        var dir = NewDir("sync-settings");
        using var srv = new PythonSyncServerHarness(token: Token);
        srv.Start();
        try
        {
            HeadlessUi.StartEnv(dir, "light");
            HeadlessUi.Invoke(() =>
            {
                var s = AppServices.Store.Settings;
                s.syncEnabled = true;
                s.syncServerUrl = srv.Url;
                s.syncToken = Token;
                s.syncCertFingerprint = "";
                s.syncDeviceName = "测试PC";
                AppServices.Store.SaveSettings();
                var book = new Book
                {
                    bookUrl = "http://src/settings-book", name = "设置页同步书", author = "作者",
                    origin = "http://source.test", originName = "测试源", totalChapterNum = 12,
                    durChapterIndex = 2, durChapterTitle = "第三章", durChapterPos = 300,
                    durChapterTime = DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeMilliseconds(),
                };
                AppServices.Store.UpsertBook(book);
                AppServices.StartSync();
            });
            Assert.True(HeadlessUi.WaitUntil(() => AppServices.Sync.State == SyncState.Connected, 10000),
                "同步服务未连接：" + AppServices.Sync.StatusMessage);

            HeadlessUi.Invoke(() =>
            {
                var mw = new MainWindow();
                mw.NavigateTo("settings");
                var view = Assert.IsType<SettingsView>(mw.CurrentViewForTest);
                HeadlessUi.Pump(400);

                // 1) 设置页同步区回显当前设置
                Assert.True(view.SyncEnabledCheck.IsChecked == true);
                Assert.Equal(srv.Url, view.SyncUrlBox.Text);
                Assert.Equal(Token, view.SyncTokenBox.Password);
                Assert.Equal("测试PC", view.SyncDeviceBox.Text);
                Assert.Equal("", view.SyncFpBox.Text);
                Assert.True(HeadlessUi.WaitUntil(() => view.SyncStatusForTest.Contains("已连接"), 4000), "状态=" + view.SyncStatusForTest);
                Assert.True(HeadlessUi.WaitUntil(() => view.SyncDevicesForTest.Contains("测试PC"), 5000), "设备=" + view.SyncDevicesForTest);

                // 2) 测试连接成功
                InvokeHandler(view, "SyncTest_Click");
                Assert.True(HeadlessUi.WaitUntil(() => view.SyncStatusForTest.Contains("连接成功"), 6000), "状态=" + view.SyncStatusForTest);
                Assert.Contains("legado-sync", view.SyncStatusForTest);

                // 3) 测试连接失败（错误密钥）→ 给出明确原因
                view.SyncTokenBox.Password = "wrong-token";
                InvokeHandler(view, "SyncTest_Click");
                Assert.True(HeadlessUi.WaitUntil(() => view.SyncStatusForTest.Contains("连接失败"), 6000), "状态=" + view.SyncStatusForTest);
                Assert.Contains("同步密钥", view.SyncStatusForTest);

                // 4) 改回正确密钥保存并应用 → 自动重连
                view.SyncTokenBox.Password = Token;
                view.TestSaveSyncSettings();
                Assert.True(HeadlessUi.WaitUntil(() => AppServices.Sync.State == SyncState.Connected && view.SyncStatusForTest.Contains("已连接"), 10000),
                    "重连状态=" + view.SyncStatusForTest + " / " + AppServices.Sync.StatusMessage);
                Assert.Equal(Token, AppServices.Store.Settings.syncToken);

                // 5) 关闭同步开关 → 状态变为未启用；再开启恢复
                view.SyncEnabledCheck.IsChecked = false;
                view.TestSaveSyncSettings();
                Assert.Equal(SyncState.Disabled, AppServices.Sync.State);
                Assert.Contains("未启用", view.SyncStatusForTest);
                Assert.False(AppServices.Store.Settings.syncEnabled);
                view.SyncEnabledCheck.IsChecked = true;
                view.TestSaveSyncSettings();
                Assert.True(HeadlessUi.WaitUntil(() => AppServices.Sync.State == SyncState.Connected, 10000), "重新启用后未连接：" + AppServices.Sync.StatusMessage);

                // 6) 立即同步：本机进度有新变化 → 上传 1 本，服务器能查到
                var synced = AppServices.Store.GetBook("http://src/settings-book")!;
                synced.durChapterIndex = 3;
                synced.durChapterTitle = "第四章";
                synced.durChapterPos = 450;
                synced.durChapterTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 500;
                AppServices.Store.UpsertBook(synced);
                var msg = WaitTask(view.TestManualSyncAsync(), 10000);
                Assert.Contains("同步完成", msg);
                Assert.Contains("上传 1 本", msg);
                using var raw = new ProgressSyncClient(srv.Url, Token, "");
                var snap = raw.PullAsync(0, CancellationToken.None).GetAwaiter().GetResult();
                var rec = Assert.Single(snap.items);
                Assert.Equal("设置页同步书", rec.name);
                Assert.Equal(3, rec.chapterIndex);
                Assert.Equal(450, rec.chapterPos);
                Assert.Equal("测试PC", rec.deviceName);
                // 没有新变化时再次立即同步：不上传、不报错
                var msg2 = WaitTask(view.TestManualSyncAsync(), 10000);
                Assert.Contains("同步完成", msg2);
                Assert.Contains("上传 0 本", msg2);

                // 7) 截图（整页设置 + 同步卡片）
                HeadlessUi.Pump(300);
                HeadlessUi.Render(mw.RootForTest, ShotPath("sync01_settings_window.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));
                var scroller = (System.Windows.Controls.ScrollViewer)view.Content;
                scroller.ScrollToVerticalOffset(1180);
                HeadlessUi.Pump(300);
                HeadlessUi.Render((FrameworkElement)view.Content, ShotPath("sync02_settings_sync_card.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));
            });
        }
        finally
        {
            HeadlessUi.StopEnv();
        }
    }

    [ServerFact]
    public void Sync_Reader_RealtimeFromPhone_AndLocalFlipAutoUpload()
    {
        var dir = NewDir("sync-reader");
        Directory.CreateDirectory(dir);
        var txt = Path.Combine(dir, "同步测试书.txt");
        File.WriteAllText(txt, MakeChapter("第一章 启程", 20) + MakeChapter("第二章 续篇", 16), new UTF8Encoding(false));
        using var srv = new PythonSyncServerHarness(token: Token);
        srv.Start();
        try
        {
            HeadlessUi.StartEnv(dir, "light");
            HeadlessUi.Invoke(() =>
            {
                var s = AppServices.Store.Settings;
                s.syncEnabled = true;
                s.syncServerUrl = srv.Url;
                s.syncToken = Token;
                s.syncCertFingerprint = "";
                s.syncDeviceName = "书房PC";
                AppServices.Store.SaveSettings();
                AppServices.StartSync();
            });
            Assert.True(HeadlessUi.WaitUntil(() => AppServices.Sync.State == SyncState.Connected, 10000), "同步未连接：" + AppServices.Sync.StatusMessage);

            using var raw = new ProgressSyncClient(srv.Url, Token, "");
            HeadlessUi.Invoke(() =>
            {
                var book = AppServices.Library.Local.ImportFile(txt);
                book.durChapterIndex = 0;
                book.durChapterTitle = "第一章 启程";
                book.durChapterPos = 0;
                book.durChapterTime = DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeMilliseconds();
                AppServices.Store.UpsertBook(book);

                var win = new ReaderWindow(book, -1);
                WaitTask(win.LoadInitialAsync(), 15000);
                HeadlessUi.Layout(win.RootForTest, 1180, 780);
                HeadlessUi.Pump(900);
                HeadlessUi.Layout(win.RootForTest, 1180, 780);
                HeadlessUi.Pump(300);
                Assert.Equal(0, win.CurrentChapterIndexForTest);
                Assert.Equal("第一章 启程", win.ChapterTitleForTest);
                Assert.True(win.PageCountForTest > 1, "章节应为多页");
                // 打开书不应把 durChapterTime 刷新为当前时间（避免未读就把旧进度当成新进度上传）
                var storedAfterOpen = AppServices.Store.GetBook(book.bookUrl)!;
                Assert.Equal(book.durChapterTime, storedAfterOpen.durChapterTime);

                // 1) 手机端推送同章进度 90%（实时长轮询到达）→ 阅读器自动跳转并提示
                var t1 = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var r1 = raw.PushAsync("phone-1", "手机", "android", new[]
                {
                    new SyncProgressItem { name = book.name, author = book.author, bookUrl = "http://phone/book", chapterIndex = 0, chapterTitle = "第一章 启程", chapterPos = 900, chapterTime = t1, totalChapters = 2 },
                }, CancellationToken.None).GetAwaiter().GetResult();
                Assert.True(r1.changed);
                var got = HeadlessUi.WaitUntil(() => win.ToastTextForTest.Contains("已同步来自「手机」"), 8000);
                Assert.True(got, $"未收到手机端进度：toast='{win.ToastTextForTest}' status='{AppServices.Sync.StatusMessage}'");
                HeadlessUi.Pump(300);
                Assert.Equal(win.PageCountForTest, win.MasterPageForTest); // 90% 位于本章最后一页
                Assert.Equal(win.CurrentPercentForTest, win.DurChapterPosForTest); // 按实际页落位（100%，最后一页）
                Assert.Equal(win.CurrentPercentForTest, book.durChapterPos);
                Assert.InRange(win.CurrentPercentForTest, 700, 1000);
                Assert.Equal(t1, win.DurChapterTimeForTest);
                Assert.Contains("本章 100%", win.ProgressTextForTest);
                _out.WriteLine($"same-chapter remote applied: {win.ProgressTextForTest}");

                // 2) 手机端换到第 2 章 35% → 阅读器自动换章并定位
                var t2 = t1 + 1500;
                raw.PushAsync("phone-1", "手机", "android", new[]
                {
                    new SyncProgressItem { name = book.name, author = book.author, bookUrl = "http://phone/book", chapterIndex = 1, chapterTitle = "第二章 续篇", chapterPos = 350, chapterTime = t2, totalChapters = 2 },
                }, CancellationToken.None).GetAwaiter().GetResult();
                var got2 = HeadlessUi.WaitUntil(() => win.ChapterTitleForTest == "第二章 续篇" && win.ProgressTextForTest.Contains("第 2/2 章"), 10000);
                Assert.True(got2, $"未自动换章：title='{win.ChapterTitleForTest}' progress='{win.ProgressTextForTest}' status='{AppServices.Sync.StatusMessage}'");
                HeadlessUi.Pump(900);
                HeadlessUi.Layout(win.RootForTest, 1180, 780);
                HeadlessUi.Pump(400);
                Assert.Equal(1, win.CurrentChapterIndexForTest);
                Assert.Equal(t2, win.DurChapterTimeForTest);
                Assert.Equal(win.CurrentPercentForTest, book.durChapterPos); // 按实际页落位
                Assert.InRange(win.CurrentPercentForTest, 200, 500);
                Assert.True(HeadlessUi.WaitUntil(() => win.ToastTextForTest.Contains("已同步来自「手机」"), 3000));
                HeadlessUi.Render(win.RootForTest, ShotPath("sync03_reader_remote_applied.png"), 1180, 780, 1.0, null);

                // 3) 接收远端进度后不回推成自己的设备（服务端仍归属手机）
                HeadlessUi.Pump(1200);
                var snap1 = raw.PullAsync(0, CancellationToken.None).GetAwaiter().GetResult();
                var rec1 = snap1.items.Single(i => i.name == book.name);
                Assert.Equal("手机", rec1.deviceName);
                Assert.Equal(1, rec1.chapterIndex);
                Assert.Equal(350, rec1.chapterPos);
                Assert.Equal(t2, rec1.chapterTime);

                // 4) 本机翻页 → 去抖后自动上传，服务端记录归属本机且为最新进度
                if (win.MasterPageForTest < win.PageCountForTest) win.TestTapRatio(0.9);
                else win.TestTapRatio(0.1);
                HeadlessUi.Pump(200);
                var localTime = win.DurChapterTimeForTest;
                var localPos = win.DurChapterPosForTest;
                Assert.True(localTime > t2, $"本机翻页应刷新 durChapterTime：{localTime} vs {t2}");
                SyncProgressItem? uploaded = null;
                var okUp = HeadlessUi.WaitUntil(() =>
                {
                    var snap = raw.PullAsync(0, CancellationToken.None).GetAwaiter().GetResult();
                    uploaded = snap.items.FirstOrDefault(i => i.name == book.name);
                    return uploaded != null && uploaded.deviceName == "书房PC" && uploaded.chapterTime == localTime && uploaded.chapterPos == localPos;
                }, 8000, 150);
                Assert.True(okUp, $"本机翻页进度未上传：localTime={localTime} localPos={localPos} uploaded={uploaded?.deviceName}/{uploaded?.chapterTime}/{uploaded?.chapterPos} status='{AppServices.Sync.StatusMessage}'");
                Assert.Equal(1, uploaded!.chapterIndex);
                Assert.Equal("第二章 续篇", uploaded.chapterTitle);
                Assert.Equal(AppServices.Sync.DeviceId, uploaded.deviceId);
                _out.WriteLine($"local upload ok: pos={localPos} time={localTime}");

                // 5) 本机设备自己的记录不会回灌到阅读器（防回环）
                win.TestApplyRemoteProgress(new SyncProgressItem
                {
                    name = book.name, author = book.author, chapterIndex = 0, chapterPos = 0, chapterTime = localTime + 99999,
                    deviceId = AppServices.Sync.DeviceId, deviceName = "书房PC",
                });
                HeadlessUi.Pump(300);
                Assert.Equal(1, win.CurrentChapterIndexForTest);
                Assert.Equal(localPos, win.DurChapterPosForTest);

                win.TestCloseSimulate();
            });
        }
        finally
        {
            HeadlessUi.StopEnv();
        }
    }
}
