using System;
using System.Collections.Generic;
using System.Globalization;

namespace FairiesLocalGui.Avalonia;

/// <summary>
/// 由 <c>/v1/models</c> 返回的模型真实能力推导出的质量参数快照。
/// 所有质量参数不再由用户显式选择，统一以本记录为准。
/// </summary>
public sealed record QualityProfile
{
    /// <summary>输出 token 上限，直接取模型 <c>max_output_tokens</c>。</summary>
    public long MaxOutputTokens { get; init; }

    /// <summary>上下文长度，取模型 <c>context_length</c>。</summary>
    public long ContextTokens { get; init; }

    /// <summary>输入总包字节上限。</summary>
    public long MaxBundleBytes { get; init; }

    /// <summary>单个 patch 字节上限。</summary>
    public long MaxPatchBytes { get; init; }

    /// <summary>单文件字节上限。</summary>
    public long MaxFileBytes { get; init; }

    /// <summary>头文件字节上限。</summary>
    public long MaxHeaderFileBytes { get; init; }

    /// <summary>源文件数上限（内部常量，不暴露 UI）。</summary>
    public int MaxSourceFiles { get; init; }

    /// <summary>从模型 <c>reasoning_levels</c> 推导出的最高 effort；空列表/未知档位回退 max（禁止降低模型能力）。</summary>
    public string? Effort { get; init; }

    /// <summary>详细度：模型支持 <c>verbosity</c> 参数时为 high，否则空串（不传）。</summary>
    public string Verbosity { get; init; } = string.Empty;

    /// <summary>推理摘要，保持 detailed。</summary>
    public string ReasoningSummary { get; init; } = QualityResolver.DefaultReasoningSummary;

    /// <summary>联网搜索，固定 off。</summary>
    public string WebSearch { get; init; } = QualityResolver.DefaultWebSearch;

    /// <summary>采样 top-p，固定不传。</summary>
    public double? TopP { get; init; }

    /// <summary>把模型基础 spec 与自动推导的 effort 后缀拼成最终 spec；effort 为空时不带 @。</summary>
    public string ModelSpecWithEffort(string baseSpec)
        => string.IsNullOrEmpty(Effort) ? baseSpec : baseSpec + "@" + Effort;

    /// <summary>只读显示正文，例如 "output=100000, bundle=1.0MB, patch=500KB, file=500KB, header=150KB, effort=max"。</summary>
    public string Describe()
    {
        var effort = string.IsNullOrEmpty(Effort) ? "none" : Effort;
        return string.Format(
            CultureInfo.InvariantCulture,
            "output={0}, bundle={1}, patch={2}, file={3}, header={4}, effort={5}",
            MaxOutputTokens,
            FormatBytes(MaxBundleBytes),
            FormatBytes(MaxPatchBytes),
            FormatBytes(MaxFileBytes),
            FormatBytes(MaxHeaderFileBytes),
            effort);
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1_000_000)
        {
            return (bytes / 1_000_000.0).ToString("0.0#", CultureInfo.InvariantCulture) + "MB";
        }

        if (bytes >= 1_000)
        {
            return (bytes / 1_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "KB";
        }

        return bytes.ToString(CultureInfo.InvariantCulture) + "B";
    }
}

/// <summary>
/// 把 <see cref="ModelInfo"/> 的真实能力映射为 <see cref="QualityProfile"/>。
/// 规则（顺序固定）：最大输出取模型值；字节上限按 2×上下文封顶 4MB；effort 取支持的最高档。
/// </summary>
public static class QualityResolver
{
    public const long DefaultMaxOutputTokens = 40_000;
    public const long DefaultContextTokens = 200_000;
    public const int MaxSourceFiles = 50;
    public const string DefaultReasoningSummary = "detailed";
    public const string DefaultWebSearch = "off";

    private const long MaxBundleCapBytes = 4_000_000;

    // 优先级从高到低；用于从模型支持的 reasoning_levels 里挑最高档。
    private static readonly string[] EffortPriority =
        { "max", "xhigh", "high", "medium", "low", "minimal", "off", "none" };

    public static QualityProfile ResolveQuality(ModelInfo? model)
    {
        var contextTokens = model?.ContextLength ?? DefaultContextTokens;
        // A stale /v1/models snapshot can omit max_output_tokens.  Deriving it
        // from the context window is safer than the old 40k fallback, which
        // let reasoning consume the whole budget and return an empty reply.
        var maxOutputTokens = model?.MaxOutputTokens ?? DeriveMaxOutputTokens(contextTokens);

        // long 运算避免溢出：context*4/2 即 2 倍上下文（字节口径），封顶 4MB。
        var maxBundleBytes = Math.Min(contextTokens * 4 / 2, MaxBundleCapBytes);
        var maxPatchBytes = maxBundleBytes / 2;
        var maxFileBytes = maxBundleBytes / 2;
        var maxHeaderFileBytes = maxFileBytes * 3 / 10;
        var verbosity = SupportsParameter(model, "verbosity") ? "high" : string.Empty;

        return new QualityProfile
        {
            MaxOutputTokens = maxOutputTokens,
            ContextTokens = contextTokens,
            MaxBundleBytes = maxBundleBytes,
            MaxPatchBytes = maxPatchBytes,
            MaxFileBytes = maxFileBytes,
            MaxHeaderFileBytes = maxHeaderFileBytes,
            MaxSourceFiles = MaxSourceFiles,
            Effort = ResolveEffort(model?.ReasoningLevels),
            Verbosity = verbosity,
            ReasoningSummary = DefaultReasoningSummary,
            WebSearch = DefaultWebSearch,
            TopP = null,
        };
    }

    /// <summary>模型列表未给出 max_output_tokens 时，按上下文窗口推一个安全的输出预算。</summary>
    private static long DeriveMaxOutputTokens(long contextTokens)
    {
        // Half the context, clamped to [32k, 128k]: large enough that
        // reasoning cannot starve the answer, small enough to avoid absurd
        // output requests for models whose real limit is unknown.
        return Math.Clamp(contextTokens / 2, 32_768, 128_000);
    }

    /// <summary>按 max&gt;xhigh&gt;high&gt;medium&gt;low&gt;minimal&gt;off&gt;none 取最高档；空列表/未知档位回退 max（禁止降低模型能力）。</summary>
    public static string? ResolveEffort(IReadOnlyList<string>? levels)
    {
        if (levels == null || levels.Count == 0)
        {
            return "max";
        }

        foreach (var candidate in EffortPriority)
        {
            foreach (var level in levels)
            {
                if (level != null && string.Equals(level.Trim(), candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
        }

        return "max";
    }

    private static bool SupportsParameter(ModelInfo? model, string name)
    {
        var parameters = model?.SupportedParameters;
        if (parameters == null)
        {
            return false;
        }

        foreach (var parameter in parameters)
        {
            if (parameter != null && string.Equals(parameter.Trim(), name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}