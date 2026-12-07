using System;
using System.Collections.Generic;

namespace FairiesLocalGui.Avalonia;

/// <summary>GUI 语言：中文 / English。</summary>
public enum AppLanguage
{
    Chinese,
    English,
}

/// <summary>轻量级中英文文案表（无第三方依赖）。</summary>
public static class Loc
{
    public static AppLanguage Current { get; private set; } = AppLanguage.Chinese;

    private static readonly Dictionary<string, string> ZhToEn = new(StringComparer.Ordinal)
    {
        ["Fairies 本地预审（Avalonia） v0.1.7"] = "Fairies Local Review (Avalonia) v0.1.7",
        ["仓库路径："] = "Repository path:",
        ["自动检测或选择本地 FFmpeg clone 路径"] = "Auto-detect or select a local FFmpeg clone",
        ["自动检测"] = "Auto-detect",
        ["浏览…"] = "Browse…",
        ["作者："] = "Author:",
        ["Forgejo 用户名"] = "Forgejo username",
        ["状态："] = "State:",
        ["语言 / Language："] = "Language:",
        ["刷新我的 PR"] = "Refresh my PRs",
        ["编号"] = "No.",
        ["标题"] = "Title",
        ["状态"] = "State",
        ["更新时间"] = "Updated",
        ["尚未选择 PR。"] = "No PR selected.",
        ["审查设置"] = "Review settings",
        ["API 地址（可手动输入）"] = "API endpoint (manual)",
        ["刷新模型列表"] = "Refresh models",
        ["未拉取"] = "Not fetched",
        ["Model（下拉，来自 API）"] = "Model (dropdown, from API)",
        ["先刷新模型列表再选择"] = "Refresh models first, then select",
        ["Effort"] = "Effort",
        ["API Key（留空=使用进程环境变量）"] = "API Key (empty = use process env)",
        ["应用本次会话"] = "Apply for this session",
        ["保存 API Key（DPAPI 加密，仅当前用户）"] = "Save API Key (DPAPI, current user)",
        ["设置自动保存：优先 %APPDATA%\\FairiesLocalGui；无权限时回退到 LocalAppData 或工作区 t\\fairies-local\\settings.json"] =
            "Settings auto-save: %APPDATA%\\FairiesLocalGui first; falls back to LocalAppData or workspace t\\fairies-local\\settings.json",
        ["项目事实文件（可留空，自动读 repo 的 fairy/project_facts.md）"] =
            "Project facts file (optional; auto-read repo fairy/project_facts.md)",
        ["DryRun：只生成 request，不调用模型"] = "DryRun: generate request only, do not call model",
        ["生成请求"] = "Generate request",
        ["开始审查"] = "Start review",
        ["换模型重跑"] = "Retry with another model",
        ["保存为当前 PR"] = "Save for this PR",
        ["清除 PR 配置"] = "Clear PR profile",
        ["全局默认"] = "Global default",
        ["取消"] = "Cancel",
        ["打开输出目录"] = "Open output folder",
        ["输出目录："] = "Output folder:",
        ["（尚未生成）"] = "(not generated)",
        ["Verdict 分类："] = "Verdict:",
        ["（无）"] = "(none)",
        ["日志（stderr / 状态）"] = "Log (stderr / status)",
        ["空闲"] = "Idle",
        ["默认（不追加）"] = "Default (none)",
        ["OpenAI Chat Completions（兼容多数 OpenAI 风格网关）"] =
            "OpenAI Chat Completions (compatible with most OpenAI-style gateways)",
        ["OpenAI 较新的 Responses API：推理、内置工具项、加密推理。Fairies 审查器使用它。"] =
            "OpenAI's newer Responses API: reasoning, built-in tools, encrypted reasoning. Used by the Fairies reviewer.",
        ["Anthropic Messages API"] = "Anthropic Messages API",
        ["Google Gemini generateContent API"] = "Google Gemini generateContent API",
        ["System One API（当前 Fairies 审查器暂不支持，可手动填地址/Key，模型列表可尝试拉取）"] =
            "System One API (not supported by the Fairies reviewer yet; enter endpoint/key manually; model list fetch is best-effort)",
        ["System One 暂不支持审查；模型列表可尝试拉取"] =
            "System One review is not supported; model list fetch is best-effort",
        ["运行中"] = "Running",
        ["成功"] = "Success",
        ["失败"] = "Failed",
        ["警告"] = "Warning",
        ["就绪"] = "Ready",
        ["正在自动检测本地 FFmpeg 仓库…"] = "Auto-detecting local FFmpeg repository…",
        ["未找到本地 FFmpeg clone。请点“浏览…”手动选择。"] =
            "No local FFmpeg clone found. Use Browse… to select one.",
        ["已自动检测仓库路径。"] = "Repository path detected.",
        ["未检测到 FFmpeg 仓库。"] = "No FFmpeg repository detected.",
        ["请填写仓库路径。"] = "Please fill in the repository path.",
        ["请填写作者（Forgejo 用户名）。"] = "Please fill in the author (Forgejo username).",
        ["请先填写 API 地址。"] = "Please fill in the API endpoint first.",
        ["请先点“刷新模型列表”并从下拉选择模型。"] =
            "Please click “Refresh models” and select a model from the dropdown.",
        ["API 未返回模型"] = "The API returned no models",
        ["自动拉取模型…"] = "Auto-fetching models…",
        ["拉取中…"] = "Fetching…",
        ["请先填写 API 地址"] = "Please fill in the API endpoint first",
        ["（保留上次列表）"] = " (keeping previous list)",
        ["已保存 verdict："] = "Saved verdict: ",
        ["刷新失败："] = "Refresh failed: ",
        ["保存设置失败："] = "Failed to save settings: ",
        ["生成 request："] = "Generating request: ",
        ["无法解析"] = "Unparseable",
        ["（空）"] = "(empty)",
        ["标题："] = "Title: ",
        ["编号："] = "No.: ",
        ["head："] = "head: ",
        ["base："] = "base: ",
        ["变更行数："] = "Changes: ",
        ["更新时间："] = "Updated: ",
        ["批量审查所选"] = "Review selected",
        ["审查状态"] = "Review status",
        ["审查中"] = "Reviewing",
        ["完成"] = "Done",
        ["已取消"] = "Cancelled",
        ["已生成 request"] = "Request generated",
        ["请先在左侧列表多选要审查的 PR（Ctrl/Shift 多选）。"] =
            "Select multiple PRs with Ctrl/Shift first.",
    };

    private static readonly Dictionary<string, string> EnToZh = new(StringComparer.Ordinal);

    static Loc()
    {
        foreach (var pair in ZhToEn)
        {
            if (!EnToZh.ContainsKey(pair.Value))
            {
                EnToZh[pair.Value] = pair.Key;
            }
        }
    }

    public static void SetLanguage(string? code)
    {
        Current = string.Equals(code, "en", StringComparison.OrdinalIgnoreCase)
            ? AppLanguage.English
            : AppLanguage.Chinese;
    }

    /// <summary>把中文原文翻译成当前语言（英文模式下无翻译则原样返回）。</summary>
    public static string T(string text)
    {
        if (Current == AppLanguage.English && ZhToEn.TryGetValue(text, out var en))
        {
            return en;
        }

        return text;
    }

    /// <summary>按当前语言翻译给定文本；切回中文时使用反向表。</summary>
    public static string Translate(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        if (Current == AppLanguage.English)
        {
            return ZhToEn.TryGetValue(text, out var en) ? en : text;
        }

        return EnToZh.TryGetValue(text, out var zh) ? zh : text;
    }
}