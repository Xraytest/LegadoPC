using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using LegadoPC.App;
using LegadoPC.App.Services;
using LegadoPC.App.Views;
using LegadoPC.Core.Models;
using LegadoPC.Core.Services;
using LegadoPC.Core.Storage;
using Newtonsoft.Json;
using Xunit.Abstractions;

namespace LegadoPC.Core.Tests;

/// <summary>
/// 沙箱内离屏 UI 测试：只使用测试进程内的离屏 WPF 可视化树与 RenderTargetBitmap，
/// 不创建可见窗口、不启动桌面进程、不抢占用户焦点、不向用户桌面发送输入。
/// </summary>
[Collection("UI")]
public class HeadlessUiTests
{
    private readonly ITestOutputHelper _out;
    public HeadlessUiTests(ITestOutputHelper output) { _out = output; }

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

    private static T WaitTask<T>(Task<T> task, int timeoutMs = 15000)
    {
        Assert.True(HeadlessUi.WaitUntil(() => task.IsCompleted, timeoutMs), "异步任务超时未完成");
        HeadlessUi.Pump(60);
        return task.GetAwaiter().GetResult();
    }

    private static void WaitTask(Task task, int timeoutMs = 15000)
    {
        Assert.True(HeadlessUi.WaitUntil(() => task.IsCompleted, timeoutMs), "异步任务超时未完成");
        HeadlessUi.Pump(60);
        if (task.IsFaulted) throw task.Exception!.GetBaseException();
    }

    private static string MakeChapter(string title, int paragraphs)
    {
        var sb = new StringBuilder();
        sb.Append(title).Append('\n');
        for (var i = 0; i < paragraphs; i++)
            sb.Append($"这是{title}的第{i + 1}段正文。夜色像一块浸了墨的绒布，星光落在船舷上，船员们正在整理补给，远处的灯塔忽明忽暗，风从舷窗灌进来，带着海水的咸味与远方的消息。\n");
        return sb.ToString();
    }

    private static string SourceJson(BookSource source) =>
        JsonConvert.SerializeObject(source, Formatting.Indented, LegadoPC.Core.Models.Settings.DefaultSettings);

    /// <summary>在独立测试环境（测试线程）中构造一套完整的演示数据，供离屏 UI 渲染与交互使用。</summary>
    private static (TestServer server, string localTxt, Book webBook, Book localBook) SeedData(string dir)
    {
        Directory.CreateDirectory(dir);
        var server = new TestServer(TestFixtures.Handle);
        var baseUrl = server.BaseUrl;
        var store = new DataStore(dir);
        var http = new LegadoPC.Core.Http.HttpService(Path.Combine(dir, "cookies.json"));
        var runtime = new LegadoPC.Core.Rule.RuleRuntime(http);
        var lib = new LibraryService(store, runtime);

        var css = TestFixtures.CssSource(baseUrl);
        var json = TestFixtures.JsonPostSource(baseUrl);
        json.bookSourceUrl = baseUrl + "/jsonpost";
        var mirror = TestFixtures.CssSource(baseUrl);
        mirror.bookSourceUrl = baseUrl + "?mirror=2";
        mirror.bookSourceName = "测试书源·镜像";
        store.UpsertSource(css);
        store.UpsertSource(json);
        store.UpsertSource(mirror);

        // 本地 TXT
        var localPath = Path.Combine(dir, "星海长卷.txt");
        var text = new StringBuilder();
        text.Append(MakeChapter("第一章 启航", 16));
        text.Append(MakeChapter("第二章 星图", 14));
        text.Append(MakeChapter("第三章 归途", 12));
        File.WriteAllText(localPath, text.ToString(), new UTF8Encoding(false));
        var localBook = lib.Local.ImportFile(localPath);

        // 网络书：搜索 -> 加入书架 -> 详情 -> 目录 -> 缓存若干章节
        var search = lib.Web.SearchBookAsync(css, "星河").GetAwaiter().GetResult();
        var sb = search.books[0];
        var webBook = lib.AddFromSearchBook(sb);
        lib.Web.GetBookInfoAsync(css, webBook, true).GetAwaiter().GetResult();
        var toc = lib.GetTocAsync(webBook).GetAwaiter().GetResult();
        lib.GetRawContentAsync(webBook, toc[0], toc).GetAwaiter().GetResult();
        lib.GetRawContentAsync(webBook, toc[1], toc).GetAwaiter().GetResult();
        webBook.durChapterIndex = 1;
        webBook.durChapterTitle = toc[1].title;
        webBook.durChapterPos = 0;
        webBook.durChapterTime = DateTimeOffset.UtcNow.AddMinutes(-30).ToUnixTimeMilliseconds();
        webBook.pinned = true;
        store.UpsertBook(webBook);

        // 替换规则
        store.UpsertReplaceRule(new ReplaceRule { id = 1, name = "去广告尾巴", group = "通用", pattern = "广告：[^\\n]*", replacement = "", isRegex = true, isEnabled = true, scopeContent = true });
        store.UpsertReplaceRule(new ReplaceRule { id = 2, name = "标题美化", pattern = "第(.)章", replacement = "卷$1", isRegex = true, isEnabled = false, scopeTitle = true, scopeContent = false });
        store.UpsertReplaceRule(new ReplaceRule { id = 3, name = "普通替换", pattern = "船员们", replacement = "众人", isRegex = false, isEnabled = true, scopeContent = true, scope = "星河彼岸" });

        // 书签
        store.AddBookmark(new Bookmark { bookUrl = webBook.bookUrl, chapterIndex = 1, chapterTitle = "第二章 星图", position = 420, excerpt = "夜色像一块浸了墨的绒布…" });

        // RSS
        var rss = new RssService(store, runtime);
        var s1 = new RssSource { rssSourceUrl = baseUrl + "/rss.xml", rssSourceName = "示例 RSS 订阅" };
        var s2 = new RssSource { rssSourceUrl = baseUrl + "/atom.xml", rssSourceName = "示例 Atom 订阅" };
        store.RssSources.Add(s1);
        store.RssSources.Add(s2);
        rss.FetchAsync(s1).GetAwaiter().GetResult();
        rss.FetchAsync(s2).GetAwaiter().GetResult();
        store.RssArticles[1].read = true;
        store.SaveRss();

        // 阅读会话
        store.AddReadingSession(new ReadingSession { startAt = DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeMilliseconds(), endAt = DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeMilliseconds(), seconds = 3725, bookUrl = webBook.bookUrl, bookName = webBook.name });
        store.Settings.theme = "light";
        store.Settings.readerTheme = "paper";
        store.Settings.readerBgColor = "#F6F1E4";
        store.Settings.readerTextColor = "#2B2620";
        store.SaveSettings();
        store.SaveVariables();

        http.Dispose();
        return (server, localPath, webBook, localBook);
    }

