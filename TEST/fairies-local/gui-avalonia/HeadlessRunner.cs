using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace FairiesLocalGui.Avalonia;

/// <summary>
/// <c>--headless</c> 入口：完全不创建 Avalonia 窗口，直接对指定 PR 跑一次 Fairies 本地审查，
/// 输出 <c>verdict.json</c> / <c>result.json</c> 并返回语义化退出码，供其他 agent 调用。
/// </summary>
public static class HeadlessRunner
{
    /// <summary>退出码：0=ok/dry_run，2=partial，3=no_verdict，4=config，5=runtime。</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        TryAttachConsole();

        HeadlessOptions options;
        try
        {
            options = ParseArgs(args);
        }
        catch (ConfigException ex)
        {
            SafeWriteStderr("[headless] 配置错误：" + ex.Message);
            return 4;
        }

        if (options.Help)
        {
            SafeWriteStdout(HelpText);
            return 0;
        }

        if (options.ListModels || options.Check)
        {
            // --list-models / --check 是轻量运维入口：不要求 --repo/--pr/--model。
            var svc = new BackendService();
            var keyEnv = options.ApiKeyEnv ?? DefaultKeyEnv(options.ApiKind);
            var key = !string.IsNullOrEmpty(options.ApiKey)
                ? options.ApiKey
                : Environment.GetEnvironmentVariable(keyEnv);
            return options.ListModels
                ? await RunListModelsAsync(svc, options, keyEnv, key)
                : await RunCheckAsync(svc, options, keyEnv, key);
        }

        string? outDir = null;
        try
        {
            var service = new BackendService();

            var runDir = Path.GetFullPath(options.Out ?? Path.Combine(
                service.ReviewsDir,
                string.Format(CultureInfo.InvariantCulture, "headless-{0:yyyyMMdd-HHmmss}-pr{1}", DateTime.Now, options.Pr)));
            outDir = runDir;
            Directory.CreateDirectory(runDir);

            Validate(options);

            var ct = CancellationToken.None;
            var keyEnv = options.ApiKeyEnv ?? DefaultKeyEnv(options.ApiKind);
            var key = !string.IsNullOrEmpty(options.ApiKey)
                ? options.ApiKey
                : Environment.GetEnvironmentVariable(keyEnv);

            var (prefix, modelId, specEffort) = ParseModelSpec(options.Model, options.ApiKind);

            ModelInfo? modelInfo = null;
            List<ModelInfo>? models = null;
            try
            {
                models = await service.FetchModelsAsync(prefix, options.BaseUrl, key, keyEnv, ct);
            }
            catch (Exception ex)
            {
                if (!options.DryRun)
                {
                    throw;
                }

                SafeWriteStderr("[headless] 警告：模型查询失败，使用默认质量参数继续（dry-run）：" + ex.Message);
            }

            if (models != null)
            {
                modelInfo = models.FirstOrDefault(m =>
                    string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase));
                if (modelInfo == null)
                {
                    var sample = string.Join(", ", models.Take(10).Select(m => m.Id));
                    throw new ConfigException(
                        $"模型 '{modelId}' 不在 provider '{prefix}' 的列表中。前 10 个 id：{sample}");
                }
            }

            var quality = QualityResolver.ResolveQuality(modelInfo);
            if (!string.IsNullOrEmpty(specEffort))
            {
                quality = quality with { Effort = specEffort };
            }

            if (!string.IsNullOrEmpty(options.Effort))
            {
                quality = quality with { Effort = options.Effort };
            }

            Log(string.Format(CultureInfo.InvariantCulture,
                "PR #{0} repo={1} out={2}", options.Pr, options.Repo, runDir));
            Log("质量参数：" + quality.Describe());

            var requestPath = Path.Combine(runDir, "request.json");
            await service.GenerateRequestAsync(
                options.Repo, options.Pr, options.Author, options.ForgeRepo, requestPath, ct);

            if (options.DryRun)
            {
                var dry = new
                {
                    status = "dry_run",
                    runDir,
                    verdictPath = (string?)null,
                    classification = (string?)null,
                    segments = new { total = 0, failed = 0 },
                    failedSegments = Array.Empty<string>(),
                    error = (string?)null,
                    requestPath,
                    quality = QualityToObject(quality),
                };
                WriteResult(runDir, dry);
                return 0;
            }

