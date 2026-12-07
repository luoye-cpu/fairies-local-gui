using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace FairiesLocalGui.Avalonia;

public partial class MainWindow : Window
{
    private const string ForgeRepo = "FFmpeg/FFmpeg";
    private const string EffortDefault = "默认（不追加）";


    private readonly Dictionary<string, string> _apiKeys = new(StringComparer.Ordinal);
    private readonly StringBuilder _runLog = new();
    private List<ModelInfo> _lastModels = new();

    private BackendService? _service;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _refreshCts;
    private CancellationTokenSource? _modelsCts;
    private string? _currentOutputDir;
    private bool _isRunning;
    private bool _isRefreshingPrs;
    private PrListItem? _lastFailedPr;
    private string? _lastFailedRequestPath;
    private Dictionary<int, PrReviewSettings> _prSettings = new();
    private UserSettings? _globalDefaults;
    private int? _activeProfilePr;
    private bool _applyingProfileSettings;
    private ApiKind _selectedApiKind = ApiKind.Responses;
    private bool _settingsLoaded;
    private string? _savedModelId;

    public MainWindow()
    {
        InitializeComponent();
    }

    // 无供应商/模型预设：仅 API 类型 + 手动输入（地址/Key/模型）。

    // ---------- 生命周期 ----------

    private async void Window_Opened(object? sender, EventArgs e)
    {
        EffortCombo.ItemsSource = new[] { EffortDefault, "low", "medium", "high", "xhigh" };
        EffortCombo.SelectedIndex = 0;
        StateCombo.ItemsSource = new[] { "open", "all", "closed" };
        StateCombo.SelectedIndex = 0;
        LanguageCombo.ItemsSource = new[] { "中文", "English" };

        LoadSettings();
        _settingsLoaded = true;
        ApplyLanguage();
        UpdateApiKindUi();

        try
        {
            _service = new BackendService();
            Log($"工作区根：{_service.WorkspaceRoot}");
            Log($"Python：{_service.PythonPath}");
            if (string.IsNullOrWhiteSpace(RepoPathBox.Text))
            {
                var detected = await Task.Run(FindLocalFfmpegRepo);
                if (!string.IsNullOrWhiteSpace(detected))
                {
                    RepoPathBox.Text = detected;
                    Log("自动检测到 FFmpeg 仓库：" + detected);
                }
            }
            UpdateApiKindUi();
            await RefreshPrsAsync(auto: true);
        }
        catch (Exception ex)
        {
            _service = null;
            HandleError("初始化失败", ex);
        }
    }

    private void Window_Closing(object? sender, WindowClosingEventArgs e)
    {
        SaveSettings();
        try { _cts?.Cancel(); } catch { /* ignore */ }
        try { _refreshCts?.Cancel(); } catch { /* ignore */ }
        try { _modelsCts?.Cancel(); } catch { /* ignore */ }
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
        var index = EffortCombo.SelectedIndex;
        var items = new[] { Loc.T(EffortDefault), "low", "medium", "high", "xhigh" };
        EffortCombo.ItemsSource = items;
        EffortCombo.SelectedIndex = index >= 0 && index < items.Length ? index : 0;
    }

