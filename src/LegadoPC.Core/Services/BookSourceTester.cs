using System.Diagnostics;
using LegadoPC.Core.Models;
using LegadoPC.Core.Rule;

namespace LegadoPC.Core.Services;

public sealed class SourceTestStep
{
    public string name { get; set; } = "";
    public bool success { get; set; }
    public long elapsedMs { get; set; }
    public string message { get; set; } = "";
}

public sealed class SourceTestResult
{
    public List<SourceTestStep> steps { get; set; } = new();
    public bool success => steps.Count > 0 && steps.All(s => s.success);
}

/// <summary>书源测试：依次验证搜索、发现、详情、目录、正文，并记录每步耗时与结果。</summary>
public sealed class BookSourceTester
{
    private readonly WebBookService _web;

    public BookSourceTester(WebBookService web) { _web = web; }

    public async Task<SourceTestResult> TestAsync(BookSource source, string keyword, CancellationToken ct = default)
    {
        var result = new SourceTestResult();
        var sw = Stopwatch.StartNew();

        // 1. 搜索
        SearchBook? candidate = null;
        {
            var step = new SourceTestStep { name = "搜索" };
            sw.Restart();
            try
            {
                var r = await _web.SearchBookAsync(source, keyword, 1, ct).ConfigureAwait(false);
                step.elapsedMs = sw.ElapsedMilliseconds;
                if (r.error != null) { step.message = r.error; }
                else if (r.books.Count == 0) { step.message = "未搜索到结果"; }
                else
                {
                    step.success = true;
                    candidate = r.books[0];
                    step.message = $"找到 {r.books.Count} 条，首条：{candidate.name} / {candidate.author}";
                }
            }
            catch (Exception ex) { step.message = ex.Message; step.elapsedMs = sw.ElapsedMilliseconds; }
            result.steps.Add(step);
        }

        // 2. 发现
        {
            var step = new SourceTestStep { name = "发现" };
            sw.Restart();
            try
            {
                if (string.IsNullOrWhiteSpace(source.exploreUrl))
                {
                    step.success = true;
                    step.message = "未配置发现地址，已跳过";
                }
                else
                {
                    var kinds = _web.GetExploreKinds(source);
                    var first = kinds.FirstOrDefault(k => !string.IsNullOrWhiteSpace(k.url));
                    if (first == null || first.title.StartsWith("ERROR"))
                    {
                        step.message = kinds.Count == 0 ? "未配置有效的发现地址" : first?.title;
                    }
                    else
                    {
                        var r = await _web.ExploreBookAsync(source, first.url!, 1, ct).ConfigureAwait(false);
                        step.elapsedMs = sw.ElapsedMilliseconds;
                        if (r.error != null) { step.message = r.error; }
                        else
                        {
                            step.success = true;
                            step.message = $"分类 {kinds.Count} 个；「{first.title}」返回 {r.books.Count} 条";
                        }
                    }
                }
            }
            catch (Exception ex) { step.message = ex.Message; step.elapsedMs = sw.ElapsedMilliseconds; }
            result.steps.Add(step);
        }

        if (candidate == null)
        {
            result.steps.Add(new SourceTestStep { name = "详情/目录/正文", success = false, message = "搜索无结果，跳过后续测试" });
            return result;
        }

        var book = new Book
        {
            bookUrl = candidate.bookUrl,
            name = candidate.name,
            author = candidate.author,
            origin = source.bookSourceUrl,
            originName = source.bookSourceName,
            originOrder = source.customOrder,
            coverUrl = candidate.coverUrl,
            intro = candidate.intro,
            kind = candidate.kind,
            infoHtml = candidate.infoHtml,
        };

        // 3. 详情
        {
            var step = new SourceTestStep { name = "详情" };
            sw.Restart();
            try
            {
                await _web.GetBookInfoAsync(source, book, false, ct).ConfigureAwait(false);
                step.elapsedMs = sw.ElapsedMilliseconds;
                step.success = !string.IsNullOrWhiteSpace(book.name);
                step.message = $"书名：{book.name}；作者：{book.author}；简介 {(book.intro ?? "").Length} 字；目录地址：{book.tocUrl}";
            }
            catch (Exception ex) { step.message = ex.Message; step.elapsedMs = sw.ElapsedMilliseconds; }
            result.steps.Add(step);
        }

        if (!result.steps[^1].success) return result;

        // 4. 目录
        List<BookChapter> toc = new();
        {
            var step = new SourceTestStep { name = "目录" };
            sw.Restart();
            try
            {
                toc = await _web.GetChapterListAsync(source, book, ct).ConfigureAwait(false);
                step.elapsedMs = sw.ElapsedMilliseconds;
                step.success = toc.Count > 0;
                step.message = toc.Count > 0 ? $"共 {toc.Count} 章；首章：{toc[0].title}；末章：{toc[^1].title}" : "目录为空";
            }
            catch (Exception ex) { step.message = ex.Message; step.elapsedMs = sw.ElapsedMilliseconds; }
            result.steps.Add(step);
        }

        if (toc.Count == 0) return result;

        // 5. 正文
        {
            var step = new SourceTestStep { name = "正文" };
            sw.Restart();
            try
            {
                var chapter = toc[0];
                var next = toc.Count > 1 ? toc[1].getAbsoluteURL() : null;
                var content = await _web.GetContentAsync(source, book, chapter, next, ct).ConfigureAwait(false);
                step.elapsedMs = sw.ElapsedMilliseconds;
                step.success = !string.IsNullOrWhiteSpace(content);
                var preview = content.Length > 120 ? content[..120].Replace("\n", " ") : content.Replace("\n", " ");
                step.message = step.success ? $"共 {content.Length} 字；预览：{preview}" : "正文为空";
            }
            catch (Exception ex) { step.message = ex.Message; step.elapsedMs = sw.ElapsedMilliseconds; }
            result.steps.Add(step);
        }

        return result;
    }
}