            var patch = ReadPatch(requestPath);
            var segments = options.Segment
                ? ReviewSplitter.Split(patch, options.SegmentFiles, options.SegmentBytes)
                : ReviewSplitter.Split(patch, int.MaxValue, int.MaxValue);
            if (segments.Count == 0)
            {
                segments.Add(new ReviewSegment { Index = 0, Patch = patch });
            }

            var single = segments.Count <= 1;
            Log(string.Format(CultureInfo.InvariantCulture, "分段模式：{0}，共 {1} 段",
                options.Segment ? "on" : "off", segments.Count));

            var modelSpec = quality.ModelSpecWithEffort($"{prefix}:{modelId}");
            var env = BuildEnv(options.ApiKind, options.BaseUrl, keyEnv, key);

            var successes = new List<(int Index, Verdict Verdict)>();
            var failedLabels = new List<string>();
            var total = segments.Count;

            for (var i = 0; i < total; i++)
            {
                var segment = segments[i];
                var label = (i + 1).ToString("D2", CultureInfo.InvariantCulture);
                var segDir = Path.Combine(runDir, "seg-" + label);
                Directory.CreateDirectory(segDir);

                var segRequest = Path.Combine(segDir, "request.json");
                if (single)
                {
                    File.Copy(requestPath, segRequest, overwrite: true);
                }
                else
                {
                    WriteSegmentRequest(requestPath, segment, segDir);
                }

                var worksetPath = Path.Combine(segDir, "workset.json");
                BackendService.EnsureWorksetFile(worksetPath);

                Log(string.Format(CultureInfo.InvariantCulture,
                    "开始分段 {0}/{1}：{2} 个文件 → {3}", i + 1, total, segment.Files.Count, segDir));

                int code;
                string stdout;
                try
                {
                    (code, stdout) = await service.RunReviewAsync(
                        options.Repo,
                        modelSpec,
                        null,
                        segRequest,
                        worksetPath,
                        options.ServiceTier,
                        options.Stream,
                        "triage-vet",
                        options.ForceReview,
                        quality,
                        null,
                        null,
                        env,
                        Log,
                        ct,
                        options.TimeoutSeconds);
                }
                catch (Exception ex)
                {
                    failedLabels.Add(label);
                    Log(string.Format(CultureInfo.InvariantCulture, "分段 {0} 调用异常：{1}", label, ex.Message));
                    continue;
                }

                File.WriteAllText(Path.Combine(segDir, "stdout.log"), stdout, new UTF8Encoding(false));

                var verdictJson = JsonUtil.TryExtract(stdout, '{');
                if (verdictJson != null)
                {
                    File.WriteAllText(Path.Combine(segDir, "verdict.json"),
                        verdictJson.Trim() + Environment.NewLine, new UTF8Encoding(false));
                }

                Verdict? verdict = null;
                if (verdictJson != null)
                {
                    try
                    {
                        verdict = JsonSerializer.Deserialize<Verdict>(verdictJson);
                    }
                    catch
                    {
                        verdict = null;
                    }
                }

                var ok = code == 0 && verdict != null && !string.IsNullOrWhiteSpace(verdict.Classification);
                if (ok)
                {
                    successes.Add((i + 1, verdict!));
                    Log(string.Format(CultureInfo.InvariantCulture, "分段 {0} 成功：{1}", label, verdict!.Classification));
                }
                else
                {
                    failedLabels.Add(label);
                    Log(string.Format(CultureInfo.InvariantCulture, "分段 {0} 失败：exit={1} verdict={2}",
                        label, code, verdict?.Classification ?? "(无法解析)"));
                }
            }

            var verdictPath = Path.Combine(runDir, "verdict.json");
            string status;
            string classification;

