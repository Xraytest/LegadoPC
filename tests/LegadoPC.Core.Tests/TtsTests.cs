using LegadoPC.Core.Models;
using LegadoPC.Core.Rule;
using LegadoPC.Core.Storage;
using LegadoPC.Core.Tts;
using LegadoPC.Core.Utils;
using Newtonsoft.Json.Linq;

namespace LegadoPC.Core.Tests;

public class TtsTests
{
    // ------------------------------------------------------------------ 测试替身

    private sealed class FakeAudio : IAudioPlayback
    {
        public bool AutoEnd;
        public Exception? PlayException;
        public readonly List<string> Played = new();
        public readonly List<double> Volumes = new();
        public int PauseCount, ResumeCount, StopCount, SetVolumeCount;
        public double LastSetVolume = -1;
        public int CurrentToken;
        public bool Disposed;
        public event Action<int>? PlaybackEnded;
        public event Action<int, string>? PlaybackFailed;

        public Task PlayFileAsync(string filePath, double volume, int token, CancellationToken ct)
        {
            lock (Played)
            {
                Played.Add(Path.GetFileNameWithoutExtension(filePath));
                Volumes.Add(volume);
            }
            CurrentToken = token;
            if (PlayException != null) throw PlayException;
            if (AutoEnd) PlaybackEnded?.Invoke(token);
            return Task.CompletedTask;
        }

        public void CompleteCurrent() => PlaybackEnded?.Invoke(CurrentToken);
        public void FailCurrent(string message) => PlaybackFailed?.Invoke(CurrentToken, message);
        public void Pause() { Interlocked.Increment(ref PauseCount); }
        public void Resume() { Interlocked.Increment(ref ResumeCount); }
        public void Stop() { Interlocked.Increment(ref StopCount); }
        public void SetVolume(double volume) { Interlocked.Increment(ref SetVolumeCount); LastSetVolume = volume; }
        public void Dispose() => Disposed = true;
    }

