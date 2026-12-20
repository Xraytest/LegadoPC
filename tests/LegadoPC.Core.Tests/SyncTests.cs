using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using LegadoPC.Core.Models;
using LegadoPC.Core.Storage;
using LegadoPC.Core.Sync;
using Xunit;
using Xunit.Abstractions;

namespace LegadoPC.Core.Tests;

/// <summary>legado-sync PC 客户端与服务端端到端测试：每个用例在本机回环随机端口起真实的 Python 同步服务进程。</summary>
public class SyncTests
{
    private readonly ITestOutputHelper _out;
    public SyncTests(ITestOutputHelper output) { _out = output; }

    private const string Token = "sync-test-token-42";

    private static string NewDir(string name) => Path.Combine(Path.GetTempPath(), "legadopc-sync", name + "-" + Guid.NewGuid().ToString("N"));

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static DataStore MakeStoreWithBook(string dir, string name, string author, string bookUrl, long time, int chapterIndex = 0, int pos = 0, string title = "")
    {
        var store = new DataStore(dir);
        store.UpsertBook(new Book
        {
            bookUrl = bookUrl,
            name = name,
            author = author,
            origin = "http://source.test",
            originName = "测试源",
            totalChapterNum = 20,
            durChapterIndex = chapterIndex,
            durChapterTitle = title,
            durChapterPos = pos,
            durChapterTime = time,
        });
        return store;
    }

    private static void Configure(DataStore store, string url, string token, string deviceName, string fingerprint = "")
    {
        var s = store.Settings;
        s.syncEnabled = true;
        s.syncServerUrl = url;
        s.syncToken = token;
        s.syncCertFingerprint = fingerprint;
        s.syncDeviceName = deviceName;
        store.SaveSettings();
    }

