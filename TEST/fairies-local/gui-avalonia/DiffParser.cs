using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FairiesLocalGui.Avalonia;

/// <summary>diff 行类别；<see cref="Meta"/> 收纳无法识别的行。</summary>
public enum DiffLineKind
{
    Context,
    Add,
    Remove,
    HunkHeader,
    Meta,
}

public enum DiffFileStatus
{
    Modified,
    Added,
    Deleted,
    Renamed,
    Binary,
}

public sealed class DiffLine
{
    public int? OldLine { get; init; }
    public int? NewLine { get; init; }
    public DiffLineKind Kind { get; init; }
    public string Text { get; init; } = "";
}

public sealed class DiffFile
{
    public string Path { get; init; } = "";
    public string? OldPath { get; init; }
    public DiffFileStatus Status { get; set; }
    public List<DiffLine> Lines { get; init; } = new();
    public int Additions { get; set; }
    public int Deletions { get; set; }
}

public sealed class PrDetailModel
{
    public int Number { get; init; }
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    public string Author { get; init; } = "";
    public string HtmlUrl { get; init; } = "";
    public string BaseRef { get; init; } = "";
    public string HeadRef { get; init; } = "";
    public int Additions { get; init; }
    public int Deletions { get; init; }
    public int ChangedFiles { get; init; }
    public List<string> Labels { get; init; } = new();
    public List<DiffFile> Files { get; init; } = new();
    public bool Truncated { get; init; }
}

public static class DiffParser
{
    private static readonly Regex HunkPattern = new(
        @"^@@ -(?<old>\d+)(?:,(?<oldCount>\d+))? \+(?<new>\d+)(?:,(?<newCount>\d+))? @@",
        RegexOptions.Compiled);

    /// <summary>
    /// 解析 git unified diff（含 <c>diff --git</c> 文件头或裸 <c>---</c>/<c>+++</c> 块）。
    /// 空输入返回空列表；畸形 hunk 不抛异常，无法识别的行降级为 <see cref="DiffLineKind.Meta"/>。
    /// </summary>
    public static List<DiffFile> Parse(string patch)
    {
        var files = new List<DiffFile>();
        if (string.IsNullOrWhiteSpace(patch))
        {
            return files;
        }

        Builder? current = null;
        int oldLine = 0;
        int newLine = 0;
        int oldRemaining = 0;
        int newRemaining = 0;
        bool inHunk = false;

        using var reader = new StringReader(patch);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                Flush(current, files);
                current = new Builder();
                var (oldPath, newPath) = SplitGitPaths(line.Substring("diff --git ".Length));
                current.OldPath = oldPath;
                current.NewPath = newPath;
                inHunk = false;
                oldRemaining = 0;
                newRemaining = 0;
                continue;
            }

            if (current is null)
            {
                // format-patch 的邮件头（From/Date/Subject）不属于任何文件，忽略。
                if (line.StartsWith("--- ", StringComparison.Ordinal))
                {
                    current = new Builder();
                    ReadHeaderPath(line.Substring(4), out var oldPath, out var oldIsNull);
                    current.OldPath = oldPath;
                    current.OldIsNull = oldIsNull;
                }
                continue;
            }

            if (current.IsBinary)
            {
                // 二进制字面量（literal/delta 段）不进入行视图。
                continue;
            }