            if (failedLabels.Count == 0)
            {
                var bestRank = -1;
                var bestClass = "skip";
                var messages = new List<string>();
                foreach (var (index, verdict) in successes)
                {
                    var rank = VerdictRank(verdict.Classification);
                    if (rank > bestRank)
                    {
                        bestRank = rank;
                        bestClass = string.IsNullOrWhiteSpace(verdict.Classification)
                            ? "skip"
                            : verdict.Classification!;
                    }

                    var msg = verdict.Message?.Trim();
                    if (string.IsNullOrEmpty(msg) || msg == "placeholder")
                    {
                        msg = $"(第 {index} 段无内容)";
                    }

                    messages.Add(msg ?? string.Empty);
                }

                classification = bestClass;
                WriteJsonFile(verdictPath, new { classification, message = BuildSegmentSummary(messages) });
                status = "ok";
            }
            else if (failedLabels.Count == total)
            {
                classification = "reply_no_verdict";
                WriteJsonFile(verdictPath, new
                {
                    classification,
                    message = $"全部 {total} 个分段审查失败（失败段：{string.Join(", ", failedLabels)}）",
                });
                status = "no_verdict";
            }
            else
            {
                classification = "partial";
                var messages = successes.Select(s =>
                {
                    var msg = s.Verdict.Message?.Trim();
                    return string.IsNullOrEmpty(msg) || msg == "placeholder"
                        ? $"(第 {s.Index} 段无内容)"
                        : msg;
                }).ToList();
                WriteJsonFile(verdictPath, new
                {
                    classification,
                    partial = true,
                    failedSegments = failedLabels.ToArray(),
                    message = $"⚠️ 失败段：{failedLabels.Count}/{total}（可断点重试）\n\n" + BuildSegmentSummary(messages),
                });
                status = "partial";
            }

            var result = new
            {
                status,
                runDir,
                verdictPath = (string?)verdictPath,
                classification,
                segments = new { total, failed = failedLabels.Count },
                failedSegments = failedLabels.ToArray(),
                error = (string?)null,
            };
            WriteResult(runDir, result);