    private static void WaitFor(Func<bool> cond, int timeoutMs, string what)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (cond()) return;
            Thread.Sleep(50);
        }
        Assert.True(cond(), "等待超时：" + what);
    }

    [ServerFact]
    public void KeyNormalization_MatchesServer()
    {
        using var srv = new PythonSyncServerHarness();
        srv.Start();
        using var client = new ProgressSyncClient(srv.Url, srv.Token, "");
        var resp = client.PushAsync("pc-1", "PC", "windows", new[]
        {
            new SyncProgressItem { name = " 斗破 苍穹 ", author = "天蚕土豆", chapterIndex = 1, chapterPos = 100, chapterTime = 100 },
        }, CancellationToken.None).GetAwaiter().GetResult();
        Assert.True(resp.ok);
        Assert.Equal(ProgressSyncService.ComputeBookKey("斗破苍穹", "天蚕土豆"), resp.results[0].key);
        Assert.Equal(ProgressSyncService.ComputeBookKey("斗破 苍穹 ", "天蚕 土豆"), resp.results[0].key);
        Assert.Equal("ab", ProgressSyncService.NormalizeText(" A　b "));
        Assert.Equal("DD04F53BAD2E", ProgressSyncClient.NormalizeFingerprint("dd:04:f5:3b:ad:2e").Substring(0, 12));
    }

    [ServerFact]
    public void Client_Auth_Errors_And_TestConnection()
    {
        using var srv = new PythonSyncServerHarness();
        srv.Start();
        using (var bad = new ProgressSyncClient(srv.Url, "wrong-token", ""))
        {
            var ex = Assert.Throws<SyncApiException>(() => bad.StatusAsync(CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal(401, ex.StatusCode);
            Assert.Contains("同步密钥", ex.Message);
        }
        Assert.Throws<ArgumentException>(() => new ProgressSyncClient("ftp://x", Token, ""));
        Assert.Equal("https://example.test", ProgressSyncClient.NormalizeServerUrl(" https://example.test/ "));
        var ok = ProgressSyncService.TestConnectionAsync(srv.Url, srv.Token, "").GetAwaiter().GetResult();
        Assert.Contains("连接成功", ok);
        Assert.Contains("legado-sync", ok);
        var ex2 = Assert.Throws<SyncApiException>(() => ProgressSyncService.TestConnectionAsync(srv.Url, "bad", "").GetAwaiter().GetResult());
        Assert.Equal(401, ex2.StatusCode);
    }

    [ServerFact]
    public void Client_PushPull_LongPoll_Realtime()
    {
        using var srv = new PythonSyncServerHarness();
        srv.Start();
        using var client = new ProgressSyncClient(srv.Url, srv.Token, "");
        var push1 = client.PushAsync("pc-1", "书房PC", "windows", new[]
        {
            new SyncProgressItem { name = "书甲", author = "作者甲", chapterIndex = 2, chapterTitle = "第三章", chapterPos = 300, chapterTime = 1000, totalChapters = 50 },
        }, CancellationToken.None).GetAwaiter().GetResult();
        Assert.True(push1.changed);
        Assert.Equal(1, push1.seq);

        var snap = client.PullAsync(0, CancellationToken.None).GetAwaiter().GetResult();
        Assert.Single(snap.items);
        Assert.Equal(2, snap.items[0].chapterIndex);
        Assert.Equal(300, snap.items[0].chapterPos);
        Assert.Equal("书房PC", snap.items[0].deviceName);

        // 立即返回已有更新
        var ev0 = client.WaitEventsAsync(0, "phone", "手机", "android", 5, CancellationToken.None).GetAwaiter().GetResult();
        Assert.Single(ev0.items);

        // 长轮询挂起后被新推送唤醒
        var sw = Stopwatch.StartNew();
        var pollTask = client.WaitEventsAsync(1, "phone", "手机", "android", 10, CancellationToken.None);
        Thread.Sleep(350);
        Assert.False(pollTask.IsCompleted, "无更新时长轮询应挂起");
        var push2 = client.PushAsync("pc-1", "书房PC", "windows", new[]
        {
            new SyncProgressItem { name = "书甲", author = "作者甲", chapterIndex = 3, chapterTitle = "第四章", chapterPos = 150, chapterTime = 2000, totalChapters = 50 },
        }, CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal(2, push2.seq);
        Assert.True(pollTask.Wait(5000), "长轮询未被推送唤醒");
        var ev = pollTask.Result;
        Assert.Single(ev.items);
        Assert.Equal(3, ev.items[0].chapterIndex);
        Assert.Equal(150, ev.items[0].chapterPos);
        Assert.Equal(2, ev.seq);
        Assert.True(sw.ElapsedMilliseconds < 4000, "实时推送延迟过大：" + sw.ElapsedMilliseconds);

        // 旧 chapterTime 被拒绝并返回权威记录
        var pushOld = client.PushAsync("phone", "手机", "android", new[]
        {
            new SyncProgressItem { name = "书甲", author = "作者甲", chapterIndex = 1, chapterPos = 10, chapterTime = 1500 },
        }, CancellationToken.None).GetAwaiter().GetResult();
        Assert.False(pushOld.results[0].applied);
        Assert.Equal(3, pushOld.results[0].record!.chapterIndex);
        Assert.Equal("书房PC", pushOld.results[0].record!.deviceName);
        Assert.Equal(2, pushOld.seq);
    }

    [ServerFact]
    public void TwoDevices_RealtimeSync_BothDirections_AndPersisted()
    {
        using var srv = new PythonSyncServerHarness();
        srv.Start();
        var dirA = NewDir("pc");
        var dirB = NewDir("phone");
        var storeA = MakeStoreWithBook(dirA, "星海长卷", "测试作者", "http://src/pc", time: 1000, chapterIndex: 0, pos: 0, title: "第一章");
        var storeB = MakeStoreWithBook(dirB, "星海长卷", "测试作者", "http://src/phone", time: 1000, chapterIndex: 0, pos: 0, title: "第一章");
        Configure(storeA, srv.Url, Token, "书房PC");
        Configure(storeB, srv.Url, Token, "手机");
        using var svcA = new ProgressSyncService(storeA);
        using var svcB = new ProgressSyncService(storeB);
        var appliedA = new List<SyncProgressItem>();
        var appliedB = new List<SyncProgressItem>();
        svcA.RemoteProgressApplied += (item, _) => { lock (appliedA) appliedA.Add(item); };
        svcB.RemoteProgressApplied += (item, _) => { lock (appliedB) appliedB.Add(item); };
        svcA.Start();
        svcB.Start();
        try
        {
            WaitFor(() => svcA.State == SyncState.Connected && svcB.State == SyncState.Connected, 10000, "两台设备连接同步服务");
            Assert.Equal(svcA.DeviceId, storeA.Settings.syncDeviceId);
            Assert.NotEqual(svcA.DeviceId, svcB.DeviceId);

            // 1) PC 阅读到第 4 章 42% → 手机端实时收到并应用
            var bookA = storeA.GetBook("http://src/pc")!;
            bookA.durChapterIndex = 3;
            bookA.durChapterTitle = "第四章 星图";
            bookA.durChapterPos = 420;
            bookA.durChapterTime = Now();
            storeA.UpsertBook(bookA);
            svcA.NotifyLocalProgress(bookA);
            WaitFor(() => { lock (appliedB) return appliedB.Any(i => i.deviceName == "书房PC" && i.chapterIndex == 3 && i.chapterPos == 420); }, 6000, "手机端实时收到 PC 进度");
            var bookB = storeB.GetBook("http://src/phone")!;
            Assert.Equal(3, bookB.durChapterIndex);
            Assert.Equal("第四章 星图", bookB.durChapterTitle);
            Assert.Equal(420, bookB.durChapterPos);
            Assert.Equal(bookA.durChapterTime, bookB.durChapterTime);
            // 手机端本地存储已落盘
            var reloadedB = new DataStore(dirB).GetBook("http://src/phone")!;
            Assert.Equal(3, reloadedB.durChapterIndex);
            Assert.Equal(420, reloadedB.durChapterPos);

            // 2) 手机继续读到第 5 章 10% → PC 端实时收到并应用
            var nextTime = Now() + 1000;
            bookB = storeB.GetBook("http://src/phone")!;
            bookB.durChapterIndex = 4;
            bookB.durChapterTitle = "第五章 归途";
            bookB.durChapterPos = 100;
            bookB.durChapterTime = nextTime;
            storeB.UpsertBook(bookB);
            svcB.NotifyLocalProgress(bookB);
            WaitFor(() => { lock (appliedA) return appliedA.Any(i => i.deviceName == "手机" && i.chapterIndex == 4 && i.chapterPos == 100); }, 6000, "PC 端实时收到手机进度");
            bookA = storeA.GetBook("http://src/pc")!;
            Assert.Equal(4, bookA.durChapterIndex);
            Assert.Equal(100, bookA.durChapterPos);
            Assert.Equal("第五章 归途", bookA.durChapterTitle);
            Assert.Equal(nextTime, bookA.durChapterTime);

            // 3) 设备列表包含两台设备
            WaitFor(() => svcA.Devices.Count >= 2 && svcB.Devices.Count >= 2, 5000, "设备列表刷新");
            Assert.Contains(svcA.Devices, d => d.name == "手机");
            Assert.Contains(svcA.Devices, d => d.name == "书房PC" && d.platform == "windows");
            Assert.Contains("已连接", svcA.StatusMessage);
        }
        finally
        {
            svcA.Stop();
            svcB.Stop();
        }
    }

    [ServerFact]
    public void OfflineDevice_CatchesUpOnStart_NewerWins()
    {
        using var srv = new PythonSyncServerHarness();
        srv.Start();
        using var raw = new ProgressSyncClient(srv.Url, Token, "");
        var remoteTime = Now() - 5000;
        raw.PushAsync("phone-x", "手机", "android", new[]
        {
            new SyncProgressItem { name = "离线测试书", author = "作者", chapterIndex = 8, chapterTitle = "第九章", chapterPos = 760, chapterTime = remoteTime },
        }, CancellationToken.None).GetAwaiter().GetResult();

        var dir = NewDir("offline")
        ;
        var store = MakeStoreWithBook(dir, "离线测试书", "作者", "http://src/offline", time: remoteTime - 10000, chapterIndex: 2, pos: 50, title: "第三章");
        Configure(store, srv.Url, Token, "书桌PC");
        using var svc = new ProgressSyncService(store);
        SyncProgressItem? applied = null;
        svc.RemoteProgressApplied += (item, _) => applied = item;
        svc.Start();
        try
        {
            WaitFor(() => applied != null, 8000, "启动快照合并应用远端较新进度");
            var book = store.GetBook("http://src/offline")!;
            Assert.Equal(8, book.durChapterIndex);
            Assert.Equal(760, book.durChapterPos);
            Assert.Equal(remoteTime, book.durChapterTime);
            WaitFor(() => svc.State == SyncState.Connected, 5000, "进入已连接状态");
            // 本机较旧进度不会覆盖服务端
            var snap = raw.PullAsync(0, CancellationToken.None).GetAwaiter().GetResult();
            var rec = snap.items.Single(i => i.name == "离线测试书");
            Assert.Equal(8, rec.chapterIndex);
            Assert.Equal("手机", rec.deviceName);
        }
        finally { svc.Stop(); }
    }

    [ServerFact]
    public void ServerRestart_PersistsRecords_AndSeqContinues()
    {
        var dataDir = NewDir("restart");
        using (var srv = new PythonSyncServerHarness(dataDir))
        {
            srv.Start();
            using var client = new ProgressSyncClient(srv.Url, Token, "");
            var r1 = client.PushAsync("pc", "PC", "windows", new[]
            {
                new SyncProgressItem { name = "持久化书", author = "作者", chapterIndex = 6, chapterPos = 500, chapterTime = 12345 },
            }, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(1, r1.seq);
        }
        using (var srv2 = new PythonSyncServerHarness(dataDir))
        {
            srv2.Start();
            using var client = new ProgressSyncClient(srv2.Url, Token, "");
            var pull = client.PullAsync(0, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(1, pull.seq);
            var rec = Assert.Single(pull.items);
            Assert.Equal("持久化书", rec.name);
            Assert.Equal(6, rec.chapterIndex);
            Assert.Equal(500, rec.chapterPos);
            var r2 = client.PushAsync("pc", "PC", "windows", new[]
            {
                new SyncProgressItem { name = "持久化书", author = "作者", chapterIndex = 7, chapterPos = 10, chapterTime = 23456 },
            }, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(2, r2.seq);
        }
    }

    [ServerFact]
    public void ManualSync_And_DisabledStates()
    {
        using var srv = new PythonSyncServerHarness();
        srv.Start();
        var dir = NewDir("manual");
        var store = MakeStoreWithBook(dir, "手动同步书", "作者", "http://src/manual", time: Now() - 3000, chapterIndex: 2, pos: 250, title: "第三章");
        var s = store.Settings;
        s.syncEnabled = true;
        s.syncToken = "";
        store.SaveSettings();
        using var svc = new ProgressSyncService(store);
        svc.Start();
        Assert.Equal(SyncState.Disabled, svc.State);
        Assert.Contains("未配置同步密钥", svc.StatusMessage);
        Assert.Equal("未配置同步密钥", svc.ManualSyncAsync().GetAwaiter().GetResult());

        s.syncToken = Token;
        s.syncServerUrl = srv.Url;
        s.syncCertFingerprint = "";
        s.syncDeviceName = "书桌PC";
        store.SaveSettings();
        var msg = svc.ManualSyncAsync().GetAwaiter().GetResult();
        Assert.Contains("同步完成", msg);
        Assert.Contains("上传 1 本", msg);
        using var raw = new ProgressSyncClient(srv.Url, Token, "");
        var pull = raw.PullAsync(0, CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal(2, pull.items[0].chapterIndex);
        Assert.Equal(250, pull.items[0].chapterPos);

        // 其他设备推来更新的进度 → 立即同步应用
        var t = Now() + 2000;
        raw.PushAsync("phone", "手机", "android", new[]
        {
            new SyncProgressItem { name = "手动同步书", author = "作者", chapterIndex = 9, chapterTitle = "第十章", chapterPos = 900, chapterTime = t },
        }, CancellationToken.None).GetAwaiter().GetResult();
        var msg2 = svc.ManualSyncAsync().GetAwaiter().GetResult();
        Assert.Contains("应用远端进度 1 本", msg2);
        var book = store.GetBook("http://src/manual")!;
        Assert.Equal(9, book.durChapterIndex);
        Assert.Equal(900, book.durChapterPos);
        Assert.Equal(t, book.durChapterTime);

        // 关闭开关 → 禁用
        s.syncEnabled = false;
        store.SaveSettings();
        svc.Restart();
        Assert.Equal(SyncState.Disabled, svc.State);
        Assert.Contains("未启用", svc.StatusMessage);
    }

    [ServerFact]
    public void InvalidServer_ReportsErrorState_And_RecoversAfterFix()
    {
        var dir = NewDir("badserver");
        var store = MakeStoreWithBook(dir, "书", "作者", "http://src/bad", time: Now(), chapterIndex: 1, pos: 100, title: "第二章");
        Configure(store, "not-a-url", Token, "PC");
        using var svc = new ProgressSyncService(store);
        svc.Start();
        Assert.Equal(SyncState.Error, svc.State);
        Assert.Contains("同步配置有误", svc.StatusMessage);
        svc.Stop();

        using var srv = new PythonSyncServerHarness();
        srv.Start();
        Configure(store, srv.Url, Token, "PC");
        svc.Restart();
        try
        {
            WaitFor(() => svc.State == SyncState.Connected, 8000, "修正地址后连接成功");
            Assert.Null(svc.LastError);
        }
        finally { svc.Stop(); }
    }
}