            if (inHunk && (oldRemaining > 0 || newRemaining > 0))
            {
                if (line.StartsWith("@@", StringComparison.Ordinal))
                {
                    inHunk = false;
                }
                else
                {
                    char marker = line.Length > 0 ? line[0] : ' ';
                    switch (marker)
                    {
                        case '\\':
                            current.Lines.Add(new DiffLine { Kind = DiffLineKind.Meta, Text = line });
                            continue;
                        case '+':
                            current.Lines.Add(new DiffLine { Kind = DiffLineKind.Add, NewLine = newLine, Text = line.Substring(1) });
                            current.Additions++;
                            newLine++;
                            newRemaining--;
                            continue;
                        case '-':
                            current.Lines.Add(new DiffLine { Kind = DiffLineKind.Remove, OldLine = oldLine, Text = line.Substring(1) });
                            current.Deletions++;
                            oldLine++;
                            oldRemaining--;
                            continue;
                        case ' ':
                            current.Lines.Add(new DiffLine { Kind = DiffLineKind.Context, OldLine = oldLine, NewLine = newLine, Text = line.Substring(1) });
                            oldLine++;
                            newLine++;
                            oldRemaining--;
                            newRemaining--;
                            continue;
                        default:
                            current.Lines.Add(new DiffLine { Kind = DiffLineKind.Meta, Text = line });
                            inHunk = false;
                            continue;
                    }
                }
            }
            else
            {
                inHunk = false;
            }

            if (TryStartHunk(line, ref oldLine, ref newLine, ref oldRemaining, ref newRemaining, current))
            {
                inHunk = true;
                continue;
            }

            if (line.StartsWith("new file mode", StringComparison.Ordinal))
            {
                current.Status = DiffFileStatus.Added;
                continue;
            }

            if (line.StartsWith("deleted file mode", StringComparison.Ordinal))
            {
                current.Status = DiffFileStatus.Deleted;
                continue;
            }

            if (line.StartsWith("rename from ", StringComparison.Ordinal))
            {
                current.OldPath = DecodePath(line.Substring("rename from ".Length));
                current.Status = DiffFileStatus.Renamed;
                continue;
            }

            if (line.StartsWith("copy from ", StringComparison.Ordinal))
            {
                current.OldPath = DecodePath(line.Substring("copy from ".Length));
                current.Status = DiffFileStatus.Renamed;
                continue;
            }

            if (line.StartsWith("rename to ", StringComparison.Ordinal))
            {
                current.NewPath = DecodePath(line.Substring("rename to ".Length));
                current.Status = DiffFileStatus.Renamed;
                continue;
            }

            if (line.StartsWith("copy to ", StringComparison.Ordinal))
            {
                current.NewPath = DecodePath(line.Substring("copy to ".Length));
                current.Status = DiffFileStatus.Renamed;
                continue;
            }

            if (line.StartsWith("Binary files ", StringComparison.Ordinal)
                || line.Equals("GIT binary patch", StringComparison.Ordinal))
            {
                current.IsBinary = true;
                current.Lines.Clear();
                continue;
            }

            if (line.StartsWith("--- ", StringComparison.Ordinal))
            {
                ReadHeaderPath(line.Substring(4), out var oldPath, out var oldIsNull);
                if (oldIsNull)
                {
                    current.OldIsNull = true;
                }
                else if (!string.IsNullOrEmpty(oldPath))
                {
                    current.OldPath = oldPath;
                }
                continue;
            }

            if (line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                ReadHeaderPath(line.Substring(4), out var newPath, out var newIsNull);
                if (newIsNull)
                {
                    current.NewIsNull = true;
                }
                else if (!string.IsNullOrEmpty(newPath))
                {
                    current.NewPath = newPath;
                }
                continue;
            }

            if (IsStructuralMetadata(line))
            {
                continue;
            }

