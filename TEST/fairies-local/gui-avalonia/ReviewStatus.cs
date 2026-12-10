using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace FairiesLocalGui.Avalonia;

/// <summary>审查子进程在 workset 文件中记录到的阶段，映射为 UI 展示用的离散阶段。</summary>
public enum ReviewPhase
{
    Idle,
    Queued,
    Preparing,
    Triaging,
    Reviewing,
    Combining,
    Vetting,
    Done,
    Failed,
    Cancelled,
}

/// <summary>
/// 一次 workset 文件读取的结果。<see cref="ParseOk"/> 为 false 表示文件缺失、不可读或不是 JSON 对象；
/// 此时 <see cref="Stage"/> 沿用上次读取到的非空阶段，其余字段保持默认值。
/// </summary>
public sealed record WorksetSnapshot(
    string? Stage,
    bool StageRunning,
    IReadOnlyList<string> ReviewerProgress,
    bool? HoldForHumanInspection,
    bool ParseOk,
    DateTime ReadAtUtc);

/// <summary>
/// 后台定时轮询 workset 文件并通过 <see cref="Updated"/> 抛给订阅者。
/// 轮询线程从不抛出异常；文件缺失或损坏时发出 <see cref="WorksetSnapshot.ParseOk"/> 为 false 的快照并沿用上次非空阶段。
/// </summary>
public sealed class WorksetWatcher : IDisposable
{
    // 防止调用方传入零/负间隔导致 Timer 空转，把忙等降级为可接受的轮询频率。
    private static readonly TimeSpan MinimumInterval = TimeSpan.FromMilliseconds(50);

    private readonly string _worksetPath;
    private readonly TimeSpan _interval;
    private readonly object _stateLock = new();

    private Timer? _timer;
    private string? _lastStage;
    private bool _started;
    private bool _disposed;

    public WorksetWatcher(string worksetPath, TimeSpan interval)
    {
        _worksetPath = worksetPath ?? throw new ArgumentNullException(nameof(worksetPath));
        _interval = interval < MinimumInterval ? MinimumInterval : interval;
    }

    /// <summary>在后台线程触发；订阅者负责切回 UI 线程再改控件。</summary>
    public event Action<WorksetSnapshot>? Updated;

    /// <summary>启动轮询；重复调用为无操作。</summary>
    public void Start()
    {
        lock (_stateLock)
        {
            if (_disposed || _started)
            {
                return;
            }

            _started = true;
            _timer ??= new Timer(_ => Poll(), null, Timeout.Infinite, Timeout.Infinite);
            _timer.Change(_interval, _interval);
        }
    }

    /// <summary>停止轮询；可在 <see cref="Start"/> 后再次启动。</summary>
    public void Stop()
    {
        lock (_stateLock)
        {
            _started = false;
            _timer?.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    /// <summary>幂等：停止并释放定时器，重复调用无副作用。</summary>
    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _started = false;
            _timer?.Change(Timeout.Infinite, Timeout.Infinite);
            _timer?.Dispose();
            _timer = null;
        }
    }

    private void Poll()
    {
        WorksetSnapshot snapshot;
        try
        {
            snapshot = ReadSnapshot();
        }
        catch
        {
            // 读取路径被并发替换等原因抛出的意外异常也只降级本次轮询，绝不打断后台线程。
            return;
        }

        try
        {
            Updated?.Invoke(snapshot);
        }
        catch
        {
            // 订阅者的异常不能污染轮询线程；由其自行处理 UI 层错误。
        }
    }

    private WorksetSnapshot ReadSnapshot()
    {
        var readAt = DateTime.UtcNow;
        try
        {
            var text = File.ReadAllText(_worksetPath);
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                var root = document.RootElement;
                var stage = ReadStage(root);
                if (stage is not null)
                {
                    _lastStage = stage;
                }

                return new WorksetSnapshot(
                    stage,
                    ReadBool(root, "stage_running") ?? false,
                    ReadReviewerProgress(root),
                    ReadHoldForHumanInspection(root),
                    true,
                    readAt);
            }
        }
        catch (Exception)
        {
            // 文件缺失、不可读、内容不是合法 JSON 等任何失败都走降级路径。
        }