            return status switch
            {
                "ok" => 0,
                "partial" => 2,
                _ => 3,
            };
        }
        catch (ConfigException ex)
        {
            SafeWriteStderr("[headless] 配置错误：" + ex.Message);
            WriteErrorResult(outDir, ex.Message);
            return 4;
        }
        catch (Exception ex)
        {
            SafeWriteStderr("[headless] 运行错误：" + ex.Message);
            WriteErrorResult(outDir, ex.Message);
            return 5;
        }
    }

    private static async Task<int> RunListModelsAsync(
        BackendService service, HeadlessOptions o, string? keyEnv, string? key)
    {
        try
        {
            var models = await service.FetchModelsAsync(
                PrefixFor(o.ApiKind), o.BaseUrl, key, keyEnv ?? DefaultKeyEnv(o.ApiKind),
                CancellationToken.None);
            var payload = new
            {
                provider = PrefixFor(o.ApiKind),
                baseUrl = o.BaseUrl,
                count = models.Count,
                models = models.OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase).Select(m => new
                {
                    m.Id,
                    m.DisplayName,
                    m.ContextLength,
                    m.MaxOutputTokens,
                    m.ReasoningLevels,
                }).ToArray(),
            };
            Console.WriteLine(JsonSerializer.Serialize(payload, JsonOpts));
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { error = ex.Message }, JsonOpts));
            return 4;
        }
    }

    private static async Task<int> RunCheckAsync(
        BackendService service, HeadlessOptions o, string? keyEnv, string? key)
    {
        var checks = new List<object>();
        var ok = true;
        List<ModelInfo> models = new();

        try
        {
            models = await service.FetchModelsAsync(
                PrefixFor(o.ApiKind), o.BaseUrl, key, keyEnv ?? DefaultKeyEnv(o.ApiKind),
                CancellationToken.None);
            checks.Add(new { name = "gateway", ok = true, detail = $"{o.BaseUrl} → {models.Count} 个模型" });
        }
        catch (Exception ex)
        {
            ok = false;
            checks.Add(new { name = "gateway", ok = false, detail = ex.Message });
        }

        if (!string.IsNullOrWhiteSpace(o.Repo))
        {
            var (repoOk, repoDetail) = service.CheckRepo(o.Repo);
            if (!repoOk)
            {
                ok = false;
            }

            checks.Add(new { name = "repo", ok = repoOk, detail = repoDetail });
        }

        var venvOk = File.Exists(service.PythonPath);
        if (!venvOk)
        {
            ok = false;
        }

        checks.Add(new { name = "venv", ok = venvOk, detail = venvOk ? service.PythonPath : "venv python 不存在" });

        if (!string.IsNullOrWhiteSpace(o.Model))
        {
            var parsed = ParseModelSpec(o.Model, o.ApiKind);
            var found = models.FirstOrDefault(m =>
                string.Equals(m.Id, parsed.ModelId, StringComparison.OrdinalIgnoreCase));
            if (found == null)
            {
                ok = false;
            }

            checks.Add(new
            {
                name = "model",
                ok = found != null,
                detail = found != null
                    ? $"{parsed.ModelId} 在 /models 列表中"
                    : $"{parsed.ModelId} 不在 /models 列表中",
            });
        }

        var payload = new { status = ok ? "ok" : "error", checks };
        Console.WriteLine(JsonSerializer.Serialize(payload, JsonOpts));
        return ok ? 0 : 4;
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private static void Validate(HeadlessOptions o)
    {
        if (string.IsNullOrWhiteSpace(o.Repo))
        {
            throw new ConfigException("缺少 --repo。");
        }

        if (!Directory.Exists(o.Repo))
        {
            throw new ConfigException("--repo 路径不存在：" + o.Repo);
        }

        if (o.Pr <= 0)
        {
            throw new ConfigException("缺少或非法 --pr。");
        }

        if (string.IsNullOrWhiteSpace(o.Model))
        {
            throw new ConfigException("缺少 --model。");
        }
    }

    private static (string Prefix, string ModelId, string? Effort) ParseModelSpec(string raw, ApiKind kind)
    {
        var spec = raw.Trim();
        string? effort = null;
        var at = spec.IndexOf('@');
        if (at >= 0)
        {
            effort = spec[(at + 1)..].Trim();
            spec = spec[..at];
        }

        string? prefix = null;
        string modelId;
        var colon = spec.IndexOf(':');
        if (colon >= 0)
        {
            prefix = spec[..colon].Trim();
            modelId = spec[(colon + 1)..].Trim();
        }
        else
        {
            modelId = spec;
        }

        if (string.IsNullOrEmpty(prefix))
        {
            prefix = PrefixFor(kind);
        }

        if (string.IsNullOrEmpty(modelId))
        {
            throw new ConfigException("--model 缺少模型 id：" + raw);
        }

        return (prefix, modelId, string.IsNullOrEmpty(effort) ? null : effort);
    }

    private static string PrefixFor(ApiKind kind) => kind switch
    {
        ApiKind.Responses => "responses",
        ApiKind.OpenAI => "openai",
        ApiKind.Anthropic => "anthropic",
        ApiKind.Gemini => "gemini",
        _ => "openai",
    };

    private static string DefaultKeyEnv(ApiKind kind) => kind switch
    {
        ApiKind.Anthropic => "ANTHROPIC_API_KEY",
        ApiKind.Gemini => "GEMINI_API_KEY",
        _ => "OPENAI_API_KEY",
    };

    private static string? BaseUrlEnvFor(ApiKind kind) => kind switch
    {
        ApiKind.OpenAI or ApiKind.Responses => "OPENAI_BASE_URL",
        _ => null,
    };

    private static Dictionary<string, string> BuildEnv(ApiKind kind, string baseUrl, string keyEnv, string? key)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        var baseEnv = BaseUrlEnvFor(kind);
        if (baseEnv != null)
        {
            var trimmed = (baseUrl ?? string.Empty).Trim().TrimEnd('/');
            if (trimmed.Length > 0)
            {
                env[baseEnv] = trimmed;
            }
        }

        if (!string.IsNullOrEmpty(key))
        {
            env[keyEnv] = key!;
        }

        return env;
    }

    private static object QualityToObject(QualityProfile q) => new
    {
        maxOutputTokens = q.MaxOutputTokens,
        contextTokens = q.ContextTokens,
        maxBundleBytes = q.MaxBundleBytes,
        maxPatchBytes = q.MaxPatchBytes,
        maxFileBytes = q.MaxFileBytes,
        maxHeaderFileBytes = q.MaxHeaderFileBytes,
        maxSourceFiles = q.MaxSourceFiles,
        effort = q.Effort,
        verbosity = q.Verbosity,
        reasoningSummary = q.ReasoningSummary,
        webSearch = q.WebSearch,
        topP = q.TopP,
    };

    private static string ReadPatch(string requestPath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(requestPath, Encoding.UTF8));
        if (doc.RootElement.TryGetProperty("patch", out var patchElement)
            && patchElement.ValueKind == JsonValueKind.String)
        {
            return patchElement.GetString() ?? string.Empty;
        }

        return string.Empty;
    }

    /// <summary>复制原 request JSON 到段目录，替换 patch 与 changed_files（与 MainWindow.WriteSegmentRequest 一致）。</summary>
    private static void WriteSegmentRequest(string requestPath, ReviewSegment segment, string segDir)
    {
        var json = File.ReadAllText(requestPath, Encoding.UTF8);
        if (JsonNode.Parse(json) is not JsonObject root)
        {
            throw new InvalidOperationException("request.json 不是 JSON 对象：" + requestPath);
        }

        root["patch"] = segment.Patch;
        if (root["pull_request"] is JsonObject pullRequest)
        {
            pullRequest["changed_files"] = segment.Files.Count;
        }

        var target = Path.Combine(segDir, "request.json");
        File.WriteAllText(target, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(false));
    }

    private static string BuildSegmentSummary(List<string> messages)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < messages.Count; i++)
        {
            if (i > 0)
            {
                sb.Append("\n\n---\n\n");
            }

            sb.Append("## Segment ").Append(i + 1).Append("\n\n").Append(messages[i]);
        }

        return sb.ToString();
    }

    /// <summary>分类严重度排序：major &gt; moderate &gt; minor_issues_approve &gt; minor_issues &gt; approve &gt; skip/未知。</summary>
    private static int VerdictRank(string? classification) => classification switch
    {
        "major_issues" => 5,
        "moderate_issues" => 4,
        "minor_issues_approve" => 3,
        "minor_issues" => 2,
        "approve" => 1,
        _ => 0,
    };

    private static void WriteResult(string runDir, object result)
    {
        WriteJsonFile(Path.Combine(runDir, "result.json"), result);
        SafeWriteStdout(JsonSerializer.Serialize(result));
    }

    private static void WriteErrorResult(string? outDir, string message)
    {
        var result = new
        {
            status = "error",
            runDir = outDir ?? string.Empty,
            verdictPath = (string?)null,
            classification = (string?)null,
            segments = new { total = 0, failed = 0 },
            failedSegments = Array.Empty<string>(),
            error = message,
        };

        if (!string.IsNullOrEmpty(outDir))
        {
            try
            {
                Directory.CreateDirectory(outDir!);
                WriteJsonFile(Path.Combine(outDir!, "result.json"), result);
            }
            catch
            {
                // 落盘失败不影响退出码，返回值仍按语义化错误码给出。
            }
        }

        SafeWriteStdout(JsonSerializer.Serialize(result));
    }

    private static void WriteJsonFile(string path, object obj)
    {
        var json = JsonSerializer.Serialize(obj, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json + Environment.NewLine, new UTF8Encoding(false));
    }

    private static void Log(string message) => SafeWriteStderr("[headless] " + message);

    private static void SafeWriteStdout(string text)
    {
        try
        {
            Console.Out.WriteLine(text);
        }
        catch
        {
            // WinExe 无控制台时 stdout 不可写；result.json 为可靠输出。
        }
    }

    private static void SafeWriteStderr(string text)
    {
        try
        {
            Console.Error.WriteLine(text);
        }
        catch
        {
            // 同上。
        }
    }

    private const int ATTACH_PARENT_PROCESS = -1;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    /// <summary>WinExe 默认无控制台；尝试挂到调用方（pwsh）控制台，让 stdout/stderr 尽量可见。</summary>
    private static void TryAttachConsole()
    {
        try
        {
            AttachConsole(ATTACH_PARENT_PROCESS);
        }
        catch
        {
            // 非 Windows 或已无父控制台，忽略。
        }

        try
        {
            var stdout = Console.OpenStandardOutput();
            if (stdout != null)
            {
                Console.SetOut(new StreamWriter(stdout, new UTF8Encoding(false)) { AutoFlush = true });
            }
        }
        catch
        {
            // 无可用标准输出句柄，忽略。
        }

        try
        {
            var stderr = Console.OpenStandardError();
            if (stderr != null)
            {
                Console.SetError(new StreamWriter(stderr, new UTF8Encoding(false)) { AutoFlush = true });
            }
        }
        catch
        {
            // 无可用标准错误句柄，忽略。
        }
    }

    private static HeadlessOptions ParseArgs(string[] args)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var boolFlags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--headless", "--segment", "--no-segment", "--force-review", "--no-force-review",
            "--stream", "--no-stream", "--dry-run", "--list-models", "--check",
        };

        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--headless", "--repo", "--pr", "--author", "--forge-repo", "--model", "--effort",
            "--api-kind", "--base-url", "--api-key-env", "--api-key", "--out", "--segment",
            "--no-segment", "--segment-bytes", "--segment-files", "--force-review", "--no-force-review",
            "--service-tier", "--stream", "--no-stream", "--dry-run", "--timeout-seconds", "--list-models",
            "--check", "--help", "-h",
        };

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.Equals(arg, "-h", StringComparison.OrdinalIgnoreCase)
                || string.Equals(arg, "--help", StringComparison.OrdinalIgnoreCase))
            {
                flags.Add("--help");
                continue;
            }

            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                throw new ConfigException("未知参数：" + arg);
            }

            string name;
            string? inline = null;
            var eq = arg.IndexOf('=');
            if (eq >= 0)
            {
                name = arg[..eq];
                inline = arg[(eq + 1)..];
            }
            else
            {
                name = arg;
            }

            if (!known.Contains(name))
            {
                throw new ConfigException("未知参数：" + name);
            }

            if (boolFlags.Contains(name))
            {
                if (inline != null)
                {
                    throw new ConfigException($"参数 {name} 不接受取值。");
                }

                flags.Add(name);
                continue;
            }

            if (inline != null)
            {
                values[name] = inline;
            }
            else
            {
                if (i + 1 >= args.Length)
                {
                    throw new ConfigException($"参数 {name} 缺少取值。");
                }

                values[name] = args[++i];
            }
        }

        ApiKind kind = ApiKind.Responses;
        var kindRaw = GetOpt(values, "--api-kind");
        if (!string.IsNullOrWhiteSpace(kindRaw)
            && !Enum.TryParse(kindRaw, ignoreCase: true, out kind))
        {
            throw new ConfigException("未知 --api-kind：" + kindRaw);
        }

        return new HeadlessOptions
        {
            Help = flags.Contains("--help"),
            Repo = GetString(values, "--repo", string.Empty),
            Pr = GetInt(values, "--pr", 0),
            Author = GetString(values, "--author", "luoye-cpu"),
            ForgeRepo = GetString(values, "--forge-repo", "FFmpeg/FFmpeg"),
            Model = GetString(values, "--model", string.Empty),
            Effort = GetOpt(values, "--effort"),
            ApiKind = kind,
            BaseUrl = GetString(values, "--base-url", "http://127.0.0.1:7777/v1"),
            ApiKeyEnv = GetOpt(values, "--api-key-env"),
            ApiKey = GetOpt(values, "--api-key"),
            Out = GetOpt(values, "--out"),
            Segment = !flags.Contains("--no-segment"),
            SegmentBytes = GetInt(values, "--segment-bytes", 120_000),
            SegmentFiles = GetInt(values, "--segment-files", 10),
            ForceReview = !flags.Contains("--no-force-review"),
            ServiceTier = GetString(values, "--service-tier", "default"),
            Stream = !flags.Contains("--no-stream"),
            DryRun = flags.Contains("--dry-run"),
            ListModels = flags.Contains("--list-models"),
            Check = flags.Contains("--check"),
            TimeoutSeconds = GetIntOpt(values, "--timeout-seconds"),
        };
    }

    private static string GetString(Dictionary<string, string?> values, string name, string fallback)
        => values.TryGetValue(name, out var v) && v != null ? v : fallback;

    private static string? GetOpt(Dictionary<string, string?> values, string name)
        => values.TryGetValue(name, out var v) ? v : null;

    private static int GetInt(Dictionary<string, string?> values, string name, int fallback)
    {
        if (values.TryGetValue(name, out var v) && v != null)
        {
            if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
            {
                return n;
            }

            throw new ConfigException($"参数 {name} 需要整数：{v}");
        }

        return fallback;
    }

    private static int? GetIntOpt(Dictionary<string, string?> values, string name)
    {
        if (values.TryGetValue(name, out var v) && v != null)
        {
            if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
            {
                return n;
            }

            throw new ConfigException($"参数 {name} 需要整数：{v}");
        }

        return null;
    }

    private sealed class HeadlessOptions
    {
        public bool Help { get; init; }
        public string Repo { get; init; } = string.Empty;
        public int Pr { get; init; }
        public string Author { get; init; } = "luoye-cpu";
        public string ForgeRepo { get; init; } = "FFmpeg/FFmpeg";
        public string Model { get; init; } = string.Empty;
        public string? Effort { get; init; }
        public ApiKind ApiKind { get; init; } = ApiKind.Responses;
        public string BaseUrl { get; init; } = "http://127.0.0.1:7777/v1";
        public string? ApiKeyEnv { get; init; }
        public string? ApiKey { get; init; }
        public string? Out { get; init; }
        public bool Segment { get; init; } = true;
        public int SegmentBytes { get; init; } = 120_000;
        public int SegmentFiles { get; init; } = 10;
        public bool ForceReview { get; init; } = true;
        public string ServiceTier { get; init; } = "default";
        public bool Stream { get; init; } = true;
        public bool DryRun { get; init; }
        public bool ListModels { get; init; }
        public bool Check { get; init; }
        public int? TimeoutSeconds { get; init; }
    }

    private sealed class ConfigException : Exception
    {
        public ConfigException(string message) : base(message)
        {
        }
    }

    private const string HelpText = """
Fairies Local GUI --headless（不显示窗口，直接对指定 PR 做本地审查）

用法：
  FairiesLocalGui.Avalonia.exe --headless --repo <path> --pr <n> --model <provider:model[@effort]> [选项]

必填：
  --repo <path>                 FFmpeg 仓库路径（--repo-root 上下文）
  --pr <n>                      要审查的 PR 编号
  --model <provider:model>      模型，例如 responses:raccoon/sn-deepseek-v4-1-flash-1017，可带 @effort

可选：
  --author <name>               默认 luoye-cpu
  --forge-repo <owner/repo>     默认 FFmpeg/FFmpeg
  --effort <level>              覆盖模型自动推导的最高档（如 max / high / medium）
  --api-kind <kind>             Responses | Anthropic | Gemini | OpenAI | SystemOne（默认 Responses）
  --base-url <url>              默认 http://127.0.0.1:7777/v1
  --api-key-env <NAME>          默认按 api-kind：Responses/OpenAI→OPENAI_API_KEY，
                                Anthropic→ANTHROPIC_API_KEY，Gemini→GEMINI_API_KEY
  --api-key <KEY>               可选，直接给 API key（优先于 --api-key-env）
  --out <dir>                   输出目录，默认 <ReviewsDir>/headless-yyyyMMdd-HHmmss-prN
  --segment                     启用分段（默认开启）
  --no-segment                  关闭分段
  --segment-bytes <n>           每段字节上限，默认 120000
  --segment-files <n>           每段文件数上限，默认 10
  --force-review                强制审查（默认开启）
  --no-force-review             关闭强制审查
  --service-tier <tier>         Fairies service tier，默认 default
  --stream                      流式输出（默认开启）
  --no-stream                   关闭流式输出
  --dry-run                     只生成 request.json（不调用审查 API）
  --timeout-seconds <n>         传给 --openai-timeout-seconds
  --list-models                拉取 provider 模型列表（JSON 输出；不需要 --repo/--pr）
  --check                      体检网关/仓库/venv/模型（JSON 输出，配合 --repo/--model）
  --help, -h                    显示本帮助

输出：
  <out>/request.json            生成的审查 request
  <out>/verdict.json            汇总 verdict（classification / message）
  <out>/result.json             机器可读结果（status / runDir / verdictPath / classification / segments / error）
  <out>/seg-XX/*                每段 request / stdout.log / verdict.json

退出码：
  0  成功（ok / dry_run）
  2  部分成功（partial）
  3  无有效 verdict（no_verdict）
  4  配置错误（config）
  5  运行时错误（runtime）
""";
}