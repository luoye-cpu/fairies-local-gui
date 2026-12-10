using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FairiesLocalGui.Avalonia;

/// <summary>本地某次审查的落盘记录（reviews/gui-*-prN/）。</summary>
public sealed class ReviewHistoryEntry
{
    public string DirPath { get; init; } = "";
    public DateTime Time { get; init; }
    public string? VerdictClass { get; init; }
    public string? VerdictMessage { get; init; }
    public string? Model { get; init; }
    public string Display { get; init; } = "";
}

/// <summary>
/// 扫描 <c>t/fairies-local/reviews</c> 下属于指定 PR 的历史目录，按时间倒序返回。
/// 只读磁盘，不调用任何模型。
/// </summary>
public static class ReviewHistory
{
    public static List<ReviewHistoryEntry> Load(string reviewsDir, int prNumber)
    {
        var result = new List<ReviewHistoryEntry>();
        if (string.IsNullOrWhiteSpace(reviewsDir) || !Directory.Exists(reviewsDir))
        {
            return result;
        }

        var suffix = $"-pr{prNumber}";
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(reviewsDir))
            {
                var name = Path.GetFileName(dir);
                if (!name.EndsWith(suffix, StringComparison.Ordinal))
                {
                    continue;
                }

                var time = Directory.GetLastWriteTime(dir);
                var verdict = ReadVerdict(dir);
                var model = ReadModel(dir);
                var display = $"{time:MM-dd HH:mm} · {verdict?.Classification ?? "无结果"}";
                if (!string.IsNullOrEmpty(model))
                {
                    display += $" · {model}";
                }

                result.Add(new ReviewHistoryEntry
                {
                    DirPath = dir,
                    Time = time,
                    VerdictClass = verdict?.Classification,
                    VerdictMessage = verdict?.Message,
                    Model = model,
                    Display = display,
                });
            }
        }
        catch
        {
            // 目录不可读时返回已收集的部分。
        }

        return result.OrderByDescending(e => e.Time).ToList();
    }

    private static Verdict? ReadVerdict(string dir)
    {
        var path = Path.Combine(dir, "verdict.json");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json) || json.Trim() == "{}")
            {
                return null;
            }

            return JsonSerializer.Deserialize<Verdict>(json);
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadModel(string dir)
    {
        var path = Path.Combine(dir, "review.log");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            foreach (var line in File.ReadLines(path))
            {
                var marker = "调用审查：model=";
                var index = line.IndexOf(marker, StringComparison.Ordinal);
                if (index < 0)
                {
                    continue;
                }

                var rest = line[(index + marker.Length)..];
                var end = rest.IndexOfAny(new[] { '（', '(', ' ' });
                return (end > 0 ? rest[..end] : rest).Trim();
            }
        }
        catch
        {
            // 忽略不可读日志。
        }

        return null;
    }
}