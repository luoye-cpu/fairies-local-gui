using System;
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
    public string? ProjectFactsFile { get; set; }
    public bool DryRun { get; set; } = true;
    public bool SaveApiKey { get; set; } = true;

    /// <summary>API Key 的 DPAPI 密文（Base64）；为空表示未保存。</summary>
    public string? ApiKeyProtected { get; set; }
}

/// <summary>
/// 读取/保存 GUI 设置到 <c>%APPDATA%\FairiesLocalGui\settings.json</c>。
/// API Key 使用 Windows DPAPI（CurrentUser，crypt32.dll P/Invoke）加密；不写日志、不存明文。
/// </summary>
public static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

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

    /// <summary>加载设置；文件不存在或损坏时返回默认值（不抛异常）。</summary>
    public static UserSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                return new UserSettings();
            }

            var json = File.ReadAllText(SettingsPath, Encoding.UTF8);
            return JsonSerializer.Deserialize<UserSettings>(json) ?? new UserSettings();
        }
        catch
        {
            return new UserSettings();
        }
    }

    /// <summary>原子保存设置：先写临时文件，再替换目标文件。</summary>
    public static void Save(UserSettings settings)
    {
        var path = SettingsPath;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(settings, JsonOptions);
        var tmp = path + ".tmp";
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
            try { File.Delete(tmp); } catch { /* ignore */ }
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