    /// <summary>按当前语言刷新主界面静态文案（不触碰绑定表达式）。</summary>
    private void ApplyLanguage()
    {
        Title = Loc.T("Fairies 本地预审（Avalonia） v0.1.7");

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

        ApiKeyBox.IsEnabled = !_isRunning;
        ApplyKeyButton.IsEnabled = !_isRunning;

        ReviewButton.IsEnabled = _selectedApiKind != ApiKind.SystemOne && !_isRunning;
        RefreshModelsButton.IsEnabled = _service != null && !_isRunning;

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


    private void SetBusy(bool busy)
    {
        _isRunning = busy;
        RefreshButton.IsEnabled = !busy;
        GenerateButton.IsEnabled = !busy;
        BrowseRepoButton.IsEnabled = !busy;
        BrowseFactsButton.IsEnabled = !busy;
        CancelButton.IsEnabled = busy;
        ReviewButton.IsEnabled = !busy && _selectedApiKind != ApiKind.SystemOne;
        RetryReviewButton.IsEnabled = !busy && _lastFailedPr != null && _selectedApiKind != ApiKind.SystemOne;
        RefreshModelsButton.IsEnabled = !busy && _service != null;

    }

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
            Log("加载设置失败：" + ex.Message);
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
            s.SaveApiKey = SaveApiKeyCheck.IsChecked == true;
            s.PrSettings = _prSettings;

            SettingsStore.Save(s);
        }
        catch (Exception ex)
        {
            Log("保存设置失败：" + ex.Message);
        }
    }

    private void SavePerPrButton_Click(object? sender, RoutedEventArgs e)
    {
        if (PrGrid.SelectedItem is not PrListItem pr)
        {
            ReportWarning("请先在左侧列表选择一个 PR。");
            return;
        }

        _prSettings[pr.Number] = CapturePrProfile();
        _activeProfilePr = pr.Number;
        PrProfileText.Text = Loc.Current == AppLanguage.English ? $"PR #{pr.Number} profile" : $"PR #{pr.Number} 独立配置";
        SaveSettings();
        Log($"已保存 PR #{pr.Number} 的独立审查配置。");
    }

    private void ClearPerPrButton_Click(object? sender, RoutedEventArgs e)
    {
        if (PrGrid.SelectedItem is not PrListItem pr)
        {
            ReportWarning("请先在左侧列表选择一个 PR。");
            return;
        }

        _prSettings.Remove(pr.Number);
        _activeProfilePr = null;
        ApplyGlobalDefaults();
        SaveSettings();
        Log($"已清除 PR #{pr.Number} 的独立审查配置，恢复全局默认。");
    }

    private void ApplyProfileForPr(PrListItem? pr)
    {
        if (pr != null && _prSettings.TryGetValue(pr.Number, out var profile))
        {
            ApplyPrProfile(profile, pr.Number);
        }
        else
        {
            ApplyGlobalDefaults();
        }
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
            SetEffortFromSaved(_globalDefaults.Effort);
            ProjectFactsBox.Text = _globalDefaults.ProjectFactsFile ?? "";
            DryRunCheck.IsChecked = _globalDefaults.DryRun;
            ApplySavedKey(_globalDefaults.ApiKeyProtected);
            _activeProfilePr = null;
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
            SetEffortFromSaved(profile.Effort);
            ProjectFactsBox.Text = profile.ProjectFactsFile ?? "";
            DryRunCheck.IsChecked = profile.DryRun;
            ApplySavedKey(profile.ApiKeyProtected);
            _activeProfilePr = prNumber;
            PrProfileText.Text = Loc.Current == AppLanguage.English
                ? $"PR #{prNumber} profile"
                : $"PR #{prNumber} 独立配置";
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
        if (string.IsNullOrWhiteSpace(savedEffort)
            || EffortCombo.ItemsSource is not IEnumerable<string> efforts)
        {
            return;
        }

        var normalized = savedEffort == "默认（不追加）" ? Loc.T("默认（不追加）") : savedEffort;
        if (efforts.Contains(normalized))
        {
            EffortCombo.SelectedItem = normalized;
        }
        else
        {
            EffortCombo.SelectedIndex = 0;
        }
    }

    private void SelectModelById(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            ModelBox.SelectedItem = null;
            return;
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
    }

    private PrReviewSettings CapturePrProfile()
    {
        var profile = new PrReviewSettings
        {
            ApiKind = _selectedApiKind.ToString(),
            ApiBaseUrl = ApiBaseUrlText.Text?.Trim(),
            ModelId = (ModelBox.SelectedItem as ModelInfo)?.Id,
            Effort = EffortCombo.SelectedIndex == 0
                ? "默认（不追加）"
                : EffortCombo.SelectedItem as string,
            ProjectFactsFile = ProjectFactsBox.Text?.Trim(),
            DryRun = DryRunCheck.IsChecked == true,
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
        _globalDefaults.Effort = EffortCombo.SelectedIndex == 0
            ? "默认（不追加）"
            : EffortCombo.SelectedItem as string;
        _globalDefaults.ProjectFactsFile = ProjectFactsBox.Text?.Trim();
        _globalDefaults.DryRun = DryRunCheck.IsChecked == true;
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
                ReportWarning("后端服务未初始化。");
            }

            return;
        }

        var author = AuthorBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(author))
        {
            if (!auto)
            {
                ReportWarning("请填写作者（Forgejo 用户名）。");
            }
            return;
        }
        var state = StateCombo.SelectedItem as string ?? "open";

        // 自动刷新进行中时，用户再次点击刷新不会取消正在进行的任务。
        if (_isRefreshingPrs)
        {
            if (!auto)
            {
                SetStatus("运行中", "正在刷新，请稍候…");
            }
            return;
        }

        _isRefreshingPrs = true;
        _refreshCts?.Dispose();
        _refreshCts = new CancellationTokenSource();

        try
        {
            SetStatus("运行中", "正在刷新我的 PR …");
            var list = await _service.ListPrsAsync(author, ForgeRepo, state, _refreshCts.Token);
            PrGrid.ItemsSource = list;
            Log($"刷新完成：{list.Count} 个 PR（author={author}, state={state}）。");
            SetStatus("成功", $"刷新完成，{list.Count} 个 PR。");
        }
        catch (OperationCanceledException)
        {
            SetStatus("空闲", "刷新已取消。");
        }
        catch (Exception ex)
        {
            Log("刷新失败：" + ex.Message);
            SetStatus("失败", "刷新失败：" + ex.Message);
            if (!auto)
            {
                ReportWarning("刷新失败：" + ex.Message);
            }
        }
        finally
        {
            _isRefreshingPrs = false;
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

            if (_settingsLoaded && !_isRunning && !_applyingProfileSettings)
            {
                ApplyProfileForPr(pr);
            }
        }
    }

    // ---------- 生成 request ----------

    private async void GenerateButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_isRunning)
        {
            return;
        }

        if (_service == null)
        {
            ReportWarning("后端服务未初始化。");
            return;
        }

        try
        {
            _cts = new CancellationTokenSource();
            SetBusy(true);
            SetStatus("运行中", "生成请求 …");
            var requestPath = await BuildRequestAsync(_cts.Token);
            SetStatus("成功", "已生成 request：" + requestPath);
        }
        catch (OperationCanceledException)
        {
            Log("已取消。");
            SetStatus("空闲", "已取消。");
        }
        catch (Exception ex)
        {
            HandleError("生成请求失败", ex);
        }
        finally
        {
            SetBusy(false);
            _cts?.Dispose();
            _cts = null;
        }
    }

    private async Task<string> BuildRequestAsync(CancellationToken ct)
    {
        if (PrGrid.SelectedItem is not PrListItem pr)
        {
            throw new InvalidOperationException("请先在左侧列表选择一个 PR。");
        }

        return await BuildRequestAsync(pr, ct);
    }

    private async Task<string> BuildRequestAsync(PrListItem pr, CancellationToken ct)
    {
        if (_service == null)
        {
            throw new InvalidOperationException("后端服务未初始化。");
        }

        var repo = GetRepoPath();
        var author = AuthorBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(author))
        {
            throw new InvalidOperationException("请填写作者（Forgejo 用户名）。");
        }
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var outDir = Path.Combine(_service.ReviewsDir, $"gui-{stamp}-pr{pr.Number}");
        Directory.CreateDirectory(outDir);
        var requestPath = Path.Combine(outDir, "request.json");

        _currentOutputDir = outDir;
        OutputDirText.Text = outDir;
        Log($"生成 request：{requestPath}");

        await _service.GenerateRequestAsync(repo, pr.Number, author, ForgeRepo, requestPath, ct);
        Log("request 生成完成。");
        return requestPath;
    }

    // ---------- 开始审查 ----------

    private async void ReviewButton_Click(object? sender, RoutedEventArgs e)
    {
        if (PrGrid.SelectedItem is not PrListItem pr)
        {
            ReportWarning("请先在左侧列表选择一个 PR。");
            return;
        }

        await RunSingleReviewAsync(pr);
    }

    private async void BatchReviewButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedApiKind == ApiKind.SystemOne)
        {
            ReportWarning("System One API 当前 Fairies 审查器暂不支持，无法开始审查。");
            return;
        }

        if (_isRunning || _service == null)
        {
            return;
        }

        var selected = PrGrid.ItemsSource?.OfType<PrListItem>()
            .Where(p => p.IsSelectedForReview)
            .ToList() ?? new List<PrListItem>();
        if (selected.Count == 0)
        {
            // 兼容习惯用 Ctrl/Shift 选择行的用户。
            selected = PrGrid.SelectedItems?.OfType<PrListItem>().ToList() ?? new List<PrListItem>();
        }
        if (selected.Count == 0)
        {
            ReportWarning("请先在左侧列表中勾选要审查的 PR。");
            return;
        }

        try
        {
            _cts = new CancellationTokenSource();
            SetBusy(true);
            _runLog.Clear();
            SetStatus("运行中", $"批量审查 0/{selected.Count} …");

            var failed = 0;
            var originalSelection = PrGrid.SelectedItem as PrListItem;
            for (var i = 0; i < selected.Count; i++)
            {
                var pr = selected[i];
                if (_cts.IsCancellationRequested)
                {
                    pr.ReviewState = Loc.T("已取消");
                    break;
                }

                ApplyProfileForPr(pr);
                pr.ReviewState = Loc.T("审查中");
                SetStatus("运行中", $"批量审查 {i + 1}/{selected.Count}：PR #{pr.Number}");
                try
                {
                    var ok = await RunReviewForPrAsync(pr, _cts.Token);
                    pr.ReviewState = DryRunCheck.IsChecked == true
                        ? Loc.T("已生成 request")
                        : ok ? Loc.T("完成") : Loc.T("失败");
                    if (!ok)
                    {
                        failed++;
                    }
                }
                catch (OperationCanceledException)
                {
                    pr.ReviewState = Loc.T("已取消");
                    Log("已取消。");
                    break;
                }
                catch (Exception ex)
                {
                    failed++;
                    pr.ReviewState = Loc.T("失败");
                    Log($"PR #{pr.Number} 审查失败：{ex.Message}");
                }
            }

            SetStatus(failed == 0 ? "成功" : "失败", $"批量审查结束（{selected.Count} 个 PR，失败 {failed} 个）。");
            ApplyProfileForPr(originalSelection);
        }
        finally
        {
            SetBusy(false);
            _cts?.Dispose();
            _cts = null;
        }
    }

    private async void RetryReviewButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_lastFailedPr is not PrListItem pr)
        {
            ReportWarning("没有可重跑的审查任务。");
            return;
        }

        await RunSingleReviewAsync(pr, _lastFailedRequestPath);
    }

    private async Task RunSingleReviewAsync(PrListItem pr, string? existingRequestPath = null)
    {
        if (_selectedApiKind == ApiKind.SystemOne)
        {
            ReportWarning("System One API 当前 Fairies 审查器暂不支持，无法开始审查。");
            return;
        }

        if (_isRunning || _service == null)
        {
            return;
        }

        try
        {
            _cts = new CancellationTokenSource();
            SetBusy(true);
            _runLog.Clear();
            SetStatus("运行中", "准备审查 …");
            pr.ReviewState = Loc.T("审查中");
            var ok = await RunReviewForPrAsync(pr, _cts.Token, existingRequestPath);
            pr.ReviewState = DryRunCheck.IsChecked == true
                ? Loc.T("已生成 request")
                : ok ? Loc.T("完成") : Loc.T("失败");
            if (ok)
            {
                if (ReferenceEquals(_lastFailedPr, pr))
                {
                    _lastFailedPr = null;
                }
            }
            else
            {
                _lastFailedPr = pr;
            }
        }
        catch (OperationCanceledException)
        {
            pr.ReviewState = Loc.T("已取消");
            Log("已取消。");
            SetStatus("失败", "已取消。");
        }
        catch (Exception ex)
        {
            _lastFailedPr = pr;
            pr.ReviewState = Loc.T("失败");
            HandleError("审查失败", ex);
        }
        finally
        {
            SetBusy(false);
            _cts?.Dispose();
            _cts = null;
        }
    }

    private async Task<bool> RunReviewForPrAsync(PrListItem pr, CancellationToken ct, string? existingRequestPath = null)
    {
        _runLog.Clear();
        var requestPath = string.IsNullOrWhiteSpace(existingRequestPath)
            ? await BuildRequestAsync(pr, ct)
            : existingRequestPath;

        if (DryRunCheck.IsChecked == true)
        {
            Log($"PR #{pr.Number} DryRun：已生成 request，未调用模型。");
            SetStatus("成功", "DryRun：已生成 request，未调用模型。");
            return true;
        }

        var spec = BuildModelSpec();
        var repo = GetRepoPath();
        var facts = ProjectFactsBox.Text?.Trim() ?? string.Empty;
        if (facts.Length > 0 && !File.Exists(facts))
        {
            throw new FileNotFoundException("项目事实文件不存在：" + facts);
        }

        var env = BuildEnv();
        const int maxAttempts = 3;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var attemptLines = new List<string>();
            void RunLog(string line)
            {
                _runLog.AppendLine(line);
                Log(line);
                attemptLines.Add(line);
            }

            Log($"PR #{pr.Number} 调用审查：model={spec}（第 {attempt}/{maxAttempts} 次）");
            SetStatus("运行中", $"审查中（PR #{pr.Number}，{spec}，第 {attempt}/{maxAttempts} 次）…");

            var (code, stdout) = await _service!.RunReviewAsync(
                repo,
                spec,
                facts.Length > 0 ? facts : null,
                requestPath,
                env,
                RunLog,
                ct);

            SaveVerdict(stdout);
            SaveReviewLog();

            if (code == 0)
            {
                var verdict = ParseVerdict(stdout);
                ShowVerdict(verdict, stdout);
                Log($"PR #{pr.Number} 审查结束，退出码 0。");
                SetStatus("成功", $"PR #{pr.Number} 审查结束，退出码 0。");
                _lastFailedRequestPath = null;
                return true;
            }

            var errorText = string.Join("\n", attemptLines);
            if (IsRetryableReviewError(errorText) && attempt < maxAttempts)
            {
                Log($"PR #{pr.Number} 连接中断，准备重连（{attempt}/{maxAttempts - 1}）…");
                SetStatus("运行中", $"连接中断，正在重连（{attempt}/{maxAttempts - 1}）…");
                await Task.Delay(TimeSpan.FromSeconds(attempt * 2), ct);
                continue;
            }

            ShowVerdict(ParseVerdict(stdout), stdout);
            Log($"PR #{pr.Number} 审查结束，退出码 {code}。");
            SetStatus("失败", $"PR #{pr.Number} 审查结束，退出码 {code}。可选择其他模型后点「换模型重跑」。");
            _lastFailedRequestPath = requestPath;
            return false;
        }

        return false;
    }

    private static bool IsRetryableReviewError(string text)
    {
        var value = text ?? string.Empty;
        foreach (var marker in new[]
                 {
                     "APIConnectionError", "APITimeoutError", "Connection error", "ConnectionError",
                     "Timeout", "timed out", "RateLimit", "429", "502", "503", "504",
                     "ServerError", "Internal Server Error", "temporarily unavailable",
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
        _cts?.Cancel();
        _refreshCts?.Cancel();
        Log("已请求取消。");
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

    private void SaveVerdict(string stdout)
    {
        if (_currentOutputDir == null)
        {
            return;
        }

        try
        {
            var json = JsonUtil.TryExtract(stdout, '{');
            var target = Path.Combine(_currentOutputDir, "verdict.json");
            File.WriteAllText(target, ((json ?? stdout).Trim()) + Environment.NewLine, new UTF8Encoding(false));
            Log("已保存 verdict：" + target);
        }
        catch (Exception ex)
        {
            Log("保存 verdict 失败：" + ex.Message);
        }
    }

    private void SaveReviewLog()
    {
        if (_currentOutputDir == null)
        {
            return;
        }

        try
        {
            var target = Path.Combine(_currentOutputDir, "review.log");
            File.WriteAllText(target, _runLog.ToString(), new UTF8Encoding(false));
            Log("已保存日志：" + target);
        }
        catch (Exception ex)
        {
            Log("保存日志失败：" + ex.Message);
        }
    }

    // ---------- 辅助 ----------

    private string BuildModelSpec()
    {
        if (_selectedApiKind == ApiKind.SystemOne)
        {
            throw new InvalidOperationException("System One API 当前 Fairies 审查器暂不支持。");
        }

        if (ModelBox.SelectedItem is not ModelInfo selected || string.IsNullOrEmpty(selected.Id))
        {
            throw new InvalidOperationException("请先点“刷新模型列表”并从下拉选择模型。");
        }

        var model = selected.Id;
        var spec = $"{SpecPrefixFor(_selectedApiKind)}:{model}";
        var effort = EffortCombo.SelectedItem as string;
        if (!string.IsNullOrEmpty(effort) && effort != EffortDefault)
        {
            spec += "@" + effort;
        }

        return spec;
    }

    /// <summary>按当前 API 类型构造子进程环境：OpenAI/Responses 注入 OPENAI_BASE_URL + OPENAI_API_KEY，
    /// Anthropic/Gemini 仅注入各自 key 变量（Fairies 后端固定端点）。</summary>
    private Dictionary<string, string> BuildEnv()
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        var kind = _selectedApiKind;

        var baseEnv = BaseUrlEnvFor(kind);
        if (baseEnv != null)
        {
            var baseUrl = (ApiBaseUrlText.Text ?? string.Empty).Trim().TrimEnd('/');
            if (baseUrl.Length > 0)
            {
                env[baseEnv] = baseUrl;
            }
        }

        var keyEnv = KeyEnvFor(kind);
        string? key = null;
        var typed = ApiKeyBox.Text;
        if (!string.IsNullOrEmpty(typed))
        {
            key = typed;
        }
        else if (_apiKeys.TryGetValue(keyEnv, out var stored) && !string.IsNullOrEmpty(stored))
        {
            key = stored;
        }

        if (!string.IsNullOrEmpty(key))
        {
            env[keyEnv] = key!;
        }
        else if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(keyEnv)))
        {
            Log($"警告：未提供 {keyEnv}，若后端需要将被拒绝。");
        }

        return env;
    }

    private string GetRepoPath()
    {
        var repo = RepoPathBox.Text?.Trim() ?? string.Empty;
        if (repo.Length == 0)
        {
            throw new InvalidOperationException("请填写仓库路径。");
        }

        if (!Directory.Exists(repo))
        {
            throw new DirectoryNotFoundException("仓库路径不存在：" + repo);
        }

        return repo;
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
        Log($"{title}：{ex.Message}");
        SetStatus("失败", $"{title}：{ex.Message}");
        // Avalonia 无内置 MessageBox；用状态栏 + 日志呈现错误，避免阻塞 UI。
    }

    private void ReportWarning(string message)
    {
        Log(message);
        SetStatus("失败", message);
    }

    private async void BrowseRepoButton_Click(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择本地 FFmpeg 仓库",
            AllowMultiple = false,
        });
        if (folders.Count > 0)
        {
            RepoPathBox.Text = folders[0].Path.LocalPath;
        }
    }

    private async void AutoDetectRepoButton_Click(object? sender, RoutedEventArgs e)
    {
        SetStatus("运行中", "正在自动检测本地 FFmpeg 仓库…");
        try
        {
            var detected = await Task.Run(FindLocalFfmpegRepo);
            if (string.IsNullOrWhiteSpace(detected))
            {
                ReportWarning("未找到本地 FFmpeg clone。请点“浏览…”手动选择。");
                SetStatus("空闲", "未检测到 FFmpeg 仓库。");
                return;
            }

            RepoPathBox.Text = detected;
            SaveSettings();
            Log("自动检测到 FFmpeg 仓库：" + detected);
            SetStatus("成功", "已自动检测仓库路径。");
        }
        catch (Exception ex)
        {
            HandleError("自动检测失败", ex);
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
            Title = "选择项目事实文件",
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
            Log($"已清除会话 API key（{keyEnv}）。");
        }
        else
        {
            _apiKeys[keyEnv] = value!;
            Log($"已应用会话 API key（{keyEnv}，不落盘）。");
        }

        await RefreshModelsAsync(auto: false);
        SaveSettings();
    }

    private void ModelBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        ShowModelDetail((ModelBox.SelectedItem as ModelInfo)?.Id);
        SaveSettings();
    }

    private void EffortCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e) => SaveSettings();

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
            ModelDetailText.Text = "能力未知（该模型未从 API 拉取）";
            return;
        }

        var parts = new List<string>
        {
            "owner=" + (string.IsNullOrEmpty(m.OwnedBy) ? "未知" : m.OwnedBy),
            "context=" + (m.ContextLength is long ctx ? ctx.ToString() : "未知"),
            "max_in=" + (m.MaxInputTokens is long mi ? mi.ToString() : "未知"),
            "max_out=" + (m.MaxOutputTokens is long mo ? mo.ToString() : "未知"),
            "modalities=" + (string.IsNullOrEmpty(m.Modalities) ? "未知" : m.Modalities),
            "tool_call=" + (m.ToolCall is bool tc ? (tc ? "yes" : "no") : "未知"),
            "reasoning=" + (m.ReasoningLevels is { Count: > 0 } rl ? string.Join("/", rl) : "未知"),
            "supported=" + (m.SupportedParameters is { Count: > 0 } sp ? string.Join(",", sp) : "未知"),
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
        if (_isRunning)
        {
            return;
        }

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
                ReportWarning("后端服务未初始化。");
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
                ReportWarning("请先填写 API 地址再拉取模型。");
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
                Log($"模型拉取返回空列表（provider={catalogProvider}）。");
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
            ModelSourceText.Text = Loc.Current == AppLanguage.English ? $"API fetched ({ids.Count}, {stamp})" : $"API 拉取（{ids.Count} 个，{stamp}）";
            Log($"模型列表已更新：provider={catalogProvider} base_url={baseUrl} count={ids.Count}（{stamp}）。");
        }
        catch (OperationCanceledException)
        {
            // 被新的拉取或窗口关闭取消，忽略。
        }
        catch (Exception ex)
        {
            ModelSourceText.Text = Loc.T("刷新失败：") + ex.Message + Loc.T("（保留上次列表）");
            Log("模型拉取失败：" + ex.Message);
            // 保留当前候选项，不改动 ModelBox.ItemsSource。
        }
        finally
        {
            RefreshModelsButton.IsEnabled = _service != null && !_isRunning;
        }
    }

    private void OpenOutputButton_Click(object? sender, RoutedEventArgs e)
    {
        var dir = _currentOutputDir ?? _service?.ReviewsDir;
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
        {
            ReportWarning("输出目录尚不存在，请先生成请求或开始审查。");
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
            HandleError("打开输出目录失败", ex);
        }
    }
}