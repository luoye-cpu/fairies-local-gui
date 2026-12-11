using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace FairiesLocalGui.Avalonia;

/// <summary>GUI 用户设定的持久化字段（API Key 以 DPAPI 密文保存，绝不存明文）。</summary>
public sealed class UserSettings
{
    public string? ApiKind { get; set; } = "Responses";
    public string? ApiBaseUrl { get; set; }
    public string? ModelId { get; set; }
    public string? RepoPath { get; set; }
    public string? Author { get; set; }
    public string? State { get; set; }
    public string? Effort { get; set; }

    /// <summary>Service Tier 选择；"default" 为默认值，空串表示不指定（走 Fairies 默认）。</summary>
    public string? ServiceTier { get; set; } = "default";

    /// <summary>拆分粒度：off（不拆分）/ triage（预筛 + 主审）/ triage-vet（预筛 + 主审 + 复核）。</summary>
    public string SplitGranularity { get; set; } = "triage-vet";

    /// <summary>强制主审（跳过 triage）：为 true 时不传 --triage-model，直接进入主审。</summary>
    public bool ForceReview { get; set; } = true;

    /// <summary>是否启用分段审查（按文件拆分 patch，保持完整质量参数）。</summary>
    public bool SegmentReview { get; set; } = true;

    /// <summary>每段目标字节数；总 patch 不超过此值且文件数不超上限时不分段。</summary>
    public int SegmentBytes { get; set; } = 120_000;

    /// <summary>每段最多包含的文件数（保险上限）。</summary>
    public int SegmentFiles { get; set; } = 10;

    /// <summary>源文件数上限；只可调高，低于 Fairies 默认时由后端钳制到默认值。</summary>
    public int MaxSourceFiles { get; set; } = 50;

    /// <summary>单文件字节上限；只可调高，低于默认时钳制到默认值。</summary>
    public int MaxFileBytes { get; set; } = 500_000;

    /// <summary>头文件字节上限；只可调高，低于默认时钳制到默认值。</summary>
    public int MaxHeaderFileBytes { get; set; } = 150_000;

    /// <summary>输入总包字节上限；只可调高，低于默认时钳制到默认值。</summary>
    public int MaxBundleBytes { get; set; } = 1_000_000;

    /// <summary>输出 token 上限；只可调高，低于默认时钳制到默认值。</summary>
    public int MaxOutputTokens { get; set; } = 40_000;

    /// <summary>输出详细度：low / medium / high。</summary>
    public string Verbosity { get; set; } = "high";

    /// <summary>推理摘要：auto / concise / detailed。</summary>
    public string ReasoningSummary { get; set; } = "detailed";

    /// <summary>联网搜索：off / live / cached。</summary>
    public string WebSearch { get; set; } = "off";

    /// <summary>多模型合议的额外模型 spec；null/空表示关闭合议。</summary>
    public string? ExtraModel { get; set; }

    /// <summary>合议汇总模型 spec；null/空表示不设。</summary>
    public string? CombineModel { get; set; }

    /// <summary>采样 top-p；null 表示不设。</summary>
    public double? TopP { get; set; }

    /// <summary>界面语言；"en" 为默认（英文），"zh" 为中文。</summary>
    public string? Language { get; set; } = "en";
    public string? ProjectFactsFile { get; set; }
    public bool DryRun { get; set; } = true;
    public bool SaveApiKey { get; set; } = true;

    /// <summary>API Key 的 DPAPI 密文（Base64）；为空表示未保存。</summary>
    public string? ApiKeyProtected { get; set; }

    /// <summary>按 PR 编号保存的独立审查配置；不存在的 PR 使用全局配置。</summary>
    public Dictionary<int, PrReviewSettings> PrSettings { get; set; } = new();
}

/// <summary>单个 PR 的独立审查配置。API Key 只保存 DPAPI 密文。</summary>
public sealed class PrReviewSettings
{
    public string? ApiKind { get; set; } = "Responses";
    public string? ApiBaseUrl { get; set; }
    public string? ModelId { get; set; }
    public string? Effort { get; set; }

