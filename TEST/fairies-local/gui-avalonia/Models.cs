using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;

namespace FairiesLocalGui.Avalonia;

/// <summary>
/// <c>local_pr_review.py --list-prs</c> 输出数组的元素。
/// 映射 GUI 用到的字段，其余未知字段被忽略。字段名与后端契约一致：
/// number/title/state/head_sha/head_ref/base_ref/updated_at/html_url/mergeable/
/// additions/deletions/changed_files/user.login（另保留 author 兼容）。
/// </summary>
public sealed class PrListItem : INotifyPropertyChanged
{
    private string _reviewState = "—";
    private bool _isSelectedForReview;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>该 PR 自己的审查进度，互不影响。</summary>
    [JsonIgnore]
    public string ReviewState
    {
        get => _reviewState;
        set
        {
            if (_reviewState == value)
            {
                return;
            }

            _reviewState = value;
            OnPropertyChanged();
        }
    }

    /// <summary>批量审查勾选状态（不依赖 DataGrid 的 Ctrl/Shift 选择）。</summary>
    [JsonIgnore]
    public bool IsSelectedForReview
    {
        get => _isSelectedForReview;
        set
        {
            if (_isSelectedForReview == value)
            {
                return;
            }

            _isSelectedForReview = value;
            OnPropertyChanged();
        }
    }

    [JsonPropertyName("number")]
    public int Number { get; set; }

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("state")]
    public string? State { get; set; }

    [JsonPropertyName("head_sha")]
    public string? HeadSha { get; set; }

    [JsonPropertyName("head_ref")]
    public string? HeadRef { get; set; }

    [JsonPropertyName("base_ref")]
    public string? BaseRef { get; set; }

    [JsonPropertyName("updated_at")]
    public string? UpdatedAt { get; set; }

    [JsonPropertyName("html_url")]
    public string? HtmlUrl { get; set; }

    [JsonPropertyName("mergeable")]
    public bool? Mergeable { get; set; }

    [JsonPropertyName("draft")]
    public bool Draft { get; set; }

    [JsonPropertyName("user")]
    public PrUser? User { get; set; }

    [JsonPropertyName("author")]
    public string? Author { get; set; }

    [JsonPropertyName("additions")]
    public int? Additions { get; set; }

    [JsonPropertyName("deletions")]
    public int? Deletions { get; set; }

    [JsonPropertyName("changed_files")]
    public int? ChangedFiles { get; set; }

    [JsonIgnore]
    public string HeadShaShort =>
        string.IsNullOrEmpty(HeadSha) ? "" : (HeadSha!.Length <= 10 ? HeadSha! : HeadSha!.Substring(0, 10));

    [JsonIgnore]
    public string AuthorLogin => User?.Login ?? Author ?? "";

    [JsonIgnore]
    public string ChangesDisplay =>
        Additions is null && Deletions is null
            ? "—"
            : $"+{Additions ?? 0} / -{Deletions ?? 0}（{ChangedFiles ?? 0} 个文件）";

    /// <summary>该 PR 是否正在审查，互不影响。</summary>
    [JsonIgnore]
    public bool IsReviewing { get; set; }

    /// <summary>该 PR 独立的日志缓冲。</summary>
    [JsonIgnore]
    public StringBuilder LiveLog { get; } = new();

    /// <summary>该 PR 独立的进度值。</summary>
    [JsonIgnore]
    public double ProgressValue { get; set; }

    /// <summary>该 PR 独立的进度文本。</summary>
    [JsonIgnore]
    public string ProgressText { get; set; } = "";

    /// <summary>该 PR 本次运行的输出目录。</summary>
    [JsonIgnore]
    public string? OutputDir { get; set; }

    /// <summary>该 PR 最近一次生成的 request 路径，供重试使用。</summary>
    [JsonIgnore]
    public string? LastRequestPath { get; set; }

    /// <summary>该 PR 独立的取消源。</summary>
    [JsonIgnore]
    public CancellationTokenSource? Cts { get; set; }

    /// <summary>该 PR 独立的阶段监听器。</summary>
    [JsonIgnore]
    public WorksetWatcher? Watcher { get; set; }

    /// <summary>该 PR 的阶段子进程是否运行中。</summary>
    [JsonIgnore]
    public bool PhaseProcessRunning { get; set; }
}

public sealed class PrUser
{
    [JsonPropertyName("login")]
    public string? Login { get; set; }
}

/// <summary><c>local_review_entry.py</c> stdout 的 verdict JSON。</summary>
public sealed class Verdict
{
    [JsonPropertyName("classification")]
    public string? Classification { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }
}

/// <summary>API 接入类型（OpenAI/Responses/Anthropic/Gemini/System One）。</summary>
public enum ApiKind
{
    OpenAI,
    Responses,
    Anthropic,
    Gemini,
    SystemOne,
}


/// <summary><c>model_catalog.py</c> 输出的单个模型项（富字段由 API 返回提供）。</summary>
public sealed class ModelInfo
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("display_name")]
    public string? DisplayName { get; set; }

    [JsonPropertyName("owned_by")]
    public string? OwnedBy { get; set; }

    [JsonPropertyName("context_length")]
    public long? ContextLength { get; set; }

    [JsonPropertyName("max_input_tokens")]
    public long? MaxInputTokens { get; set; }

    [JsonPropertyName("max_output_tokens")]
    public long? MaxOutputTokens { get; set; }

    [JsonPropertyName("reasoning_levels")]
    public List<string>? ReasoningLevels { get; set; }

    [JsonPropertyName("supported_parameters")]
    public List<string>? SupportedParameters { get; set; }

    [JsonPropertyName("modalities")]
    public string? Modalities { get; set; }

    [JsonPropertyName("tool_call")]
    public bool? ToolCall { get; set; }

    /// <summary>ComboBox 显示文本：有 DisplayName 时「DisplayName · id」，否则 id。</summary>
    [JsonIgnore]
    public string DisplayText =>
        string.IsNullOrEmpty(DisplayName)
            ? (Id ?? string.Empty)
            : (DisplayName == Id ? (Id ?? string.Empty) : $"{DisplayName} · {Id}");

    public override string ToString() => DisplayText;
}

/// <summary><c>model_catalog.py</c> stdout 的完整响应（成功或错误）。</summary>
public sealed class ModelCatalogResponse
{
    [JsonPropertyName("provider")]
    public string? Provider { get; set; }

    [JsonPropertyName("base_url")]
    public string? BaseUrl { get; set; }

    [JsonPropertyName("models")]
    public List<ModelInfo>? Models { get; set; }

    [JsonPropertyName("count")]
    public int? Count { get; set; }

    [JsonPropertyName("fetched_at")]
    public string? FetchedAt { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("status")]
    public int? Status { get; set; }
}