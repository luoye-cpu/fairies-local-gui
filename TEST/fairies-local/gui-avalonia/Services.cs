using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FairiesLocalGui.Avalonia;

/// <summary>从 <see cref="AppContext.BaseDirectory"/> 向上定位工作区根（含 <c>TEST/fairies-local</c>）。</summary>
public static class WorkspaceLocator
{
    public static string? FindWorkspaceRoot()
    {
        var dir = AppContext.BaseDirectory;
        for (var i = 0; i < 12 && !string.IsNullOrEmpty(dir); i++)
        {
            if (Directory.Exists(Path.Combine(dir, "TEST", "fairies-local")))
            {
                return dir;
            }

            dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar));
        }

        return null;
    }
}

/// <summary>JSON 抽取工具：后端的 stdout 可能混有进度/日志行，需从中抠出 JSON 片段。</summary>
public static class JsonUtil
{
    public static string Extract(string text, char open)
    {
        var close = open == '[' ? ']' : '}';
        var start = text.IndexOf(open);
        var end = text.LastIndexOf(close);
        if (start < 0 || end <= start)
        {
            throw new InvalidOperationException("后端未返回可解析的 JSON：" + Truncate(text, 400));
        }

        return text.Substring(start, end - start + 1);
    }

    public static string? TryExtract(string text, char open)
    {
        try
        {
            return Extract(text, open);
        }
        catch
        {
            return null;
        }
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s.Substring(0, n) + "…";
}


/// <summary>
/// 驱动 Python 后端：定位脚本/解释器、生成 request、调用审查、流式读取输出。
/// 所有方法均为异步，且支持通过 <see cref="CancellationToken"/> 终止整个进程树。
/// </summary>
public sealed class BackendService
{
    public string WorkspaceRoot { get; }
    public string LocalDir { get; }
    public string PythonPath { get; }

    public string LocalPrReviewScript => Path.Combine(LocalDir, "local_pr_review.py");
    public string LocalReviewEntryScript => Path.Combine(LocalDir, "local_review_entry.py");
    public string ModelCatalogScript => Path.Combine(LocalDir, "model_catalog.py");
    public string ReviewsDir => Path.Combine(WorkspaceRoot, "t", "fairies-local", "reviews");

    public BackendService()
    {
        WorkspaceRoot = WorkspaceLocator.FindWorkspaceRoot()
            ?? throw new InvalidOperationException(
                "找不到工作区根（向上未发现 TEST/fairies-local 目录）。请确认程序位于工作区内运行。");

        LocalDir = Path.Combine(WorkspaceRoot, "TEST", "fairies-local");
        var venv = Path.Combine(WorkspaceRoot, "t", "fairies-local", "venv", "Scripts", "python.exe");
        PythonPath = File.Exists(venv) ? venv : "python";

        if (!File.Exists(LocalPrReviewScript))
        {
            throw new FileNotFoundException("后端脚本不存在：local_pr_review.py", LocalPrReviewScript);
        }

        if (!File.Exists(LocalReviewEntryScript))
        {
            throw new FileNotFoundException("后端脚本不存在：local_review_entry.py", LocalReviewEntryScript);
        }
    }

    /// <summary>列出作者的 PR（调用 <c>--list-prs</c>）。</summary>
    public async Task<List<PrListItem>> ListPrsAsync(
        string author, string forgeRepo, string state, CancellationToken ct)
    {
        var psi = BuildPsi();
        psi.ArgumentList.Add(LocalPrReviewScript);
        psi.ArgumentList.Add("--list-prs");
        psi.ArgumentList.Add("--author");
        psi.ArgumentList.Add(author);
        psi.ArgumentList.Add("--forge-repo");
        psi.ArgumentList.Add(forgeRepo);
        psi.ArgumentList.Add("--state");
        psi.ArgumentList.Add(state);

        var (code, stdout, stderr) = await RunCaptureAsync(psi, null, ct);
        if (code != 0)
        {
            throw new InvalidOperationException($"--list-prs 退出码 {code}：{FirstLine(stderr, stdout)}");
        }

        var json = JsonUtil.Extract(stdout, '[');
        return JsonSerializer.Deserialize<List<PrListItem>>(json) ?? new List<PrListItem>();
    }

