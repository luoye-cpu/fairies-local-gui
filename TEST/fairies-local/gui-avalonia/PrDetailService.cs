using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FairiesLocalGui.Avalonia;

/// <summary>
/// 为 PR 详情窗口准备 <see cref="PrDetailModel"/>：优先复用本地审查缓存中的
/// request.json，缺失时只调用后端生成 request，绝不触发 LLM 审阅
/// （即从不调用 local_review_entry.py）。
/// </summary>
public sealed class PrDetailService
{
    private readonly BackendService _backend;
    private readonly Dictionary<int, PrDetailModel> _cache = new();
    private readonly object _cacheGate = new();

    public PrDetailService(BackendService backend)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
    }

    public async Task<PrDetailModel> LoadAsync(
        PrListItem pr,
        string repoPath,
        string author,
        string forgeRepo,
        CancellationToken ct)
    {
        lock (_cacheGate)
        {
            if (_cache.TryGetValue(pr.Number, out var cached))
            {
                return cached;
            }
        }

        var model = FindCachedModel(pr.Number)
            ?? await GenerateModelAsync(pr, repoPath, author, forgeRepo, ct);

        lock (_cacheGate)
        {
            // 并发加载同一 PR 时，以先写入缓存的实例为准，保证后续调用拿到同一对象。
            if (_cache.TryGetValue(pr.Number, out var existing))
            {
                return existing;
            }

            _cache[pr.Number] = model;
        }

        return model;
    }

    /// <summary>按 <c>-pr{N}</c> 后缀查找最新可解析的缓存 request.json。</summary>
    private PrDetailModel? FindCachedModel(int number)
    {
        var reviewsDir = _backend.ReviewsDir;
        if (!Directory.Exists(reviewsDir))
        {
            return null;
        }

        var suffix = "-pr" + number;
        List<string> candidates;
        try
        {
            candidates = Directory.EnumerateDirectories(reviewsDir)
                .Where(dir => Path.GetFileName(dir).EndsWith(suffix, StringComparison.Ordinal))
                .OrderByDescending(Directory.GetLastWriteTimeUtc)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        foreach (var dir in candidates)
        {
            var requestPath = Path.Combine(dir, "request.json");
            if (!File.Exists(requestPath))
            {
                continue;
            }

            try
            {
                var model = DiffParser.FromRequestJson(File.ReadAllText(requestPath));
                if (model != null && model.Number == number)
                {
                    return model;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 损坏或不可读的缓存跳过，继续尝试更旧的目录。
            }
        }

        return null;
    }

    private async Task<PrDetailModel> GenerateModelAsync(
        PrListItem pr, string repoPath, string author, string forgeRepo, CancellationToken ct)
    {
        var requestPath = Path.Combine(_backend.ReviewsDir, $"detail-pr{pr.Number}", "request.json");
        var dir = Path.GetDirectoryName(requestPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        try
        {
            await _backend.GenerateRequestAsync(repoPath, pr.Number, author, forgeRepo, requestPath, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 异常消息保留后端的首行错误信息（GenerateRequestAsync 已附带）。
            throw new InvalidOperationException($"未能生成 PR #{pr.Number} 的 request.json：{ex.Message}", ex);
        }

        string json;
        try
        {
            json = await File.ReadAllTextAsync(requestPath, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"未能读取 PR #{pr.Number} 的 request.json：{ex.Message}", ex);
        }

        var model = DiffParser.FromRequestJson(json);
        if (model == null)
        {
            throw new InvalidOperationException(
                $"PR #{pr.Number} 的 request.json 无法解析（缺少 pull_request 或 JSON 非法）。");
        }

        return model;
    }
}