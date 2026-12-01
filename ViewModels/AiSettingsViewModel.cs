using System.Collections.ObjectModel;
using System.ComponentModel;
using YuLiangToolkit.Core.AI;
using YuLiangToolkit.Core.Mvvm;
using YuLiangToolkit.Core.Tools;

namespace YuLiangToolkit.App.ViewModels;

/// <summary>主页设置 →「AI 设置」里「按工具启用」的一行。</summary>
public sealed class AiToolToggleItem : ObservableObject
{
    private readonly AiConfig _config;

    public AiToolToggleItem(AiToolDescriptor descriptor, AiConfig config)
    {
        _config = config;
        ToolId = descriptor.ToolId;
        ToolName = descriptor.ToolName;
        FeatureName = descriptor.FeatureName;
        FeatureDescription = descriptor.FeatureDescription;
    }

    /// <summary>工具 Id（配置里保存的键）。</summary>
    public string ToolId { get; }

    /// <summary>工具名称。</summary>
    public string ToolName { get; }

    /// <summary>AI 功能名称。</summary>
    public string FeatureName { get; }

    /// <summary>AI 功能说明。</summary>
    public string FeatureDescription { get; }

    /// <summary>这个工具的 AI 功能是否启用（缺省 = 启用）。</summary>
    public bool IsEnabled
    {
        get => _config.IsToolEnabled(ToolId);
        set
        {
            if (_config.IsToolEnabled(ToolId) == value) return;
            _config.SetToolEnabled(ToolId, value);
            OnPropertyChanged();
        }
    }

    /// <summary>外部配置重置 / 导入后刷新界面。</summary>
    public void Refresh() => OnPropertyChanged(nameof(IsEnabled));
}

/// <summary>
/// 主页设置 →「AI 设置」面板的 ViewModel（全局 Key / 地址 / 模型 + 按工具开关）。
///
/// <para><b>扩展性</b>：工具列表由 <see cref="AiToolRegistry"/> 从已发现工具里现算，
/// 以后任何工具只要实现 <see cref="IAiTool"/>，这里自动多一行开关，不用改设置页。</para>
/// </summary>
public sealed class AiSettingsViewModel : ObservableObject
{
    private readonly AiConfig _config;
    private bool _apiKeyLoaded;
    private string _apiKeyCache = "";
    private string _testResultText = "";
    private bool _isTesting;

    public AiSettingsViewModel(IEnumerable<ITool> tools)
    {
        AiRuntime.Initialize();
        _config = AiRuntime.Config;
        _config.PropertyChanged += OnConfigChanged;

        foreach (var descriptor in AiToolRegistry.Discover(tools))
            ToolItems.Add(new AiToolToggleItem(descriptor, _config));

        ThinkingOptions = OptionItem.From(
            (AiThinkingLevel.Off, AiThinkingLevels.DisplayNames[0]),
            (AiThinkingLevel.Low, AiThinkingLevels.DisplayNames[1]),
            (AiThinkingLevel.Medium, AiThinkingLevels.DisplayNames[2]),
            (AiThinkingLevel.High, AiThinkingLevels.DisplayNames[3]));

        TestConnectionCommand = new AsyncRelayCommand(_ => TestConnectionAsync(), _ => !IsTesting);
        ClearApiKeyCommand = new RelayCommand(_ => ApiKey = "");
        OpenConfigFolderCommand = new RelayCommand(_ => OpenConfigFolder());
    }

    /// <summary>全局 AI 配置对象（所有绑定都落到它上面，自动保存）。</summary>
    public AiConfig Config => _config;

    /// <summary>按工具启用列表。</summary>
    public ObservableCollection<AiToolToggleItem> ToolItems { get; } = new();

    /// <summary>思考强度选项。</summary>
    public IReadOnlyList<OptionItem<AiThinkingLevel>> ThinkingOptions { get; }

    /// <summary>AI 总开关。</summary>
    public bool Enabled
    {
        get => _config.Enabled;
        set
        {
            if (_config.Enabled == value) return;
            _config.Enabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
        }
    }

    /// <summary>API Key 明文（只存在内存；写配置时转 DPAPI 密文）。</summary>
    public string ApiKey
    {
        get
        {
            if (_apiKeyLoaded) return _apiKeyCache;
            _apiKeyLoaded = true;
            _apiKeyCache = AiRuntime.GetApiKey();
            return _apiKeyCache;
        }
        set
        {
            var key = (value ?? "").Trim();
            if (string.Equals(ApiKey, key, StringComparison.Ordinal)) return;
            _apiKeyCache = key;
            _apiKeyLoaded = true;
            _config.ApiKeyProtected = key.Length == 0 ? "" : AiKeyProtector.Protect(key);
            OnPropertyChanged();
            OnPropertyChanged(nameof(KeyMaskText));
            OnPropertyChanged(nameof(StatusText));
        }
    }

    /// <summary>Key 的打码状态文案。</summary>
    public string KeyMaskText => AiKeyProtector.Describe(_config.ApiKeyProtected);

