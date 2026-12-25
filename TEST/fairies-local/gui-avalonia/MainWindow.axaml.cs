using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace FairiesLocalGui.Avalonia;

public partial class MainWindow : Window
{
    private const string ForgeRepo = "FFmpeg/FFmpeg";
    private const string EffortDefault = "默认（不追加）";


    private readonly Dictionary<string, string> _apiKeys = new(StringComparer.Ordinal);
    private List<ModelInfo> _lastModels = new();

    private BackendService? _service;
    private CancellationTokenSource? _refreshCts;
    private CancellationTokenSource? _modelsCts;
    private bool _isRefreshingPrs;
    private Dictionary<int, PrReviewSettings> _prSettings = new();
    private UserSettings? _globalDefaults;
    private int? _activeProfilePr;
    private bool _applyingProfileSettings;
    private bool _applyingHistory;
    private bool _applyingEffortOptions;
    private readonly List<PrListItem> _allPrs = new();
    private ApiKind _selectedApiKind = ApiKind.Responses;
    private bool _settingsLoaded;
    private string? _savedModelId;
    private bool _applyingTheme;

    // System/Light/Dark 的取值（持久化用英文标识，界面文案走 Loc.T 本地化）。
    private static readonly (string Value, string ZhLabel)[] ThemeItems =
    {
        ("System", "跟随系统"),
        ("Light", "浅色"),
        ("Dark", "深色"),
    };

    private PrDetailService? _detailService;
    private CancellationTokenSource? _detailCts;

    public MainWindow()
    {
        InitializeComponent();
    }

    // 无供应商/模型预设：仅 API 类型 + 手动输入（地址/Key/模型）。

    // ---------- 生命周期 ----------

    private async void Window_Opened(object? sender, EventArgs e)
    {
        // 档位保持可选；默认取最高档 max，禁止降低模型能力。
        EffortCombo.ItemsSource = new[] { "low", "medium", "high", "xhigh", "max" };
        EffortCombo.SelectedIndex = 4;
        StateCombo.ItemsSource = new[] { "open", "WIP", "all", "closed" };
        StateCombo.SelectedIndex = 0;
        LanguageCombo.ItemsSource = new[] { "中文", "English" };

        LoadSettings();
        _settingsLoaded = true;
        ApplyLanguage();
        SetReviewProgress(0, Loc.T("空闲"));
        UpdateApiKindUi();

        try
        {
            _service = new BackendService();
            Log(Loc.T("工作区根：") + _service.WorkspaceRoot);
            Log($"Python：{_service.PythonPath}");
            if (string.IsNullOrWhiteSpace(RepoPathBox.Text))
            {
                var detected = await Task.Run(FindLocalFfmpegRepo);
                if (!string.IsNullOrWhiteSpace(detected))
                {
                    RepoPathBox.Text = detected;
                    Log(Loc.T("自动检测到 FFmpeg 仓库：") + detected);
                }
            }
            UpdateApiKindUi();
            await RefreshPrsAsync(auto: true);
        }
        catch (Exception ex)
        {
            _service = null;
            HandleError(Loc.T("初始化失败"), ex);
        }
    }

    private void Window_Closing(object? sender, WindowClosingEventArgs e)
    {
        SaveSettings();
        if (PrGrid.ItemsSource is IEnumerable<PrListItem> running)
        {
            foreach (var pr in running.ToList())
            {
                try { pr.Cts?.Cancel(); } catch { /* ignore */ }
                try { StopPhaseWatch(pr); } catch { /* ignore */ }
            }
        }
        try { _refreshCts?.Cancel(); } catch { /* ignore */ }
        try { _modelsCts?.Cancel(); } catch { /* ignore */ }
        try { _detailCts?.Cancel(); } catch { /* ignore */ }
    }

