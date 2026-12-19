using LegadoPC.Core.Models;
using LegadoPC.Core.Storage;

namespace LegadoPC.Core.Services;

/// <summary>
/// 多书源并发搜索与结果聚合（对齐 Legado SearchModel.mergeItems 的分级排序）：
/// 精确匹配书名/作者 > 包含匹配 > 其他，同级按命中来源数排序；同名同作者合并来源。
/// </summary>
public sealed class SearchService
{
    private readonly WebBookService _web;
    private readonly DataStore _store;

    public SearchService(WebBookService web, DataStore store)
    {
        _web = web;
        _store = store;
    }

    public sealed class SearchOptions
    {
        public int maxThreads { get; set; } = 8;
    }

    /// <summary>搜索单个书源并返回结果。</summary>
    public Task<SearchSourceResult> SearchSourceAsync(BookSource source, string key, int page = 1, CancellationToken ct = default)
        => _web.SearchBookAsync(source, key, page, ct);

    /// <summary>
    /// 并发搜索多个书源。每完成一个书源即回调 onSourceCompleted（可能在任何线程调用），
    /// 返回聚合后的最终列表。
    /// </summary>
    public async Task<List<SearchBook>> SearchAllAsync(
        IEnumerable<BookSource> sources,
        string key,
        IProgress<(BookSource source, SearchSourceResult result)>? progress = null,
        CancellationToken ct = default)
    {
        var sourceList = sources.ToList();
        var threads = Math.Clamp(_store.Settings.searchThreads, 1, 32);
        using var semaphore = new SemaphoreSlim(threads, threads);
        var gate = new object();
        var merged = new List<SearchBook>();

        void Merge(List<SearchBook> incoming)
        {
            lock (gate)
            {
                foreach (var nBook in incoming)
                {
                    if (string.IsNullOrEmpty(nBook.originName)) nBook.originName = sourceList.FirstOrDefault(s => s.bookSourceUrl == nBook.origin)?.bookSourceName ?? "";
                    if (!nBook.origins.Contains(nBook.origin)) nBook.origins.Add(nBook.origin);
                    if (nBook.candidates.Count == 0) nBook.candidates.Add(nBook);
                    var same = merged.FirstOrDefault(b => b.name == nBook.name && b.author == nBook.author);
                    if (same != null)
                    {
                        if (!same.origins.Contains(nBook.origin)) same.origins.Add(nBook.origin);
                        if (!same.candidates.Any(c => c.origin == nBook.origin && c.bookUrl == nBook.bookUrl))
                            same.candidates.Add(nBook);
                    }
                    else
                    {
                        merged.Add(nBook);
                    }
                }
                SortMerged(merged, key);
            }
        }

        var tasks = sourceList.Select(async source =>
        {
            await semaphore.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();
                var result = await _web.SearchBookAsync(source, key, 1, ct).ConfigureAwait(false);
                if (!result.cancelled && result.books.Count > 0) Merge(result.books);
                progress?.Report((source, result));
            }
            catch (OperationCanceledException)
            {
                // 取消：静默结束
            }
            catch (Exception ex)
            {
                progress?.Report((source, new SearchSourceResult { error = ex.Message }));
            }
            finally
            {
                semaphore.Release();
            }
        }).ToList();

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        lock (gate)
        {
            return merged.ToList();
        }
    }

    private static void SortMerged(List<SearchBook> merged, string key)
    {
        int Rank(SearchBook b)
        {
            if (b.name == key || b.author == key) return 0;
            if (b.name.Contains(key, StringComparison.OrdinalIgnoreCase) || b.author.Contains(key, StringComparison.OrdinalIgnoreCase)) return 1;
            return 2;
        }
        var sorted = merged
            .OrderBy(Rank)
            .ThenByDescending(b => b.origins.Count)
            .ThenBy(b => b.name, StringComparer.Ordinal)
            .ToList();
        merged.Clear();
        merged.AddRange(sorted);
    }
}