    [Fact]
    public void EmptyStates_RenderHeadless()
    {
        var dir = NewDir("empty");
        try
        {
            HeadlessUi.StartEnv(dir, "light");
            HeadlessUi.Invoke(() =>
            {
                var mw = new MainWindow();
                mw.NavigateTo("bookshelf");
                HeadlessUi.Pump(400);
                HeadlessUi.Render(mw.RootForTest, ShotPath("e01_bookshelf_empty_light.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));
                mw.NavigateTo("sources");
                HeadlessUi.Pump(300);
                HeadlessUi.Render(mw.RootForTest, ShotPath("e02_sources_empty_light.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));
                mw.NavigateTo("explore");
                HeadlessUi.Pump(400);
                var explore = Assert.IsType<ExploreView>(mw.CurrentViewForTest);
                Assert.Contains("没有可用于发现的书源", explore.ExploreStatusForTest);
                HeadlessUi.Render(mw.RootForTest, ShotPath("e03_explore_empty_light.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));
                mw.NavigateTo("search");
                HeadlessUi.Pump(300);
                HeadlessUi.Render(mw.RootForTest, ShotPath("e04_search_empty_light.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));
                mw.NavigateTo("rss");
                HeadlessUi.Pump(300);
                HeadlessUi.Render(mw.RootForTest, ShotPath("e05_rss_empty_light.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));
                mw.NavigateTo("replace");
                HeadlessUi.Pump(300);
                HeadlessUi.Render(mw.RootForTest, ShotPath("e06_replace_empty_light.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));
                ThemeManager.Apply("dark");
                mw.NavigateTo("bookshelf");
                HeadlessUi.Pump(400);
                HeadlessUi.Render(mw.RootForTest, ShotPath("e07_bookshelf_empty_dark.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));
            });
        }
        finally
        {
            HeadlessUi.StopEnv();
        }
    }

    private static void InvokeMenuHandler(object target, string method)
    {
        var mi = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)
                 ?? throw new Exception("找不到菜单处理方法：" + method);
        mi.Invoke(target, new object?[] { target, new RoutedEventArgs() });
    }

    [Fact]
    public void Reader_ClickZones_AndMenu_Headless()
    {
        var dir = NewDir("reader-menu");
        Directory.CreateDirectory(dir);
        var txt = Path.Combine(dir, "交互测试书.txt");
        File.WriteAllText(txt, MakeChapter("第一章 启程", 16) + MakeChapter("第二章 续篇", 12), new UTF8Encoding(false));
        try
        {
            HeadlessUi.StartEnv(dir, "light");
            HeadlessUi.Invoke(() =>
            {
                var book = AppServices.Library.Local.ImportFile(txt);
                var win = new ReaderWindow(book, -1);
                WaitTask(win.LoadInitialAsync(), 15000);
                HeadlessUi.Layout(win.RootForTest, 1180, 780);
                HeadlessUi.Pump(900);
                HeadlessUi.Layout(win.RootForTest, 1180, 780);
                HeadlessUi.Pump(300);
                Assert.Equal("第一章 启程", win.ChapterTitleForTest);
                Assert.True(win.PageCountForTest > 1, "应分为多页以便测试点击切页");
                Assert.Contains("第 1/", win.ProgressTextForTest);

                // 右侧点击 → 下一页
                win.TestTapRatio(0.9);
                HeadlessUi.Pump(400);
                Assert.Equal(2, win.MasterPageForTest);
                Assert.Contains("第 2/" + win.PageCountForTest, win.ProgressTextForTest);
                // 左侧点击 → 上一页
                win.TestTapRatio(0.1);
                HeadlessUi.Pump(400);
                Assert.Equal(1, win.MasterPageForTest);
                Assert.Contains("第 1/" + win.PageCountForTest, win.ProgressTextForTest);

                // 中部点击 → 阅读菜单
                win.TestTapRatio(0.5);
                HeadlessUi.Pump(200);
                Assert.True(win.MenuOpenForTest, "单击页面中部应打开阅读菜单");
                Assert.Contains("交互测试书", win.MenuSubTextForTest);
                Assert.Contains("第一章 启程", win.MenuSubTextForTest);
                Assert.Contains("第 1/2 章", win.MenuSubTextForTest);
                Assert.Equal("开始朗读", win.MenuTtsTextForTest);
                Assert.Equal("未在朗读", win.MenuTtsStatusForTest);
                Assert.Equal("定时：关", win.MenuTtsSleepTextForTest);
                Assert.Equal("语速 0（5）", win.MenuTtsRateTextForTest);
                Assert.True(win.MenuTtsSourceCountForTest >= 1);
                Assert.False(win.MenuTtsPrevEnabledForTest);
                Assert.False(win.MenuTtsNextEnabledForTest);
                Assert.False(win.MenuTtsStopEnabledForTest);
                Assert.Equal("添加书签", win.MenuBookmarkTextForTest);
                HeadlessUi.Layout(win.RootForTest, 1180, 780);
                HeadlessUi.Pump(250);
                HeadlessUi.Render(win.RootForTest, ShotPath("m01_reader_menu.png"), 1180, 780, 1.0, null);

                // 菜单：切换主题（纸墨 → 素白），菜单关闭并提示
                InvokeMenuHandler(win, "MenuTheme_Click");
                HeadlessUi.Pump(700);
                HeadlessUi.Layout(win.RootForTest, 1180, 780);
                HeadlessUi.Pump(300);
                Assert.False(win.MenuOpenForTest);
                Assert.Equal("white", AppServices.Store.Settings.readerTheme);
                Assert.Contains("已切换主题：素白", win.ToastTextForTest);
                HeadlessUi.Render(win.RootForTest, ShotPath("m02_reader_theme_white_after_menu.png"), 1180, 780, 1.0, null);

                // 菜单：目录
                win.TestTapRatio(0.5);
                HeadlessUi.Pump(150);
                Assert.True(win.MenuOpenForTest);
                InvokeMenuHandler(win, "MenuToc_Click");
                HeadlessUi.Pump(250);
                Assert.False(win.MenuOpenForTest);
                Assert.True(win.TocDrawerOpenForTest);
                // 抽屉打开时点击正文 → 收起抽屉，不打开菜单
                win.TestTapRatio(0.5);
                HeadlessUi.Pump(150);
                Assert.False(win.TocDrawerOpenForTest);
                Assert.False(win.MenuOpenForTest);

                // 菜单：添加 / 移除书签（动态文案）
                win.TestTapRatio(0.5);
                HeadlessUi.Pump(120);
                Assert.Equal("添加书签", win.MenuBookmarkTextForTest);
                InvokeMenuHandler(win, "MenuBookmarkToggle_Click");
                HeadlessUi.Pump(200);
                Assert.False(win.MenuOpenForTest);
                Assert.Single(AppServices.Store.GetBookmarks(book.bookUrl));
                win.TestTapRatio(0.5);
                HeadlessUi.Pump(150);
                Assert.Equal("移除书签", win.MenuBookmarkTextForTest);
                InvokeMenuHandler(win, "MenuBookmarkToggle_Click");
                HeadlessUi.Pump(200);
                Assert.Empty(AppServices.Store.GetBookmarks(book.bookUrl));

                // 菜单：阅读设置
                win.TestTapRatio(0.5);
                HeadlessUi.Pump(120);
                InvokeMenuHandler(win, "MenuSettings_Click");
                HeadlessUi.Pump(250);
                Assert.False(win.MenuOpenForTest);
                Assert.True(win.SettingsDrawerOpenForTest);
                win.TestTapRatio(0.9); // 抽屉打开时点击正文仅关闭抽屉，不翻页
                HeadlessUi.Pump(150);
                Assert.False(win.SettingsDrawerOpenForTest);
                Assert.Equal(1, win.MasterPageForTest);

                // 菜单：开始朗读（未配置服务提示；菜单保持打开以便继续操作）
                win.TestTapRatio(0.5);
                HeadlessUi.Pump(120);
                InvokeMenuHandler(win, "MenuTtsPlay_Click");
                HeadlessUi.Pump(250);
                Assert.True(win.MenuOpenForTest);
                Assert.Contains("尚未配置 HTTP TTS 服务", win.ToastTextForTest);
                Assert.Equal("未在朗读", win.MenuTtsStatusForTest);
                InvokeMenuHandler(win, "CloseMenu_Click");
                HeadlessUi.Pump(150);
                Assert.False(win.MenuOpenForTest);

                // 右键打开 / 右键关闭；顶栏菜单按钮切换；中部再次点击关闭
                win.TestRightClick();
                HeadlessUi.Pump(120);
                Assert.True(win.MenuOpenForTest);
                win.TestRightClick();
                HeadlessUi.Pump(120);
                Assert.False(win.MenuOpenForTest);
                InvokeMenuHandler(win, "ToggleMenu_Click");
                HeadlessUi.Pump(120);
                Assert.True(win.MenuOpenForTest);
                InvokeMenuHandler(win, "CloseMenu_Click");
                HeadlessUi.Pump(120);
                Assert.False(win.MenuOpenForTest);

                // 菜单：下一章
                win.TestTapRatio(0.5);
                HeadlessUi.Pump(120);
                InvokeMenuHandler(win, "MenuNextChapter_Click");
                Assert.True(HeadlessUi.WaitUntil(() => win.ChapterTitleForTest == "第二章 续篇", 12000), "菜单下一章应加载第二章：" + win.ChapterTitleForTest);
                HeadlessUi.Pump(600);
                HeadlessUi.Layout(win.RootForTest, 1180, 780);
                HeadlessUi.Pump(300);
                Assert.False(win.MenuOpenForTest);
                HeadlessUi.Render(win.RootForTest, ShotPath("m03_reader_chapter2_after_menu.png"), 1180, 780, 1.0, null);

                // 滚动模式：左/右侧点击翻一屏、中部打开菜单
                win.TestSetScrollMode(true);
                HeadlessUi.Layout(win.RootForTest, 1180, 780);
                HeadlessUi.Pump(700);
                HeadlessUi.Layout(win.RootForTest, 1180, 780);
                HeadlessUi.Pump(300);
                Assert.Contains("本章", win.ProgressTextForTest);
                Assert.True(win.ScrollableHeightForTest > 20, "第二章应可滚动，实际可滚动高度 " + win.ScrollableHeightForTest);
                var off0 = win.ScrollOffsetForTest;
                win.TestTapRatio(0.9);
                HeadlessUi.Pump(450);
                var off1 = win.ScrollOffsetForTest;
                Assert.True(off1 > off0, $"滚动模式右侧点击应向下翻一屏（{off0} → {off1}）");
                win.TestTapRatio(0.1);
                HeadlessUi.Pump(450);
                var off2 = win.ScrollOffsetForTest;
                Assert.True(off2 < off1, $"滚动模式左侧点击应向上翻一屏（{off1} → {off2}）");
                win.TestTapRatio(0.5);
                HeadlessUi.Pump(200);
                Assert.True(win.MenuOpenForTest);
                HeadlessUi.Layout(win.RootForTest, 1180, 780);
                HeadlessUi.Pump(250);
                HeadlessUi.Render(win.RootForTest, ShotPath("m04_reader_menu_scroll_mode.png"), 1180, 780, 1.0, null);
                InvokeMenuHandler(win, "CloseMenu_Click");
                HeadlessUi.Pump(150);
                win.TestSetScrollMode(false);
                HeadlessUi.Pump(600);
                win.TestCloseSimulate();
            });
        }
        finally
        {
            HeadlessUi.StopEnv();
        }
    }

    // ------------------------------------------------------------------ 主界面各视图离屏渲染

    [Fact]
    public void MainViews_RenderHeadless_LightAndDark()
    {
        var dir = NewDir("views");
        var seed = SeedData(dir);
        try
        {
            HeadlessUi.StartEnv(dir, "light");
            HeadlessUi.Invoke(() =>
            {
                var mw = new MainWindow();
                Assert.NotNull(mw.RootForTest);

                // 书架（浅色）
                mw.NavigateTo("bookshelf");
                HeadlessUi.Pump(1500);
                Assert.IsType<BookshelfView>(mw.CurrentViewForTest);
                HeadlessUi.Render(mw.RootForTest, ShotPath("v01_bookshelf_light.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));

                // 发现
                mw.NavigateTo("explore");
                var explore = Assert.IsType<ExploreView>(mw.CurrentViewForTest);
                Assert.True(HeadlessUi.WaitUntil(() => explore.KindCountForTest > 0 && explore.ResultCountForTest > 0, 12000),
                    "发现页未加载结果：" + explore.ExploreStatusForTest);
                Assert.True(explore.KindCountForTest >= 2);
                HeadlessUi.Pump(900);
                HeadlessUi.Render(mw.RootForTest, ShotPath("v02_explore_light.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));

                // 搜索
                mw.NavigateTo("search");
                var search = Assert.IsType<SearchView>(mw.CurrentViewForTest);
                WaitTask(search.SearchForTestAsync("星河"), 20000);
                HeadlessUi.Pump(900);
                Assert.True(search.ResultCountForTest >= 2, "搜索结果应至少 2 条，实际 " + search.ResultCountForTest);
                var firstResult = search.ResultsForTest[0];
                _out.WriteLine("搜索源：" + string.Join(" | ", AppServices.Store.Sources.Select(x => $"{x.bookSourceName}=>{x.bookSourceUrl}")));
                _out.WriteLine("搜索结果：" + string.Join(" | ", search.ResultsForTest.Select(r => $"{r.Title}[" + string.Join(",", r.Candidates.Select(c => $"{c.SourceName}#{c.Book.origin}={c.Book.originName}")) + "]")));
                Assert.Equal("星河彼岸", firstResult.Title);
                Assert.True(firstResult.Candidates.Count >= 2, "同名结果应合并多个来源，实际 " + firstResult.Candidates.Count);
                HeadlessUi.Render(mw.RootForTest, ShotPath("v03_search_light.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));

                // 书源
                mw.NavigateTo("sources");
                var sources = Assert.IsType<SourcesView>(mw.CurrentViewForTest);
                HeadlessUi.Pump(400);
                HeadlessUi.Render(mw.RootForTest, ShotPath("v04_sources_light.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));
                // 再导入一个书源（测试 UI 导入逻辑）
                var before = AppServices.Store.Sources.Count;
                var extra = TestFixtures.CssSource(seed.server.BaseUrl);
                extra.bookSourceUrl = seed.server.BaseUrl + "/extra";
                extra.bookSourceName = "导入的新书源";
                sources.ImportTextForTest(SourceJson(extra), "测试");
                HeadlessUi.Pump(300);
                Assert.Equal(before + 1, AppServices.Store.Sources.Count);

                // 替换净化
                mw.NavigateTo("replace");
                Assert.IsType<ReplaceRulesView>(mw.CurrentViewForTest);
                HeadlessUi.Pump(350);
                HeadlessUi.Render(mw.RootForTest, ShotPath("v05_replace_light.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));

                // 订阅
                mw.NavigateTo("rss");
                var rss = Assert.IsType<RssView>(mw.CurrentViewForTest);
                HeadlessUi.Pump(400);
                rss.SelectFirstArticleForTest();
                HeadlessUi.Pump(500);
                Assert.True(rss.ArticleTextForTest.Contains("正文"), "文章正文应显示，实际：" + rss.ArticleTextForTest);
                Assert.True(rss.ArticleCountForTest >= 3, "订阅文章数不足：" + rss.ArticleCountForTest);
                HeadlessUi.Render(mw.RootForTest, ShotPath("v06_rss_light.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));

                // 设置
                mw.NavigateTo("settings");
                var settings = Assert.IsType<SettingsView>(mw.CurrentViewForTest);
                HeadlessUi.Pump(500);
                HeadlessUi.Render(mw.RootForTest, ShotPath("v07_settings_light.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));
                // 通过设置页切换为深色主题
                settings.ThemeCombo.SelectedIndex = 2;
                HeadlessUi.Pump(500);
                Assert.True(ThemeManager.IsDark);
                Assert.Equal("dark", AppServices.Store.Settings.theme);

                // 深色主题下的主要界面
                mw.NavigateTo("bookshelf");
                HeadlessUi.Pump(1200);
                HeadlessUi.Render(mw.RootForTest, ShotPath("v08_bookshelf_dark.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));
                mw.NavigateTo("search");
                HeadlessUi.Pump(700);
                HeadlessUi.Render(mw.RootForTest, ShotPath("v09_search_dark.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));
                mw.NavigateTo("settings");
                HeadlessUi.Pump(500);
                HeadlessUi.Render(mw.RootForTest, ShotPath("v10_settings_dark.png"), 1180, 780, 1.0, ThemeManager.Brush("BgWindow"));
            });
        }
        finally
        {
            HeadlessUi.StopEnv();
            seed.server.Dispose();
        }
    }

    // ------------------------------------------------------------------ 阅读器离屏交互与渲染

    [Fact]
    public void Reader_Headless_Pagination_Drawers_Themes_Scroll_Bookmark_Resume()
    {
        var dir = NewDir("reader");
        Directory.CreateDirectory(dir);
        var txt = Path.Combine(dir, "星海长卷.txt");
        var text = new StringBuilder();
        text.Append(MakeChapter("第一章 启航", 16));
        text.Append(MakeChapter("第二章 星图", 14));
        text.Append(MakeChapter("第三章 归途", 12));
        File.WriteAllText(txt, text.ToString(), new UTF8Encoding(false));
        try
        {
            HeadlessUi.StartEnv(dir, "light");
            HeadlessUi.Invoke(() =>
            {
                var book = AppServices.Library.Local.ImportFile(txt);
                var win = new ReaderWindow(book, -1);
                WaitTask(win.LoadInitialAsync(), 15000);
                HeadlessUi.Layout(win.RootForTest, 1180, 780);
                HeadlessUi.Pump(900);
                HeadlessUi.Layout(win.RootForTest, 1180, 780);
                HeadlessUi.Pump(300);
                Assert.Equal("第一章 启航", win.ChapterTitleForTest);
                Assert.True(win.PageCountForTest > 1, "第一章应分为多页，实际页数 " + win.PageCountForTest);
                Assert.Contains("第 1/" + win.PageCountForTest, win.ProgressTextForTest);
                Assert.Contains("第 1/3 章", win.ProgressTextForTest);
                HeadlessUi.Render(win.RootForTest, ShotPath("r01_reader_paper.png"), 1180, 780, 1.0, null);
                var p0 = win.CurrentPercentForTest;

                // 翻页
                win.TestNextPage();
                HeadlessUi.Pump(500);
                Assert.Equal(2, win.MasterPageForTest);
                Assert.True(win.CurrentPercentForTest > p0, "翻页后进度应前进");
                Assert.Contains("第 2/" + win.PageCountForTest, win.ProgressTextForTest);
                HeadlessUi.Render(win.RootForTest, ShotPath("r02_reader_page2.png"), 1180, 780, 1.0, null);

                // 下一章
                var tNext = win.TestNextChapterAsync();
                WaitTask(tNext, 12000);
                HeadlessUi.Layout(win.RootForTest, 1180, 780);
                HeadlessUi.Pump(700);
                HeadlessUi.Layout(win.RootForTest, 1180, 780);
                HeadlessUi.Pump(300);
                Assert.Equal("第二章 星图", win.ChapterTitleForTest);
                Assert.Equal(1, win.CurrentChapterIndexForTest);
                Assert.Contains("第 2/3 章", win.ProgressTextForTest);
                HeadlessUi.Render(win.RootForTest, ShotPath("r03_reader_chapter2.png"), 1180, 780, 1.0, null);

                // 目录抽屉
                win.TestToggleToc();
                HeadlessUi.Pump(350);
                HeadlessUi.Render(win.RootForTest, ShotPath("r04_reader_toc_drawer.png"), 1180, 780, 1.0, null);
                win.TestCloseDrawers();
                HeadlessUi.Pump(150);

                // 设置抽屉与主题
                win.TestToggleSettings();
                HeadlessUi.Pump(400);
                HeadlessUi.Render(win.RootForTest, ShotPath("r05_reader_settings.png"), 1180, 780, 1.0, null);
                win.TestApplyThemePreset("green");
                HeadlessUi.Pump(650);
                HeadlessUi.Render(win.RootForTest, ShotPath("r06_reader_green.png"), 1180, 780, 1.0, null);
                win.TestApplyThemePreset("night");
                HeadlessUi.Pump(650);
                HeadlessUi.Render(win.RootForTest, ShotPath("r07_reader_night.png"), 1180, 780, 1.0, null);

                // 滚动模式
                win.TestSetScrollMode(true);
                HeadlessUi.Pump(800);
                Assert.Contains("本章", win.ProgressTextForTest);
                HeadlessUi.Render(win.RootForTest, ShotPath("r08_reader_scroll_night.png"), 1180, 780, 1.0, null);
                win.TestSetScrollMode(false);
                HeadlessUi.Pump(700);
                Assert.Contains("页", win.ProgressTextForTest);

                // 字号变化导致重新分页
                var pagesBefore = win.PageCountForTest;
                win.TestSetFontSize(26);
                HeadlessUi.Pump(800);
                var pagesAfter = win.PageCountForTest;
                Assert.True(pagesAfter >= pagesBefore, $"字号增大后页数不应减少（{pagesBefore} → {pagesAfter}）");
                HeadlessUi.Render(win.RootForTest, ShotPath("r09_reader_font26_night.png"), 1180, 780, 1.0, null);
                win.TestSetFontSize(20);
                HeadlessUi.Pump(700);
                win.TestApplyThemePreset("paper");
                HeadlessUi.Pump(600);
                win.TestCloseDrawers();

                // 书签
                win.TestToggleBookmark();
                Assert.Single(AppServices.Store.GetBookmarks(book.bookUrl));
                win.TestToggleBookmark();
                Assert.Empty(AppServices.Store.GetBookmarks(book.bookUrl));
                win.TestToggleBookmark();
                Assert.Single(AppServices.Store.GetBookmarks(book.bookUrl));

                // 翻页后关闭，保存进度与会话
                win.TestNextPage();
                HeadlessUi.Pump(450);
                var savedPercent = win.CurrentPercentForTest;
                win.TestCloseSimulate();
                var stored = AppServices.Store.GetBook(book.bookUrl)!;
                Assert.Equal(1, stored.durChapterIndex);
                Assert.Equal("第二章 星图", stored.durChapterTitle);
                Assert.Equal(savedPercent, stored.durChapterPos);

                // 重新打开恢复进度
                var win2 = new ReaderWindow(stored, -1);
                WaitTask(win2.LoadInitialAsync(), 15000);
                HeadlessUi.Layout(win2.RootForTest, 1180, 780);
                HeadlessUi.Pump(900);
                HeadlessUi.Layout(win2.RootForTest, 1180, 780);
                HeadlessUi.Pump(400);
                Assert.Equal(1, win2.CurrentChapterIndexForTest);
                Assert.Equal("第二章 星图", win2.ChapterTitleForTest);
                _out.WriteLine($"resume diag: savedPercent={savedPercent} storedPos={stored.durChapterPos} win2Percent={win2.CurrentPercentForTest} pages={win2.PageCountForTest} master={win2.MasterPageForTest} progress='{win2.ProgressTextForTest}'");
                Assert.InRange(Math.Abs(win2.CurrentPercentForTest - savedPercent), 0, 80);
                HeadlessUi.Render(win2.RootForTest, ShotPath("r10_reader_resumed.png"), 1180, 780, 1.0, null);
                win2.TestCloseSimulate();
            });
        }
        finally
        {
            HeadlessUi.StopEnv();
        }
    }

    // ------------------------------------------------------------------ 对话框离屏渲染与业务逻辑

    [Fact]
    public void Dialogs_Headless_RenderAndLogic()
    {
        var dir = NewDir("dialogs");
        var seed = SeedData(dir);
        try
        {
            HeadlessUi.StartEnv(dir, "light");
            HeadlessUi.Invoke(() =>
            {
                // 1) 新建书源编辑窗口：解析 + 测试 + 保存
                var editor = new SourceEditWindow(null, false);
                var newSource = TestFixtures.CssSource(seed.server.BaseUrl);
                newSource.bookSourceUrl = seed.server.BaseUrl + "/dialog";
                newSource.bookSourceName = "对话框测试书源";
                editor.JsonEditor.Text = SourceJson(newSource);
                WaitTask(editor.RunTestAsync(), 25000);
                HeadlessUi.Pump(300);
                Assert.Contains("全部通过", editor.TestStatus.Text);
                Assert.Contains("5/5", editor.TestStatus.Text);
                HeadlessUi.Render((FrameworkElement)editor.Content, ShotPath("d01_source_editor.png"), 1000, 740, 1.0, ThemeManager.Brush("BgWindow"));
                Assert.True(editor.SaveSourceInternal());
                Assert.NotNull(AppServices.Store.Sources.FirstOrDefault(s => s.bookSourceName == "对话框测试书源"));

                // 2) 替换规则编辑窗口：测试替换 + 保存
                var ruleDlg = new ReplaceRuleEditWindow(null);
                ruleDlg.NameBox.Text = "测试去广告";
                ruleDlg.GroupBox.Text = "测试";
                ruleDlg.PatternBox.Text = "广告：[^\\n]*";
                ruleDlg.TestInputBox.Text = "第一行正文\n广告：请支持正版阅读\n第二行正文";
                ruleDlg.TestForTest();
                Assert.DoesNotContain("广告", ruleDlg.TestOutputForTest);
                Assert.Contains("第一行正文", ruleDlg.TestOutputForTest);
                Assert.Contains("已替换", ruleDlg.TestInfo.Text);
                HeadlessUi.Render((FrameworkElement)ruleDlg.Content, ShotPath("d02_replace_rule_editor.png"), 620, 720, 1.0, ThemeManager.Brush("BgWindow"));
                Assert.True(ruleDlg.SaveForTest());
                Assert.Contains(AppServices.Store.ReplaceRules, r => r.name == "测试去广告");

                // 3) 书籍详情窗口（本地/已缓存网络）与缓存全部章节
                var localBook = AppServices.Store.Books.First(b => b.isLocal);
                var localDetail = new BookDetailWindow(localBook);
                WaitTask(localDetail.LoadOnOpenAsync(), 12000);
                HeadlessUi.Pump(400);
                Assert.Equal(3, localDetail.FilteredChaptersForTest.Count);
                HeadlessUi.Render((FrameworkElement)localDetail.Content, ShotPath("d03_book_detail_local.png"), 960, 700, 1.0, ThemeManager.Brush("BgWindow"));

                var webBook = AppServices.Store.Books.First(b => !b.isLocal);
                AppServices.Store.DeleteBookCache(webBook.bookUrl);
                var webDetail = new BookDetailWindow(webBook);
                WaitTask(webDetail.LoadOnOpenAsync(), 12000);
                HeadlessUi.Pump(400);
                Assert.Equal(5, webDetail.FilteredChaptersForTest.Count);
                WaitTask(webDetail.RunCacheAllAsync(), 30000);
                HeadlessUi.Pump(400);
                Assert.Contains("缓存完成", webDetail.StatusForTest);
                Assert.True(AppServices.Store.HasCachedChapter(webBook.bookUrl, 4));
                HeadlessUi.Render((FrameworkElement)webDetail.Content, ShotPath("d04_book_detail_cached.png"), 960, 700, 1.0, ThemeManager.Brush("BgWindow"));

                // 4) 书签窗口
                var marks = new BookmarksWindow(webBook);
                Assert.Single(AppServices.Store.GetBookmarks(webBook.bookUrl));
                HeadlessUi.Render((FrameworkElement)marks.Content, ShotPath("d05_bookmarks.png"), 520, 560, 1.0, ThemeManager.Brush("BgWindow"));

                // 5) 规则说明窗口
                var help = new RuleHelpWindow();
                HeadlessUi.Render((FrameworkElement)help.Content, ShotPath("d06_rule_help.png"), 760, 680, 1.0, ThemeManager.Brush("BgWindow"));

                // 6) 文本输入对话框
                var input = new TextInputDialog("添加订阅", "输入 RSS / Atom 订阅地址（http/https）：", "", "https://example.com/feed.xml");
                HeadlessUi.Render((FrameworkElement)input.Content, ShotPath("d07_text_input.png"), 480, 250, 1.0, ThemeManager.Brush("BgWindow"));

                // 7) 换源窗口：搜索候选并切换书源
                var switchBook = AppServices.Store.GetBook(webBook.bookUrl)!;
                var originBefore = switchBook.origin;
                var sw = new SourceSwitchWindow(switchBook);
                WaitTask(sw.StartSearchAsync(), 25000);
                HeadlessUi.Pump(400);
                Assert.True(sw.ResultCountForTest >= 1, "换源搜索应找到候选来源，状态：" + sw.StatusForTest);
                HeadlessUi.Render((FrameworkElement)sw.Content, ShotPath("d08_source_switch.png"), 780, 620, 1.0, ThemeManager.Brush("BgWindow"));
                var candidate = sw.ResultsForTest.First(c => c.CanSwitch);
                WaitTask(sw.SwitchToAsync(candidate, needConfirm: false), 25000);
                Assert.True(sw.Switched);
                var afterSwitch = AppServices.Store.GetBook(webBook.bookUrl)!;
                Assert.NotEqual(originBefore, afterSwitch.origin);
                Assert.Equal(candidate.Candidate.origin, afterSwitch.origin);
            });
        }
        finally
        {
            HeadlessUi.StopEnv();
            seed.server.Dispose();
        }
    }
}

[CollectionDefinition("UI", DisableParallelization = true)]
public class UiCollectionDefinition { }