        return new WorksetSnapshot(
            _lastStage,
            false,
            Array.Empty<string>(),
            null,
            false,
            readAt);
    }

    private static string? ReadStage(JsonElement root)
    {
        if (!root.TryGetProperty("stage", out var element)
            || element.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var stage = element.GetString()?.Trim();
        return string.IsNullOrEmpty(stage) ? null : stage;
    }

    private static bool? ReadBool(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element))
        {
            return null;
        }

        return element.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }

    private static IReadOnlyList<string> ReadReviewerProgress(JsonElement root)
    {
        if (!root.TryGetProperty("reviewer_progress", out var element)
            || element.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        var states = new List<string>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var state = item.GetString();
            if (!string.IsNullOrEmpty(state))
            {
                states.Add(state);
            }
        }

        return states;
    }

    private static bool? ReadHoldForHumanInspection(JsonElement root)
    {
        // wrapper 把复核结论写成 {"vetting": {"hold_for_human_inspection": bool, ...}}。
        return root.TryGetProperty("vetting", out var vetting)
               && vetting.ValueKind == JsonValueKind.Object
            ? ReadBool(vetting, "hold_for_human_inspection")
            : null;
    }
}

/// <summary>把 workset 快照映射为 <see cref="ReviewPhase"/> 与审查进度明细。</summary>
public static class ReviewPhaseMap
{
    public static ReviewPhase FromWorkset(WorksetSnapshot snapshot, bool processRunning)
    {
        var stage = snapshot.Stage;
        if (string.IsNullOrWhiteSpace(stage))
        {
            return processRunning ? ReviewPhase.Preparing : ReviewPhase.Idle;
        }

        return stage.Trim().ToLowerInvariant() switch
        {
            "triage" => ReviewPhase.Triaging,
            "review" => ReviewPhase.Reviewing,
            "combine" => ReviewPhase.Combining,
            "vet" => ReviewPhase.Vetting,
            _ => ReviewPhase.Preparing,
        };
    }

    /// <summary>
    /// 把 workset 快照映射为 0..100 的阶段百分比：
    /// 空闲 0 / 排队 2 / 准备 10 / 预筛 20 / 审查 40–70（按 reviewer 进度）/ 综合 80 / 复核 90 / 终态 100。
    /// </summary>
    public static int Percent(WorksetSnapshot snapshot)
    {
        var percent = ResolvePhase(snapshot) switch
        {
            ReviewPhase.Idle => 0,
            ReviewPhase.Queued => 2,
            ReviewPhase.Preparing => 10,
            ReviewPhase.Triaging => 20,
            ReviewPhase.Reviewing => 40 + (int)(30 * ReviewingRatio(snapshot)),
            ReviewPhase.Combining => 80,
            ReviewPhase.Vetting => 90,
            ReviewPhase.Done => 100,
            ReviewPhase.Failed => 100,
            ReviewPhase.Cancelled => 100,
            _ => 0,
        };

        return Math.Clamp(percent, 0, 100);
    }

    private static ReviewPhase ResolvePhase(WorksetSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot.Stage))
        {
            // 文件缺失/不可读视为空闲；文件存在但阶段尚未写入视为准备中。
            return snapshot.ParseOk ? ReviewPhase.Preparing : ReviewPhase.Idle;
        }

        return snapshot.Stage.Trim().ToLowerInvariant() switch
        {
            "queued" => ReviewPhase.Queued,
            "preparing" => ReviewPhase.Preparing,
            "triage" => ReviewPhase.Triaging,
            "review" => ReviewPhase.Reviewing,
            "combine" => ReviewPhase.Combining,
            "vet" => ReviewPhase.Vetting,
            "done" or "complete" or "completed" or "success" => ReviewPhase.Done,
            "failed" or "failure" or "error" => ReviewPhase.Failed,
            "cancelled" or "canceled" => ReviewPhase.Cancelled,
            _ => ReviewPhase.Preparing,
        };
    }

    // reviewer 进度比例：running + done 占总数的比例；无进度时按 0 处理，避免审查阶段停在 40 以下。
    private static double ReviewingRatio(WorksetSnapshot snapshot)
    {
        var total = snapshot.ReviewerProgress.Count;
        if (total <= 0)
        {
            return 0;
        }

        var doneOrRunning = 0;
        foreach (var state in snapshot.ReviewerProgress)
        {
            if (string.Equals(state, "done", StringComparison.Ordinal)
                || string.Equals(state, "running", StringComparison.Ordinal))
            {
                doneOrRunning++;
            }
        }

        return (double)doneOrRunning / total;
    }

    /// <summary>审查阶段的 reviewer 进度，形如 <c>"2/3"</c>；不适用时返回空串（绝不返回 null）。</summary>
    public static string Detail(WorksetSnapshot snapshot)
    {
        if (!string.Equals(snapshot.Stage, "review", StringComparison.Ordinal)
            || snapshot.ReviewerProgress.Count == 0)
        {
            return string.Empty;
        }

        var done = 0;
        var running = 0;
        foreach (var state in snapshot.ReviewerProgress)
        {
            if (string.Equals(state, "done", StringComparison.Ordinal))
            {
                done++;
            }
            else if (string.Equals(state, "running", StringComparison.Ordinal))
            {
                running++;
            }
        }

        return $"{done + running}/{snapshot.ReviewerProgress.Count}";
    }
}