    /// <summary>Service Tier；null 表示继承全局设置。</summary>
    public string? ServiceTier { get; set; }

    /// <summary>拆分粒度；null 表示继承全局设置。</summary>
    public string? SplitGranularity { get; set; }

    /// <summary>强制主审（跳过 triage）；null 表示继承全局设置。</summary>
    public bool? ForceReview { get; set; }

    /// <summary>是否启用分段审查；null 表示继承全局设置。</summary>
    public bool? SegmentReview { get; set; }

    /// <summary>每段目标字节数；null 表示继承全局设置。</summary>
    public int? SegmentBytes { get; set; }

    /// <summary>每段最多包含的文件数；null 表示继承全局设置。</summary>
    public int? SegmentFiles { get; set; }

    // 质量参数：null 表示继承全局设置。
    public int? MaxSourceFiles { get; set; }
    public int? MaxFileBytes { get; set; }
    public int? MaxHeaderFileBytes { get; set; }
    public int? MaxBundleBytes { get; set; }
    public int? MaxOutputTokens { get; set; }
    public string? Verbosity { get; set; }
    public string? ReasoningSummary { get; set; }
    public string? WebSearch { get; set; }
    public string? ExtraModel { get; set; }
    public string? CombineModel { get; set; }
    public double? TopP { get; set; }

    public string? ProjectFactsFile { get; set; }
    public bool DryRun { get; set; } = true;
    public string? ApiKeyProtected { get; set; }
}

