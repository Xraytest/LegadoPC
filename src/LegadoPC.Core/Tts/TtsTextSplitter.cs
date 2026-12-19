using System.Text;

namespace LegadoPC.Core.Tts;

/// <summary>可朗读的一句（位置相对于所在段落原文，便于阅读器高亮）。</summary>
public sealed record TtsSentence(int ParagraphIndex, int Start, int Length, string Text);

/// <summary>一章的朗读队列。</summary>
public sealed class TtsChapterQueue
{
    public string ChapterTitle { get; set; } = "";
    public int ParagraphCount { get; set; }
    public List<TtsSentence> Sentences { get; } = new();
}

/// <summary>把章节段落切分为适合 HTTP TTS 请求的句子（按标点、限长、保留原文偏移）。</summary>
public static class TtsTextSplitter
{
    public const int MaxSentenceLength = 120;

    private static readonly char[] SoftBreaks = { '，', ',', '、', '：', ':', '；', ';', '—', ' ', '　' };
    private static readonly char[] ClosingChars = { '”', '’', '」', '』', '）', ')', '】', ']', '》', '〉', '"', '\'' };

    public static TtsChapterQueue BuildChapter(IReadOnlyList<string> paragraphTexts, string chapterTitle)
    {
        var queue = new TtsChapterQueue { ChapterTitle = chapterTitle ?? "", ParagraphCount = paragraphTexts?.Count ?? 0 };
        if (paragraphTexts == null) return queue;
        for (var p = 0; p < paragraphTexts.Count; p++)
        {
            foreach (var s in SplitParagraph(p, paragraphTexts[p]))
                queue.Sentences.Add(s);
        }
        return queue;
    }

    public static List<TtsSentence> SplitParagraph(int paragraphIndex, string? paragraph)
    {
        var result = new List<TtsSentence>();
        if (string.IsNullOrEmpty(paragraph)) return result;
        var len = paragraph.Length;
        var i = 0;
        while (i < len)
        {
            // 跳过句间空白，定位句首
            while (i < len && IsTrimChar(paragraph[i])) i++;
            if (i >= len) break;
            var start = i;
            while (i < len)
            {
                var isTerm = IsTerminator(paragraph, i);
                i++;
                if (isTerm)
                {
                    // 连续终止符
                    while (i < len && (IsTerminator(paragraph, i) || IsTerminatorChar(paragraph[i]))) i++;
                    // 紧跟的右引号/括号归入本句
                    while (i < len && ClosingChars.Contains(paragraph[i])) i++;
                    break;
                }
            }
            Emit(result, paragraphIndex, paragraph, start, i);
        }
        return result;
    }

    private static void Emit(List<TtsSentence> result, int paragraphIndex, string paragraph, int rawStart, int rawEnd)
    {
        // 修剪首尾空白
        var s = rawStart;
        var e = Math.Min(rawEnd, paragraph.Length);
        while (s < e && IsTrimChar(paragraph[s])) s++;
        while (e > s && IsTrimChar(paragraph[e - 1])) e--;
        if (e <= s) return;
        if (!HasSpeakableChar(paragraph, s, e)) return;
        if (e - s <= MaxSentenceLength)
        {
            AddSentence(result, paragraphIndex, paragraph, s, e);
            return;
        }
        // 超长句：按软分隔符或硬切分
        var pos = s;
        while (pos < e)
        {
            var limit = Math.Min(e, pos + MaxSentenceLength);
            if (limit >= e)
            {
                AddSentence(result, paragraphIndex, paragraph, pos, e);
                break;
            }
            var cut = -1;
            for (var k = limit - 1; k > pos + MaxSentenceLength / 4; k--)
            {
                if (SoftBreaks.Contains(paragraph[k])) { cut = k + 1; break; }
            }
            if (cut <= pos) cut = limit;
            AddSentence(result, paragraphIndex, paragraph, pos, cut);
            pos = cut;
            while (pos < e && IsTrimChar(paragraph[pos])) pos++;
        }
    }

    private static void AddSentence(List<TtsSentence> result, int paragraphIndex, string paragraph, int s, int e)
    {
        while (s < e && IsTrimChar(paragraph[s])) s++;
        while (e > s && IsTrimChar(paragraph[e - 1])) e--;
        if (e <= s) return;
        if (!HasSpeakableChar(paragraph, s, e)) return;
        result.Add(new TtsSentence(paragraphIndex, s, e - s, paragraph[s..e]));
    }

    private static bool IsTrimChar(char c) => c <= ' ' || c == '　' || c == ' ' || c == '﻿' || c == '​';

    private static bool IsTerminatorChar(char c) => c is '。' or '！' or '？' or '!' or '?' or '；' or ';' or '…' or '．' or '\n';

    private static bool IsTerminator(string s, int i)
    {
        var c = s[i];
        if (IsTerminatorChar(c)) return true;
        if (c == '.')
        {
            // 英文句点：后接空白/结尾/引号，且不是数字小数
            var prevDigit = i > 0 && char.IsDigit(s[i - 1]);
            var next = i + 1 < s.Length ? s[i + 1] : '\0';
            if (prevDigit && char.IsDigit(next)) return false;
            return next == '\0' || char.IsWhiteSpace(next) || ClosingChars.Contains(next) || next == '.';
        }
        return false;
    }

    private static bool HasSpeakableChar(string s, int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            if (char.IsLetterOrDigit(s[i])) return true;
        }
        return false;
    }
}
