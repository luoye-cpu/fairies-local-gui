using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace FairiesLocalGui.Avalonia;

/// <summary>分段审查中的一段：独立 patch 及其包含的文件路径。</summary>
public sealed class ReviewSegment
{
    public int Index { get; init; }
    public string Patch { get; init; } = "";
    public List<string> Files { get; init; } = new();
}

/// <summary>
/// 按 <c>diff --git</c> 文件边界把整份 patch 拆成若干段：每段同时受
/// 目标字节数与文件数两个上限约束，尽量把相邻文件块装进同一段。
/// </summary>
public static class ReviewSplitter
{
    private const int DefaultMaxBytes = 120_000;

    private static readonly Regex DiffHeaderPattern = new(
        @"^diff --git a/(?<old>.+) b/(?<new>.+)$",
        RegexOptions.Compiled);

    /// <summary>
    /// 拆分 patch。空/空白输入返回空列表；<paramref name="maxFilesPerSegment"/> ≤0 按 1 处理，
    /// <paramref name="maxBytesPerSegment"/> ≤0 按 120000 处理。
    /// 总字节不超上限时整体为 1 段（不因文件数多而切碎）；否则按文件块贪心装箱（文件数与字节双上限），单块超目标时单独成段。
    /// 首段保留 <c>diff --git</c> 之前的 format-patch 邮件头，各段按序拼接与原 patch 逐字相同。
    /// </summary>
    public static List<ReviewSegment> Split(string patch, int maxFilesPerSegment, int maxBytesPerSegment)
    {
        var segments = new List<ReviewSegment>();
        if (string.IsNullOrWhiteSpace(patch))
            return segments;

        if (maxFilesPerSegment <= 0)
            maxFilesPerSegment = 1;
        if (maxBytesPerSegment <= 0)
            maxBytesPerSegment = DefaultMaxBytes;

        var length = patch.Length;
        var fileStarts = new List<int>();
        var lineStart = 0;
        while (lineStart <= length)
        {
            var lineEnd = patch.IndexOf('\n', lineStart);
            var contentEnd = lineEnd < 0 ? length : lineEnd;
            if (StartsWithDiffHeader(patch, lineStart, contentEnd))
                fileStarts.Add(lineStart);

            if (lineEnd < 0)
                break;
            lineStart = lineEnd + 1;
        }

        if (fileStarts.Count == 0)
        {
            segments.Add(new ReviewSegment
            {
                Index = 0,
                Patch = patch,
                Files = new List<string>(),
            });
            return segments;
        }

        var blockCount = fileStarts.Count;
        var blockStarts = new int[blockCount];
        var blockBytes = new long[blockCount];
        long totalBytes = 0;
        for (var i = 0; i < blockCount; i++)
        {
            // 首块的起点取 0，使邮件头计入首块字节；块之间首尾相接覆盖整份 patch。
            blockStarts[i] = i == 0 ? 0 : fileStarts[i];
            var end = i + 1 < blockCount ? fileStarts[i + 1] : length;
            blockBytes[i] = Encoding.UTF8.GetByteCount(patch.Substring(blockStarts[i], end - blockStarts[i]));
            totalBytes += blockBytes[i];
        }

        // 总字节在目标内即整体 1 段；文件数上限只约束多段装箱。
        if (totalBytes <= maxBytesPerSegment)
        {
            segments.Add(new ReviewSegment
            {
                Index = 0,
                Patch = patch,
                Files = ParseFiles(patch, fileStarts, 0, blockCount),
            });
            return segments;
        }

        var segStart = -1;
        var segFiles = 0;
        long segBytes = 0;

        void Flush(int lastExclusive)
        {
            var start = segStart == 0 ? 0 : blockStarts[segStart];
            var end = lastExclusive < blockCount ? blockStarts[lastExclusive] : length;
            segments.Add(new ReviewSegment
            {
                Index = segments.Count,
                Patch = patch.Substring(start, end - start),
                Files = ParseFiles(patch, fileStarts, segStart, lastExclusive),
            });
            segStart = -1;
            segFiles = 0;
            segBytes = 0;
        }

        for (var i = 0; i < blockCount; i++)
        {
            // 加入当前块会突破任一上限时先收口；块自身已超目标时它必然独占一段。
            if (segStart >= 0
                && (segFiles + 1 > maxFilesPerSegment || segBytes + blockBytes[i] > maxBytesPerSegment))
                Flush(i);

            if (segStart < 0)
                segStart = i;
            segFiles++;
            segBytes += blockBytes[i];
        }
        if (segStart >= 0)
            Flush(blockCount);

        return segments;
    }

    private static List<string> ParseFiles(string patch, List<int> fileStarts, int first, int lastExclusive)
    {
        var files = new List<string>();
        for (var i = first; i < lastExclusive; i++)
        {
            var path = ParseNewPath(patch, fileStarts[i]);
            if (!string.IsNullOrEmpty(path))
                files.Add(path);
        }
        return files;
    }

    private static bool StartsWithDiffHeader(string patch, int start, int contentEnd)
    {
        const string marker = "diff --git ";
        if (contentEnd - start < marker.Length)
            return false;
        return string.CompareOrdinal(patch, start, marker, 0, marker.Length) == 0;
    }

    private static string? ParseNewPath(string patch, int lineStart)
    {
        var lineEnd = patch.IndexOf('\n', lineStart);
        var contentEnd = lineEnd < 0 ? patch.Length : lineEnd;
        if (contentEnd > lineStart && patch[contentEnd - 1] == '\r')
            contentEnd--;

        var line = patch.Substring(lineStart, contentEnd - lineStart);
        var match = DiffHeaderPattern.Match(line);
        if (!match.Success)
            return null;

        var path = match.Groups["new"].Value.Trim();
        if (path.Length >= 2 && path[0] == '"' && path[^1] == '"')
            path = path.Substring(1, path.Length - 2);
        return path;
    }
}