    /// <summary>针对指定 PR 生成 wrapper stdin 的 request JSON。</summary>
    public async Task GenerateRequestAsync(
        string repo, int prNumber, string author, string forgeRepo, string outputPath, CancellationToken ct)
    {
        var psi = BuildPsi();
        psi.ArgumentList.Add(LocalPrReviewScript);
        psi.ArgumentList.Add("--repo");
        psi.ArgumentList.Add(repo);
        psi.ArgumentList.Add("--pr");
        psi.ArgumentList.Add(prNumber.ToString());
        psi.ArgumentList.Add("--author");
        psi.ArgumentList.Add(author);
        psi.ArgumentList.Add("--forge-repo");
        psi.ArgumentList.Add(forgeRepo);
        psi.ArgumentList.Add("--output");
        psi.ArgumentList.Add(outputPath);

        var (code, stdout, stderr) = await RunCaptureAsync(psi, null, ct);
        if (code != 0)
        {
            // 真正的失败原因（fsmonitor/文件锁/proxy/provider 401）只在完整 stderr 里；
            // 落盘 error.log 供 UI/agent 追溯，异常里带尾部原文而不是只给第一行。
            TryWriteErrorLog(outputPath + ".error.log", stderr, stdout);
            throw new InvalidOperationException(
                $"local_pr_review.py 退出码 {code}：{FirstLine(stderr, stdout)}"
                + "\n" + TruncateTail(stderr, 4000));
        }
    }

