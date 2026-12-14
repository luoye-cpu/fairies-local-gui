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
    public static AppLanguage Current { get; private set; } = AppLanguage.English;

    private static readonly Dictionary<string, string> ZhToEn = new(StringComparer.Ordinal)
    {
        ["Fairies 本地预审（Avalonia） v0.1.12"] = "Fairies Local Review (Avalonia) v0.1.12",
        ["仓库路径："] = "Repository path:",
        ["自动检测或选择本地 FFmpeg clone 路径"] = "Auto-detect or select a local FFmpeg clone",
        ["自动检测"] = "Auto-detect",
        ["浏览…"] = "Browse…",
        ["作者："] = "Author:",
        ["Forgejo 用户名"] = "Forgejo username",
        ["状态："] = "State:",
        ["语言 / Language："] = "Language:",
        ["主题"] = "Theme",
        ["跟随系统"] = "System",
        ["浅色"] = "Light",
        ["深色"] = "Dark",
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
        ["自动推导："] = "Auto: ",
        ["Service Tier"] = "Service Tier",
        ["不指定（Fairies 默认 flex-2h）"] = "Unspecified (Fairies default flex-2h)",
        ["default（标准）"] = "default (standard)",
        ["priority（最快，最贵）"] = "priority (fastest, most expensive)",
        ["flex（便宜，慢）"] = "flex (cheap, slow)",
        ["flex-2h（便宜，最长 2 小时）"] = "flex-2h (cheap, up to 2 hours)",
        ["background-2h（后台 2 小时）"] = "background-2h (background 2 hours)",
        ["background-8h（后台 8 小时）"] = "background-8h (background 8 hours)",
        ["auto（服务端决定）"] = "auto (server decides)",
        ["负载档"] = "Load profile",
        ["轻量（推荐）"] = "Light (recommended)",
        ["标准"] = "Standard",
        ["深度（Fairies 默认）"] = "Deep (Fairies default)",
        ["拆分粒度"] = "Split granularity",
        ["不拆分"] = "No split",
        ["预筛 + 主审"] = "Triage + Review",
        ["预筛 + 主审 + 复核（推荐）"] = "Triage + Review + Vet (recommended)",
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
        ["准备"] = "Prepare",
        ["审查"] = "Review",
        ["预筛"] = "Triage",
        ["审查中"] = "Reviewing",
        ["综合"] = "Combining",
        ["复核"] = "Vetting",
        ["准备中"] = "Preparing",
        ["已排队"] = "Queued",
        ["完成"] = "Done",
        ["已取消"] = "Cancelled",
        ["已生成 request"] = "Request generated",
        ["审查详情"] = "Review details",
        ["正文"] = "Description",
        ["文件"] = "Files",
        ["请先在左侧列表多选要审查的 PR（Ctrl/Shift 多选）。"] =
            "Select multiple PRs with Ctrl/Shift first.",

        // —— MainWindow.axaml 文案（静态界面） ——
        ["批量数量："] = "Batch count:",
        ["并发："] = "Concurrency:",
        ["批量"] = "Batch",
        ["正常 open"] = "Normal open",
        ["WIP open"] = "WIP open",
        ["强制主审（跳过 triage）"] = "Force main review (skip triage)",
        ["批量审查"] = "Batch review",
        ["全选"] = "Select all",
        ["清空"] = "Clear",
        ["选择"] = "Select",
        ["当前 PR：（未选择）"] = "Current PR: (none)",
        ["流式（推荐）"] = "Streaming (recommended)",
        ["分段审查（按文件，保持完整质量）"] = "Segmented review (per file, keeps full quality)",
        ["每段目标字节（默认 120000）"] = "Target bytes per segment (default 120000)",
        ["每段文件数"] = "Files per segment",
        ["高级质量设置"] = "Advanced quality settings",
        ["输出详细度"] = "Output verbosity",
        ["推理摘要"] = "Reasoning summary",
        ["联网搜索"] = "Web search",
        ["源文件数（只可调高）"] = "Max source files (can only increase)",
        ["单文件上限（只可调高）"] = "Max file size (can only increase)",
        ["头文件上限（只可调高）"] = "Max header file size (can only increase)",
        ["输入总包（只可调高）"] = "Max input bundle (can only increase)",
        ["输出上限（只可调高）"] = "Max output tokens (can only increase)",
        ["多模型合议"] = "Multi-model combine",
        ["空=不合议，如 openai:raccoon/sn-kimi-k3-1-pro@max"] =
            "Empty = no combine, e.g. openai:raccoon/sn-kimi-k3-1-pro@max",
        ["合议汇总"] = "Combine summary model",
        ["空=不设"] = "Empty = unset",
        ["采样 top-p"] = "Sampling top-p",
        ["取消当前 PR"] = "Cancel current PR",
        ["历史审查（本地）"] = "Review history (local)",
        ["（该 PR 暂无历史审查）"] = "(no review history for this PR)",
        ["日志"] = "Log",
        ["○ 准备"] = "○ Prepare",
        ["○ 预筛"] = "○ Triage",
        ["○ 审查"] = "○ Review",
        ["○ 综合"] = "○ Combine",
        ["○ 复核"] = "○ Vet",
        ["○ 完成"] = "○ Done",

        // —— MainWindow.axaml.cs 文案（含动态拼接片段） ——
        ["工作区根："] = "Workspace root: ",
        ["Python："] = "Python: ",
        ["自动检测到 FFmpeg 仓库："] = "Detected FFmpeg repository: ",
        ["初始化失败"] = "Initialization failed",
        ["加载设置失败："] = "Failed to load settings: ",
        ["请先在左侧列表选择一个 PR。"] = "Select a PR in the left list first.",
        ["独立配置"] = "profile",
        ["（未独立配置，修改后自动保存）"] = " (follows global until edited)",
        ["已保存 PR #"] = "Saved profile for PR #",
        [" 的独立审查配置。"] = " independent review profile.",
        ["已清除 PR #"] = "Cleared profile for PR #",
        [" 的独立审查配置，恢复全局默认。"] = " independent review profile; restored global defaults.",
        ["后端服务未初始化。"] = "Backend service is not initialized.",
        ["正在刷新，请稍候…"] = "Refreshing, please wait…",
        ["正在刷新我的 PR …"] = "Refreshing my PRs…",
        ["刷新失败，2 秒后自动重试一次："] = "Refresh failed; retrying once in 2 seconds: ",
        ["刷新完成："] = "Refresh complete: ",
        [" 个 PR（author="] = " PRs (author=",
        ["刷新完成，"] = "Refresh complete, ",
        [" 个 PR。"] = " PRs.",
        ["刷新已取消。"] = "Refresh cancelled.",
        ["URL："] = "URL: ",
        ["生成请求 …"] = "Generating request…",
        ["已生成 request："] = "Request generated: ",
        ["已取消。"] = "Cancelled.",
        ["生成请求失败"] = "Failed to generate request",
        ["request 生成完成。"] = "Request generation complete.",
        ["该 PR 正在审查中"] = "This PR is already under review.",
        ["：取消当前审查后重跑。"] = ", cancel the current review and rerun.",
        ["取消当前审查后重跑。"] = "Cancel the current review and rerun.",
        ["旧任务仍在退出，请稍后再试。"] = "The previous task is still exiting; please try again shortly.",
        ["请先勾选要审查的 PR。"] = "Select the PRs to review first.",
        ["批量审查开始："] = "Batch review started: ",
        [" 个 PR（已勾选 "] = " PRs (selected ",
        [" 个，并发 "] = ", concurrency ",
        ["）。"] = ").",
        ["批量审查中："] = "Batch reviewing: ",
        [" 个 PR，并发 "] = " PRs, concurrency ",
        ["批量审查结束："] = "Batch review finished: ",
        ["System One API 当前 Fairies 审查器暂不支持，无法开始审查。"] =
            "The System One API is not supported by the Fairies reviewer yet; cannot start a review.",
        [" · 准备中"] = " · Preparing",
        ["DryRun：已生成 request，未调用模型。"] =
            "DryRun: request generated, the model was not called.",
        ["项目事实文件不存在："] = "Project facts file not found: ",
        [" 调用审查：model="] = " calling review: model=",
        ["（第 "] = " (attempt ",
        [" 次）"] = ")",
        ["审查中（PR #"] = "Reviewing (PR #",
        ["，第 "] = ", attempt ",
        [" 次）…"] = ")…",
        [" 审查结束，退出码 0。"] = " review finished, exit code 0.",
        [" 审查结束，退出码 "] = " review finished, exit code ",
        ["。可选择其他模型后点「换模型重跑」。"] =
            ". You can pick another model and click “Retry with another model”.",
        [" 连接中断，准备重连（"] = " connection interrupted, reconnecting (",
        ["）…"] = ")…",
        ["连接中断，正在重连（"] = "Connection interrupted, reconnecting (",
        ["读取 patch 分段失败，退回单次审查："] =
            "Failed to split the patch into segments; falling back to a single review: ",
        ["request.json 不是 JSON 对象："] = "request.json is not a JSON object: ",
        [" 分段 "] = " segment ",
        [" 复用已完成的检查点："] = " reusing completed checkpoint: ",
        [" 失败："] = " failed: ",
        [" · 分段 "] = " · segment ",
        ["(第 "] = "(segment ",
        [" 段无内容)"] = " has no content)",
        ["⚠️ 失败段："] = "⚠️ Failed segments: ",
        ["（可断点重试）"] = " (resumable retry)",
        [" 分段审查完成："] = " segmented review complete: ",
        [" 段，classification="] = " segments, classification=",
        [" 分段审查失败 "] = " segmented review failed ",
        ["（可断点重试）。"] = " (resumable retry).",
        [" 分段审查汇总完成：classification="] =
            " segmented review summary complete: classification=",
        ["，失败顶层段 "] = ", failed top-level segments ",
        ["分段"] = "segment",
        ["分段 "] = "segment ",
        ["（细分）"] = " (subdivided)",
        [" 失败（退出码 "] = " failed (exit code ",
        ["），拆成 "] = "), splitting into ",
        [" 个子段重试…"] = " sub-segments for retry…",
        ["第 "] = "Segment ",
        [" 段失败（细分后仍失败："] = " failed (still failing after split: ",
        [" 段"] = " ",
        ["），重试一次…"] = "), retrying once…",
        ["失败：退出码 "] = "failed: exit code ",
        ["，无法解析 verdict"] = ", unparseable verdict",
        [" 个文件 → "] = " files → ",
        ["已保存分段汇总 verdict："] = "Saved segment summary verdict: ",
        ["保存分段汇总 verdict 失败："] = "Failed to save the segment summary verdict: ",
        ["已保存段检查点："] = "Saved segment checkpoint: ",
        ["保存段检查点失败："] = "Failed to save the segment checkpoint: ",
        ["已记录失败段："] = "Recorded failed segment: ",
        ["保存失败段标记失败："] = "Failed to save the failed-segment marker: ",
        ["当前没有正在运行的审查。"] = "No review is currently running.",
        ["已请求取消。"] = "Cancellation requested.",
        ["当前 PR：#"] = "Current PR: #",
        ["加载历史审查失败："] = "Failed to load review history: ",
        ["请填写有效的仓库路径。"] = "Please fill in a valid repository path.",
        ["正在加载 PR #"] = "Loading PR #",
        [" 详情 …"] = " details…",
        [" 详情加载已取消。"] = " detail loading cancelled.",
        [" 详情已打开。"] = " details opened.",
        ["加载 PR 详情失败"] = "Failed to load PR details",
        ["已保存日志："] = "Saved log: ",
        ["保存日志失败："] = "Failed to save the log: ",
        ["System One API 当前 Fairies 审查器暂不支持。"] =
            "The System One API is not supported by the Fairies reviewer yet.",
        ["警告：未提供 "] = "Warning: missing ",
        ["，若后端需要将被拒绝。"] = "; requests will be rejected if the backend requires it.",
        ["仓库路径不存在："] = "Repository path does not exist: ",
        ["选择本地 FFmpeg 仓库"] = "Select a local FFmpeg repository",
        ["自动检测失败"] = "Auto-detect failed",
        ["选择项目事实文件"] = "Select the project facts file",
        ["已清除会话 API key（"] = "Cleared session API key (",
        ["已应用会话 API key（"] = "Applied session API key (",
        ["，不落盘）。"] = ", not persisted).",
        ["能力未知（该模型未从 API 拉取）"] = "Capability unknown (model not fetched from the API)",
        ["未知"] = "unknown",
        ["模型拉取返回空列表（provider="] = "Model fetch returned an empty list (provider=",
        ["API 拉取（"] = "API fetched (",
        [" 个，"] = " models, ",
        ["模型列表已更新：provider="] = "Model list updated: provider=",
        ["模型拉取失败："] = "Model fetch failed: ",
        ["保存 verdict 失败："] = "Failed to save the verdict: ",
        ["请先填写 API 地址再拉取模型。"] = "Please fill in the API endpoint before fetching models.",
        ["输出目录尚不存在，请先生成请求或开始审查。"] =
            "The output folder does not exist yet; generate a request or start a review first.",
        ["打开输出目录失败"] = "Failed to open the output folder",

        // —— MainWindow.axaml.cs 经 Loc.T + string.Format 包装的复合格式键 ——
        ["批量审查开始：{0} 个 PR（已勾选 {1} 个，并发 {2}）。"] =
            "Batch review started: {0} PRs (selected {1}, concurrency {2}).",
        ["批量审查中：{0} 个 PR，并发 {1}。"] = "Batch reviewing: {0} PRs, concurrency {1}.",
        ["批量审查结束：{0} 个 PR。"] = "Batch review finished: {0} PRs.",
        ["：已生成 request，未调用模型。"] =
            ": request generated, the model was not called.",
        ["PR #{0} 调用审查：model={1}（第 {2}/{3} 次）"] =
            "PR #{0} calling review: model={1} (attempt {2}/{3})",
        ["审查中（PR #{0}，{1}，第 {2}/{3} 次）…"] =
            "Reviewing (PR #{0}, {1}, attempt {2}/{3})…",
        ["PR #{0} 审查结束，退出码 0。"] = "PR #{0} review finished, exit code 0.",
        ["PR #{0} 连接中断，准备重连（{1}/{2}）…"] =
            "PR #{0} connection interrupted, reconnecting ({1}/{2})…",
        ["连接中断，正在重连（{0}/{1}）…"] = "Connection interrupted, reconnecting ({0}/{1})…",
        ["PR #{0} 审查结束，退出码 {1}。"] = "PR #{0} review finished, exit code {1}.",
        ["PR #{0} 审查结束，退出码 {1}。可选择其他模型后点「换模型重跑」。"] =
            "PR #{0} review finished, exit code {1}. You can pick another model and click “Retry with another model”.",
        ["PR #{0} 分段 {1}/{2} 复用已完成的检查点：{3}"] =
            "PR #{0} segment {1}/{2} reusing completed checkpoint: {3}",
        ["PR #{0} 分段 {1}/{2} 失败：{3}"] = "PR #{0} segment {1}/{2} failed: {3}",
        ["PR #{0} · 分段 {1}/{2}"] = "PR #{0} · segment {1}/{2}",
        ["(第 {0} 段无内容)"] = "(segment {0} has no content)",
        ["⚠️ 失败段：{0}/{1}（可断点重试）"] = "⚠️ Failed segments: {0}/{1} (resumable retry)",
        ["PR #{0} 分段审查完成：{1} 段，classification={2}。"] =
            "PR #{0} segmented review complete: {1} segments, classification={2}.",
        ["PR #{0} 分段审查失败 {1}/{2} 段，classification={3}（可断点重试）。"] =
            "PR #{0} segmented review failed for {1}/{2} segments, classification={3} (resumable retry).",
        ["PR #{0} 分段审查汇总完成：classification={1}，失败顶层段 {2}/{3}。"] =
            "PR #{0} segmented review summary complete: classification={1}, failed top-level segments {2}/{3}.",
        ["分段 {0}/{1}"] = "segment {0}/{1}",
        ["PR #{0} {1} 失败（退出码 {2}），拆成 {3} 个子段重试…"] =
            "PR #{0} {1} failed (exit code {2}), splitting into {3} sub-segments for retry…",
        ["第 {0} 段失败（细分后仍失败：{1}）"] =
            "Segment {0} failed (still failing after split: {1})",
        ["PR #{0} {1} 失败（退出码 {2}），重试一次…"] =
            "PR #{0} {1} failed (exit code {2}), retrying once…",
        ["第 {0} 段{1}失败：退出码 {2}，无法解析 verdict"] =
            "Segment {0}{1} failed: exit code {2}, unparseable verdict",
        ["PR #{0} {1}：{2} 个文件 → {3}"] = "PR #{0} {1}: {2} files → {3}",
        ["当前 PR：#{0} · {1}"] = "Current PR: #{0} · {1}",
        ["正在加载 PR #{0} 详情 …"] = "Loading PR #{0} details…",
        ["PR #{0} 详情已打开。"] = "PR #{0} details opened.",
        ["PR #{0} 详情加载已取消。"] = "PR #{0} detail loading cancelled.",
        ["警告：未提供 {0}，若后端需要将被拒绝。"] =
            "Warning: missing {0}; requests will be rejected if the backend requires it.",
        ["已清除会话 API key（{0}）。"] = "Cleared session API key ({0}).",
        ["已应用会话 API key（{0}，不落盘）。"] = "Applied session API key ({0}, not persisted).",
        ["模型拉取返回空列表（provider={0}）。"] =
            "Model fetch returned an empty list (provider={0}).",
        ["API 拉取（{0} 个，{1}）"] = "API fetched ({0} models, {1})",
        ["模型列表已更新：provider={0} base_url={1} count={2}（{3}）。"] =
            "Model list updated: provider={0} base_url={1} count={2} ({3}).",
        ["PR #{0} 独立配置"] = "PR #{0} profile",
        ["已保存 PR #{0} 的独立审查配置。"] = "Saved an independent review profile for PR #{0}.",
        ["已清除 PR #{0} 的独立审查配置，恢复全局默认。"] =
            "Cleared the independent review profile for PR #{0}; restored global defaults.",
        ["PR #{0}（未独立配置，修改后自动保存）"] = "PR #{0} (follows global until edited)",
        ["刷新失败，2 秒后自动重试一次：{0}"] =
            "Refresh failed; retrying once in 2 seconds: {0}",
        ["刷新完成：{0} 个 PR（author={1}, state={2}）。"] =
            "Refresh complete: {0} PRs (author={1}, state={2}).",
        ["刷新完成，{0} 个 PR。"] = "Refresh complete, {0} PRs.",

        // 拼接用的标点片段：让 $"...{Loc.T(...)}..." 组合后仍是英文语序。
        ["："] = ": ",
        ["，"] = ", ",
        ["（"] = " (",
        ["）"] = ")",
        ["；"] = "; ",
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