    /// <summary>接口根地址。</summary>
    public string BaseUrl
    {
        get => _config.BaseUrl;
        set
        {
            var text = (value ?? "").Trim();
            if (string.Equals(_config.BaseUrl, text, StringComparison.Ordinal)) return;
            _config.BaseUrl = text;
            OnPropertyChanged();
        }
    }

    /// <summary>模型名。</summary>
    public string Model
    {
        get => _config.Model;
        set
        {
            var text = (value ?? "").Trim();
            if (string.Equals(_config.Model, text, StringComparison.Ordinal)) return;
            _config.Model = text;
            OnPropertyChanged();
        }
    }

    /// <summary>思考强度。</summary>
    public OptionItem<AiThinkingLevel>? SelectedThinking
    {
        get => OptionItem<AiThinkingLevel>.Find(ThinkingOptions, _config.Thinking) ?? ThinkingOptions[0];
        set
        {
            if (value is null) return;
            _config.ThinkingLevel = AiThinkingLevels.ToConfig(value.Value);
            OnPropertyChanged();
        }
    }

    /// <summary>单次最大 token。</summary>
    public int MaxTokens
    {
        get => Math.Clamp(_config.MaxTokens, 1, 32768);
        set
        {
            var clamped = Math.Clamp(value, 1, 32768);
            if (_config.MaxTokens == clamped) return;
            _config.MaxTokens = clamped;
            OnPropertyChanged();
        }
    }

    /// <summary>默认 temperature（0 ~ 2）。</summary>
    public double Temperature
    {
        get => Math.Clamp(_config.Temperature, 0, 2);
        set
        {
            var clamped = Math.Clamp(value, 0, 2);
            if (Math.Abs(_config.Temperature - clamped) < 0.0001) return;
            _config.Temperature = clamped;
            OnPropertyChanged();
        }
    }

    /// <summary>是否默认允许 AI 分析类功能联网搜索。</summary>
    public bool WebSearchEnabled
    {
        get => _config.WebSearchEnabled;
        set
        {
            if (_config.WebSearchEnabled == value) return;
            _config.WebSearchEnabled = value;
            OnPropertyChanged();
        }
    }

    /// <summary>测试连接的状态文案。</summary>
    public string TestResultText
    {
        get => _testResultText;
        private set => Set(ref _testResultText, value);
    }

    /// <summary>是否正在测试连接。</summary>
    public bool IsTesting
    {
        get => _isTesting;
        private set => Set(ref _isTesting, value);
    }

    /// <summary>AI 设置摘要（设置页标题下方那行）。</summary>
    public string StatusText
    {
        get
        {
            if (!_config.Enabled) return "AI 总开关已关闭：所有工具的 AI 功能都不可用。";
            if (string.IsNullOrWhiteSpace(AiRuntime.GetApiKey())) return "AI 已启用，但还没填写 API Key。";
            var total = ToolItems.Count;
            var enabled = ToolItems.Count(item => item.IsEnabled);
            return $"AI 已启用 · 已填写 API Key · {enabled} / {total} 个工具开启 AI";
        }
    }

    /// <summary>打开全局 AI 配置文件夹（排错 / 备份用）。</summary>
    public RelayCommand OpenConfigFolderCommand { get; }

    /// <summary>测试连接。</summary>
    public AsyncRelayCommand TestConnectionCommand { get; }

    /// <summary>清空 API Key。</summary>
    public RelayCommand ClearApiKeyCommand { get; }

    /// <summary>配置重置 / 导入后重读所有显示值。</summary>
    public void RefreshAll()
    {
        _apiKeyLoaded = false;
        _apiKeyCache = "";
        foreach (var item in ToolItems) item.Refresh();
        OnPropertyChanged(string.Empty);
        OnPropertyChanged(nameof(KeyMaskText));
        OnPropertyChanged(nameof(StatusText));
    }

    private async Task TestConnectionAsync()
    {
        IsTesting = true;
        TestResultText = "正在测试连接…";
        try
        {
            var result = await AiRuntime.TestConnectionAsync();
            TestResultText = result.Message;
        }
        catch (Exception ex)
        {
            TestResultText = "连接失败：" + ex.Message;
        }
        finally
        {
            IsTesting = false;
        }
    }

    private void OpenConfigFolder()
    {
        try
        {
            Config.Store?.OpenInExplorer();
        }
        catch
        {
            // 打不开就安静忽略（不影响设置）
        }
    }

    private void OnConfigChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AiConfig.ApiKeyProtected) || string.IsNullOrEmpty(e.PropertyName))
        {
            _apiKeyLoaded = false;
            _apiKeyCache = "";
        }

        if (e.PropertyName is nameof(AiConfig.Enabled) or nameof(AiConfig.ThinkingLevel)
            or nameof(AiConfig.MaxTokens) or nameof(AiConfig.Temperature) or nameof(AiConfig.BaseUrl)
            or nameof(AiConfig.Model) or nameof(AiConfig.WebSearchEnabled) or nameof(AiConfig.ApiKeyProtected)
            || string.IsNullOrEmpty(e.PropertyName))
        {
            OnPropertyChanged(string.Empty);
            OnPropertyChanged(nameof(KeyMaskText));
            OnPropertyChanged(nameof(StatusText));
        }
    }
}