    private sealed class FakeProvider : ITtsAudioProvider
    {
        public Func<HttpTtsSource, string, double, CancellationToken, Task<string>> Handler = (_, text, _, _) => Task.FromResult(text + ".wav");
        public readonly List<(string text, double speed)> Calls = new();
        public Task<string> GetAudioFileAsync(HttpTtsSource source, string text, double speakSpeed, CancellationToken ct = default)
        {
            lock (Calls) Calls.Add((text, speakSpeed));
            return Handler(source, text, speakSpeed, ct);
        }
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 6000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (condition()) return true;
            await Task.Delay(15);
        }
        return condition();
    }

    private static HttpTtsSource Src(string url, string method = "GET", string? body = null) => new()
    {
        id = 1,
        name = "测试 TTS",
        url = url,
        method = method,
        body = body,
        enabled = true,
        timeoutSeconds = 10
    };

    private static TtsChapterQueue Queue(params string[] sentences)
    {
        var q = new TtsChapterQueue { ChapterTitle = "第一章", ParagraphCount = sentences.Length };
        for (var i = 0; i < sentences.Length; i++) q.Sentences.Add(new TtsSentence(i, 0, sentences[i].Length, sentences[i]));
        return q;
    }

    // ------------------------------------------------------------------ 句子切分

    [Fact]
    public void TtsTextSplitter_SplitsSentencesWithExactOffsets()
    {
        var p0 = "第一句。第二句！第三句？“引用。”最后一句没有标点";
        var sentences = TtsTextSplitter.SplitParagraph(0, p0);
        Assert.Equal(new[] { "第一句。", "第二句！", "第三句？", "“引用。”", "最后一句没有标点" }, sentences.Select(s => s.Text));
        foreach (var s in sentences)
        {
            Assert.Equal(s.Text, p0.Substring(s.Start, s.Length));
            Assert.Equal(0, s.ParagraphIndex);
        }

        // 空白、纯标点段落跳过；英文句点与小数
        Assert.Empty(TtsTextSplitter.SplitParagraph(1, "   "));
        Assert.Empty(TtsTextSplitter.SplitParagraph(2, "……——！？"));
        var en = TtsTextSplitter.SplitParagraph(3, "Hello world. Value is 3.14 now! Ok?");
        Assert.Contains(en, s => s.Text.Contains("3.14"));
        Assert.True(en.Count >= 3, "英文句子应按句点/感叹号/问号切分：" + string.Join("|", en.Select(s => s.Text)));

        // 超长句切分且每段不超过上限
        var longText = string.Concat(Enumerable.Repeat("这是一段很长很长的朗读文本，", 24)) + "结束。";
        var parts = TtsTextSplitter.SplitParagraph(4, longText);
        Assert.True(parts.Count >= 2, "超长句应被拆分为多句");
        Assert.All(parts, s => Assert.InRange(s.Length, 1, TtsTextSplitter.MaxSentenceLength));
        for (var i = 0; i + 1 < parts.Count; i++) Assert.Equal(parts[i].Start + parts[i].Length, parts[i + 1].Start);
        Assert.Equal(longText, string.Concat(parts.Select(s => s.Text)));
    }

    [Fact]
    public void TtsTextSplitter_BuildChapter_MultiParagraph()
    {
        var q = TtsTextSplitter.BuildChapter(new[] { "甲段一。甲段二。", "   ", "乙段一！", "……！" }, "第二章");
        Assert.Equal("第二章", q.ChapterTitle);
        Assert.Equal(4, q.ParagraphCount);
        Assert.Equal(new[] { "甲段一。", "甲段二。", "乙段一！" }, q.Sentences.Select(s => s.Text));
        Assert.Equal(new[] { 0, 0, 2 }, q.Sentences.Select(s => s.ParagraphIndex));
    }

    // ------------------------------------------------------------------ 模板与请求构建

    [Fact]
    public void HttpTtsTemplate_ExpandsUrlBodyHeadersAndEncodes()
    {
        var src = Src("https://tts.example.com/speech?text={{speakText}}&speed={{speakSpeed}}", "GET");
        src.header = "{\"X-Say\":\"{{speakText}}\",\"Authorization\":\"Bearer t\"}";
        var req = HttpTtsRequestBuilder.BuildRequest(src, "你好 世界", 6.5, null);
        Assert.Equal("GET", req.method);
        Assert.Equal("https://tts.example.com/speech?text=%E4%BD%A0%E5%A5%BD%20%E4%B8%96%E7%95%8C&speed=6.5", req.url);
        Assert.Equal("Bearer t", req.headers["Authorization"]);
        Assert.Equal("你好 世界", req.headers["X-Say"]);
        Assert.Null(req.body);

        // encodeURIComponent 预编码不会被二次编码
        var src2 = Src("https://tts.example.com/s?q={{encodeURIComponent(speakText)}}&s={{speakSpeed}}", "GET");
        var req2 = HttpTtsRequestBuilder.BuildRequest(src2, "中文&符号=1", 5, null);
        Assert.Equal("https://tts.example.com/s?q=%E4%B8%AD%E6%96%87%26%E7%AC%A6%E5%8F%B7%3D1&s=5", req2.url);

        // POST JSON 模板：JSON.stringify 保证转义
        var jsonSrc = Src("https://tts.example.com/v1/audio", "POST",
            "{\"text\": {{JSON.stringify(speakText)}}, \"speed\": {{speakSpeed}}, \"ok\": true}");
        var textWithSpecial = "他说：\"你好\"\n第二行\\反斜杠";
        var req3 = HttpTtsRequestBuilder.BuildRequest(jsonSrc, textWithSpecial, 7, null);
        Assert.Equal("POST", req3.method);
        Assert.StartsWith("application/json", req3.headers["Content-Type"]);
        var parsed = JObject.Parse(System.Text.Encoding.UTF8.GetString(req3.body!));
        Assert.Equal(textWithSpecial, parsed["text"]!.ToString());
        Assert.Equal(7m, parsed["speed"]!.Value<decimal>());
        Assert.True(parsed["ok"]!.Value<bool>());

        // POST 表单模板
        var formSrc = Src("https://tts.example.com/form", "POST", "text={{encodeURIComponent(speakText)}}&speed={{speakSpeed}}");
        var req4 = HttpTtsRequestBuilder.BuildRequest(formSrc, "朗读测试", 4, null);
        Assert.StartsWith("application/x-www-form-urlencoded", req4.headers["Content-Type"]);
        Assert.Equal("text=%E6%9C%97%E8%AF%BB%E6%B5%8B%E8%AF%95&speed=4", System.Text.Encoding.UTF8.GetString(req4.body!));

        // 非 http 地址拒绝
        Assert.Throws<HttpTtsException>(() => HttpTtsRequestBuilder.BuildRequest(Src("ftp://x/tts"), "a", 5, null));
        // 模板语法错误不抛出（JS 求值为空）
        var bad = Src("https://tts.example.com/s?t={{not valid js ((( }}", "GET");
        var req5 = HttpTtsRequestBuilder.BuildRequest(bad, "a", 5, null);
        Assert.StartsWith("https://tts.example.com/s?t=", req5.url);
    }

    // ------------------------------------------------------------------ HTTP TTS 客户端（测试服务器）

    [Fact]
    public async Task HttpTtsService_GetRequest_DecodesAudioCachesAndProbes()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var svc = new HttpTtsService(env.runtime, Path.Combine(env.store.Root, "cache", "tts"));
            var src = Src(env.server.BaseUrl + "/tts/get?text={{speakText}}&speed={{speakSpeed}}");
            src.header = "{\"X-Token\":\"abc123\"}";
            var path = await svc.GetAudioFileAsync(src, "你好 世界", 6.5);
            Assert.EndsWith(".wav", path);
            Assert.True(File.Exists(path));
            Assert.Equal(TestFixtures.TinyWav, await File.ReadAllBytesAsync(path));
            var req = env.server.Requests.Last(r => r.Path == "/tts/get");
            Assert.Equal("你好 世界", req.Query["text"]);
            Assert.Equal("6.5", req.Query["speed"]);
            Assert.Equal("abc123", req.Header("X-Token"));
            Assert.Equal((1, (long)TestFixtures.TinyWav.Length), svc.GetCacheStats());

            // 第二次命中缓存，不再发起请求
            var countBefore = env.server.Requests.Count;
            var path2 = await svc.GetAudioFileAsync(src, "你好 世界", 6.5);
            Assert.Equal(path, path2);
            Assert.Equal(countBefore, env.server.Requests.Count);
            // 语速不同 → 不同缓存键与请求
            await svc.GetAudioFileAsync(src, "你好 世界", 7);
            Assert.Equal(countBefore + 1, env.server.Requests.Count);

            // ProbeAsync 总是真实请求
            var probe = await svc.ProbeAsync(src, "探针", 5);
            Assert.True(probe.success, probe.error);
            Assert.Equal("wav", probe.extension);
            Assert.Equal("audio/wav", probe.contentType);
            Assert.Equal(TestFixtures.TinyWav.Length, probe.bytes);
            Assert.Equal(countBefore + 2, env.server.Requests.Count);

            svc.ClearCache();
            Assert.Equal((0, 0L), svc.GetCacheStats());
        }
        finally { env.Cleanup(); }
    }

    [Fact]
    public async Task HttpTtsService_PostJsonForm_AndHeaderTemplate()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var svc = new HttpTtsService(env.runtime, Path.Combine(env.store.Root, "cache", "tts"));
            var jsonSrc = Src(env.server.BaseUrl + "/tts/post", "POST",
                "{\"text\": {{JSON.stringify(speakText)}}, \"speed\": {{speakSpeed}}, \"format\": \"mp3\"}");
            var text = "带\"引号\"与\n换行";
            var path = await svc.GetAudioFileAsync(jsonSrc, text, 7);
            Assert.EndsWith(".mp3", path);
            Assert.Equal(TestFixtures.TinyMp3, await File.ReadAllBytesAsync(path));
            var req = env.server.Requests.Last(r => r.Path == "/tts/post");
            Assert.Equal("POST", req.Method);
            Assert.StartsWith("application/json", req.Header("Content-Type"));
            var jo = JObject.Parse(req.Body);
            Assert.Equal(text, jo["text"]!.ToString());
            Assert.Equal(7m, jo["speed"]!.Value<decimal>());
            Assert.Equal("mp3", jo["format"]!.ToString());

            var formSrc = Src(env.server.BaseUrl + "/tts/form", "POST", "text={{encodeURIComponent(speakText)}}&speed={{speakSpeed}}");
            var path2 = await svc.GetAudioFileAsync(formSrc, "表单 文本", 9);
            Assert.EndsWith(".mp3", path2); // 服务端 speed=9 时返回 mp3
            var formReq = env.server.Requests.Last(r => r.Path == "/tts/form");
            var form = TestServer.ParseQuery(formReq.Body);
            Assert.Equal("表单 文本", form["text"]);
            Assert.Equal("9", form["speed"]);
        }
        finally { env.Cleanup(); }
    }

    [Fact]
    public async Task HttpTtsService_Errors_Retries_And_formatChecks()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var svc = new HttpTtsService(env.runtime, Path.Combine(env.store.Root, "cache", "tts"));

            var exJson = await Assert.ThrowsAsync<HttpTtsException>(() => svc.SynthesizeOnceAsync(Src(env.server.BaseUrl + "/tts/error-json"), "a", 5, CancellationToken.None));
            Assert.Contains("quota exceeded", exJson.Message);
            Assert.False(exJson.Retryable);

            var exText = await Assert.ThrowsAsync<HttpTtsException>(() => svc.SynthesizeOnceAsync(Src(env.server.BaseUrl + "/tts/error-text"), "a", 5, CancellationToken.None));
            Assert.Contains("错误响应", exText.Message);
            Assert.Contains("bad request", exText.Message);

            // 配置的响应内容类型正则不匹配
            var badType = Src(env.server.BaseUrl + "/tts/badtype");
            badType.contentType = "^audio/mpeg$";
            var exType = await Assert.ThrowsAsync<HttpTtsException>(() => svc.SynthesizeOnceAsync(badType, "a", 5, CancellationToken.None));
            Assert.Contains("不符合", exType.Message);
            Assert.False(exType.Retryable);
            // 正则匹配时通过
            badType.contentType = "audio/(wav|mpeg)";
            var okAudio = await svc.SynthesizeOnceAsync(badType, "a", 5, CancellationToken.None);
            Assert.Equal("wav", okAudio.Extension);

            // OGG 不受支持（Windows 原生播放不支持）
            var exOgg = await Assert.ThrowsAsync<HttpTtsException>(() => svc.SynthesizeOnceAsync(Src(env.server.BaseUrl + "/tts/ogg"), "a", 5, CancellationToken.None));
            Assert.Contains("OGG", exOgg.Message);

            var exEmpty = await Assert.ThrowsAsync<HttpTtsException>(() => svc.SynthesizeOnceAsync(Src(env.server.BaseUrl + "/tts/empty"), "a", 5, CancellationToken.None));
            Assert.Contains("空音频", exEmpty.Message);

            // 500 重试：SynthesizeWithRetryAsync(retries=1) 共请求 2 次并回调 onRetry
            var before = env.server.Requests.Count(r => r.Path == "/tts/500");
            var retryMessages = new List<string>();
            var ex500 = await Assert.ThrowsAsync<HttpTtsException>(() => svc.SynthesizeWithRetryAsync(Src(env.server.BaseUrl + "/tts/500"), "a", 5, 1, m => retryMessages.Add(m), CancellationToken.None));
            Assert.Contains("HTTP 500", ex500.Message);
            Assert.Equal(before + 2, env.server.Requests.Count(r => r.Path == "/tts/500"));
            Assert.Single(retryMessages);

            // ProbeAsync 不抛出，返回错误信息
            var probe = await svc.ProbeAsync(Src(env.server.BaseUrl + "/tts/error-json"), "a", 5);
            Assert.False(probe.success);
            Assert.Contains("quota exceeded", probe.error);

            // 网络不可达 → 可重试错误
            var netEx = await Assert.ThrowsAsync<HttpTtsException>(() => svc.SynthesizeOnceAsync(Src("http://127.0.0.1:1/none"), "a", 5, CancellationToken.None));
            Assert.True(netEx.Retryable);
        }
        finally { env.Cleanup(); }
    }

    [Fact]
    public void HttpTtsSourcesJson_ImportLegadoAndRoundtrip()
    {
        var json = """
[
  {"id": 101, "name": "Legado 风格", "url": "https://tts.example.com/a?text={{speakText}}&speed={{speakSpeed}}", "contentType": "audio/.*", "header": "{\"X-A\":\"1\"}", "concurrentRate": "0", "enabledCookieJar": false},
  {"name": "无 id POST", "url": "https://tts.example.com/b", "method": "POST", "body": "{\"text\":{{JSON.stringify(speakText)}}}"}
]
""";
        var list = DataStore.ParseTtsSourcesJson(json, out var errors);
        Assert.Empty(errors);
        Assert.Equal(2, list.Count);
        Assert.Equal(101, list[0].id);
        Assert.Equal("GET", list[0].method);
        Assert.True(list[0].enabled);
        Assert.Equal("audio/.*", list[0].contentType);
        Assert.Equal("POST", list[1].method);
        Assert.Contains("JSON.stringify", list[1].body);

        // 包装对象
        var wrapped = "{\"httpTTS\":[{\"name\":\"w\",\"url\":\"https://x/y\"}]}";
        Assert.Single(DataStore.ParseTtsSourcesJson(wrapped, out var e2));
        Assert.Empty(e2);
        // 缺少 url 报错
        Assert.Empty(DataStore.ParseTtsSourcesJson("[{\"name\":\"bad\"}]", out var e3));
        Assert.NotEmpty(e3);

        // 导出再解析保持一致
        var exported = DataStore.TtsSourcesToJson(list);
        var round = DataStore.ParseTtsSourcesJson(exported, out var e4);
        Assert.Empty(e4);
        Assert.Equal(2, round.Count);
        Assert.Equal(list[0].url, round[0].url);
        Assert.Equal("POST", round[1].method);
    }

    // ------------------------------------------------------------------ 播放控制器

    [Fact]
    public async Task Controller_PlaysQueue_PauseResume_PrevNext_SpeedVolume()
    {
        var provider = new FakeProvider();
        var audio = new FakeAudio();
        var controller = new TtsPlaybackController(provider, audio);
        var states = new List<TtsPlaybackState>();
        var progresses = new List<TtsProgress>();
        controller.StateChanged += s => states.Add(s);
        controller.ProgressChanged += p => progresses.Add(p);

        var queue = Queue("第一句。", "第二句。", "第三句。");
        controller.Start(queue, 0, Src("https://x/tts"), new TtsPlaybackOptions { Speed = 6, Volume = 70, PrefetchCount = 1 });
        // 手动完成播放：首句进入 Playing，且预取了下一句
        Assert.True(await WaitUntilAsync(() => audio.Played.Count == 1 && audio.Played[0] == "第一句。"));
        Assert.Equal(TtsPlaybackState.Playing, controller.State);
        Assert.True(await WaitUntilAsync(() => provider.Calls.Any(c => c.text == "第二句。")), "应预取下一句");
        Assert.Contains(progresses, p => p.SentenceIndex == 0 && p.Sentence?.Text == "第一句。" && p.SentenceCount == 3);
        Assert.Equal(70, audio.Volumes[0]);

        // 暂停 / 继续
        controller.Pause();
        Assert.True(controller.IsPaused);
        Assert.Equal(TtsPlaybackState.Paused, controller.State);
        Assert.Equal(1, audio.PauseCount);
        controller.Pause(); // 幂等
        Assert.Equal(1, audio.PauseCount);
        controller.Resume();
        Assert.False(controller.IsPaused);
        Assert.Equal(TtsPlaybackState.Playing, controller.State);
        Assert.Equal(1, audio.ResumeCount);

        // 音量实时调整
        controller.UpdateVolume(35);
        Assert.Equal(35, audio.LastSetVolume);

        // 完成首句 → 自动播放第二句（使用预取结果，不重复请求第二句）
        var secondCallsBefore = provider.Calls.Count(c => c.text == "第二句。");
        audio.CompleteCurrent();
        Assert.True(await WaitUntilAsync(() => audio.Played.Count == 2 && audio.Played[1] == "第二句。"));
        Assert.Equal(secondCallsBefore, provider.Calls.Count(c => c.text == "第二句。"));
        Assert.Equal(35, audio.Volumes[1]);

        // 上一句
        controller.Previous();
        Assert.True(await WaitUntilAsync(() => audio.Played.Count == 3 && audio.Played[2] == "第一句。"));
        // 下一句
        controller.Next();
        Assert.True(await WaitUntilAsync(() => audio.Played.Count == 4 && audio.Played[3] == "第二句。"));

        // 调整语速后，下一句按新语速重新请求（不复用旧预取）
        controller.UpdateSpeed(9);
        controller.Next();
        Assert.True(await WaitUntilAsync(() => audio.Played.Count >= 5 && audio.Played[^1] == "第三句。"));
        Assert.True(await WaitUntilAsync(() => provider.Calls.Any(c => c.text == "第三句。" && Math.Abs(c.speed - 9) < 0.001)), "语速变更后应按新语速请求");
        Assert.Equal(35, audio.Volumes[4]); // 音量保持
        Assert.Equal(35, controller.Options.Volume);

        // 播放完最后一句 → Completed
        audio.CompleteCurrent();
        Assert.True(await WaitUntilAsync(() => controller.State == TtsPlaybackState.Completed));
        Assert.Contains(TtsPlaybackState.Completed, states);
        controller.Dispose();
        Assert.True(audio.Disposed);
    }

    [Fact]
    public async Task Controller_Retry_SkipOnFailure_AndFatalAfterFive()
    {
        var provider = new FakeProvider();
        var audio = new FakeAudio { AutoEnd = true };
        var controller = new TtsPlaybackController(provider, audio);
        var notices = new List<string>();
        controller.Notice += m => { lock (notices) notices.Add(m); };

        var attemptsB = 0;
        provider.Handler = (_, text, _, _) =>
        {
            if (text == "A。")
            {
                // 第一次失败，重试成功
                if (!provider.Calls.Any(c => c.text == "A。" && c != provider.Calls.Last())) { }
                var countA = provider.Calls.Count(c => c.text == "A。");
                if (countA == 1) throw new HttpTtsException("临时失败", true);
                return Task.FromResult("A。.wav");
            }
            if (text == "B。")
            {
                attemptsB++;
                return Task.FromException<string>(new HttpTtsException("B 永久失败", false));
            }
            return Task.FromResult(text + ".wav");
        };

        controller.Start(Queue("A。", "B。", "C。"), 0, Src("https://x/tts"), new TtsPlaybackOptions { MaxRetries = 1, PrefetchCount = 0 });
        Assert.True(await WaitUntilAsync(() => controller.State == TtsPlaybackState.Completed), "失败句应被跳过并继续完成后续朗读");
        Assert.Equal(new[] { "A。", "C。" }, audio.Played);
        Assert.Equal(1, attemptsB); // 不可重试错误不重试
        Assert.Contains(notices, m => m.Contains("正在重试"));
        Assert.Contains(notices, m => m.Contains("第 2 句朗读失败") && m.Contains("B 永久失败"));

        // 连续 5 句失败 → 进入 Error 并停止
        var provider2 = new FakeProvider { Handler = (_, _, _, _) => Task.FromException<string>(new HttpTtsException("服务不可用", false)) };
        var audio2 = new FakeAudio { AutoEnd = true };
        var controller2 = new TtsPlaybackController(provider2, audio2);
        var notices2 = new List<string>();
        controller2.Notice += m => { lock (notices2) notices2.Add(m); };
        controller2.Start(Queue("1。", "2。", "3。", "4。", "5。", "6。"), 0, Src("https://x/tts"), new TtsPlaybackOptions { MaxRetries = 0, PrefetchCount = 0 });
        Assert.True(await WaitUntilAsync(() => controller2.State == TtsPlaybackState.Error));
        Assert.Empty(audio2.Played);
        Assert.Contains(notices2, m => m.Contains("连续 5 次失败"));
        controller2.Dispose();
        controller.Dispose();
    }

    [Fact]
    public async Task Controller_AudioPlaybackFailure_SkipsAndContinues()
    {
        var provider = new FakeProvider();
        var audio = new FakeAudio();
        var controller = new TtsPlaybackController(provider, audio);
        var notices = new List<string>();
        controller.Notice += m => { lock (notices) notices.Add(m); };
        controller.Start(Queue("A。", "B。"), 0, Src("https://x/tts"), new TtsPlaybackOptions { MaxRetries = 0, PrefetchCount = 0 });
        Assert.True(await WaitUntilAsync(() => audio.Played.Count == 1));
        audio.FailCurrent("解码失败");
        Assert.True(await WaitUntilAsync(() => audio.Played.Count == 2 && audio.Played[1] == "B。"));
        Assert.Contains(notices, m => m.Contains("音频播放失败") && m.Contains("解码失败"));
        audio.CompleteCurrent();
        Assert.True(await WaitUntilAsync(() => controller.State == TtsPlaybackState.Completed));
        controller.Dispose();
    }

    [Fact]
    public async Task Controller_AutoNextChapterAndStop()
    {
        var provider = new FakeProvider();
        var audio = new FakeAudio { AutoEnd = true };
        var controller = new TtsPlaybackController(provider, audio);
        var loads = 0;
        Func<CancellationToken, Task<TtsChapterQueue?>> loader = _ =>
        {
            loads++;
            if (loads == 1) return Task.FromResult<TtsChapterQueue?>(Queue("二章一。", "二章二。"));
            return Task.FromResult<TtsChapterQueue?>(null);
        };
        controller.Start(Queue("一章一。"), 0, Src("https://x/tts"), new TtsPlaybackOptions { AutoNextChapter = true, PrefetchCount = 0 }, loader);
        Assert.True(await WaitUntilAsync(() => controller.State == TtsPlaybackState.Completed));
        Assert.Equal(new[] { "一章一。", "二章一。", "二章二。" }, audio.Played);
        Assert.Equal(2, loads);

        // 关闭自动续章：不调用 loader，本章结束即 Completed
        var provider2 = new FakeProvider();
        var audio2 = new FakeAudio { AutoEnd = true };
        var controller2 = new TtsPlaybackController(provider2, audio2);
        var loads2 = 0;
        controller2.Start(Queue("唯一。"), 0, Src("https://x/tts"), new TtsPlaybackOptions { AutoNextChapter = false }, _ => { loads2++; return Task.FromResult<TtsChapterQueue?>(Queue("不应播放。")); });
        Assert.True(await WaitUntilAsync(() => controller2.State == TtsPlaybackState.Completed));
        Assert.Equal(0, loads2);
        Assert.Equal(new[] { "唯一。" }, audio2.Played);

        // Stop 立即取消并回到 Idle
        var provider3 = new FakeProvider();
        var audio3 = new FakeAudio();
        var controller3 = new TtsPlaybackController(provider3, audio3);
        controller3.Start(Queue("A。", "B。"), 0, Src("https://x/tts"), new TtsPlaybackOptions { PrefetchCount = 0 });
        Assert.True(await WaitUntilAsync(() => audio3.Played.Count == 1));
        controller3.Stop();
        Assert.Equal(TtsPlaybackState.Idle, controller3.State);
        Assert.False(controller3.IsActive);
        audio3.CompleteCurrent();
        await Task.Delay(120);
        Assert.Single(audio3.Played); // 停止后不会继续下一句
        Assert.True(audio3.StopCount >= 1);
        controller.Dispose();
        controller2.Dispose();
        controller3.Dispose();
    }

    [Fact]
    public async Task Controller_SleepTimer_StopsPlayback()
    {
        var provider = new FakeProvider();
        var audio = new FakeAudio();
        var controller = new TtsPlaybackController(provider, audio, (_, ct) => Task.Delay(130, ct));
        var notices = new List<string>();
        controller.Notice += m => { lock (notices) notices.Add(m); };
        controller.Start(Queue("A。", "B。", "C。"), 0, Src("https://x/tts"), new TtsPlaybackOptions { SleepAfter = TimeSpan.FromMinutes(15), PrefetchCount = 0 });
        Assert.True(await WaitUntilAsync(() => audio.Played.Count == 1));
        Assert.True(await WaitUntilAsync(() => controller.State == TtsPlaybackState.Idle, 3000), "定时到达后应停止朗读");
        Assert.Contains(notices, m => m.Contains("定时朗读结束"));
        Assert.True(audio.StopCount >= 1);

        // 定时被取消（Stop）后不会误触发
        var audio2 = new FakeAudio { AutoEnd = true };
        var controller2 = new TtsPlaybackController(new FakeProvider(), audio2, (_, ct) => Task.Delay(200, ct));
        controller2.Start(Queue("A。"), 0, Src("https://x/tts"), new TtsPlaybackOptions { SleepAfter = TimeSpan.FromMinutes(5) });
        Assert.True(await WaitUntilAsync(() => controller2.State == TtsPlaybackState.Completed));
        await Task.Delay(300);
        Assert.Equal(TtsPlaybackState.Completed, controller2.State);
        controller.Dispose();
        controller2.Dispose();
    }

    [Fact]
    public async Task Controller_PauseWhileBuffering_ThenResume()
    {
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new FakeProvider { Handler = (_, _, _, _) => gate.Task };
        var audio = new FakeAudio();
        var controller = new TtsPlaybackController(provider, audio);
        controller.Start(Queue("延迟句。"), 0, Src("https://x/tts"), new TtsPlaybackOptions { PrefetchCount = 0 });
        Assert.Equal(TtsPlaybackState.Buffering, controller.State);
        controller.Pause();
        Assert.True(controller.IsPaused);
        Assert.Equal(TtsPlaybackState.Paused, controller.State);
        gate.SetResult("延迟句.wav");
        Assert.True(await WaitUntilAsync(() => audio.Played.Count == 1), "音频就绪后应开始播放并立刻暂停");
        Assert.Equal(TtsPlaybackState.Paused, controller.State);
        Assert.True(audio.PauseCount >= 1);
        controller.Resume();
        Assert.Equal(TtsPlaybackState.Playing, controller.State);
        audio.CompleteCurrent();
        Assert.True(await WaitUntilAsync(() => controller.State == TtsPlaybackState.Completed));
        controller.Dispose();
    }
}