            current.Lines.Add(new DiffLine { Kind = DiffLineKind.Meta, Text = line });
        }

        Flush(current, files);
        return files;
    }

    /// <summary>
    /// 从 <c>request.json</c> 构造详情数据；JSON 无效或缺少 <c>pull_request</c> 对象时返回 null。
    /// </summary>
    public static PrDetailModel? FromRequestJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("pull_request", out var pr)
                || pr.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var labels = new List<string>();
            if (pr.TryGetProperty("labels", out var labelsElement) && labelsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in labelsElement.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        var label = item.GetString();
                        if (!string.IsNullOrEmpty(label))
                        {
                            labels.Add(label!);
                        }
                    }
                }
            }

            var patch = "";
            if (root.TryGetProperty("patch", out var patchElement) && patchElement.ValueKind == JsonValueKind.String)
            {
                patch = patchElement.GetString() ?? "";
            }

            var author = ReadString(pr, "author");
            if (author.Length == 0 && pr.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object)
            {
                author = ReadString(user, "login");
            }

            return new PrDetailModel
            {
                Number = ReadInt(pr, "number"),
                Title = ReadString(pr, "title"),
                Body = ReadString(pr, "body"),
                Author = author,
                HtmlUrl = ReadString(pr, "html_url"),
                BaseRef = ReadString(pr, "base_ref"),
                HeadRef = ReadString(pr, "head_ref"),
                Additions = ReadInt(pr, "additions"),
                Deletions = ReadInt(pr, "deletions"),
                ChangedFiles = ReadInt(pr, "changed_files"),
                Labels = labels,
                Files = Parse(patch),
                Truncated = root.TryGetProperty("patch_truncated", out var truncated)
                    && truncated.ValueKind == JsonValueKind.True,
            };
        }
    }

    private static bool TryStartHunk(
        string line,
        ref int oldLine,
        ref int newLine,
        ref int oldRemaining,
        ref int newRemaining,
        Builder current)
    {
        if (!line.StartsWith("@@", StringComparison.Ordinal))
        {
            return false;
        }

        var match = HunkPattern.Match(line);
        if (!match.Success
            || !int.TryParse(match.Groups["old"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var oldStart)
            || !int.TryParse(match.Groups["new"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var newStart))
        {
            current.Lines.Add(new DiffLine { Kind = DiffLineKind.Meta, Text = line });
            return true;
        }

        oldLine = oldStart;
        newLine = newStart;
        oldRemaining = ReadCount(match.Groups["oldCount"]);
        newRemaining = ReadCount(match.Groups["newCount"]);
        current.Lines.Add(new DiffLine { Kind = DiffLineKind.HunkHeader, Text = line });
        return true;
    }

    private static int ReadCount(Group group)
    {
        if (!group.Success)
        {
            return 1;
        }

        return int.TryParse(group.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : 1;
    }

    private static bool IsStructuralMetadata(string line) =>
        line.StartsWith("index ", StringComparison.Ordinal)
        || line.StartsWith("old mode ", StringComparison.Ordinal)
        || line.StartsWith("new mode ", StringComparison.Ordinal)
        || line.StartsWith("similarity index ", StringComparison.Ordinal)
        || line.StartsWith("dissimilarity index ", StringComparison.Ordinal);

    private static void Flush(Builder? builder, List<DiffFile> files)
    {
        if (builder is null)
        {
            return;
        }

        var status = builder.IsBinary
            ? DiffFileStatus.Binary
            : builder.OldIsNull && !builder.NewIsNull
                ? DiffFileStatus.Added
                : builder.NewIsNull && !builder.OldIsNull
                    ? DiffFileStatus.Deleted
                    : builder.Status;

        var path = status == DiffFileStatus.Deleted
            ? builder.OldPath ?? builder.NewPath ?? ""
            : builder.NewPath ?? builder.OldPath ?? "";
        var oldPath = status is DiffFileStatus.Deleted or DiffFileStatus.Renamed
            ? builder.OldPath ?? builder.NewPath
            : null;

        // Forgejo 的 .patch 是逐 commit 分段的：同一文件可能多次出现 diff --git 头。
        // 归并为一条文件项，段间插入 Meta 分隔行，文件树与 changed_files 才一致。
        var existing = files.FirstOrDefault(f => string.Equals(f.Path, path, StringComparison.Ordinal));
        if (existing != null)
        {
            existing.Status = status == DiffFileStatus.Modified ? existing.Status : status;
            existing.Additions += builder.Additions;
            existing.Deletions += builder.Deletions;
            if (!builder.IsBinary)
            {
                existing.Lines.Add(new DiffLine { Kind = DiffLineKind.Meta, Text = "--- commit segment ---" });
                existing.Lines.AddRange(builder.Lines);
            }
            return;
        }

        files.Add(new DiffFile
        {
            Path = path,
            OldPath = oldPath,
            Status = status,
            Lines = builder.IsBinary ? new List<DiffLine>() : builder.Lines,
            Additions = builder.Additions,
            Deletions = builder.Deletions,
        });
    }

    private static (string? oldPath, string? newPath) SplitGitPaths(string body)
    {
        var tokens = new List<string>(2);
        var index = 0;
        while (index < body.Length && tokens.Count < 2)
        {
            if (body[index] == ' ')
            {
                index++;
                continue;
            }

            if (body[index] == '"')
            {
                var start = index;
                index++;
                while (index < body.Length)
                {
                    if (body[index] == '\\')
                    {
                        index += 2;
                        continue;
                    }

                    if (body[index] == '"')
                    {
                        index++;
                        break;
                    }

                    index++;
                }

                tokens.Add(DecodePath(body.Substring(start, Math.Min(index, body.Length) - start)));
            }
            else
            {
                var start = index;
                while (index < body.Length && body[index] != ' ')
                {
                    index++;
                }

                tokens.Add(DecodePath(body.Substring(start, index - start)));
            }
        }

        var oldPath = tokens.Count > 0 ? StripPathPrefix(tokens[0]) : null;
        var newPath = tokens.Count > 1 ? StripPathPrefix(tokens[1]) : oldPath;
        return (oldPath, newPath);
    }

    private static void ReadHeaderPath(string raw, out string? path, out bool isNull)
    {
        path = null;
        isNull = false;

        var value = raw;
        var tab = value.IndexOf('\t');
        if (tab >= 0)
        {
            value = value.Substring(0, tab);
        }

        value = DecodePath(value);
        if (value.Length == 0)
        {
            return;
        }

        if (value == "/dev/null")
        {
            isNull = true;
            return;
        }

        path = StripPathPrefix(value);
    }

    private static string StripPathPrefix(string path) =>
        path.StartsWith("a/", StringComparison.Ordinal) || path.StartsWith("b/", StringComparison.Ordinal)
            ? path.Substring(2)
            : path;

    /// <summary>去掉 git 的引号包裹并处理常见 C 风格转义（路径含空格时 git 会加引号）。</summary>
    private static string DecodePath(string raw)
    {
        var value = raw.Trim();
        if (value.Length < 2 || value[0] != '"' || value[value.Length - 1] != '"')
        {
            return value;
        }

        var inner = value.Substring(1, value.Length - 2);
        var decoded = new StringBuilder(inner.Length);
        for (var i = 0; i < inner.Length; i++)
        {
            var ch = inner[i];
            if (ch != '\\' || i + 1 >= inner.Length)
            {
                decoded.Append(ch);
                continue;
            }

            var escape = inner[++i];
            decoded.Append(escape switch
            {
                'n' => '\n',
                't' => '\t',
                'r' => '\r',
                '\\' => '\\',
                '"' => '"',
                'a' => '\a',
                'b' => '\b',
                'f' => '\f',
                'v' => '\v',
                _ => escape,
            });
        }

        return decoded.ToString();
    }

    private static string ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static int ReadInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number)
            ? number
            : 0;

    private sealed class Builder
    {
        public string? OldPath { get; set; }
        public string? NewPath { get; set; }
        public DiffFileStatus Status { get; set; } = DiffFileStatus.Modified;
        public bool OldIsNull { get; set; }
        public bool NewIsNull { get; set; }
        public bool IsBinary { get; set; }
        public List<DiffLine> Lines { get; } = new();
        public int Additions { get; set; }
        public int Deletions { get; set; }
    }
}