    private void LanguageCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_settingsLoaded)
        {
            return;
        }

        Loc.SetLanguage((LanguageCombo.SelectedItem as string) == "English" ? "en" : "zh");
        ApplyLanguage();
        SaveSettings();
    }

    private void RefreshEffortItems()
    {
        ApplyModelEffortOptions(ModelBox.SelectedItem as ModelInfo, EffortCombo.SelectedItem as string);
    }

    /// <summary>按当前语言刷新主界面静态文案（不触碰绑定表达式）。</summary>
    private void ApplyLanguage()
    {
        Title = Loc.T("Fairies 本地预审（Avalonia） v0.1.12");

        foreach (var visual in this.GetVisualDescendants())
        {
            if (visual is TextBlock tb && !IsInsideDataGrid(tb))
            {
                var translated = Loc.Translate(tb.Text);
                if (translated != tb.Text)
                {
                    tb.Text = translated;
                }
            }
            else if (visual is Button button && button.Content is string buttonText)
            {
                var translated = Loc.Translate(buttonText);
                if (translated != buttonText)
                {
                    button.Content = translated;
                }
            }
            else if (visual is CheckBox checkBox && checkBox.Content is string checkText)
            {
                var translated = Loc.Translate(checkText);
                if (translated != checkText)
                {
                    checkBox.Content = translated;
                }
            }
            else if (visual is TextBox textBox)
            {
                var placeholder = Loc.Translate(textBox.PlaceholderText);
                if (placeholder != textBox.PlaceholderText)
                {
                    textBox.PlaceholderText = placeholder;
                }
            }
        }

        if (PrGrid.Columns.Count >= 7)
        {
            PrGrid.Columns[0].Header = Loc.T("编号");
            PrGrid.Columns[1].Header = Loc.T("标题");
            PrGrid.Columns[2].Header = Loc.T("状态");
            PrGrid.Columns[3].Header = "head SHA";
            PrGrid.Columns[4].Header = Loc.T("更新时间");
            PrGrid.Columns[5].Header = Loc.T("审查状态");
            PrGrid.Columns[6].Header = Loc.T("选择");
        }

        RefreshEffortItems();
        UpdateApiKindUi();
        UpdateQualityAutoText();
        PopulateThemeCombo();
    }

    /// <summary>
    /// 按保存的主题值（System/Light/Dark）切换运行时主题，并同步到 ThemeCombo 选中项。
    /// 未知值回退为 System（跟随系统）。供启动加载与下拉选择共用。
    /// </summary>
    internal void ApplyTheme(string? theme)
    {
        var normalized = NormalizeTheme(theme);
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = normalized switch
            {
                "Light" => ThemeVariant.Light,
                "Dark" => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        }

        SelectThemeInCombo(normalized);

        // 状态列底色由 converter 在渲染时一次性求值；主题切换后需重建 DataGrid 行才能按新主题重算。
        // 延迟到主题变更落地后再刷新，避免读到尚未更新的 ActualThemeVariant。
        Dispatcher.UIThread.Post(() =>
        {
            if (!_settingsLoaded)
            {
                return;
            }

            ApplyPrFilter();
            PrGrid.InvalidateVisual();
        }, DispatcherPriority.Background);
    }

    /// <summary>测试入口：填充主题下拉、按给定值应用主题并立即保存（不依赖窗口显示）。</summary>
    internal void ApplyThemeForTest(string? theme)
    {
        PopulateThemeCombo();
        _settingsLoaded = true;
        ApplyTheme(theme);
        SaveSettings();
    }

    /// <summary>用本地化文案填充 ThemeCombo，并尽量保持当前选中值（切换语言时刷新文案）。</summary>
    private void PopulateThemeCombo()
    {
        var current = GetSelectedThemeValue();
        _applyingTheme = true;
        try
        {
            ThemeCombo.Items.Clear();
            foreach (var (value, label) in ThemeItems)
            {
                ThemeCombo.Items.Add(new ComboBoxItem { Tag = value, Content = Loc.T(label) });
            }
        }
        finally
        {
            _applyingTheme = false;
        }

        SelectThemeInCombo(current);
    }

    private void SelectThemeInCombo(string? theme)
    {
        var wanted = NormalizeTheme(theme);
        _applyingTheme = true;
        try
        {
            foreach (var obj in ThemeCombo.Items)
            {
                if (obj is ComboBoxItem item && string.Equals(item.Tag as string, wanted, StringComparison.Ordinal))
                {
                    ThemeCombo.SelectedItem = item;
                    return;
                }
            }

            ThemeCombo.SelectedIndex = 0;
        }
        finally
        {
            _applyingTheme = false;
        }
    }

    private string GetSelectedThemeValue()
        => (ThemeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "System";

    private static string NormalizeTheme(string? theme)
        => string.Equals(theme, "Light", StringComparison.OrdinalIgnoreCase) ? "Light"
         : string.Equals(theme, "Dark", StringComparison.OrdinalIgnoreCase) ? "Dark"
         : "System";

    private void ThemeCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_settingsLoaded || _applyingTheme)
        {
            return;
        }

        ApplyTheme(GetSelectedThemeValue());
        SaveSettings();
    }

    private static bool IsInsideDataGrid(Visual visual)
    {
        for (var parent = visual.GetVisualParent(); parent != null; parent = parent.GetVisualParent())
        {
            if (parent is DataGrid)
            {
                return true;
            }
        }

        return false;
    }

    // ---------- 单点刷新 UI ----------


    /// <summary>根据当前 API 类型刷新分段按钮选中态、说明、Key 提示、可用状态（不改地址/模型）。</summary>
    private void UpdateApiKindUi()
    {
        SetSeg(OpenAIApiButton, ApiKind.OpenAI);
        SetSeg(ResponsesApiButton, ApiKind.Responses);
        SetSeg(AnthropicApiButton, ApiKind.Anthropic);
        SetSeg(GeminiApiButton, ApiKind.Gemini);
        SetSeg(SystemOneApiButton, ApiKind.SystemOne);

        ApiTypeDescriptionText.Text = _selectedApiKind switch
        {
            ApiKind.OpenAI => Loc.T("OpenAI Chat Completions（兼容多数 OpenAI 风格网关）"),
            ApiKind.Responses => Loc.T("OpenAI 较新的 Responses API：推理、内置工具项、加密推理。Fairies 审查器使用它。"),
            ApiKind.Anthropic => Loc.T("Anthropic Messages API"),
            ApiKind.Gemini => Loc.T("Google Gemini generateContent API"),
            _ => Loc.T("System One API（当前 Fairies 审查器暂不支持，可手动填地址/Key，模型列表可尝试拉取）"),
        };

        ApiKeyVarText.Text = _selectedApiKind == ApiKind.SystemOne
            ? "—"
            : KeyEnvFor(_selectedApiKind);

        ApiKeyBox.IsEnabled = true;
        ApplyKeyButton.IsEnabled = true;
        RefreshModelsButton.IsEnabled = _service != null;
        UpdateReviewButtons();

        ApiBaseUrlText.PlaceholderText = _selectedApiKind switch
        {
            ApiKind.Anthropic => "https://api.anthropic.com/v1",
            ApiKind.Gemini => "https://generativelanguage.googleapis.com/v1beta",
            _ => "http://127.0.0.1:7777/v1",
        };

        if (_selectedApiKind == ApiKind.SystemOne)
        {
            ModelSourceText.Text = Loc.T("System One 暂不支持审查；模型列表可尝试拉取");
        }
    }

    private void SetSeg(ToggleButton button, ApiKind kind)
    {
        var selected = _selectedApiKind == kind;
        button.IsChecked = selected;
        button.FontWeight = selected ? FontWeight.Bold : FontWeight.Normal;
    }

    private void ApiTypeButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton tb && tb.Tag is string tag && Enum.TryParse<ApiKind>(tag, out var kind))
        {
            _selectedApiKind = kind;
            UpdateApiKindUi();
            SaveSettings();
        }
    }

    private static string SpecPrefixFor(ApiKind kind) => kind switch
    {
        ApiKind.Anthropic => "anthropic",
        ApiKind.Gemini => "gemini",
        _ => "openai",
    };

    private static string KeyEnvFor(ApiKind kind) => kind switch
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

    /// <summary>当前 API 协议类型对应的 model_catalog.py provider id（仅按协议，不含供应商）。</summary>
    private string CatalogProviderForCurrent() => _selectedApiKind switch
    {
        ApiKind.OpenAI => "openai",
        ApiKind.Responses => "responses",
        ApiKind.Anthropic => "anthropic",
        ApiKind.Gemini => "gemini",
        _ => "system-one",
    };

    private bool HasKeyForKind()
    {
        var keyEnv = KeyEnvFor(_selectedApiKind);
        if (!string.IsNullOrEmpty(ApiKeyBox.Text))
        {
            return true;
        }

        if (_apiKeys.TryGetValue(keyEnv, out var stored) && !string.IsNullOrEmpty(stored))
        {
            return true;
        }

        return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(keyEnv));
    }


    private void SetBusy(bool busy) => UpdateReviewButtons();

    private void SetStatus(string phase, string detail) => StatusText.Text = Loc.Current == AppLanguage.English ? $"{Loc.T(phase)} | {Loc.T(detail)}" : $"{Loc.T(phase)}｜{Loc.T(detail)}";

    // ---------- 用户设定持久化 ----------

    private void LoadSettings()
    {
        try
        {
            var s = SettingsStore.Load();
            _globalDefaults = s;
            _prSettings = s.PrSettings ?? new Dictionary<int, PrReviewSettings>();
            Loc.SetLanguage(s.Language);
            LanguageCombo.SelectedItem = Loc.Current == AppLanguage.English ? "English" : "中文";
            PopulateThemeCombo();
            ApplyTheme(s.Theme);
            RefreshEffortItems();
            if (!string.IsNullOrWhiteSpace(s.RepoPath)) RepoPathBox.Text = s.RepoPath;
            if (!string.IsNullOrWhiteSpace(s.Author)) AuthorBox.Text = s.Author;

            if (!string.IsNullOrWhiteSpace(s.State)
                && StateCombo.ItemsSource is IEnumerable<string> states
                && states.Contains(s.State))
            {
                StateCombo.SelectedItem = s.State;
            }

            if (Enum.TryParse<ApiKind>(s.ApiKind, ignoreCase: true, out var kind))
            {
                _selectedApiKind = kind;
            }

            if (!string.IsNullOrWhiteSpace(s.ApiBaseUrl)) ApiBaseUrlText.Text = s.ApiBaseUrl;

            if (!string.IsNullOrWhiteSpace(s.Effort))
            {
                var savedEffort = s.Effort;
                if (savedEffort == "默认（不追加）")
                {
                    savedEffort = Loc.T("默认（不追加）");
                }

                if (EffortCombo.ItemsSource is IEnumerable<string> efforts
                    && efforts.Contains(savedEffort))
                {
                    EffortCombo.SelectedItem = savedEffort;
                }
            }

            ApplyServiceTierToUi(s.ServiceTier);
            ApplySplitGranularityToUi(s.SplitGranularity);
            ForceReviewCheck.IsChecked = s.ForceReview;
            ApplySegmentToUi(s.SegmentReview, s.SegmentFiles, s.SegmentBytes);
            ExtraModelBox.Text = s.ExtraModel ?? string.Empty;
            CombineModelBox.Text = s.CombineModel ?? string.Empty;
            UpdateQualityAutoText();

            if (!string.IsNullOrWhiteSpace(s.ProjectFactsFile)) ProjectFactsBox.Text = s.ProjectFactsFile;
            DryRunCheck.IsChecked = s.DryRun;
            SaveApiKeyCheck.IsChecked = s.SaveApiKey;

            if (!string.IsNullOrWhiteSpace(s.ApiKeyProtected))
            {
                var plain = SettingsStore.UnprotectString(s.ApiKeyProtected);
                if (!string.IsNullOrEmpty(plain))
                {
                    ApiKeyBox.Text = plain;
                    _apiKeys[KeyEnvFor(_selectedApiKind)] = plain!;
                }
            }

            if (!string.IsNullOrWhiteSpace(s.ModelId)) _savedModelId = s.ModelId;
        }
        catch (Exception ex)
        {
            Log(Loc.T("加载设置失败：") + ex.Message);
        }
    }

    private void SaveSettings()
    {
        if (!_settingsLoaded || _applyingProfileSettings)
        {
            return;
        }

        try
        {
            if (_activeProfilePr is int activePr)
            {
                _prSettings[activePr] = CapturePrProfile();
            }
            else
            {
                UpdateGlobalDefaultsFromUi();
            }

            var s = _globalDefaults ?? new UserSettings();
            s.RepoPath = RepoPathBox.Text?.Trim();
            s.Author = AuthorBox.Text?.Trim();
            s.State = StateCombo.SelectedItem as string;
            s.Language = Loc.Current == AppLanguage.English ? "en" : "zh";
            s.Theme = GetSelectedThemeValue();
            s.SaveApiKey = SaveApiKeyCheck.IsChecked == true;
            s.PrSettings = _prSettings;

            SettingsStore.Save(s);
        }
        catch (Exception ex)
        {
            Log(Loc.T("保存设置失败：") + ex.Message);
        }
    }

    private void SavePerPrButton_Click(object? sender, RoutedEventArgs e)
    {
        if (PrGrid.SelectedItem is not PrListItem pr)
        {
            ReportWarning(Loc.T("请先在左侧列表选择一个 PR。"));
            return;
        }

        _prSettings[pr.Number] = CapturePrProfile();
        _activeProfilePr = pr.Number;
        PrProfileText.Text = string.Format(Loc.T("PR #{0} 独立配置"), pr.Number);
        SaveSettings();
        Log(string.Format(Loc.T("已保存 PR #{0} 的独立审查配置。"), pr.Number));
    }

    private void ClearPerPrButton_Click(object? sender, RoutedEventArgs e)
    {
        if (PrGrid.SelectedItem is not PrListItem pr)
        {
            ReportWarning(Loc.T("请先在左侧列表选择一个 PR。"));
            return;
        }

        _prSettings.Remove(pr.Number);
        _activeProfilePr = null;
        ApplyGlobalDefaults();
        SaveSettings();
        Log(string.Format(Loc.T("已清除 PR #{0} 的独立审查配置，恢复全局默认。"), pr.Number));
    }

    private void ApplyProfileForPr(PrListItem? pr)
    {
        if (pr == null)
        {
            ApplyGlobalDefaults();
            _activeProfilePr = null;
            PrProfileText.Text = Loc.T("全局默认");
            return;
        }

        if (_prSettings.TryGetValue(pr.Number, out var profile))
        {
            ApplyPrProfile(profile, pr.Number);
            return;
        }

        // 还没有独立配置时先显示全局默认，但把后续修改落在这个 PR 上，
        // 避免所有 PR 共用同一套设置。
        ApplyGlobalDefaults();
        _activeProfilePr = pr.Number;
        PrProfileText.Text = string.Format(Loc.T("PR #{0}（未独立配置，修改后自动保存）"), pr.Number);
    }

    private void ApplyGlobalDefaults()
    {
        if (_globalDefaults == null)
        {
            return;
        }

        _applyingProfileSettings = true;
        try
        {
            if (Enum.TryParse<ApiKind>(_globalDefaults.ApiKind, ignoreCase: true, out var kind))
            {
                _selectedApiKind = kind;
            }

            UpdateApiKindUi();
            ApiBaseUrlText.Text = _globalDefaults.ApiBaseUrl ?? "";
            SelectModelById(_globalDefaults.ModelId);
            ApplyModelEffortOptions(ModelBox.SelectedItem as ModelInfo, _globalDefaults.Effort);
            ApplyServiceTierToUi(_globalDefaults.ServiceTier);
            ApplySplitGranularityToUi(_globalDefaults.SplitGranularity);
            ForceReviewCheck.IsChecked = _globalDefaults.ForceReview;
            ApplySegmentToUi(_globalDefaults.SegmentReview, _globalDefaults.SegmentFiles,
                _globalDefaults.SegmentBytes);
            ExtraModelBox.Text = _globalDefaults.ExtraModel ?? string.Empty;
            CombineModelBox.Text = _globalDefaults.CombineModel ?? string.Empty;
            UpdateQualityAutoText();
            ProjectFactsBox.Text = _globalDefaults.ProjectFactsFile ?? "";
        DryRunCheck.IsChecked = _globalDefaults.DryRun;
        ApplySavedKey(_globalDefaults.ApiKeyProtected);
        PrProfileText.Text = Loc.T("全局默认");
        }
        finally
        {
            _applyingProfileSettings = false;
        }
    }

    private void ApplyPrProfile(PrReviewSettings profile, int prNumber)
    {
        _applyingProfileSettings = true;
        try
        {
            if (Enum.TryParse<ApiKind>(profile.ApiKind, ignoreCase: true, out var kind))
            {
                _selectedApiKind = kind;
            }

            UpdateApiKindUi();
            ApiBaseUrlText.Text = profile.ApiBaseUrl ?? "";
            SelectModelById(profile.ModelId);
            ApplyModelEffortOptions(ModelBox.SelectedItem as ModelInfo, profile.Effort);
            ApplyServiceTierToUi(profile.ServiceTier ?? _globalDefaults?.ServiceTier);
            ApplySplitGranularityToUi(profile.SplitGranularity ?? _globalDefaults?.SplitGranularity);
            ForceReviewCheck.IsChecked = profile.ForceReview ?? _globalDefaults?.ForceReview ?? true;
            ApplySegmentToUi(
                profile.SegmentReview ?? _globalDefaults?.SegmentReview ?? true,
                profile.SegmentFiles ?? _globalDefaults?.SegmentFiles ?? 10,
                profile.SegmentBytes ?? _globalDefaults?.SegmentBytes ?? 120_000);
            ExtraModelBox.Text = (profile.ExtraModel ?? _globalDefaults?.ExtraModel) ?? string.Empty;
            CombineModelBox.Text = (profile.CombineModel ?? _globalDefaults?.CombineModel) ?? string.Empty;
            UpdateQualityAutoText();
            ProjectFactsBox.Text = profile.ProjectFactsFile ?? "";
            DryRunCheck.IsChecked = profile.DryRun;
            ApplySavedKey(profile.ApiKeyProtected);
            _activeProfilePr = prNumber;
            PrProfileText.Text = string.Format(Loc.T("PR #{0} 独立配置"), prNumber);
        }
        finally
        {
            _applyingProfileSettings = false;
        }
    }

    private void ApplySavedKey(string? protectedKey)
    {
        // PR 未保存独立 key 时回落到全局 key，避免切换 PR 后沿用上一个 PR 的 key。
        var effective = protectedKey;
        if (string.IsNullOrWhiteSpace(effective))
        {
            effective = _globalDefaults?.ApiKeyProtected;
        }

        var keyEnv = KeyEnvFor(_selectedApiKind);
        var plain = SettingsStore.UnprotectString(effective);
        if (string.IsNullOrEmpty(plain))
        {
            ApiKeyBox.Text = string.Empty;
            _apiKeys.Remove(keyEnv);
            return;
        }

        ApiKeyBox.Text = plain;
        _apiKeys[keyEnv] = plain;
    }

    private void SetEffortFromSaved(string? savedEffort)
    {
        if (EffortCombo.ItemsSource is not IEnumerable<string> efforts)
        {
            return;
        }

        var items = efforts.ToList();
        // 默认（不追加）或未指定：思考深度默认取模型最高档，禁止降低模型能力。
        if (string.IsNullOrWhiteSpace(savedEffort) || savedEffort == "默认（不追加）")
        {
            EffortCombo.SelectedIndex = items.Count - 1;
            return;
        }

        var normalized = savedEffort == "默认（不追加）" ? Loc.T("默认（不追加）") : savedEffort;
        if (items.Contains(normalized))
        {
            EffortCombo.SelectedItem = normalized;
        }
        else
        {
            EffortCombo.SelectedIndex = items.Count - 1;
        }
    }

    /// <summary>当前 Service Tier 下拉选中的 Tag（空串表示「不指定」）。</summary>
    private string GetSelectedServiceTierTag()
    {
        return (ServiceTierCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
    }

    /// <summary>传给后端的 service tier；空串归一为 null（不追加 --service-tier）。</summary>
    private string? GetSelectedServiceTierForBackend()
    {
        var tag = GetSelectedServiceTierTag();
        return string.IsNullOrEmpty(tag) ? null : tag;
    }

    /// <summary>Effort 下拉当前值；「默认（不追加）」视为未指定（返回 null，不传 @ 后缀）。</summary>
    private string? GetSelectedEffortForBackend()
    {
        var value = EffortCombo.SelectedItem as string;
        if (string.IsNullOrEmpty(value) || value == EffortDefault || value == Loc.T(EffortDefault))
        {
            return null;
        }

        return value;
    }

    /// <summary>按保存的 tier 选中下拉项；未设置或找不到时回退到 default，绝不静默落到 flex-2h。</summary>
    private void ApplyServiceTierToUi(string? tier)
    {
        var wanted = string.IsNullOrWhiteSpace(tier) ? "default" : tier;
        foreach (var obj in ServiceTierCombo.Items)
        {
            if (obj is ComboBoxItem item
                && string.Equals((item.Tag as string) ?? string.Empty, wanted, StringComparison.Ordinal))
            {
                ServiceTierCombo.SelectedItem = item;
                ApplyStreamToggleForTier();
                return;
            }
        }

        ServiceTierCombo.SelectedIndex = 1; // default
        ApplyStreamToggleForTier();
    }

    /// <summary>当前拆分粒度下拉选中的 Tag；空选或越界回退 triage-vet。</summary>
    private string GetSelectedSplitGranularityTag()
    {
        return NormalizeSplitGranularity((SplitGranularityCombo.SelectedItem as ComboBoxItem)?.Tag as string);
    }

    private static string NormalizeSplitGranularity(string? tag) =>
        tag is "off" or "triage" ? tag : "triage-vet";

    /// <summary>按保存值同步分段审查开关、每段目标字节与每段文件数；null 回退全局默认（开、120000、10）。</summary>
    private void ApplySegmentToUi(bool? segmentReview, int? segmentFiles, int? segmentBytes)
    {
        SegmentReviewCheck.IsChecked = segmentReview ?? true;
        SegmentFilesBox.Text = (segmentFiles ?? 10).ToString(CultureInfo.InvariantCulture);
        SegmentBytesBox.Text = (segmentBytes ?? 120_000).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>读取每段文件数并钳制到 1..1000（非法回退 10）。</summary>
    private int ReadSegmentFiles() => ParseClamped(SegmentFilesBox.Text, 10, 1, 1000);

    /// <summary>读取每段目标字节并钳制到 1..int.MaxValue（非法回退 120000）。</summary>
    private int ReadSegmentBytes() => ParseClamped(SegmentBytesBox.Text, 120_000, 1, int.MaxValue);

    /// <summary>按保存值选中拆分粒度；未知值回退到 triage-vet（预筛 + 主审 + 复核）。</summary>
    private void ApplySplitGranularityToUi(string? splitGranularity)
    {
        var wanted = NormalizeSplitGranularity(splitGranularity);
        foreach (var obj in SplitGranularityCombo.Items)
        {
            if (obj is ComboBoxItem item
                && string.Equals((item.Tag as string) ?? string.Empty, wanted, StringComparison.Ordinal))
            {
                SplitGranularityCombo.SelectedItem = item;
                return;
            }
        }

        SplitGranularityCombo.SelectedIndex = 2; // triage-vet
    }

    /// <summary>走后台批处理的档位不支持流式；其余档位默认流式。</summary>
    private static readonly string[] NonStreamTiers =
    {
        "flex", "flex-2h", "flex-8h", "background-2h", "background-8h",
    };

    private static readonly string[] StreamTiers = { "", "default", "priority", "auto" };

    /// <summary>按当前 Service Tier 同步流式复选框；未知 Tag 保持用户手选。</summary>
    private void ApplyStreamToggleForTier()
    {
        var tag = GetSelectedServiceTierTag();
        if (NonStreamTiers.Contains(tag, StringComparer.Ordinal))
        {
            StreamCheck.IsChecked = false;
        }
        else if (StreamTiers.Contains(tag, StringComparer.Ordinal))
        {
            StreamCheck.IsChecked = true;
        }
    }

    private static readonly string[] EffortOrder = { "none", "off", "minimal", "low", "medium", "high", "xhigh", "max" };

    /// <summary>
    /// 按当前模型真实的 reasoning_levels 重建 Effort 选项，并默认选最高档；
    /// 模型未提供任何档位时仍保留 max（禁止降低模型能力）。档位保持可选，用户改动生效。
    /// </summary>
    private void ApplyModelEffortOptions(ModelInfo? model, string? preferred)
    {
        _applyingEffortOptions = true;
        try
        {
            var levels = model?.ReasoningLevels;
            var items = new List<string>();
            if (levels != null && levels.Count > 0)
            {
                items.AddRange(levels
                    .Where(l => !string.IsNullOrWhiteSpace(l))
                    .Select(l => l.Trim().ToLowerInvariant())
                    .Distinct()
                    .OrderBy(l =>
                    {
                        var index = Array.IndexOf(EffortOrder, l);
                        return index >= 0 ? index : 0;
                    }));
            }

            if (items.Count == 0)
            {
                items.Add("max");
            }

            var fallback = items[^1];
            var keep = !string.IsNullOrWhiteSpace(preferred)
                && preferred != EffortDefault
                && items.Contains(preferred)
                    ? preferred
                    : fallback;
            var index = items.IndexOf(keep);
            EffortCombo.ItemsSource = items;
            EffortCombo.SelectedIndex = index >= 0 ? index : items.Count - 1;
        }
        finally
        {
            _applyingEffortOptions = false;
        }
    }

    private ModelInfo? SelectModelById(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            ModelBox.SelectedItem = null;
            return null;
        }

        var model = _lastModels.FirstOrDefault(m => string.Equals(m.Id, modelId, StringComparison.Ordinal));
        if (model == null)
        {
            model = new ModelInfo { Id = modelId, DisplayName = modelId };
            _lastModels.Insert(0, model);
            ModelBox.ItemsSource = null;
            ModelBox.ItemsSource = _lastModels;
        }

        ModelBox.SelectedItem = model;
        return model;
    }

    private PrReviewSettings CapturePrProfile()
    {
        var profile = new PrReviewSettings
        {
            ApiKind = _selectedApiKind.ToString(),
            ApiBaseUrl = ApiBaseUrlText.Text?.Trim(),
            ModelId = (ModelBox.SelectedItem as ModelInfo)?.Id,
            Effort = GetSelectedEffortForBackend(),
            ProjectFactsFile = ProjectFactsBox.Text?.Trim(),
            DryRun = DryRunCheck.IsChecked == true,
            ServiceTier = GetSelectedServiceTierTag(),
            SplitGranularity = GetSelectedSplitGranularityTag(),
            ForceReview = ForceReviewCheck.IsChecked == true,
            SegmentReview = SegmentReviewCheck.IsChecked == true,
            SegmentBytes = ReadSegmentBytes(),
            SegmentFiles = ReadSegmentFiles(),
            ExtraModel = ReadOptionalText(ExtraModelBox),
            CombineModel = ReadOptionalText(CombineModelBox),
            LastUsed = DateTimeOffset.Now.ToString("O"),
        };

        if (SaveApiKeyCheck.IsChecked == true && !string.IsNullOrWhiteSpace(ApiKeyBox.Text))
        {
            profile.ApiKeyProtected = SettingsStore.ProtectString(ApiKeyBox.Text);
        }

        return profile;
    }

    private void UpdateGlobalDefaultsFromUi()
    {
        if (_globalDefaults == null)
        {
            return;
        }

        _globalDefaults.ApiKind = _selectedApiKind.ToString();
        _globalDefaults.ApiBaseUrl = ApiBaseUrlText.Text?.Trim();
        _globalDefaults.ModelId = (ModelBox.SelectedItem as ModelInfo)?.Id;
        _globalDefaults.Effort = GetSelectedEffortForBackend();
        _globalDefaults.ProjectFactsFile = ProjectFactsBox.Text?.Trim();
        _globalDefaults.DryRun = DryRunCheck.IsChecked == true;
        _globalDefaults.ServiceTier = GetSelectedServiceTierTag();
        _globalDefaults.SplitGranularity = GetSelectedSplitGranularityTag();
        _globalDefaults.ForceReview = ForceReviewCheck.IsChecked == true;
        _globalDefaults.SegmentReview = SegmentReviewCheck.IsChecked == true;
        _globalDefaults.SegmentBytes = ReadSegmentBytes();
        _globalDefaults.SegmentFiles = ReadSegmentFiles();
        _globalDefaults.ExtraModel = ReadOptionalText(ExtraModelBox);
        _globalDefaults.CombineModel = ReadOptionalText(CombineModelBox);
        _globalDefaults.ApiKeyProtected = SaveApiKeyCheck.IsChecked == true && !string.IsNullOrWhiteSpace(ApiKeyBox.Text)
            ? SettingsStore.ProtectString(ApiKeyBox.Text)
            : null;
    }

    // ---------- 刷新 PR ----------

    private async void RefreshButton_Click(object? sender, RoutedEventArgs e) => await RefreshPrsAsync(auto: false);

    private async Task RefreshPrsAsync(bool auto)
    {
        if (_service == null)
        {
            if (!auto)
            {
                ReportWarning(Loc.T("后端服务未初始化。"));
            }

            return;
        }

        var author = AuthorBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(author))
        {
            if (!auto)
            {
                ReportWarning(Loc.T("请填写作者（Forgejo 用户名）。"));
            }
            return;
        }
        var state = StateCombo.SelectedItem as string ?? "open";
        // WIP 是 open 的子集：API 仍拉 open，显示层再按 draft/标题过滤。
        var apiState = state == "WIP" ? "open" : state;

        // 自动刷新进行中时，用户再次点击刷新不会取消正在进行的任务。
        if (_isRefreshingPrs)
        {
            if (!auto)
            {
                SetStatus(Loc.T("运行中"), Loc.T("正在刷新，请稍候…"));
            }
            return;
        }

        _isRefreshingPrs = true;
        _refreshCts?.Dispose();
        _refreshCts = new CancellationTokenSource();

        try
        {
            SetStatus(Loc.T("运行中"), Loc.T("正在刷新我的 PR …"));
            List<PrListItem> list;
            try
            {
                list = await _service.ListPrsAsync(author, ForgeRepo, apiState, _refreshCts.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 首次失败多为瞬时网络抖动：等 2 秒自动重试一次，仍失败才走外层报错。
                Log(string.Format(Loc.T("刷新失败，2 秒后自动重试一次：{0}"), ex.Message));
                await Task.Delay(2000, _refreshCts.Token);
                list = await _service.ListPrsAsync(author, ForgeRepo, apiState, _refreshCts.Token);
            }

            // 按 PR 号复用旧对象，保留正在运行的 Cts/日志/进度/输出目录，
            // 否则刷新列表会把在跑任务的运行态全部丢掉。
            var previous = _allPrs.ToDictionary(p => p.Number);
            if (previous != null && previous.Count > 0)
            {
                var merged = new List<PrListItem>(list.Count);
                foreach (var item in list)
                {
                    if (previous.TryGetValue(item.Number, out var old))
                    {
                        old.Title = item.Title;
                        old.State = item.State;
                        old.HeadSha = item.HeadSha;
                        old.HeadRef = item.HeadRef;
                        old.BaseRef = item.BaseRef;
                        old.UpdatedAt = item.UpdatedAt;
                        old.HtmlUrl = item.HtmlUrl;
                        old.Mergeable = item.Mergeable;
                        old.User = item.User;
                        old.Author = item.Author;
                        old.Additions = item.Additions;
                        old.Deletions = item.Deletions;
                        old.ChangedFiles = item.ChangedFiles;
                        merged.Add(old);
                    }
                    else
                    {
                        merged.Add(item);
                    }
                }

                list = merged;
            }

            _allPrs.Clear();
            _allPrs.AddRange(list);
            ApplyPrFilter();

            Log(string.Format(Loc.T("刷新完成：{0} 个 PR（author={1}, state={2}）。"), list.Count, author, state));
            SetStatus(Loc.T("成功"), string.Format(Loc.T("刷新完成，{0} 个 PR。"), list.Count));
        }
        catch (OperationCanceledException)
        {
            SetStatus(Loc.T("空闲"), Loc.T("刷新已取消。"));
        }
        catch (Exception ex)
        {
            Log(Loc.T("刷新失败：") + ex.Message);
            SetStatus(Loc.T("失败"), Loc.T("刷新失败：") + ex.Message);
            if (!auto)
            {
                ReportWarning(Loc.T("刷新失败：") + ex.Message);
            }
        }
        finally
        {
            _isRefreshingPrs = false;
        }
    }

    private static bool IsWip(PrListItem p)
    {
        if (p.Draft)
        {
            return true;
        }

        var title = p.Title?.TrimStart();
        return title != null
               && (title.StartsWith("WIP:", StringComparison.OrdinalIgnoreCase)
                   || title.StartsWith("[WIP]", StringComparison.OrdinalIgnoreCase));
    }

    private void ApplyPrFilter()
    {
        if (!_settingsLoaded)
        {
            return;
        }

        var state = StateCombo.SelectedItem as string ?? "open";
        // 状态统一由下拉决定：open 显示非 WIP，WIP 只显示 WIP，all/closed 不过滤。
        var wantWip = state == "WIP";
        var filtered = state is "all" or "closed"
            ? _allPrs.ToList()
            : _allPrs.Where(p => IsWip(p) == wantWip).ToList();
        var selectedNumber = (PrGrid.SelectedItem as PrListItem)?.Number;
        PrGrid.ItemsSource = filtered;
        if (selectedNumber is int number)
        {
            PrGrid.SelectedItem = filtered.FirstOrDefault(p => p.Number == number);
        }
    }


    private void PrGrid_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (PrGrid.SelectedItem is PrListItem pr)
        {
            PrDetailText.Text =
                $"{Loc.T("标题：")}{pr.Title}\n" +
                $"{Loc.T("编号：")}#{pr.Number}\n" +
                $"head：{pr.HeadSha}\n" +
                $"base：{pr.BaseRef}\n" +
                $"{Loc.T("变更行数：")}{pr.ChangesDisplay}\n" +
                $"{Loc.T("更新时间：")}{pr.UpdatedAt}\n" +
                $"URL：{pr.HtmlUrl}";
        }

        if (_settingsLoaded && !_applyingProfileSettings)
        {
            RefreshRightPanel();
        }
    }

    // ---------- 生成 request ----------

    private async void GenerateButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_service == null)
        {
            ReportWarning(Loc.T("后端服务未初始化。"));
            return;
        }

        try
        {
            using var cts = new CancellationTokenSource();
            SetBusy(true);
            SetStatus(Loc.T("运行中"), Loc.T("生成请求 …"));
            var requestPath = await BuildRequestAsync(cts.Token);
            SetStatus(Loc.T("成功"), Loc.T("已生成 request：") + requestPath);
        }
        catch (OperationCanceledException)
        {
            Log(Loc.T("已取消。"));
            SetStatus(Loc.T("空闲"), Loc.T("已取消。"));
        }
        catch (Exception ex)
        {
            HandleError(Loc.T("生成请求失败"), ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task<string> BuildRequestAsync(CancellationToken ct)
    {
        if (PrGrid.SelectedItem is not PrListItem pr)
        {
            throw new InvalidOperationException(Loc.T("请先在左侧列表选择一个 PR。"));
        }

        return await BuildRequestAsync(pr, CaptureRunOptions(), ct);
    }

    private async Task<string> BuildRequestAsync(
        PrListItem pr, ReviewRunOptions options, CancellationToken ct, string? reuseOutDir = null)
    {
        if (_service == null)
        {
            throw new InvalidOperationException(Loc.T("后端服务未初始化。"));
        }

        var repo = options.RepoPath;
        var author = options.Author;
        if (string.IsNullOrWhiteSpace(author))
        {
            throw new InvalidOperationException(Loc.T("请填写作者（Forgejo 用户名）。"));
        }

        // 断点重跑复用既有目录，保留其中已完成的 seg-* 检查点。
        var outDir = !string.IsNullOrEmpty(reuseOutDir)
            ? reuseOutDir
            : Path.Combine(_service.ReviewsDir, $"gui-{DateTime.Now:yyyyMMdd-HHmmss}-pr{pr.Number}");
        Directory.CreateDirectory(outDir);
        var requestPath = Path.Combine(outDir, "request.json");

        pr.OutputDir = outDir;
        if (ReferenceEquals(PrGrid.SelectedItem, pr))
        {
            OutputDirText.Text = outDir;
        }
        LogFor(pr, Loc.T("生成 request：") + requestPath);

        await _service.GenerateRequestAsync(repo, pr.Number, author, ForgeRepo, requestPath, ct);
        LogFor(pr, Loc.T("request 生成完成。"));
        return requestPath;
    }

    // ---------- 开始审查 ----------

    private async void ReviewButton_Click(object? sender, RoutedEventArgs e)
    {
        if (PrGrid.SelectedItem is not PrListItem pr)
        {
            ReportWarning(Loc.T("请先在左侧列表选择一个 PR。"));
            return;
        }

        if (pr.IsReviewing)
        {
            ReportWarning(Loc.T("该 PR 正在审查中"));
            return;
        }

        await StartReviewAsync(pr, null);
    }

    private async void RetryReviewButton_Click(object? sender, RoutedEventArgs e)
    {
        if (PrGrid.SelectedItem is not PrListItem pr)
        {
            ReportWarning(Loc.T("请先在左侧列表选择一个 PR。"));
            return;
        }

        // 正在跑（含某段已报错但仍在重试/后续分段）时，先取消旧任务再重跑。
        if (pr.IsReviewing)
        {
            LogFor(pr, $"PR #{pr.Number}{Loc.T("：取消当前审查后重跑。")}");
            pr.Cts?.Cancel();
            for (var i = 0; i < 30 && pr.IsReviewing; i++)
            {
                await Task.Delay(100);
            }

            if (pr.IsReviewing)
            {
                ReportWarning(Loc.T("旧任务仍在退出，请稍后再试。"));
                return;
            }
        }

        // 有 request.json 就只换模型重跑；没有则走完整流程重新生成。
        await StartReviewAsync(pr, pr.LastRequestPath);
    }

    private void SelectAllButton_Click(object? sender, RoutedEventArgs e)
    {
        if (PrGrid.ItemsSource is not IEnumerable<PrListItem> all)
        {
            return;
        }

        foreach (var p in all)
        {
            p.IsSelectedForReview = true;
        }
    }

    private void ClearSelectionButton_Click(object? sender, RoutedEventArgs e)
    {
        if (PrGrid.ItemsSource is not IEnumerable<PrListItem> all)
        {
            return;
        }

        foreach (var p in all)
        {
            p.IsSelectedForReview = false;
        }
    }

    private async void BatchReviewButton_Click(object? sender, RoutedEventArgs e)
    {
        var all = (PrGrid.ItemsSource as IEnumerable<PrListItem>)?.ToList() ?? new List<PrListItem>();
        var maxCount = ParseClamped(BatchCountBox.Text, 10, 1, 200);
        var concurrency = ParseClamped(BatchConcurrencyBox.Text, 3, 1, 16);
        var selected = all.Where(p => p.IsSelectedForReview && !p.IsReviewing).ToList();

        if (selected.Count == 0)
        {
            ReportWarning(Loc.T("请先勾选要审查的 PR。"));
            return;
        }

        var targets = selected.Take(maxCount).ToList();
        BatchReviewButton.IsEnabled = false;
        Log(string.Format(Loc.T("批量审查开始：{0} 个 PR（已勾选 {1} 个，并发 {2}）。"), targets.Count, selected.Count, concurrency));
        SetStatus(Loc.T("运行中"), string.Format(Loc.T("批量审查中：{0} 个 PR，并发 {1}。"), targets.Count, concurrency));

        try
        {
            using var sem = new SemaphoreSlim(concurrency);

            async Task RunOne(PrListItem pr)
            {
                await sem.WaitAsync();
                try
                {
                    await StartReviewAsync(pr, null);
                }
                finally
                {
                    sem.Release();
                }
            }

            await Task.WhenAll(targets.Select(RunOne));
            Log(string.Format(Loc.T("批量审查结束：{0} 个 PR。"), targets.Count));
            SetStatus(Loc.T("成功"), string.Format(Loc.T("批量审查结束：{0} 个 PR。"), targets.Count));
        }
        catch (Exception ex)
        {
            HandleError(Loc.T("批量审查"), ex);
        }
        finally
        {
            BatchReviewButton.IsEnabled = true;
        }
    }

    private static int ParseClamped(string? text, int fallback, int min, int max)
    {
        if (!int.TryParse((text ?? string.Empty).Trim(), out var value))
        {
            return fallback;
        }

        return Math.Clamp(value, min, max);
    }


    private static string? ReadOptionalText(TextBox box)
    {
        var text = (box.Text ?? string.Empty).Trim();
        return text.Length == 0 ? null : text;
    }


    /// <summary>刷新只读的自动质量推导显示；模型切换/语言切换/加载设置后调用。</summary>
    private void UpdateQualityAutoText()
    {
        var profile = QualityResolver.ResolveQuality(ModelBox.SelectedItem as ModelInfo);
        var selectedEffort = GetSelectedEffortForBackend();
        if (!string.IsNullOrEmpty(selectedEffort))
        {
            profile = profile with { Effort = selectedEffort };
        }
        QualityAutoText.Text = Loc.T("自动推导：") + profile.Describe();
    }

    private async Task StartReviewAsync(PrListItem pr, string? existingRequestPath)
    {
        if (_selectedApiKind == ApiKind.SystemOne)
        {
            ReportWarning(Loc.T("System One API 当前 Fairies 审查器暂不支持，无法开始审查。"));
            return;
        }

        if (_service == null)
        {
            return;
        }

        if (pr.IsReviewing)
        {
            ReportWarning(Loc.T("该 PR 正在审查中"));
            return;
        }

        pr.Cts?.Dispose();
        var cts = new CancellationTokenSource();
        pr.Cts = cts;
        var token = cts.Token;
        pr.IsReviewing = true;
        pr.LiveLog.Clear();
        SetPrProgress(pr, 10, $"PR #{pr.Number} · {Loc.T("准备中")}");
        UpdateReviewButtons();

        try
        {
            // 启动瞬间捕获本 PR 的完整配置，之后不再读共享 UI，
            // 否则并行审查时会被其他 PR 的切换覆盖。
            var options = CaptureRunOptions();
            // 历史记录 / 中断重跑：复用该 PR 既有输出目录，让已完成段走检查点跳过。
            var reuseOutDir = existingRequestPath != null
                              && pr.OutputDir != null
                              && Directory.Exists(pr.OutputDir)
                ? pr.OutputDir
                : null;
            var ok = await RunReviewForPrAsync(pr, options, token, existingRequestPath, reuseOutDir);
            pr.ReviewState = options.DryRun
                ? Loc.T("已生成 request")
                : ok ? Loc.T("完成") : (pr.ReviewState == "partial" ? "partial" : Loc.T("失败"));
            SetPrProgress(pr, options.DryRun ? 0 : 100, $"PR #{pr.Number} · {pr.ReviewState}");
        }
        catch (OperationCanceledException)
        {
            pr.ReviewState = Loc.T("已取消");
            SetPrProgress(pr, 100, $"PR #{pr.Number} · {pr.ReviewState}");
        }
        catch (Exception ex)
        {
            pr.ReviewState = Loc.T("失败");
            SetPrProgress(pr, 100, $"PR #{pr.Number} · {pr.ReviewState}");
            LogFor(pr, ex.Message);
        }
        finally
        {
            pr.IsReviewing = false;
            pr.Cts?.Dispose();
            pr.Cts = null;
            UpdateReviewButtons();
            if (ReferenceEquals(PrGrid.SelectedItem, pr))
            {
                RefreshRightPanel();
            }
        }
    }

    private async Task<bool> RunReviewForPrAsync(
        PrListItem pr, ReviewRunOptions options, CancellationToken ct,
        string? existingRequestPath = null, string? reuseOutDir = null)
    {
        var requestPath = !string.IsNullOrWhiteSpace(existingRequestPath) && File.Exists(existingRequestPath)
            ? existingRequestPath
            : await BuildRequestAsync(pr, options, ct, reuseOutDir);
        pr.LastRequestPath = requestPath;

        if (options.DryRun)
        {
            LogFor(pr, $"PR #{pr.Number} DryRun{Loc.T("：已生成 request，未调用模型。")}");
            SetStatus(Loc.T("成功"), Loc.T("DryRun：已生成 request，未调用模型。"));
            SetPrProgress(pr, 0, Loc.T("空闲"));
            return true;
        }

        var spec = BuildModelSpec(options);
        var repo = options.RepoPath;
        var facts = options.ProjectFactsFile ?? string.Empty;
        if (facts.Length > 0 && !File.Exists(facts))
        {
            throw new FileNotFoundException(Loc.T("项目事实文件不存在：") + facts);
        }

        var env = BuildEnv(options);
        if (options.SegmentReview)
        {
            var segments = TryLoadSegments(pr, requestPath, options);
            if (segments.Count > 1)
            {
                return await RunSegmentedReviewAsync(
                    pr, options, ct, requestPath, spec, repo,
                    facts.Length > 0 ? facts : null, env, segments);
            }
        }

        var worksetPath = Path.Combine(
            Path.GetDirectoryName(requestPath) ?? _service!.ReviewsDir,
            "workset.json");
        StartPhaseWatch(pr, worksetPath);
        try
        {
            const int maxAttempts = 5;
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                var attemptLines = new List<string>();
                void RunLog(string line)
                {
                    LogFor(pr, line);
                    attemptLines.Add(line);
                }

                LogFor(pr, string.Format(
                    Loc.T("PR #{0} 调用审查：model={1}（第 {2}/{3} 次）"),
                    pr.Number, spec, attempt, maxAttempts));
                SetStatus(Loc.T("运行中"), string.Format(
                    Loc.T("审查中（PR #{0}，{1}，第 {2}/{3} 次）…"),
                    pr.Number, spec, attempt, maxAttempts));

                pr.PhaseProcessRunning = true;
                var (code, stdout) = await _service!.RunReviewAsync(
                    repo,
                    spec,
                    facts.Length > 0 ? facts : null,
                    requestPath,
                    worksetPath,
                    options.ServiceTier,
                    options.Stream,
                    options.SplitGranularity,
                    options.ForceReview,
                    options.Quality,
                    options.ExtraModel,
                    options.CombineModel,
                    env,
                    RunLog,
                    ct);

                SaveVerdict(pr, stdout);
                SaveReviewLog(pr);

                if (code == 0)
                {
                    var verdict = ParseVerdict(stdout);
                    ShowVerdict(verdict, stdout);
                    LogFor(pr, string.Format(Loc.T("PR #{0} 审查结束，退出码 0。"), pr.Number));
                    SetStatus(Loc.T("成功"), string.Format(Loc.T("PR #{0} 审查结束，退出码 0。"), pr.Number));
                    SetPrProgress(pr, 100, DescribePhase(ReviewPhase.Done, string.Empty));
                    pr.LastRequestPath = requestPath;
                    return true;
                }

                var errorText = string.Join("\n", attemptLines);
                if (IsRetryableReviewError(errorText) && attempt < maxAttempts)
                {
                    LogFor(pr, string.Format(
                        Loc.T("PR #{0} 连接中断，准备重连（{1}/{2}）…"),
                        pr.Number, attempt, maxAttempts - 1));
                    SetStatus(Loc.T("运行中"), string.Format(Loc.T("连接中断，正在重连（{0}/{1}）…"), attempt, maxAttempts - 1));
                    await Task.Delay(TimeSpan.FromSeconds(attempt * 2), ct);
                    continue;
                }

                ShowVerdict(ParseVerdict(stdout), stdout);
                LogFor(pr, string.Format(Loc.T("PR #{0} 审查结束，退出码 {1}。"), pr.Number, code));
                SetStatus(Loc.T("失败"), string.Format(Loc.T("PR #{0} 审查结束，退出码 {1}。可选择其他模型后点「换模型重跑」。"), pr.Number, code));
                SetPrProgress(pr, 100, DescribePhase(ReviewPhase.Failed, string.Empty));
                pr.LastRequestPath = requestPath;
                return false;
            }

            return false;
        }
        finally
        {
            StopPhaseWatch(pr);
        }
    }

    /// <summary>读取 request.json 的 patch 并按目标字节与文件数上限分段；失败或无 patch 时返回空（走单次路径）。</summary>
    private List<ReviewSegment> TryLoadSegments(PrListItem pr, string requestPath, ReviewRunOptions options)
    {
        try
        {
            var json = File.ReadAllText(requestPath, Encoding.UTF8);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("patch", out var patchElement)
                || patchElement.ValueKind != JsonValueKind.String)
            {
                return new List<ReviewSegment>();
            }

            return ReviewSplitter.Split(
                patchElement.GetString() ?? string.Empty,
                options.SegmentFiles,
                options.SegmentBytes);
        }
        catch (Exception ex)
        {
            LogFor(pr, Loc.T("读取 patch 分段失败，退回单次审查：") + ex.Message);
            return new List<ReviewSegment>();
        }
    }

    /// <summary>复制原 request JSON 到 seg-{label} 目录，替换 patch 与 changed_files。</summary>
    private static string WriteSegmentRequest(string requestPath, ReviewSegment segment, string label)
    {
        var json = File.ReadAllText(requestPath, Encoding.UTF8);
        if (JsonNode.Parse(json) is not JsonObject root)
        {
            throw new InvalidOperationException(Loc.T("request.json 不是 JSON 对象：") + requestPath);
        }

        root["patch"] = segment.Patch;
        if (root["pull_request"] is JsonObject pullRequest)
        {
            pullRequest["changed_files"] = segment.Files.Count;
        }

        var dir = Path.Combine(Path.GetDirectoryName(requestPath) ?? ".", $"seg-{label}");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, "request.json");
        File.WriteAllText(target, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(false));
        return target;
    }

    /// <summary>一次分段执行所需的快照；避免二分/重试时重复传递整串参数。</summary>
    private sealed class SegmentRunContext
    {
        public PrListItem Pr { get; init; } = null!;
        public string RequestPath { get; init; } = "";
        public string Spec { get; init; } = "";
        public string Repo { get; init; } = "";
        public string? Facts { get; init; }
        public IReadOnlyDictionary<string, string> Env { get; init; } = new Dictionary<string, string>();
        public ReviewRunOptions Options { get; init; } = new();
        public CancellationToken Ct { get; init; }
    }

    /// <summary>单段执行结果；失败时 Failure 为可直接汇总的文字，Code 为该段最终的退出码。</summary>
    private readonly record struct SegmentOutcome(bool Ok, IReadOnlyList<Verdict> Verdicts, string Failure, int Code);

    /// <summary>
    /// 分段审查：逐段独立 request/workset 调用 Fairies，完整透传质量参数。
    /// 每段成功即落盘 <c>seg-{label}/verdict.json</c> 与 <c>seg-{label}/meta.json</c> 检查点，
    /// 重跑时模型与段 patch 哈希一致才跳过该段；
    /// 失败段写 <c>failed.json</c>，汇总按失败段数给出 partial / reply_no_verdict。
    /// </summary>
    private async Task<bool> RunSegmentedReviewAsync(
        PrListItem pr,
        ReviewRunOptions options,
        CancellationToken ct,
        string requestPath,
        string spec,
        string repo,
        string? facts,
        IReadOnlyDictionary<string, string> env,
        List<ReviewSegment> segments)
    {
        var outDir = Path.GetDirectoryName(requestPath) ?? _service!.ReviewsDir;
        var total = segments.Count;
        var failedTopSegments = 0;
        var bestRank = -1;
        var bestClass = "skip";
        var messages = new List<string>();
        var context = new SegmentRunContext
        {
            Pr = pr,
            RequestPath = requestPath,
            Spec = spec,
            Repo = repo,
            Facts = facts,
            Env = env,
            Options = options,
            Ct = ct,
        };

        for (var i = 1; i <= total; i++)
        {
            ct.ThrowIfCancellationRequested();
            var segment = segments[i - 1];
            var label = i.ToString("D2", CultureInfo.InvariantCulture);
            var segDir = Path.Combine(outDir, $"seg-{label}");
            var startPercent = Math.Clamp(10 + (int)(80.0 * (i - 1) / total), 0, 99);
            var segmentHash = ComputePatchHash(segment.Patch);

            // 顶层段目录与 label 一一对应；二分产生的 seg-{label}-{h} 子段不单独复用。
            // 复用前校验 meta.json：模型或段 patch 变了就重跑，避免拿旧模型的结果充数。
            var reused = TryLoadSegmentVerdict(segDir, options.ModelId, segmentHash);
            if (reused != null)
            {
                LogFor(pr, string.Format(Loc.T("PR #{0} 分段 {1}/{2} 复用已完成的检查点：{3}"), pr.Number, i, total, segDir));
                ApplyVerdict(reused, i);
            }
            else
            {
                var outcome = await RunSegmentWithFallbackAsync(
                    context, segment, i, total, label, depth: 0, progressPercent: startPercent);
                if (outcome.Ok)
                {
                    var merged = MergeSegmentVerdicts(outcome.Verdicts);
                    SaveSegmentVerdict(pr, segDir, merged, options.ModelId, segmentHash);
                    ApplyVerdict(merged, i);
                }
                else
                {
                    failedTopSegments++;
                    SaveSegmentFailure(pr, segDir, outcome.Code, outcome.Failure);
                    LogFor(pr, string.Format(Loc.T("PR #{0} 分段 {1}/{2} 失败：{3}"), pr.Number, i, total, outcome.Failure));
                }
            }

            SetPrProgress(pr, Math.Clamp(10 + (int)(80.0 * i / total), 0, 99),
                string.Format(Loc.T("PR #{0} · 分段 {1}/{2}"), pr.Number, i, total));
        }

        void ApplyVerdict(Verdict verdict, int segmentIndex)
        {
            var rank = VerdictRank(verdict.Classification);
            if (rank > bestRank)
            {
                bestRank = rank;
                bestClass = verdict.Classification ?? "skip";
            }

            var msg = verdict.Message?.Trim();
            if (string.IsNullOrEmpty(msg) || msg == "placeholder")
            {
                msg = string.Format(Loc.T("(第 {0} 段无内容)"), segmentIndex);
            }

            messages.Add(msg);
        }

        var allOk = failedTopSegments == 0;
        var classification = allOk
            ? bestClass
            : failedTopSegments == total ? "reply_no_verdict" : "partial";

        var message = allOk
            ? BuildSegmentSummary(messages)
            : string.Format(Loc.T("⚠️ 失败段：{0}/{1}（可断点重试）"), failedTopSegments, total);
        if (!allOk && messages.Count > 0)
        {
            message += "\n\n" + BuildSegmentSummary(messages);
        }

        if (classification == "partial")
        {
            pr.ReviewState = "partial";
        }

        var summary = new Verdict
        {
            Classification = classification,
            Message = message,
        };
        WriteSummaryVerdict(pr, outDir, summary);
        ShowVerdict(summary, summary.Message ?? string.Empty);
        SaveReviewLog(pr);

        SetPrProgress(pr, 100, DescribePhase(allOk ? ReviewPhase.Done : ReviewPhase.Failed, string.Empty));
        SetStatus(allOk ? Loc.T("成功") : Loc.T("失败"),
            allOk
                ? string.Format(Loc.T("PR #{0} 分段审查完成：{1} 段，classification={2}。"), pr.Number, total, classification)
                : string.Format(
                    Loc.T("PR #{0} 分段审查失败 {1}/{2} 段，classification={3}（可断点重试）。"),
                    pr.Number, failedTopSegments, total, classification));
        LogFor(pr, string.Format(
            Loc.T("PR #{0} 分段审查汇总完成：classification={1}，失败顶层段 {2}/{3}。"),
            pr.Number, classification, failedTopSegments, total));
        return allOk;
    }

    /// <summary>
    /// 执行一段；首层失败且文件数 &gt; 1 时按文件数折半二分一次，
    /// 子段各自再执行一次，子段仍失败才记该段失败（最多递归 1 层）。
    /// </summary>
    private async Task<SegmentOutcome> RunSegmentWithFallbackAsync(
        SegmentRunContext context,
        ReviewSegment segment,
        int index,
        int total,
        string label,
        int depth,
        int progressPercent)
    {
        var pr = context.Pr;
        var display = string.Format(Loc.T("分段 {0}/{1}"), index, total) + (depth > 0 ? Loc.T("（细分）") : "");
        SetPrProgress(pr, progressPercent, $"PR #{pr.Number} · {display}");

        var (code, stdout) = await RunSegmentOnceAsync(segment, index, total, label, depth > 0, context);

        if (code != 0 && depth == 0 && segment.Files.Count > 1)
        {
            var halves = ReviewSplitter.Split(
                segment.Patch, Math.Max(1, segment.Files.Count / 2), int.MaxValue);
            if (halves.Count > 1)
            {
                LogFor(pr, string.Format(
                    Loc.T("PR #{0} {1} 失败（退出码 {2}），拆成 {3} 个子段重试…"),
                    pr.Number, display, code, halves.Count));
                var verdicts = new List<Verdict>();
                var failures = new List<string>();
                for (var h = 0; h < halves.Count; h++)
                {
                    context.Ct.ThrowIfCancellationRequested();
                    var child = await RunSegmentWithFallbackAsync(
                        context, halves[h], index, total, $"{label}-{h + 1}", depth + 1, progressPercent);
                    verdicts.AddRange(child.Verdicts);
                    if (!child.Ok)
                    {
                        failures.Add(child.Failure);
                    }
                }

                return failures.Count == 0 && verdicts.Count > 0
                    ? new SegmentOutcome(true, verdicts, "", 0)
                    : new SegmentOutcome(false, verdicts,
                        string.Format(Loc.T("第 {0} 段失败（细分后仍失败：{1}）"), index, string.Join("；", failures)), code);
            }
        }

        if (code != 0 && depth == 0)
        {
            LogFor(pr, string.Format(Loc.T("PR #{0} {1} 失败（退出码 {2}），重试一次…"), pr.Number, display, code));
            (code, stdout) = await RunSegmentOnceAsync(
                segment, index, total, label, subdivided: false, context);
        }

        var verdict = ParseVerdict(stdout);
        if (code != 0 || verdict == null)
        {
            var suffix = depth > 0 ? Loc.T("（细分）") : "";
            return new SegmentOutcome(false, Array.Empty<Verdict>(),
                string.Format(Loc.T("第 {0} 段{1}失败：退出码 {2}，无法解析 verdict"), index, suffix, code), code);
        }

        return new SegmentOutcome(true, new[] { verdict }, "", 0);
    }

    /// <summary>写入该段 request 并执行一次 Fairies 调用；日志行带段号，细分时带「（细分）」。</summary>
    private async Task<(int Code, string Stdout)> RunSegmentOnceAsync(
        ReviewSegment segment,
        int index,
        int total,
        string label,
        bool subdivided,
        SegmentRunContext context)
    {
        var pr = context.Pr;
        var display = string.Format(Loc.T("分段 {0}/{1}"), index, total) + (subdivided ? Loc.T("（细分）") : "");
        var segRequestPath = WriteSegmentRequest(context.RequestPath, segment, label);
        var worksetPath = Path.Combine(Path.GetDirectoryName(segRequestPath)!, "workset.json");

        LogFor(pr, string.Format(
            Loc.T("PR #{0} {1}：{2} 个文件 → {3}"),
            pr.Number, display, segment.Files.Count, segRequestPath));
        StartPhaseWatch(pr, worksetPath);
        try
        {
            void SegLog(string line) => LogFor(pr, line);

            return await _service!.RunReviewAsync(
                context.Repo,
                context.Spec,
                context.Facts,
                segRequestPath,
                worksetPath,
                context.Options.ServiceTier,
                context.Options.Stream,
                context.Options.SplitGranularity,
                context.Options.ForceReview,
                context.Options.Quality,
                context.Options.ExtraModel,
                context.Options.CombineModel,
                context.Env,
                SegLog,
                context.Ct);
        }
        finally
        {
            StopPhaseWatch(pr);
        }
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

    /// <summary>分类严重度排序：major &gt; moderate &gt; minor &gt; approve &gt; skip/未知。</summary>
    private static int VerdictRank(string? classification) => classification switch
    {
        "major_issues" => 4,
        "moderate_issues" => 3,
        "minor_issues_approve" => 2,
        "approve" => 1,
        _ => 0,
    };

    private void WriteSummaryVerdict(PrListItem pr, string outDir, Verdict summary)
    {
        try
        {
            var target = Path.Combine(outDir, "verdict.json");
            var json = JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(target, json + Environment.NewLine, new UTF8Encoding(false));
            LogFor(pr, Loc.T("已保存分段汇总 verdict：") + target);
        }
        catch (Exception ex)
        {
            LogFor(pr, Loc.T("保存分段汇总 verdict 失败：") + ex.Message);
        }
    }

    /// <summary>段 patch 的 SHA256（UTF-8，大写十六进制），用于判定检查点是否仍对应当前分段。</summary>
    private static string ComputePatchHash(string patch)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(patch ?? string.Empty)));

    /// <summary>写 <c>meta.json</c>：记录该段使用的模型、patch 哈希与文件列表，作为复用前置条件。</summary>
    private static void SaveSegmentMeta(string segDir, string model, string patchHash, IReadOnlyList<string> files)
    {
        Directory.CreateDirectory(segDir);
        var meta = new
        {
            model,
            patchHash,
            files = files.Count > 0 ? files : Array.Empty<string>(),
        };
        var json = JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(segDir, "meta.json"), json + Environment.NewLine, new UTF8Encoding(false));
    }

    /// <summary>meta.json 存在且模型（Ordinal）与段 patch 哈希（OrdinalIgnoreCase）都一致才可复用；解析失败按不匹配处理。</summary>
    private static bool SegmentMetaMatches(string segDir, string model, string patchHash)
    {
        var path = Path.Combine(segDir, "meta.json");
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            var root = doc.RootElement;
            if (!root.TryGetProperty("model", out var metaModel)
                || metaModel.ValueKind != JsonValueKind.String
                || !string.Equals(metaModel.GetString(), model, StringComparison.Ordinal))
            {
                return false;
            }

            return root.TryGetProperty("patchHash", out var metaHash)
                && metaHash.ValueKind == JsonValueKind.String
                && string.Equals(metaHash.GetString(), patchHash, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>读取段检查点：meta 校验通过且 <c>classification</c> 非空才算有效，否则该段需要重跑。</summary>
    private static Verdict? TryLoadSegmentVerdict(string segDir, string model, string patchHash)
    {
        if (!SegmentMetaMatches(segDir, model, patchHash))
        {
            return null;
        }

        var path = Path.Combine(segDir, "verdict.json");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var verdict = JsonSerializer.Deserialize<Verdict>(File.ReadAllText(path, Encoding.UTF8));
            return string.IsNullOrWhiteSpace(verdict?.Classification) ? null : verdict;
        }
        catch
        {
            // 检查点损坏按缺失处理，重跑该段即可修复。
            return null;
        }
    }

    /// <summary>从段 request.json 的 patch 提取该段文件列表，写入 meta 供人工核对。</summary>
    private static IReadOnlyList<string> ReadSegmentFileList(string segDir)
    {
        var path = Path.Combine(segDir, "request.json");
        if (!File.Exists(path))
        {
            return Array.Empty<string>();
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            if (!doc.RootElement.TryGetProperty("patch", out var patchElement)
                || patchElement.ValueKind != JsonValueKind.String)
            {
                return Array.Empty<string>();
            }

            // 整段 patch 不切分（上限取 int.MaxValue），只借 Split 的文件解析结果。
            return ReviewSplitter.Split(patchElement.GetString() ?? string.Empty, int.MaxValue, int.MaxValue)
                .SelectMany(segment => segment.Files)
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private void SaveSegmentVerdict(
        PrListItem pr, string segDir, Verdict verdict, string model, string patchHash)
    {
        try
        {
            Directory.CreateDirectory(segDir);
            var target = Path.Combine(segDir, "verdict.json");
            var json = JsonSerializer.Serialize(verdict, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(target, json + Environment.NewLine, new UTF8Encoding(false));

            // verdict 与 meta 一起更新，复用判断才不会读到上一次模型留下的半套检查点。
            SaveSegmentMeta(segDir, model, patchHash, ReadSegmentFileList(segDir));

            // 该段此前失败过的标记已作废，避免下次重跑又被判为待重跑。
            var failedPath = Path.Combine(segDir, "failed.json");
            if (File.Exists(failedPath))
            {
                File.Delete(failedPath);
            }

            LogFor(pr, Loc.T("已保存段检查点：") + target);
        }
        catch (Exception ex)
        {
            LogFor(pr, Loc.T("保存段检查点失败：") + ex.Message);
        }
    }

    private void SaveSegmentFailure(PrListItem pr, string segDir, int code, string failure)
    {
        try
        {
            Directory.CreateDirectory(segDir);
            var target = Path.Combine(segDir, "failed.json");
            var firstLine = (failure ?? string.Empty)
                .Replace("\r\n", "\n")
                .Split('\n')[0]
                .Trim();
            var json = JsonSerializer.Serialize(new { code, message = firstLine });
            File.WriteAllText(target, json + Environment.NewLine, new UTF8Encoding(false));
            LogFor(pr, Loc.T("已记录失败段：") + target);
        }
        catch (Exception ex)
        {
            LogFor(pr, Loc.T("保存失败段标记失败：") + ex.Message);
        }
    }

    /// <summary>细分成功时把多个子段 verdict 合并为一个顶层段检查点（取最高严重度）。</summary>
    private static Verdict MergeSegmentVerdicts(IReadOnlyList<Verdict> verdicts)
    {
        if (verdicts.Count == 1)
        {
            return verdicts[0];
        }

        var bestRank = -1;
        var bestClass = "skip";
        var messages = new List<string>();
        foreach (var verdict in verdicts)
        {
            var rank = VerdictRank(verdict.Classification);
            if (rank > bestRank)
            {
                bestRank = rank;
                bestClass = verdict.Classification ?? "skip";
            }

            messages.Add(verdict.Message ?? string.Empty);
        }

        return new Verdict
        {
            Classification = bestClass,
            Message = string.Join("\n\n---\n\n", messages),
        };
    }

    private static bool IsRetryableReviewError(string text)
    {
        var value = text ?? string.Empty;
        foreach (var marker in new[]
                 {
                     "APIConnectionError", "APITimeoutError", "Connection error", "ConnectionError",
                     "Timeout", "timed out", "RateLimit", "429", "502", "503", "504",
                     "ServerError", "Internal Server Error", "temporarily unavailable",
                     "Didn't receive a `response.completed` event", "response.completed",
                     "stream ended without response.completed", "APIStatusError", "408",
                     "SchemaError", "missing required key", "did not match the requested schema",
                 })
        {
            if (value.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private void CancelButton_Click(object? sender, RoutedEventArgs e)
    {
        if (PrGrid.SelectedItem is not PrListItem pr || pr.Cts == null)
        {
            ReportWarning(Loc.T("当前没有正在运行的审查。"));
            return;
        }

        pr.Cts.Cancel();
        LogFor(pr, Loc.T("已请求取消。"));
    }

    // ---------- 审查阶段监听 ----------

    /// <summary>在审查子进程启动前创建 workset 文件并开始轮询；每个 PR 独立监听。</summary>
    private void StartPhaseWatch(PrListItem pr, string worksetPath)
    {
        StopPhaseWatch(pr);
        BackendService.EnsureWorksetFile(worksetPath);
        pr.PhaseProcessRunning = false;
        var watcher = new WorksetWatcher(worksetPath, TimeSpan.FromMilliseconds(500));
        // Updated 在后台线程触发，必须切回 UI 线程再改 PrListItem。
        watcher.Updated += snapshot => Dispatcher.UIThread.Post(() => ApplyWorksetSnapshot(pr, snapshot));
        pr.Watcher = watcher;
        watcher.Start();
    }

    private void StopPhaseWatch(PrListItem pr)
    {
        var watcher = pr.Watcher;
        pr.Watcher = null;
        pr.PhaseProcessRunning = false;
        if (watcher == null)
        {
            return;
        }

        watcher.Stop();
        watcher.Dispose();
    }

    private void ApplyWorksetSnapshot(PrListItem pr, WorksetSnapshot snapshot)
    {
        var phase = ReviewPhaseMap.FromWorkset(snapshot, pr.PhaseProcessRunning);
        if (phase == ReviewPhase.Idle)
        {
            // 进程已退出且无阶段记录：终态由审查调用方写入，这里不回退。
            return;
        }

        var detail = ReviewPhaseMap.Detail(snapshot);
        pr.ReviewState = DescribePhase(phase, detail);
        SetPrProgress(pr, ReviewPhaseMap.Percent(snapshot), $"PR #{pr.Number} · {pr.ReviewState}");
    }

    private static string DescribePhase(ReviewPhase phase, string detail)
    {
        if (phase == ReviewPhase.Reviewing && detail.Length > 0)
        {
            return $"{Loc.T("审查中")} ({detail})";
        }

        return phase switch
        {
            ReviewPhase.Queued => Loc.T("已排队"),
            ReviewPhase.Preparing => Loc.T("准备中"),
            ReviewPhase.Triaging => Loc.T("预筛"),
            ReviewPhase.Reviewing => Loc.T("审查中"),
            ReviewPhase.Combining => Loc.T("综合"),
            ReviewPhase.Vetting => Loc.T("复核"),
            ReviewPhase.Done => Loc.T("完成"),
            ReviewPhase.Failed => Loc.T("失败"),
            ReviewPhase.Cancelled => Loc.T("已取消"),
            _ => "—",
        };
    }

    /// <summary>同步底部阶段指示器与阶段文字；value 夹到 0..100。</summary>
    private void SetReviewProgress(double value, string phaseText)
    {
        ProgressPhaseText.Text = phaseText;
        var v = Math.Clamp(value, 0, 100);
        var failed = phaseText.Contains(Loc.T("失败"), StringComparison.Ordinal);
        var cancelled = phaseText.Contains(Loc.T("已取消"), StringComparison.Ordinal);

        int active;
        if (v <= 0) { active = -1; }
        else if (v < 20) { active = 0; }   // 10 = 准备
        else if (v < 40) { active = 1; }   // 20 = 预筛
        else if (v < 80) { active = 2; }   // 40-70 = 审查
        else if (v < 90) { active = 3; }   // 80 = 综合
        else if (v < 100) { active = 4; }  // 90 = 复核
        else { active = 5; }               // 100 = 完成/失败/取消

        var names = new[]
        {
            Loc.T("准备"), Loc.T("预筛"), Loc.T("审查"),
            Loc.T("综合"), Loc.T("复核"), Loc.T("完成"),
        };

        for (var i = 0; i < names.Length; i++)
        {
            var (border, label) = i switch
            {
                0 => (StageBorder0, StageText0),
                1 => (StageBorder1, StageText1),
                2 => (StageBorder2, StageText2),
                3 => (StageBorder3, StageText3),
                4 => (StageBorder4, StageText4),
                _ => (StageBorder5, StageText5),
            };

            string glyph;
            string background;
            if (i < active)
            {
                glyph = "✓";
                background = "#DDF4DD";
            }
            else if (i == active)
            {
                if (failed) { glyph = "✕"; background = "#FBE0E0"; }
                else if (cancelled) { glyph = "—"; background = "#EEEEEE"; }
                else if (v >= 100) { glyph = "✓"; background = "#DDF4DD"; }
                else { glyph = "●"; background = "#DCEBFF"; }
            }
            else
            {
                glyph = "○";
                background = "#EEEEEE";
            }

            label.Text = $"{glyph} {names[i]}";
            border.Background = Brush.Parse(background);
        }
    }

    /// <summary>把一行日志写入该 PR 独立缓冲；若该 PR 为当前选中项，同步刷新底部日志区。</summary>
    private void LogFor(PrListItem pr, string line)
    {
        pr.LiveLog.AppendLine($"[{DateTime.Now:HH:mm:ss}] {line}");
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(PrGrid.SelectedItem, pr))
                {
                    Log(line);
                }
            });
            return;
        }

        if (ReferenceEquals(PrGrid.SelectedItem, pr))
        {
            Log(line);
        }
    }

    /// <summary>写入该 PR 独立进度；若该 PR 为当前选中项，同步刷新底部阶段条。</summary>
    private void SetPrProgress(PrListItem pr, double value, string text)
    {
        pr.ProgressValue = value;
        pr.ProgressText = text;
        if (ReferenceEquals(PrGrid.SelectedItem, pr))
        {
            SetReviewProgress(value, text);
        }
    }

    /// <summary>按当前选中 PR 重刷右侧面板（配置、日志、进度、输出目录）。</summary>
    private void RefreshRightPanel()
    {
        var pr = PrGrid.SelectedItem as PrListItem;
        CurrentPrText.Text = pr == null
            ? Loc.T("当前 PR：（未选择）")
            : string.Format(Loc.T("当前 PR：#{0} · {1}"), pr.Number, pr.Title);
        if (pr != null)
        {
            ApplyProfileForPr(pr);
            LogBox.Text = pr.LiveLog.ToString();
            SetReviewProgress(pr.ProgressValue, pr.ProgressText);
            OutputDirText.Text = pr.OutputDir ?? Loc.T("（尚未生成）");
        }
        else
        {
            LogBox.Text = "";
            SetReviewProgress(0, Loc.T("空闲"));
            OutputDirText.Text = Loc.T("（尚未生成）");
        }

        LoadHistoryFor(pr);
        UpdateReviewButtons();
    }

    /// <summary>加载选中 PR 的本地历史审查；未跑过本次会话时默认展示最新一条。</summary>
    private void LoadHistoryFor(PrListItem? pr)
    {
        _applyingHistory = true;
        try
        {
            if (pr == null || _service == null)
            {
                HistoryCombo.ItemsSource = null;
                HistoryCombo.SelectedItem = null;
                return;
            }

            var entries = ReviewHistory.Load(_service.ReviewsDir, pr.Number);
            HistoryCombo.ItemsSource = entries;
            var selected = entries.FirstOrDefault(e =>
                               string.Equals(e.DirPath, pr.OutputDir, StringComparison.Ordinal))
                           ?? entries.FirstOrDefault();
            HistoryCombo.SelectedItem = selected;

            if (selected != null)
            {
                var reqPath = Path.Combine(selected.DirPath, "request.json");
                if (File.Exists(reqPath))
                {
                    pr.LastRequestPath = reqPath;
                }
            }

            if (selected != null && pr.LiveLog.Length == 0)
            {
                ShowHistoryEntry(selected);
            }
        }
        catch (Exception ex)
        {
            Log(Loc.T("加载历史审查失败：") + ex.Message);
        }
        finally
        {
            _applyingHistory = false;
        }
    }

    private void HistoryCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_applyingHistory || HistoryCombo.SelectedItem is not ReviewHistoryEntry entry)
        {
            return;
        }

        ShowHistoryEntry(entry);
    }

    private void ShowHistoryEntry(ReviewHistoryEntry entry)
    {
        ShowVerdict(
            new Verdict { Classification = entry.VerdictClass, Message = entry.VerdictMessage },
            entry.VerdictMessage ?? string.Empty);

        try
        {
            var logPath = Path.Combine(entry.DirPath, "review.log");
            LogBox.Text = File.Exists(logPath) ? File.ReadAllText(logPath) : string.Empty;
        }
        catch
        {
            LogBox.Text = string.Empty;
        }

        OutputDirText.Text = entry.DirPath;
        if (PrGrid.SelectedItem is PrListItem pr)
        {
            pr.OutputDir = entry.DirPath;
            // 选中历史（含失败记录）后，重跑可直接复用该次 request.json，无需重新拉 PR。
            var reqPath = Path.Combine(entry.DirPath, "request.json");
            if (File.Exists(reqPath))
            {
                pr.LastRequestPath = reqPath;
            }
            UpdateReviewButtons();
        }
    }

    /// <summary>按当前选中 PR 的运行态与 API 类型刷新审查/取消/重跑按钮可用性。</summary>
    private void UpdateReviewButtons()
    {
        var pr = PrGrid.SelectedItem as PrListItem;
        ReviewButton.IsEnabled = pr != null && !pr.IsReviewing && _selectedApiKind != ApiKind.SystemOne;
        CancelButton.IsEnabled = pr?.IsReviewing == true;
        RetryReviewButton.IsEnabled = pr != null && _selectedApiKind != ApiKind.SystemOne;
    }

    // ---------- PR 详情 ----------

    private async void PrGrid_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (PrGrid.SelectedItem is not PrListItem pr)
        {
            return;
        }

        await OpenPrDetailAsync(pr);
    }

    private async Task OpenPrDetailAsync(PrListItem pr)
    {
        if (_service == null)
        {
            ReportWarning(Loc.T("后端服务未初始化。"));
            return;
        }

        var author = AuthorBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(author))
        {
            ReportWarning(Loc.T("请填写作者（Forgejo 用户名）。"));
            return;
        }

        var repo = RepoPathBox.Text?.Trim() ?? "";
        if (!Directory.Exists(repo))
        {
            ReportWarning(Loc.T("请填写有效的仓库路径。"));
            return;
        }

        _detailCts?.Cancel();
        _detailCts?.Dispose();
        _detailCts = new CancellationTokenSource();
        var ct = _detailCts.Token;

        SetStatus(Loc.T("运行中"), string.Format(Loc.T("正在加载 PR #{0} 详情 …"), pr.Number));
        try
        {
            _detailService ??= new PrDetailService(_service);
            var model = await _detailService.LoadAsync(pr, repo, author, ForgeRepo, ct);
            var window = new PrDetailWindow();
            window.ShowDetail(model);
            window.Show(this);
            SetStatus(Loc.T("成功"), string.Format(Loc.T("PR #{0} 详情已打开。"), pr.Number));
        }
        catch (OperationCanceledException)
        {
            Log(string.Format(Loc.T("PR #{0} 详情加载已取消。"), pr.Number));
        }
        catch (Exception ex)
        {
            HandleError(Loc.T("加载 PR 详情失败"), ex);
        }
    }

    // ---------- 结果展示与落盘 ----------

    private static Verdict? ParseVerdict(string stdout)
    {
        var json = JsonUtil.TryExtract(stdout, '{');
        if (json == null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Verdict>(json);
        }
        catch
        {
            return null;
        }
    }

    private void ShowVerdict(Verdict? verdict, string raw)
    {
        if (verdict == null)
        {
            VerdictClassText.Text = Loc.T("无法解析");
            VerdictClassText.Foreground = Brushes.DimGray;
            VerdictMessageBox.Text = raw ?? string.Empty;
            return;
        }

        var cls = verdict.Classification ?? string.Empty;
        VerdictClassText.Text = string.IsNullOrEmpty(cls) ? Loc.T("（空）") : cls;
        VerdictClassText.Foreground = cls switch
        {
            "approve" => Brushes.Green,
            "minor_issues_approve" => Brushes.DarkGoldenrod,
            "moderate_issues" => Brushes.OrangeRed,
            "major_issues" => Brushes.Red,
            _ => Brushes.DimGray,
        };
        VerdictMessageBox.Text = verdict.Message ?? string.Empty;
    }

    private void SaveVerdict(PrListItem pr, string stdout)
    {
        if (pr.OutputDir == null)
        {
            return;
        }

        try
        {
            var json = JsonUtil.TryExtract(stdout, '{');
            var target = Path.Combine(pr.OutputDir, "verdict.json");
            if (string.IsNullOrWhiteSpace(json))
            {
                // A failed run often has no JSON at all.  Writing the raw
                // (possibly empty) output leaves a 2-byte verdict.json that
                // the list renders as PARSE_ERR; record an explicit
                // no-verdict result with the error tail instead.
                var message = (stdout ?? string.Empty).Trim();
                if (message.Length > 4000)
                {
                    message = message[^4000..];
                }

                var payload = "{\"classification\":\"reply_no_verdict\",\"message\":"
                    + JsonSerializer.Serialize(message) + "}";
                File.WriteAllText(target, payload + Environment.NewLine, new UTF8Encoding(false));
                LogFor(pr, Loc.T("已保存无结论 verdict：") + target);
                return;
            }

            File.WriteAllText(target, json.Trim() + Environment.NewLine, new UTF8Encoding(false));
            LogFor(pr, Loc.T("已保存 verdict：") + target);
        }
        catch (Exception ex)
        {
            LogFor(pr, Loc.T("保存 verdict 失败：") + ex.Message);
        }
    }

    private void SaveReviewLog(PrListItem pr)
    {
        if (pr.OutputDir == null)
        {
            return;
        }

        try
        {
            var target = Path.Combine(pr.OutputDir, "review.log");
            File.WriteAllText(target, pr.LiveLog.ToString(), new UTF8Encoding(false));
            LogFor(pr, Loc.T("已保存日志：") + target);
        }
        catch (Exception ex)
        {
            LogFor(pr, Loc.T("保存日志失败：") + ex.Message);
        }
    }

    // ---------- 辅助 ----------

    private string BuildModelSpec(ReviewRunOptions options)
    {
        if (options.ApiKind == ApiKind.SystemOne)
        {
            throw new InvalidOperationException(Loc.T("System One API 当前 Fairies 审查器暂不支持。"));
        }

        if (string.IsNullOrEmpty(options.ModelId))
        {
            throw new InvalidOperationException(Loc.T("请先点“刷新模型列表”并从下拉选择模型。"));
        }

        // effort 唯一来源：QualityResolver.Effort（模型 reasoning_levels 推导）；为空则不带 @ 后缀。
        return options.Quality.ModelSpecWithEffort($"{SpecPrefixFor(options.ApiKind)}:{options.ModelId}");
    }

    /// <summary>按当前 API 类型构造子进程环境：OpenAI/Responses 注入 OPENAI_BASE_URL + OPENAI_API_KEY，
    /// Anthropic/Gemini 仅注入各自 key 变量（Fairies 后端固定端点）。</summary>
    private Dictionary<string, string> BuildEnv(ReviewRunOptions options)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        var kind = options.ApiKind;

        var baseEnv = BaseUrlEnvFor(kind);
        if (baseEnv != null)
        {
            var baseUrl = (options.ApiBaseUrl ?? string.Empty).Trim().TrimEnd('/');
            if (baseUrl.Length > 0)
            {
                env[baseEnv] = baseUrl;
            }
        }

        var keyEnv = KeyEnvFor(kind);
        var key = options.ApiKey;

        if (!string.IsNullOrEmpty(key))
        {
            env[keyEnv] = key!;
        }
        else if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(keyEnv)))
        {
            Log(string.Format(Loc.T("警告：未提供 {0}，若后端需要将被拒绝。"), keyEnv));
        }

        return env;
    }

    private string GetRepoPath()
    {
        var repo = RepoPathBox.Text?.Trim() ?? string.Empty;
        if (repo.Length == 0)
        {
            throw new InvalidOperationException(Loc.T("请填写仓库路径。"));
        }

        if (!Directory.Exists(repo))
        {
            throw new DirectoryNotFoundException(Loc.T("仓库路径不存在：") + repo);
        }

        return repo;
    }

    private ReviewRunOptions CaptureRunOptions()
    {
        var kind = _selectedApiKind;
        var keyEnv = KeyEnvFor(kind);
        var typed = ApiKeyBox.Text;
        var key = !string.IsNullOrEmpty(typed)
            ? typed
            : (_apiKeys.TryGetValue(keyEnv, out var stored) ? stored : null);

        var modelInfo = ModelBox.SelectedItem as ModelInfo;
        var quality = QualityResolver.ResolveQuality(modelInfo);
        // 档位可选：用户在下拉里的选择覆盖默认（默认已是模型最高档）。
        var selectedEffort = GetSelectedEffortForBackend();
        if (!string.IsNullOrEmpty(selectedEffort))
        {
            quality = quality with { Effort = selectedEffort };
        }

        return new ReviewRunOptions
        {
            ApiKind = kind,
            ApiBaseUrl = (ApiBaseUrlText.Text ?? string.Empty).Trim(),
            ModelId = modelInfo?.Id ?? string.Empty,
            Effort = quality.Effort,
            ServiceTier = GetSelectedServiceTierForBackend(),
            Stream = StreamCheck.IsChecked == true,
            SplitGranularity = GetSelectedSplitGranularityTag(),
            ForceReview = ForceReviewCheck.IsChecked == true,
            SegmentReview = SegmentReviewCheck.IsChecked == true,
            SegmentBytes = ReadSegmentBytes(),
            SegmentFiles = ReadSegmentFiles(),
            ProjectFactsFile = ProjectFactsBox.Text?.Trim(),
            DryRun = DryRunCheck.IsChecked == true,
            ApiKey = key,
            RepoPath = GetRepoPath(),
            Author = AuthorBox.Text?.Trim() ?? string.Empty,
            ExtraModel = ReadOptionalText(ExtraModelBox),
            CombineModel = ReadOptionalText(CombineModelBox),
            Quality = quality,
        };
    }

    private void Log(string line)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Log(line));
            return;
        }

        LogBox.Text = (LogBox.Text ?? string.Empty) + $"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}";
        LogBox.CaretIndex = (LogBox.Text ?? string.Empty).Length;
    }

    private void HandleError(string title, Exception ex)
    {
        var message = $"{Loc.T(title)}{Loc.T("：")}{ex.Message}";
        Log(message);
        SetStatus(Loc.T("失败"), message);
        // Avalonia 无内置 MessageBox；用状态栏 + 日志呈现错误，避免阻塞 UI。
    }

    private void ReportWarning(string message)
    {
        Log(message);
        SetStatus(Loc.T("失败"), message);
    }

    private async void BrowseRepoButton_Click(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Loc.T("选择本地 FFmpeg 仓库"),
            AllowMultiple = false,
        });
        if (folders.Count > 0)
        {
            RepoPathBox.Text = folders[0].Path.LocalPath;
        }
    }

    private async void AutoDetectRepoButton_Click(object? sender, RoutedEventArgs e)
    {
        SetStatus(Loc.T("运行中"), Loc.T("正在自动检测本地 FFmpeg 仓库…"));
        try
        {
            var detected = await Task.Run(FindLocalFfmpegRepo);
            if (string.IsNullOrWhiteSpace(detected))
            {
                ReportWarning(Loc.T("未找到本地 FFmpeg clone。请点“浏览…”手动选择。"));
                SetStatus(Loc.T("空闲"), Loc.T("未检测到 FFmpeg 仓库。"));
                return;
            }

            RepoPathBox.Text = detected;
            SaveSettings();
            Log(Loc.T("自动检测到 FFmpeg 仓库：") + detected);
            SetStatus(Loc.T("成功"), Loc.T("已自动检测仓库路径。"));
        }
        catch (Exception ex)
        {
            HandleError(Loc.T("自动检测失败"), ex);
        }
    }

    /// <summary>在常见位置与环境变量中查找本地 FFmpeg git clone（不依赖用户手填）。</summary>
    private static string? FindLocalFfmpegRepo()
    {
        var candidates = new List<string>();

        void AddCandidate(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                return;
            }

            try
            {
                var full = Path.GetFullPath(dir);
                if (IsFfmpegRepo(full) && !candidates.Contains(full, StringComparer.OrdinalIgnoreCase))
                {
                    candidates.Add(full);
                }
            }
            catch
            {
                // 忽略无权限/非法路径。
            }
        }

        foreach (var name in new[] { "FAIRIES_FFMPEG_REPO", "FFMPEG_REPO" })
        {
            AddCandidate(Environment.GetEnvironmentVariable(name));
        }
        if (candidates.Count > 0)
        {
            return candidates[0];
        }

        var cwd = Directory.GetCurrentDirectory();
        var cwdInfo = new DirectoryInfo(cwd);
        while (cwdInfo != null)
        {
            AddCandidate(cwdInfo.FullName);
            cwdInfo = cwdInfo.Parent;
        }

        var workspace = WorkspaceLocator.FindWorkspaceRoot();
        if (workspace != null)
        {
            AddCandidate(workspace);
            ScanForFfmpegRepos(workspace, 3, candidates);
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
        {
            foreach (var root in new[]
            {
                home,
                Path.Combine(home, "source"),
                Path.Combine(home, "Source"),
                Path.Combine(home, "git"),
                Path.Combine(home, "projects"),
                Path.Combine(home, "Projects"),
                Path.Combine(home, "Documents"),
                Path.Combine(home, "Desktop"),
                Path.Combine(home, "Downloads"),
            })
            {
                if (Directory.Exists(root))
                {
                    AddCandidate(root);
                    ScanForFfmpegRepos(root, 3, candidates);
                }
            }
        }

        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady || (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable))
                {
                    continue;
                }

                foreach (var child in Directory.EnumerateDirectories(drive.RootDirectory.FullName))
                {
                    if (Path.GetFileName(child).Contains("ffmpeg", StringComparison.OrdinalIgnoreCase))
                    {
                        AddCandidate(child);
                    }
                }
            }
            catch
            {
                // 忽略不可访问的驱动器。
            }
        }

        return candidates
            .OrderByDescending(ScoreFfmpegRepo)
            .FirstOrDefault();
    }

    private static void ScanForFfmpegRepos(string root, int maxDepth, List<string> candidates)
    {
        var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "AppData", "node_modules", ".git", "bin", "obj", "venv", ".venv",
            "packages", "Windows", "Program Files", "Program Files (x86)",
            "$Recycle.Bin", "System Volume Information",
            "t", "_scratch", "build", "out", "dist",
        };

        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((root, 0));
        while (queue.Count > 0)
        {
            var (dir, depth) = queue.Dequeue();
            if (depth >= maxDepth)
            {
                continue;
            }

            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateDirectories(dir, "*", new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    RecurseSubdirectories = false,
                });
            }
            catch
            {
                continue;
            }

            foreach (var child in children)
            {
                var name = Path.GetFileName(child);
                if (skipped.Contains(name))
                {
                    continue;
                }

                if (IsFfmpegRepo(child))
                {
                    if (!candidates.Contains(child, StringComparer.OrdinalIgnoreCase))
                    {
                        candidates.Add(child);
                    }
                }
                else
                {
                    queue.Enqueue((child, depth + 1));
                }
            }
        }
    }

    private static bool IsFfmpegRepo(string dir)
    {
        try
        {
            if (!Directory.Exists(Path.Combine(dir, "libavcodec")))
            {
                return false;
            }

            if (!Directory.Exists(Path.Combine(dir, ".git")) && !File.Exists(Path.Combine(dir, ".git")))
            {
                return false;
            }

            return File.Exists(Path.Combine(dir, "fftools", "ffmpeg.c"))
                || File.Exists(Path.Combine(dir, "libavcodec", "avcodec.h"))
                || File.Exists(Path.Combine(dir, "ffbuild", "config.mak"));
        }
        catch
        {
            return false;
        }
    }

    private static long ScoreFfmpegRepo(string dir)
    {
        try
        {
            var info = new DirectoryInfo(Path.Combine(dir, "libavcodec"));
            return info.Exists ? info.LastWriteTimeUtc.Ticks : 0;
        }
        catch
        {
            return 0;
        }
    }

    private async void BrowseFactsButton_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("选择项目事实文件"),
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Markdown") { Patterns = new[] { "*.md" } },
                FilePickerFileTypes.All,
            },
        });
        if (files.Count > 0)
        {
            ProjectFactsBox.Text = files[0].Path.LocalPath;
        }
    }

    private async void ApplyKeyButton_Click(object? sender, RoutedEventArgs e)
    {
        var keyEnv = KeyEnvFor(_selectedApiKind);
        var value = ApiKeyBox.Text;
        if (string.IsNullOrEmpty(value))
        {
            _apiKeys.Remove(keyEnv);
            Log(string.Format(Loc.T("已清除会话 API key（{0}）。"), keyEnv));
        }
        else
        {
            _apiKeys[keyEnv] = value!;
            Log(string.Format(Loc.T("已应用会话 API key（{0}，不落盘）。"), keyEnv));
        }

        await RefreshModelsAsync(auto: false);
        SaveSettings();
    }

    private void ModelBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var model = ModelBox.SelectedItem as ModelInfo;
        ShowModelDetail(model?.Id);
        ApplyModelEffortOptions(model, EffortCombo.SelectedItem as string);
        UpdateQualityAutoText();
        SaveSettings();
    }

    private void EffortCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_applyingEffortOptions)
        {
            UpdateQualityAutoText();
            SaveSettings();
        }
    }

    private void ServiceTierCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        // 构造期与 LoadSettings 早期由 ApplyServiceTierToUi 统一联动，避免访问尚未生成的控件。
        if (!_settingsLoaded)
        {
            return;
        }

        ApplyStreamToggleForTier();
        SaveSettings();
    }

    private void DryRunCheck_Click(object? sender, RoutedEventArgs e) => SaveSettings();

    private void SaveApiKeyCheck_Click(object? sender, RoutedEventArgs e) => SaveSettings();

    private void ApiBaseUrlText_LostFocus(object? sender, FocusChangedEventArgs e) => SaveSettings();

    /// <summary>展示所选模型的能力摘要；API 未返回的字段显示「未知」（不猜测、不填默认能力）。</summary>
    private void ShowModelDetail(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            ModelDetailText.Text = string.Empty;
            return;
        }

        var m = _lastModels.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        if (m == null)
        {
            ModelDetailText.Text = Loc.T("能力未知（该模型未从 API 拉取）");
            return;
        }

        var parts = new List<string>
        {
            "owner=" + (string.IsNullOrEmpty(m.OwnedBy) ? Loc.T("未知") : m.OwnedBy),
            "context=" + (m.ContextLength is long ctx ? ctx.ToString() : Loc.T("未知")),
            "max_in=" + (m.MaxInputTokens is long mi ? mi.ToString() : Loc.T("未知")),
            "max_out=" + (m.MaxOutputTokens is long mo ? mo.ToString() : Loc.T("未知")),
            "modalities=" + (string.IsNullOrEmpty(m.Modalities) ? Loc.T("未知") : m.Modalities),
            "tool_call=" + (m.ToolCall is bool tc ? (tc ? "yes" : "no") : Loc.T("未知")),
            "reasoning=" + (m.ReasoningLevels is { Count: > 0 } rl ? string.Join("/", rl) : Loc.T("未知")),
            "supported=" + (m.SupportedParameters is { Count: > 0 } sp ? string.Join(",", sp) : Loc.T("未知")),
        };

        if (!string.IsNullOrEmpty(m.DisplayName)
            && !string.Equals(m.DisplayName, m.Id, StringComparison.Ordinal))
        {
            parts.Insert(0, "name=" + m.DisplayName);
        }

        ModelDetailText.Text = string.Join("  ", parts);
    }

    // ---------- 拉取模型列表 ----------

    private async void RefreshModelsButton_Click(object? sender, RoutedEventArgs e)
    {

        await RefreshModelsAsync(auto: false);
    }


    /// <summary>
    /// 刷新当前 API 类型的模型下拉：成功时用 API 返回的模型对象替换 ModelBox.ItemsSource，
    /// 保持原选中 id（不存在则选第一项）；失败保留上次列表，不崩溃。
    /// key 只经子进程环境注入，日志/提示均不含 key。
    /// </summary>
    private async Task RefreshModelsAsync(bool auto)
    {
        if (_service == null)
        {
            if (!auto)
            {
                ReportWarning(Loc.T("后端服务未初始化。"));
            }

            return;
        }

        var catalogProvider = CatalogProviderForCurrent();
        var keyEnv = KeyEnvFor(_selectedApiKind);

        _modelsCts?.Cancel();
        _modelsCts?.Dispose();
        _modelsCts = new CancellationTokenSource();
        var ct = _modelsCts.Token;

        string? key = null;
        if (!string.IsNullOrEmpty(ApiKeyBox.Text))
        {
            key = ApiKeyBox.Text;
        }
        else if (_apiKeys.TryGetValue(keyEnv, out var stored) && !string.IsNullOrEmpty(stored))
        {
            key = stored;
        }

        if (auto)
        {
            ModelSourceText.Text = Loc.T("自动拉取模型…");
        }
        else
        {
            RefreshModelsButton.IsEnabled = false;
            ModelSourceText.Text = Loc.T("拉取中…");
        }

        var baseUrl = (ApiBaseUrlText.Text ?? string.Empty).Trim();
        if (baseUrl.Length == 0)
        {
            ModelSourceText.Text = Loc.T("请先填写 API 地址");
            if (!auto)
            {
                ReportWarning(Loc.T("请先填写 API 地址再拉取模型。"));
            }

            return;
        }

        try
        {
            var models = await _service.FetchModelsAsync(catalogProvider, baseUrl, key, keyEnv, ct);
            var ids = models
                .Select(m => m.Id)
                .Where(id => !string.IsNullOrEmpty(id))
                .Select(id => id!)
                .ToList();

            if (ids.Count == 0)
            {
                _lastModels = new List<ModelInfo>();
                ModelBox.ItemsSource = null;
                ModelBox.SelectedItem = null;
                ModelDetailText.Text = string.Empty;
                ModelSourceText.Text = Loc.T("API 未返回模型");
                Log(string.Format(Loc.T("模型拉取返回空列表（provider={0}）。"), catalogProvider));
                return;
            }

            var wantId = _savedModelId ?? (ModelBox.SelectedItem as ModelInfo)?.Id;
            _lastModels = models;
            ModelBox.ItemsSource = _lastModels;
            ModelBox.SelectedItem =
                _lastModels.FirstOrDefault(m => string.Equals(m.Id, wantId, StringComparison.OrdinalIgnoreCase))
                ?? _lastModels[0];
            _savedModelId = null;
            ShowModelDetail((ModelBox.SelectedItem as ModelInfo)?.Id);

            var stamp = DateTime.Now.ToString("HH:mm:ss");
            ModelSourceText.Text = string.Format(Loc.T("API 拉取（{0} 个，{1}）"), ids.Count, stamp);
            Log(string.Format(
                Loc.T("模型列表已更新：provider={0} base_url={1} count={2}（{3}）。"),
                catalogProvider, baseUrl, ids.Count, stamp));
        }
        catch (OperationCanceledException)
        {
            // 被新的拉取或窗口关闭取消，忽略。
        }
        catch (Exception ex)
        {
            ModelSourceText.Text = Loc.T("刷新失败：") + ex.Message + Loc.T("（保留上次列表）");
            Log(Loc.T("模型拉取失败：") + ex.Message);
            // 保留当前候选项，不改动 ModelBox.ItemsSource。
        }
        finally
        {
            RefreshModelsButton.IsEnabled = _service != null;
        }
    }

    private void OpenOutputButton_Click(object? sender, RoutedEventArgs e)
    {
        var dir = (PrGrid.SelectedItem as PrListItem)?.OutputDir ?? _service?.ReviewsDir;
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
        {
            ReportWarning(Loc.T("输出目录尚不存在，请先生成请求或开始审查。"));
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{dir}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            HandleError(Loc.T("打开输出目录失败"), ex);
        }
    }
}
/// <summary>一次审查启动时捕获的完整配置快照，避免并行任务读取共享 UI。</summary>
public sealed class ReviewRunOptions
{
    public ApiKind ApiKind { get; init; }
    public string ApiBaseUrl { get; init; } = "";
    public string ModelId { get; init; } = "";
    public string? Effort { get; init; }
    public string? ServiceTier { get; init; }
    public bool SegmentReview { get; init; } = true;
    public int SegmentBytes { get; init; } = 120_000;
    public int SegmentFiles { get; init; } = 10;
    public string SplitGranularity { get; init; } = "triage-vet";
    public bool ForceReview { get; init; } = true;
    public bool Stream { get; init; }
    public string? ProjectFactsFile { get; init; }
    public bool DryRun { get; init; }
    public string? ApiKey { get; init; }
    public string RepoPath { get; init; } = "";
    public string Author { get; init; } = "";
    public QualityProfile Quality { get; init; } = QualityResolver.ResolveQuality(null);
    public string? ExtraModel { get; init; }
    public string? CombineModel { get; init; }
}