    /// <summary>
    /// 调用 <c>local_review_entry.py</c>：request 文件内容经 stdin 喂入，
    /// 逐行读取 stdout/stderr（实时回调），返回退出码与完整 stdout。
    /// </summary>
    public async Task<(int code, string stdout)> RunReviewAsync(
        string repoRoot,
        string model,
        string? projectFactsFile,
        string requestPath,
        string? worksetPath,
        string? serviceTier,
        bool stream,
        string splitGranularity,
        bool forceReview,
        QualityProfile quality,
        string? extraModelSpec,
        string? combineModelSpec,
        IReadOnlyDictionary<string, string> extraEnv,
        Action<string> onLog,
        CancellationToken ct,
        int? openaiTimeoutSeconds = null)
    {
        var psi = BuildPsi();
        psi.ArgumentList.Add(LocalReviewEntryScript);
        psi.ArgumentList.Add("--repo-root");
        psi.ArgumentList.Add(repoRoot);
        if (!string.IsNullOrWhiteSpace(projectFactsFile))
        {
            psi.ArgumentList.Add("--project-facts-file");
            psi.ArgumentList.Add(projectFactsFile!);
        }

        // Fairies 仅在传入 --workset-file 时记录阶段，旧调用（null/空）保持原有参数序列。
        if (!string.IsNullOrWhiteSpace(worksetPath))
        {
            psi.ArgumentList.Add("--workset-file");
            psi.ArgumentList.Add(worksetPath!);
        }

        // 质量参数全部来自模型真实能力（QualityProfile），不再按 Fairies 默认下限钳制。
        psi.ArgumentList.Add("--max-bundle-bytes");
        psi.ArgumentList.Add(quality.MaxBundleBytes.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--max-patch-bytes");
        psi.ArgumentList.Add(quality.MaxPatchBytes.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--max-output-tokens");
        psi.ArgumentList.Add(quality.MaxOutputTokens.ToString(CultureInfo.InvariantCulture));

        // 在既有 --max-* 之后按固定顺序追加质量参数（design C-BACKEND@4）。
        psi.ArgumentList.Add("--max-source-files");
        psi.ArgumentList.Add(quality.MaxSourceFiles.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--max-file-bytes");
        psi.ArgumentList.Add(quality.MaxFileBytes.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--max-header-file-bytes");
        psi.ArgumentList.Add(quality.MaxHeaderFileBytes.ToString(CultureInfo.InvariantCulture));

        // 仅当模型支持 verbosity 时才传；否则沿用后端默认（不传）。
        if (!string.IsNullOrEmpty(quality.Verbosity))
        {
            psi.ArgumentList.Add("--verbosity");
            psi.ArgumentList.Add(quality.Verbosity);
        }

        psi.ArgumentList.Add("--reasoning-summary");
        psi.ArgumentList.Add(quality.ReasoningSummary);
        psi.ArgumentList.Add("--web-search");
        psi.ArgumentList.Add(quality.WebSearch);
        if (quality.TopP.HasValue)
        {
            psi.ArgumentList.Add("--top-p");
            psi.ArgumentList.Add(quality.TopP.Value.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(extraModelSpec))
        {
            psi.ArgumentList.Add("--extra-model");
            psi.ArgumentList.Add(EnsureEffortSuffix(extraModelSpec!));
        }

        if (!string.IsNullOrWhiteSpace(combineModelSpec))
        {
            psi.ArgumentList.Add("--combine-model");
            psi.ArgumentList.Add(EnsureEffortSuffix(combineModelSpec!));
        }

        // 仅在明确指定 tier 时透传；空串/null 沿用 Fairies 默认（flex-2h）。
        if (!string.IsNullOrWhiteSpace(serviceTier))
        {
            psi.ArgumentList.Add("--service-tier");
            psi.ArgumentList.Add(serviceTier!);
        }

        if (stream)
        {
            psi.ArgumentList.Add("--openai-stream");
        }

        // headless --timeout-seconds：仅在显式给出正数时透传，避免改变 GUI 既有参数序列。
        if (openaiTimeoutSeconds is > 0)
        {
            psi.ArgumentList.Add("--openai-timeout-seconds");
            psi.ArgumentList.Add(openaiTimeoutSeconds.Value.ToString(CultureInfo.InvariantCulture));
        }

        // --model 原样透传，不改写其 effort 后缀；拆分参数沿用同一 baseSpec 与 effort。
        psi.ArgumentList.Add("--model");
        psi.ArgumentList.Add(model);
        AppendSplitModels(model, quality.Effort, splitGranularity, forceReview, psi);

        foreach (var kv in extraEnv)
        {
            psi.Environment[kv.Key] = kv.Value;
        }

        var requestText = await File.ReadAllTextAsync(requestPath, ct);

        using var proc = new Process { StartInfo = psi };
        using var reg = ct.Register(() => TryKill(proc));
        if (!proc.Start())
        {
            throw new InvalidOperationException("无法启动 Python 进程（Start 返回 false）。");
        }

        var stdoutBuf = new StringBuilder();

        var outTask = Task.Run(async () =>
        {
            while (true)
            {
                var line = await proc.StandardOutput.ReadLineAsync();
                if (line == null)
                {
                    break;
                }

                stdoutBuf.AppendLine(line);
                onLog("[stdout] " + line);
            }
        });

        var errTask = Task.Run(async () =>
        {
            while (true)
            {
                var line = await proc.StandardError.ReadLineAsync();
                if (line == null)
                {
                    break;
                }

                onLog(line);
            }
        });

        await proc.StandardInput.WriteAsync(requestText);
        proc.StandardInput.Close();

        try
        {
            await proc.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            TryKill(proc);
            try
            {
                await Task.WhenAll(outTask, errTask);
            }
            catch
            {
                // 取消路径下吞掉读流异常。
            }

            throw;
        }

        await Task.WhenAll(outTask, errTask);
        return (proc.ExitCode, stdoutBuf.ToString());
    }

    /// <summary>
    /// 创建 workset 文件（内容为 <c>{}</c>）供 Fairies 记录审查阶段。
    /// 已存在则原样保留，保证同一路径重复调用不会覆盖后端写入的阶段数据。
    /// </summary>
    public static void EnsureWorksetFile(string worksetPath)
    {
        if (string.IsNullOrWhiteSpace(worksetPath))
        {
            throw new ArgumentException("workset 路径不能为空。", nameof(worksetPath));
        }

        var fullPath = Path.GetFullPath(worksetPath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        if (File.Exists(fullPath))
        {
            return;
        }

        File.WriteAllText(fullPath, "{}", new UTF8Encoding(false));
    }

    /// <summary>
    /// 调用 <c>model_catalog.py</c> 拉取指定 provider 的模型列表。
    /// API key 只通过子进程环境变量注入（不放命令行）；失败抛含后端 error 的异常。
    /// </summary>
    public async Task<List<ModelInfo>> FetchModelsAsync(
        string providerSpec, string? baseUrl, string? apiKey, string apiKeyEnvVar, CancellationToken ct)
    {
        if (!File.Exists(ModelCatalogScript))
        {
            throw new FileNotFoundException("后端脚本不存在：model_catalog.py", ModelCatalogScript);
        }

        var psi = BuildPsi();
        psi.ArgumentList.Add(ModelCatalogScript);
        psi.ArgumentList.Add("--provider");
        psi.ArgumentList.Add(providerSpec);
        if (!string.IsNullOrEmpty(baseUrl))
        {
            psi.ArgumentList.Add("--base-url");
            psi.ArgumentList.Add(baseUrl!);
        }
        if (!string.IsNullOrEmpty(apiKeyEnvVar))
        {
            psi.ArgumentList.Add("--api-key-env");
            psi.ArgumentList.Add(apiKeyEnvVar);
            if (!string.IsNullOrEmpty(apiKey))
            {
                psi.Environment[apiKeyEnvVar] = apiKey!;
            }
        }

        var (code, stdout, stderr) = await RunCaptureAsync(psi, null, ct);
        var json = JsonUtil.TryExtract(stdout, '{');
        ModelCatalogResponse? response = null;
        if (json != null)
        {
            try
            {
                response = JsonSerializer.Deserialize<ModelCatalogResponse>(json);
            }
            catch
            {
                response = null;
            }
        }

        if (code != 0 || response?.Error != null)
        {
            var statusPart = response?.Status is int status ? $"（HTTP {status}）" : string.Empty;
            var message = response?.Error ?? FirstLine(stderr, stdout);
            throw new InvalidOperationException($"拉取模型失败{statusPart}：{message}");
        }

        return response?.Models ?? new List<ModelInfo>();
    }

    /// <summary>把失败请求的完整 stderr/stdout 落盘（与 request.json 同目录、同名 .error.log）。</summary>
    private static void TryWriteErrorLog(string path, string stderr, string stdout)
    {
        try
        {
            var text = "== stderr ==\n" + (stderr ?? string.Empty)
                + "\n== stdout ==\n" + (stdout ?? string.Empty);
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }
        catch
        {
            // 诊断日志写不进去也不能掩盖原始错误。
        }
    }

    private static string TruncateTail(string text, int maxChars)
    {
        var trimmed = (text ?? string.Empty).Trim();
        return trimmed.Length <= maxChars ? trimmed : "…" + trimmed[^maxChars..];
    }

    /// <summary>
    /// 体检本地仓库：路径存在且是有效的 git 工作树（worktree 也算）。
    /// </summary>
    public (bool ok, string detail) CheckRepo(string repo)
    {
        if (!Directory.Exists(repo))
        {
            return (false, "路径不存在：" + repo);
        }

        var gitExe = FindGitExecutable();
        if (gitExe == null)
        {
            return (false, "找不到 git 可执行文件");
        }

        var psi = new ProcessStartInfo
        {
            FileName = gitExe,
            Arguments = $"-C \"{repo}\" rev-parse --is-inside-work-tree",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        using var process = Process.Start(psi);
        if (process == null)
        {
            return (false, "git 进程启动失败");
        }

        var output = process.StandardOutput.ReadToEnd().Trim();
        var err = process.StandardError.ReadToEnd().Trim();
        process.WaitForExit(10_000);
        if (process.ExitCode != 0)
        {
            return (false, "rev-parse 失败：" + err);
        }

        return (string.Equals(output, "true", StringComparison.OrdinalIgnoreCase),
            output == "true" ? "git 工作树有效" : "不是 git 工作树：" + output);
    }

    /// <summary>模型 spec 缺少 @effort 时补 @max，禁止因缺省而降低模型能力。</summary>
    private static string EnsureEffortSuffix(string spec)
        => spec.Contains('@') ? spec : spec + "@max";

    /// <summary>
    /// 按拆分粒度追加 --triage-model / --vet-model，复用 --model 的 baseSpec 与 effort。
    /// forceReview 为 true 时强制跳过 triage：不传 --triage-model，但 --vet-model 仍按粒度保留。
    /// </summary>
    private static void AppendSplitModels(
        string model, string? effort, string splitGranularity, bool forceReview, ProcessStartInfo psi)
    {
        var at = model.IndexOf('@');
        var baseSpec = at >= 0 ? model.Substring(0, at) : model;
        // effort 由 QualityProfile 决定；为空表示模型无可用档位，split spec 不带 @ 后缀。
        var splitModel = string.IsNullOrEmpty(effort) ? baseSpec : baseSpec + "@" + effort;

        switch (splitGranularity)
        {
            case "off":
                break;
            case "triage":
                if (!forceReview)
                {
                    psi.ArgumentList.Add("--triage-model");
                    psi.ArgumentList.Add(splitModel);
                }

                break;
            default:
                // triage-vet 及未知值统一按 triage-vet 处理。
                if (!forceReview)
                {
                    psi.ArgumentList.Add("--triage-model");
                    psi.ArgumentList.Add(splitModel);
                }

                psi.ArgumentList.Add("--vet-model");
                psi.ArgumentList.Add(splitModel);
                break;
        }
    }

    private static string? FindGitExecutable()
    {
        var candidates = new List<string>();
        var vsRoot = @"C:\Program Files\Microsoft Visual Studio";
        if (Directory.Exists(vsRoot))
        {
            foreach (var vs in Directory.GetDirectories(vsRoot))
            {
                foreach (var edition in Directory.GetDirectories(vs))
                {
                    candidates.Add(Path.Combine(
                        edition,
                        "Common7", "IDE", "CommonExtensions", "Microsoft", "TeamFoundation",
                        "Team Explorer", "Git", "cmd", "git.exe"));
                }
            }
        }

        candidates.Add(@"C:\Program Files\Git\ucrt64\bin\git.exe");
        candidates.Add(@"C:\Program Files\Git\cmd\git.exe");
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private ProcessStartInfo BuildPsi()
    {
        var psi = new ProcessStartInfo
        {
            FileName = PythonPath,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = WorkspaceRoot,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
        };

        // 强制 Python 以 UTF-8 处理 stdio，避免中文 locale 下解码错位。
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["FAIRIES_CACHE_DIR"] = Path.Combine(WorkspaceRoot, "t", "fairies-local", "cache");

        // 本机 git 默认不在 PATH，补上（与 run-local-review.ps1 一致）。
        const string gitCmd = @"C:\Program Files\Git\cmd";
        if (Directory.Exists(gitCmd))
        {
            var path = psi.Environment.TryGetValue("PATH", out var p) && !string.IsNullOrEmpty(p)
                ? p
                : (Environment.GetEnvironmentVariable("PATH") ?? string.Empty);
            if (!path.Split(';').Contains(gitCmd, StringComparer.OrdinalIgnoreCase))
            {
                psi.Environment["PATH"] = gitCmd + ";" + path;
            }
        }

        var gitExe = FindGitExecutable();
        if (gitExe != null)
        {
            psi.Environment["GIT_EXE"] = gitExe;
        }

        return psi;
    }

    private static async Task<(int code, string stdout, string stderr)> RunCaptureAsync(
        ProcessStartInfo psi, string? stdinText, CancellationToken ct)
    {
        using var proc = new Process { StartInfo = psi };
        using var reg = ct.Register(() => TryKill(proc));
        if (!proc.Start())
        {
            throw new InvalidOperationException("无法启动 Python 进程（Start 返回 false）。");
        }

        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();

        if (!string.IsNullOrEmpty(stdinText))
        {
            await proc.StandardInput.WriteAsync(stdinText);
        }

        proc.StandardInput.Close();

        try
        {
            await proc.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            TryKill(proc);
            throw;
        }

        return (proc.ExitCode, await outTask, await errTask);
    }

    private static void TryKill(Process proc)
    {
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // 进程可能已退出，忽略。
        }
    }

    private static string FirstLine(params string[] texts)
    {
        foreach (var t in texts)
        {
            if (string.IsNullOrWhiteSpace(t))
            {
                continue;
            }

            var s = t.Trim();
            var idx = s.IndexOf('\n');
            return idx > 0 ? s.Substring(0, idx).Trim() : s;
        }

        return "(无输出)";
    }
}