/// <summary>
/// 读取/保存 GUI 设置到 <c>%APPDATA%\FairiesLocalGui\settings.json</c>。
/// API Key 使用 Windows DPAPI（CurrentUser，crypt32.dll P/Invoke）加密；不写日志、不存明文。
/// </summary>
public static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly object SaveLock = new();

    /// <summary>设置文件完整路径（默认 %APPDATA%\FairiesLocalGui\settings.json）。</summary>
    public static string SettingsPath
    {
        get
        {
            // 可选覆盖（便于测试/便携部署）；默认仍为用户 Roaming 目录。
            var overridePath = Environment.GetEnvironmentVariable("FAIRIES_GUI_SETTINGS_PATH");
            if (!string.IsNullOrWhiteSpace(overridePath))
            {
                return overridePath!;
            }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "FairiesLocalGui",
                "settings.json");
        }
    }

    /// <summary>
    /// 按优先级返回设置文件路径：Roaming → LocalAppData → 工作区 t/fairies-local。
    /// 某些受限进程（IDE sandbox/受控目录）无权写 Roaming，此时自动落到可写位置。
    /// </summary>
    private static IEnumerable<string> CandidatePaths()
    {
        var overridePath = Environment.GetEnvironmentVariable("FAIRIES_GUI_SETTINGS_PATH");
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            yield return overridePath!;
            yield break;
        }

        var roaming = SettingsPath;
        yield return roaming;

        var localRoot = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localRoot))
        {
            var localPath = Path.Combine(localRoot, "FairiesLocalGui", "settings.json");
            if (!string.Equals(localPath, roaming, StringComparison.OrdinalIgnoreCase))
            {
                yield return localPath;
            }
        }

        var workspace = WorkspaceLocator.FindWorkspaceRoot();
        if (workspace != null)
        {
            var workspacePath = Path.Combine(workspace, "t", "fairies-local", "settings.json");
            if (!string.Equals(workspacePath, roaming, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(workspacePath, Path.Combine(localRoot, "FairiesLocalGui", "settings.json"), StringComparison.OrdinalIgnoreCase))
            {
                yield return workspacePath;
            }
        }
    }

    /// <summary>加载设置；文件不存在或损坏时返回默认值（不抛异常）。</summary>
    public static UserSettings Load()
    {
        foreach (var path in CandidatePaths())
        {
            try
            {
                if (!File.Exists(path))
                {
                    continue;
                }

                var json = File.ReadAllText(path, Encoding.UTF8);
                var settings = JsonSerializer.Deserialize<UserSettings>(json) ?? new UserSettings();
                Migrate(settings);
                return settings;
            }
            catch
            {
                // 尝试下一个候选路径。
            }
        }

        return new UserSettings();
    }

    /// <summary>
    /// 旧版本默认值迁移：每段文件数旧默认 5/2 的语义已变为「保险上限」，统一提到 10
    /// （按字节分段才是主依据）。Per-PR 值同样迁移，值为 null 时保持继承语义。
    /// </summary>
    private static void Migrate(UserSettings settings)
    {
        if (settings.SegmentFiles <= 5)
        {
            settings.SegmentFiles = 10;
        }

        if (settings.PrSettings is { } perPr)
        {
            foreach (var pr in perPr.Values)
            {
                // JSON 里的 null 元素反序列化为 null 引用，模式匹配自动跳过。
                if (pr is { SegmentFiles: <= 5 })
                {
                    pr.SegmentFiles = 10;
                }
            }
        }
    }

    /// <summary>原子保存设置：先写临时文件，再替换目标文件；失败时自动换用可写路径。</summary>
    public static void Save(UserSettings settings)
    {
        lock (SaveLock)
        {
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            Exception? firstError = null;

            foreach (var path in CandidatePaths())
            {
                try
                {
                    SaveTo(path, json);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    firstError ??= ex;
                }
            }

            throw firstError ?? new IOException("无法保存设置：没有可写路径。");
        }
    }

    private static void SaveTo(string path, string json)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        // 使用唯一临时名，避免多个保存事件并发时互相抢 settings.json.tmp。
        var tmp = path + "." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, json, new UTF8Encoding(false));

            try
            {
                if (File.Exists(path))
                {
                    File.Replace(tmp, path, null);
                }
                else
                {
                    File.Move(tmp, path);
                }
            }
            catch
            {
                // 跨卷/权限等场景回退为覆盖复制。
                File.Copy(tmp, path, overwrite: true);
            }
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
        }
    }

    // ---------- DPAPI（Windows CurrentUser） ----------

    private const int CryptProtectUiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        ref DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        ref DataBlob pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    /// <summary>DPAPI 加密字符串 → Base64；空或失败返回 null。</summary>
    public static string? ProtectString(string? plainText)
    {
        if (string.IsNullOrEmpty(plainText))
        {
            return null;
        }

        var inputBytes = Encoding.UTF8.GetBytes(plainText);
        var inPtr = Marshal.AllocHGlobal(inputBytes.Length);
        var outBlob = default(DataBlob);
        try
        {
            Marshal.Copy(inputBytes, 0, inPtr, inputBytes.Length);
            var inBlob = new DataBlob { cbData = inputBytes.Length, pbData = inPtr };
            if (!CryptProtectData(ref inBlob, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    CryptProtectUiForbidden, ref outBlob))
            {
                return null;
            }

            var cipher = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, cipher, 0, outBlob.cbData);
            return Convert.ToBase64String(cipher);
        }
        catch
        {
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(inPtr);
            if (outBlob.pbData != IntPtr.Zero)
            {
                LocalFree(outBlob.pbData);
            }
        }
    }

    /// <summary>DPAPI 解密 Base64 密文 → 明文字符串；空或失败返回 null。</summary>
    public static string? UnprotectString(string? protectedBase64)
    {
        if (string.IsNullOrEmpty(protectedBase64))
        {
            return null;
        }

        byte[] cipher;
        try
        {
            cipher = Convert.FromBase64String(protectedBase64);
        }
        catch
        {
            return null;
        }

        var inPtr = Marshal.AllocHGlobal(cipher.Length);
        var outBlob = default(DataBlob);
        try
        {
            Marshal.Copy(cipher, 0, inPtr, cipher.Length);
            var inBlob = new DataBlob { cbData = cipher.Length, pbData = inPtr };
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    CryptProtectUiForbidden, ref outBlob))
            {
                return null;
            }

            var plain = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, plain, 0, outBlob.cbData);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(inPtr);
            if (outBlob.pbData != IntPtr.Zero)
            {
                LocalFree(outBlob.pbData);
            }
        }
    }
}