using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using SeriTerm.App.Common;
using SeriTerm.App.Services;
using SeriTerm.Core.Documents;
using SeriTerm.Core.Framing;
using SeriTerm.Core.Logging;
using SeriTerm.Core.Mcp;
using SeriTerm.Core.Pipeline;
using SeriTerm.Core.Presets;
using SeriTerm.Core.Search;
using SeriTerm.Core.Send;
using SeriTerm.Core.Serial;
using SeriTerm.Core.Terminal;
using SeriTerm.Core.Text;

namespace SeriTerm.App.ViewModels;

/// <summary>
/// 主窗口视图模型。
///
/// 线程模型（关键）：
/// <list type="bullet">
/// <item>串口读取线程累加计数、在 <c>_pipelineLock</c> 保护下断帧并排队，然后请求界面刷新。</item>
/// <item>界面在输入之后分批取日志。定时器处理连续接收产生的积压、暂停后的回放和空闲断帧的尾帧。</item>
/// </list>
/// </summary>
public partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    /// <summary>界面刷新间隔（约 30 fps）。</summary>
    private static readonly TimeSpan UiRefreshInterval = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan MinimumLogRefreshInterval = TimeSpan.FromMilliseconds(25);

    /// <summary>暂停显示期间最多缓冲的行数，超出部分丢弃（避免内存无上限增长）。</summary>
    private const int MaxPausedBufferLines = 10_000;

    // 同时限制行数和文字量，避免少数很长的行占住一次刷新。
    private const int MaxLinesPerFlush = 600;
    private const int MaxCharactersPerFlush = 64 * 1024;
    // HEX 每字节约占三个字符。不换行时只布局可见行，积压时一次推进约一屏，减少重复绘制搜索高亮。
    private const int MaxUnwrappedHexCharactersPerFlush = 256 * 1024;
    private const int MaxPendingLines = 10_000;
    private const long MaxPendingMemoryBytes = 8L * 1024 * 1024;

    /// <summary>断帧方式下拉项。</summary>
    private static readonly (FramingMode Value, string Display)[] FramingModeOptions =
    [
        (FramingMode.Gap, "空闲间隔断帧"),
        (FramingMode.Delimiter, "分隔符断帧"),
        (FramingMode.None, "不断帧（每块一行）"),
    ];

    private readonly ISerialTransport _transport;
    private readonly PortFriendlyNameProvider _friendlyNames;
    private readonly IUserNotifier _notifier;
    private readonly ISettingsStore _settingsStore;
    private readonly IThemeService _themeService;
    private readonly IFileDialogService _fileDialogs;
    private readonly ILogger<MainViewModel> _logger;
    private readonly AppSettings _settings;
    private readonly DispatcherQueue _dispatcher;

    private readonly object _pipelineLock = new();
    private readonly ReceiveProcessor _processor;
    private readonly Queue<DisplayLine> _pendingLines = new();
    private long _pendingMemoryBytes;
    private long _pendingDroppedLines;
    private readonly List<DisplayLine> _scratch = [];
    private readonly Queue<DisplayLine> _pausedBuffer = new();
    private int _pausedReformatCount;

    private readonly TimedSender _timedSender;

    /// <summary>自动重连监督者（M6）。</summary>
    private readonly ReconnectSupervisor _reconnect;

    /// <summary>当前日志落盘会话（M7）；未开启时为 null。</summary>
    private SessionLogger? _sessionLogger;
    private readonly List<Task> _closingLoggers = [];
    private bool _workspaceServicesStarted;

    /// <summary>断帧间隔/分隔符输入防抖：避免每敲一个字符就重建断帧器并把挂起数据吐出来。</summary>
    private readonly DispatcherQueueTimer _receiveOptionsDebounce;

    /// <summary>
    /// 波特率防抖：输入框每敲一个字符都会更新绑定，逐字符去改串口会先把链路打成乱码
    /// （"115200" 的中间态是 1、11、115…）。停下 400 ms 再写一次。
    /// </summary>
    private readonly DispatcherQueueTimer _baudRateDebounce;

    private CancellationTokenSource? _sendFileCts;

    private ReceiveOptions _appliedOptions;

    private long _rxBytes;
    private long _txBytes;

    private readonly DispatcherQueueTimer _uiTimer;
    private readonly DispatcherQueueTimer _savedLogCopyTimer;
    private string _savedLogPath = string.Empty;
    private string _savedLogMessage = string.Empty;
    private string _savedLogCopyNotice = string.Empty;
    private readonly SemaphoreSlim _clipboardWriteGate = new(1, 1);

    internal Func<string, Task<(bool Success, int Error)>> ClipboardWriter { get; set; } = text =>
    {
        var owner = App.CurrentWindow is { } window
            ? WinRT.Interop.WindowNative.GetWindowHandle(window) : IntPtr.Zero;
        return ClipboardText.TrySetAsync(text, owner);
    };

    // 两个字段都由 _pipelineLock 保护。
    private bool _flushQueued;
    private long _lastLineFlushTimestamp = Stopwatch.GetTimestamp() - Stopwatch.Frequency;

    public MainViewModel(
        ISerialTransport transport,
        PortFriendlyNameProvider friendlyNames,
        IUserNotifier notifier,
        ISettingsStore settingsStore,
        IThemeService themeService,
        IFileDialogService fileDialogs,
        ILogger<MainViewModel> logger)
    {
        _transport = transport;
        _friendlyNames = friendlyNames;
        _notifier = notifier;
        _settingsStore = settingsStore;
        _themeService = themeService;
        _fileDialogs = fileDialogs;
        _logger = logger;
        _settings = settingsStore.Load();
        _dispatcher = DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("视图模型必须在界面线程上创建。");

        _savedLogCopyTimer = _dispatcher.CreateTimer();
        _savedLogCopyTimer.Interval = TimeSpan.FromSeconds(3);
        _savedLogCopyTimer.IsRepeating = false;
        _savedLogCopyTimer.Tick += (_, _) =>
        {
            if (StatusDetail == _savedLogCopyNotice)
                StatusDetail = _savedLogMessage;
        };

        Ports = [];
        BaudRateOptions =
        [
            .. SerialSettings.CommonBaudRates.Select(r => r.ToString(CultureInfo.InvariantCulture)),
            CustomBaudRateItem,
        ];
        DataBitOptions = SerialSettings.CommonDataBits;
        ParityOptions = [.. SerialSettings.ParityOptions.Select(o => new Choice<Parity>(o.Value, o.Display))];
        StopBitsOptions = [.. SerialSettings.StopBitsOptions.Select(o => new Choice<StopBits>(o.Value, o.Display))];
        HandshakeOptions = [.. SerialSettings.HandshakeOptions.Select(o => new Choice<Handshake>(o.Value, o.Display))];
        FramingOptions = [.. FramingModeOptions.Select(o => new Choice<FramingMode>(o.Value, o.Display))];
        LineEndingOptions = [.. SendPayloadBuilder.LineEndingOptions.Select(o => new Choice<LineEnding>(o.Value, o.Display))];
        EncodingOptions = StatefulTextDecoder.SupportedEncodingNames;

        // 定时发送器：发送动作复用界面上的发送内容与当前设置
        _timedSender = new TimedSender(SendCurrentPayloadAsync);
        _timedSender.SendFailed += OnTimedSendFailed;

        // 自动重连：传输层只报故障，重连策略由监督者负责。
        //
        // 注意这里必须显式给 Enabled 赋初值：AutoReconnect 字段默认就是 true，
        // 若配置文件里也是 true，属性值没有变化 → OnAutoReconnectChanged 不会被调用，
        // 监督者就会一直是"关"的（界面勾着自动重连却从不重连）。这个坑真的踩过。
        _reconnect = new ReconnectSupervisor(_transport) { Enabled = AutoReconnect };
        _reconnect.StatusChanged += OnReconnectStatusChanged;

        _receiveOptionsDebounce = _dispatcher.CreateTimer();
        _receiveOptionsDebounce.Interval = TimeSpan.FromMilliseconds(400);
        _receiveOptionsDebounce.IsRepeating = false;
        _receiveOptionsDebounce.Tick += (_, _) =>
        {
            ApplyReceiveOptions();
        };

        // 波特率防抖要早于 ApplySettingsToUi 建好：配置里若是"启动即打开"，
        // 后面任何一次 BaudRateText 赋值都不该碰到空定时器。
        _baudRateDebounce = _dispatcher.CreateTimer();
        _baudRateDebounce.Interval = TimeSpan.FromMilliseconds(400);
        _baudRateDebounce.IsRepeating = false;
        _baudRateDebounce.Tick += async (_, _) =>
        {
            await ApplyBaudRateToOpenPortAsync().ConfigureAwait(true);
        };

        // 注意顺序：_processor 必须先建好，因为 ApplySettingsToUi 改动接收设置时会触发
        // ApplyReceiveOptions，那里要用到 _processor。
        _processor = new ReceiveProcessor(BuildReceiveOptions());
        _appliedOptions = _processor.Options;

        ApplySettingsToUi(_settings);

        // 兜底：配置里的值与字段默认值相同时属性通知不会触发，这里再同步一次
        _reconnect.Enabled = AutoReconnect;

        Log.SearchChanged += (_, _) => UpdateSearchStatus();

        _transport.StateChanged += OnTransportStateChanged;
        _transport.BytesReceived += OnBytesReceived;

        _uiTimer = _dispatcher.CreateTimer();
        _uiTimer.Interval = UiRefreshInterval;
        _uiTimer.Tick += (_, _) => OnUiRefresh();
        _uiTimer.Start();

        State = _transport.State;
        StatusText = State.ToDisplayText();
        UpdateSearchStatus();
        InitializeWorkspace();
    }

    /// <summary>请求把某一行滚入视野（由日志视图处理）。</summary>
    public event EventHandler<DisplayLine?>? ScrollToLineRequested;

    /// <summary>请求滚动到最新位置。</summary>
    public event EventHandler? ScrollToEndRequested;

    public LogDocument Log { get; } = new();

    // ---------- 集合与选项 ----------

    public ObservableCollection<PortItem> Ports { get; }

    /// <summary>
    /// 波特率下拉框的最后一项。它不是波特率，而是"切到手动输入"的开关：
    /// 选中后由视图清空输入框并把光标交还给用户（见 MainWindow.OnBaudRateSelectionChanged）。
    /// 列表里放字符串而不是 int，正是为了能混进这一项。
    /// </summary>
    public const string CustomBaudRateItem = "自定义输入…";

    public IReadOnlyList<string> BaudRateOptions { get; }

    public IReadOnlyList<int> DataBitOptions { get; }

    public IReadOnlyList<Choice<Parity>> ParityOptions { get; }

    public IReadOnlyList<Choice<StopBits>> StopBitsOptions { get; }

    public IReadOnlyList<Choice<Handshake>> HandshakeOptions { get; }

    public IReadOnlyList<Choice<FramingMode>> FramingOptions { get; }

    public IReadOnlyList<Choice<LineEnding>> LineEndingOptions { get; }

    public IReadOnlyList<string> EncodingOptions { get; }

    /// <summary>
    /// 日志字号可选值。原来是 A-/A+ 两个按钮，得先点一下才知道当前字号是多少，
    /// 也不像字号控件；直接用下拉框，当前值一眼可见。
    /// </summary>
    public IReadOnlyList<double> FontSizeOptions { get; } = [9, 10, 11, 12, 13, 14, 15, 16, 18, 20, 22, 24];

    // ---------- 串口参数 ----------

    [ObservableProperty]
    private PortItem? _selectedPort;

    [ObservableProperty]
    private string _baudRateText = "115200";

    [ObservableProperty]
    private int _dataBits = 8;

    [ObservableProperty]
    private Choice<Parity>? _selectedParity;

    [ObservableProperty]
    private Choice<StopBits>? _selectedStopBits;

    [ObservableProperty]
    private Choice<Handshake>? _selectedHandshake;

    [ObservableProperty]
    private bool _dtrEnable;

    [ObservableProperty]
    private bool _rtsEnable;

    /// <summary>
    /// 波特率的"边打边生效"入口：串口打开时，停止输入 400 ms 后写进已打开的端口。
    /// 未打开时什么都不做——那时波特率只是"下次打开要用的值"。
    /// </summary>
    partial void OnBaudRateTextChanged(string value)
    {
        if (_baudRateDebounce is null)
        {
            return;
        }

        _baudRateDebounce.Stop();

        if (IsOpen && !_applyingPreset && !_switchingPort)
        {
            _baudRateDebounce.Start();
        }
    }

    // ---------- 接收设置 ----------

    [ObservableProperty]
    private bool _hexDisplay;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGapFraming))]
    [NotifyPropertyChangedFor(nameof(IsDelimiterFraming))]
    private Choice<FramingMode>? _selectedFraming;

    [ObservableProperty]
    private string _autoFrameGapText = "20";

    [ObservableProperty]
    private string _delimiterText = "\\r\\n";

    [ObservableProperty]
    private string _selectedEncodingName = "UTF-8";

    [ObservableProperty]
    private bool _showTimestamp;

    public bool IsGapFraming => SelectedFraming?.Value == FramingMode.Gap;

    public bool IsDelimiterFraming => SelectedFraming?.Value == FramingMode.Delimiter;

    // ---------- 发送设置 ----------

    [ObservableProperty]
    private string _sendText = string.Empty;

    [ObservableProperty]
    private bool _sendHex;

    [ObservableProperty]
    private Choice<LineEnding>? _selectedLineEnding;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimedSendButtonText))]
    private bool _timedSendEnabled;

    [ObservableProperty]
    private string _timedSendIntervalText = "1.0";

    [ObservableProperty]
    private string _timedSendStatusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SendFileButtonText))]
    private bool _isSendingFile;

    [ObservableProperty]
    private double _sendFileProgress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSendFileStatus))]
    private string _sendFileStatusText = string.Empty;

    public string TimedSendButtonText => TimedSendEnabled ? "停止定时" : "定时发送";

    public string SendFileButtonText => IsSendingFile ? "取消发送" : "发送文件";

    public bool HasSendFileStatus => !string.IsNullOrWhiteSpace(SendFileStatusText);

    // ---------- 日志落盘（M7） ----------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoggingEnabled))]
    private bool _saveLogToFile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoggingEnabled))]
    private bool _saveRawLog;

    [ObservableProperty]
    private string _logDirectory = LogSessionOptions.DefaultDirectory;

    [ObservableProperty]
    private string _logStatusText = string.Empty;

    public bool IsLoggingEnabled => SaveLogToFile || SaveRawLog;

    // ---------- 终端模式（M5） ----------

    [ObservableProperty]
    private bool _terminalMode;

    [ObservableProperty]
    private bool _terminalLocalEcho;

    [ObservableProperty]
    private bool _terminalBackspaceSendsDel = true;

    /// <summary>当前已敲入但还没回车的终端输入（仅用于界面提示）。</summary>
    [ObservableProperty]
    private string _terminalEchoText = string.Empty;

    private readonly StringBuilder _terminalEchoBuffer = new();

    // ---------- 自动重连（M6） ----------

    [ObservableProperty]
    private bool _autoReconnect = true;

    [ObservableProperty]
    private bool _autoOpenOnStartup;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReconnectStatus))]
    private string _reconnectStatusText = string.Empty;

    public bool HasReconnectStatus => !string.IsNullOrEmpty(ReconnectStatusText);

    // ---------- 配置预设（M8） ----------

    /// <summary>已保存的配置预设；下拉选择即套用。</summary>
    public ObservableCollection<SerialPreset> Presets { get; } = [];

    [ObservableProperty]
    private SerialPreset? _selectedPreset;

    /// <summary>套用预设期间抑制"选择变化 → 再套用"的回环。</summary>
    private bool _applyingPreset;

    [RelayCommand]
    private async Task SavePresetAsync()
    {
        if (!TryBuildSettings(out var serial, out var error))
        {
            _notifier.ShowError("参数不合法", error);
            return;
        }

        var name = await _notifier.AskTextAsync("保存预设", "预设名称：", SerialPreset.BuildDefaultName(serial));

        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var preset = BuildPreset(name, serial);
        var updated = SerialPreset.Upsert([.. Presets], preset);

        _applyingPreset = true;
        try
        {
            Presets.Clear();
            foreach (var item in updated)
            {
                Presets.Add(item);
            }

            SelectedPreset = Presets.First(p => string.Equals(p.Name, preset.Name, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _applyingPreset = false;
        }

        _settings.Presets = [.. Presets];
        StatusDetail = $"已保存预设：{preset.Name}";
        AddSystemLine($"已保存配置预设：{preset.Name}");
    }

    [RelayCommand]
    private void DeletePreset()
    {
        var current = SelectedPreset;

        if (current is null)
        {
            _notifier.ShowInfo("提示", "请先在预设下拉框里选择一个预设。");
            return;
        }

        var remaining = SerialPreset.Remove([.. Presets], current.Name, out var removed);

        if (!removed)
        {
            return;
        }

        _applyingPreset = true;
        try
        {
            Presets.Clear();
            foreach (var item in remaining)
            {
                Presets.Add(item);
            }

            SelectedPreset = null;
        }
        finally
        {
            _applyingPreset = false;
        }

        _settings.Presets = [.. Presets];
        StatusDetail = $"已删除预设：{current.Name}";
        AddSystemLine($"已删除配置预设：{current.Name}");
    }

    partial void OnSelectedPresetChanged(SerialPreset? value)
    {
        if (value is null || _applyingPreset)
        {
            return;
        }

        _ = ApplyPresetAsync(value);
    }

    private async Task ApplyPresetAsync(SerialPreset preset)
    {
        var port = Ports.FirstOrDefault(p => string.Equals(p.PortName, preset.Serial.PortName, StringComparison.OrdinalIgnoreCase));
        if (port is null)
        {
            RejectPreset(preset, $"找不到串口 {preset.Serial.PortName}，请检查设备是否连接。");
            return;
        }

        try { preset.Serial.Validate(); }
        catch (ArgumentException ex)
        {
            RejectPreset(preset, ex.Message);
            return;
        }

        var wasOpen = IsOpen;
        var needsReconnect = wasOpen && _transport.CurrentSettings != preset.Serial;
        _switchingPort = true;
        OnPropertyChanged(nameof(CanSelectPort));
        ToggleOpenCommand.NotifyCanExecuteChanged();
        _baudRateDebounce.Stop();
        _applyingPreset = true;
        try
        {
            var serial = preset.Serial;

            BaudRateText = serial.BaudRate.ToString();
            DataBits = DataBitOptions.Contains(serial.DataBits) ? serial.DataBits : 8;
            SelectedParity = ParityOptions.FirstOrDefault(o => o.Value == serial.Parity) ?? ParityOptions[0];
            SelectedStopBits = StopBitsOptions.FirstOrDefault(o => o.Value == serial.StopBits) ?? StopBitsOptions[0];
            SelectedHandshake = HandshakeOptions.FirstOrDefault(o => o.Value == serial.Handshake) ?? HandshakeOptions[0];
            DtrEnable = serial.DtrEnable;
            RtsEnable = serial.RtsEnable;

            SelectedPort = port;

            SelectedFraming = FramingOptions.FirstOrDefault(o => o.Value == preset.Framing) ?? FramingOptions[0];
            AutoFrameGapText = preset.AutoFrameGapMilliseconds.ToString();
            DelimiterText = preset.DelimiterText;
            SelectedEncodingName = EncodingOptions.Contains(preset.EncodingName) ? preset.EncodingName : "UTF-8";
            HexDisplay = preset.HexDisplay;
            SelectedLineEnding = LineEndingOptions.FirstOrDefault(o => o.Value == preset.SendLineEnding) ?? LineEndingOptions[0];
            SendHex = preset.SendHex;

            if (needsReconnect)
            {
                await _reconnect.StopAsync().ConfigureAwait(true);
                await _transport.CloseAsync().ConfigureAwait(true);
                await _transport.OpenAsync(serial).ConfigureAwait(true);
                _settings.LastSerial = serial;
            }

            StatusDetail = $"已套用预设：{preset.Name}";
            AddSystemLine($"已套用配置预设：{preset.Name}" + (needsReconnect ? $"，串口已切换：{serial.ToShortDescription()}" : string.Empty));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "套用连接预设 {PresetName} 失败", preset.Name);
            RejectPreset(preset, ex.Message);
        }
        finally
        {
            _applyingPreset = false;
            _switchingPort = false;
            OnPropertyChanged(nameof(CanSelectPort));
            ToggleOpenCommand.NotifyCanExecuteChanged();
        }
    }

    private void RejectPreset(SerialPreset preset, string error)
    {
        _applyingPreset = true;
        try { SelectedPreset = null; }
        finally { _applyingPreset = false; }
        StatusDetail = $"套用预设 {preset.Name} 失败。";
        AddSystemLine($"套用预设 {preset.Name} 失败：{error}");
        _notifier.ShowError($"套用预设 {preset.Name} 失败", error);
    }

    private SerialPreset BuildPreset(string name, SerialSettings serial) => new()
    {
        Name = name,
        Serial = serial,
        Framing = SelectedFraming?.Value ?? FramingMode.Gap,
        AutoFrameGapMilliseconds = int.TryParse(AutoFrameGapText?.Trim(), out var gap) ? gap : 20,
        DelimiterText = DelimiterText,
        EncodingName = SelectedEncodingName,
        HexDisplay = HexDisplay,
        SendLineEnding = SelectedLineEnding?.Value ?? LineEnding.CrLf,
        SendHex = SendHex,
    };

    // ---------- 界面状态 ----------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    [NotifyPropertyChangedFor(nameof(CanEditSettings))]
    [NotifyPropertyChangedFor(nameof(CanEditBaudRate))]
    [NotifyPropertyChangedFor(nameof(OpenButtonText))]
    private TransportState _state = TransportState.Closed;

    [ObservableProperty]
    private string _statusText = "就绪";

    [ObservableProperty]
    private string _statusDetail = string.Empty;

    private bool IsSavedLogStatus => _savedLogMessage.Length > 0 &&
        (StatusDetail == _savedLogMessage ||
         (_savedLogCopyNotice.Length > 0 && StatusDetail == _savedLogCopyNotice));
    public string StatusDetailPrefix => IsSavedLogStatus
        ? _savedLogMessage[..^_savedLogPath.Length] : StatusDetail;
    public string SavedLogPathText => IsSavedLogStatus ? _savedLogPath : string.Empty;
    public string StatusDetailSuffix => IsSavedLogStatus ? StatusDetail[_savedLogMessage.Length..] : string.Empty;

    partial void OnStatusDetailChanged(string value)
    {
        OnPropertyChanged(nameof(StatusDetailPrefix));
        OnPropertyChanged(nameof(SavedLogPathText));
        OnPropertyChanged(nameof(StatusDetailSuffix));
    }

    [ObservableProperty]
    private string _rxText = "0 B";

    [ObservableProperty]
    private string _txText = "0 B";

    [ObservableProperty]
    private double _logFontSize = 13;

    [ObservableProperty]
    private bool _lineWrap = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PauseButtonText))]
    private bool _isPaused;

    [ObservableProperty]
    private string _pausedHintText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingNewLines))]
    [NotifyPropertyChangedFor(nameof(NewDataBarText))]
    private int _pendingNewLines;

    [ObservableProperty]
    private bool _autoScroll = true;

    // ---------- 搜索状态 ----------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSearchOverlay))]
    private bool _searchVisible;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _searchCaseSensitive;

    [ObservableProperty]
    private string _searchStatusText = "输入关键字开始查找";

    public bool IsOpen => State == TransportState.Open;

    public bool CanEditSettings => State is TransportState.Closed or TransportState.Faulted;

    /// <summary>
    /// 波特率任何时候都能改（唯一例外是正在打开的那一瞬间）。
    /// 串口打开时改的是已打开的端口本身——收发表不用关、缓冲不清空，
    /// 所以不像端口名/数据位那样必须"关掉重开"。见 <see cref="ApplyBaudRateToOpenPortAsync"/>。
    /// </summary>
    public bool CanEditBaudRate => State != TransportState.Opening;

    public string OpenButtonText => State == TransportState.Opening ? "正在连接…" : IsOpen ? "关闭串口" : "打开串口";

    public string PauseButtonText => IsPaused ? "继续显示" : "暂停显示";

    public bool HasPendingNewLines => PendingNewLines > 0;

    public string NewDataBarText => $"▾ {PendingNewLines} 条新数据（点击回到最新）";

    public AppSettings Settings => _settings;

    // ---------- 命令 ----------

    internal void StartWorkspaceServices()
    {
        if (_disposed || _workspaceServicesStarted) return;
        _workspaceServicesStarted = true;
        RestartLogging();
        InitializeMcp();
    }

    public async Task InitializeAsync()
    {
        StartWorkspaceServices();
        await UpdatePortsAsync(force: true).ConfigureAwait(true);
        if (_disposed) return;
        _portRefreshTimer.Start();

        if (AutoOpenOnStartup && CanEditSettings && SelectedPort is not null)
        {
            AddSystemLine($"自动打开串口：{SelectedPort.PortName}");
            await ToggleOpenAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanToggleConnection))]
    private async Task ToggleOpenAsync()
    {
        if (IsOpen)
        {
            await _transport.CloseAsync().ConfigureAwait(true);
            return;
        }

        // 用户手动操作优先：先停掉可能正在进行的自动重连
        await _reconnect.StopAsync().ConfigureAwait(true);

        if (!TryBuildSettings(out var settings, out var error))
        {
            _notifier.ShowError("参数不合法", error);
            return;
        }

        try
        {
            await _transport.OpenAsync(settings).ConfigureAwait(true);
            _settings.LastSerial = settings;
            StatusDetail = settings.ToShortDescription();
            AddSystemLine($"串口已打开：{settings.ToShortDescription()}");
        }
        catch (SerialLinkException ex)
        {
            StatusDetail = "打开失败。";
            _notifier.ShowError($"打开 {settings.PortName} 失败", ex.Message);
        }
    }

    /// <summary>
    /// 串口打开时把输入框里的波特率写进已打开的端口，不必关闭重开。
    ///
    /// 失败只写状态栏与日志、**不弹模态框、也不回滚输入框**：
    /// 触发它的是输入防抖，用户可能正打到一半（"115200" 的中间态本来就非法），
    /// 这时弹窗或改他刚敲的内容都是添乱。真正不合法时按钮那边还有一道 <see cref="TryBuildSettings"/>。
    /// </summary>
    private async Task ApplyBaudRateToOpenPortAsync()
    {
        if (!IsOpen)
        {
            return;
        }

        var text = BaudRateText?.Trim();

        // 输入框被清空（例如刚选「自定义输入…」）属于"正要输入"，不是错误，不打扰
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (!int.TryParse(text, out var baudRate) || baudRate <= 0)
        {
            StatusDetail = "波特率必须是大于 0 的整数，本次修改未生效。";
            return;
        }

        if (_transport.CurrentSettings?.BaudRate == baudRate)
        {
            return;
        }

        try
        {
            await _transport.SetBaudRateAsync(baudRate).ConfigureAwait(true);
            StatusDetail = $"{_transport.CurrentSettings?.PortName ?? "串口"} {baudRate},{DataBits}," +
                $"{SerialSettings.ParityText(SelectedParity?.Value ?? Parity.None)}," +
                $"{SerialSettings.StopBitsText(SelectedStopBits?.Value ?? StopBits.One)}（波特率已立即生效）";
            AddSystemLine($"波特率已改为 {baudRate}，串口保持打开。");
        }
        catch (SerialLinkException ex)
        {
            StatusDetail = $"波特率修改失败：{ex.Message}";
            AddSystemLine($"波特率改为 {baudRate} 失败：{ex.Message}");
        }
        catch (Exception ex)
        {
            StatusDetail = "波特率修改失败。";
            _logger.LogError(ex, "修改波特率时出现未预期的异常");
            AddSystemLine($"波特率改为 {baudRate} 失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private void ToggleLineWrap() => LineWrap = !LineWrap;

    [RelayCommand]
    private void ClearLog()
    {
        Log.Clear();
        PendingNewLines = 0;
        _pausedBuffer.Clear();
        _pausedReformatCount = 0;
        _pausedBytes = 0;
        _pausedDroppedLines = 0;
        PausedHintText = string.Empty;

        lock (_pipelineLock)
        {
            _pendingLines.Clear();
            _pendingMemoryBytes = 0;
            _pendingDroppedLines = 0;
            _processor.Reset();
        }

        UpdateSearchStatus();
        AddSystemLine("显示数据已清空。");
        ResumeAutoScroll();
    }

    [RelayCommand]
    private async Task SaveLogAsync()
    {
        if (Log.Lines.Count == 0)
        {
            _notifier.ShowInfo("提示", "当前没有可保存的数据。");
            return;
        }

        // 在文件对话框开始处理消息之前，固定点击保存时屏幕上的内容。
        var snapshot = Log.Lines.Select(line => (line.Timestamp, line.DirectionText, line.Text)).ToArray();
        var path = await _fileDialogs.AskSaveFileAsync(
            $"SeriTerm_{DateTime.Now:yyyyMMdd_HHmmss}.log",
            "文本日志 (*.log)|*.log|所有文件 (*.*)|*.*",
            "保存显示数据");

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            StatusDetail = $"正在保存 {snapshot.Length:N0} 行…";
            await Task.Run(async () =>
            {
                await using var writer = new StreamWriter(path, append: false, new UTF8Encoding(true));
                foreach (var line in snapshot)
                    await writer.WriteLineAsync($"{line.Timestamp:HH:mm:ss.fff} [{line.DirectionText}] {line.Text}").ConfigureAwait(false);
            }).ConfigureAwait(true);

            _savedLogCopyTimer.Stop();
            _savedLogPath = path;
            _savedLogMessage = $"已保存 {snapshot.Length:N0} 行到 {path}";
            _savedLogCopyNotice = string.Empty;
            StatusDetail = _savedLogMessage;
            try
            {
                var (copied, error) = await WriteClipboardAsync(Path.GetFileName(path));
                if (!copied) _logger.LogWarning("复制已保存的文件名失败，Windows 错误码 {Error}", error);
                if (StatusDetail == _savedLogMessage && _savedLogPath == path)
                    ShowSavedLogCopyNotice(copied ? "文件名已复制" : "文件名复制失败");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "复制已保存的文件名失败");
                if (StatusDetail == _savedLogMessage && _savedLogPath == path)
                    ShowSavedLogCopyNotice("文件名复制失败");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "保存显示数据失败");
            _notifier.ShowError("保存失败", ex.Message);
        }
    }

    internal async Task CopySavedLogPathAsync()
    {
        if (!IsSavedLogStatus) return;
        var path = _savedLogPath;
        try
        {
            var (copied, error) = await WriteClipboardAsync(path);
            if (!copied) _logger.LogWarning("复制日志路径失败，Windows 错误码 {Error}", error);
            if (IsSavedLogStatus && _savedLogPath == path)
                ShowSavedLogCopyNotice(copied ? "路径已复制" : "路径复制失败");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "复制日志路径失败");
            if (IsSavedLogStatus && _savedLogPath == path)
                ShowSavedLogCopyNotice("路径复制失败");
        }
    }

    private void ShowSavedLogCopyNotice(string notice)
    {
        if (_disposed) return;
        _savedLogCopyTimer.Stop();
        _savedLogCopyNotice = _savedLogMessage + " · " + notice;
        StatusDetail = _savedLogCopyNotice;
        _savedLogCopyTimer.Start();
    }

    private async Task<(bool Success, int Error)> WriteClipboardAsync(string text)
    {
        await _clipboardWriteGate.WaitAsync();
        try { return await ClipboardWriter(text); }
        finally { _clipboardWriteGate.Release(); }
    }

    [RelayCommand]
    private void TogglePause()
    {
        if (IsPaused)
        {
            IsPaused = false;
            PausedHintText = string.Empty;

            if (_pausedBuffer.Count > 0)
                AddSystemLine($"已恢复显示（补显示暂停期间的 {_pausedBuffer.Count} 行）。");

            return;
        }

        IsPaused = true;
        _pausedDroppedLines = 0;
        PausedHintText = "已暂停显示（数据仍在接收，恢复后补显示）";
    }

    // ---------- 自动滚动 ----------

    /// <summary>离开底部时调用：停止跟随。</summary>
    public void PauseAutoScroll()
    {
        if (AutoScroll)
        {
            AutoScroll = false;
        }
    }

    /// <summary>回到最新位置时调用：恢复跟随并滚到底。</summary>
    public void ResumeAutoScroll()
    {
        PendingNewLines = 0;

        var changed = !AutoScroll;
        AutoScroll = true;

        // 值发生变化时由 OnAutoScrollChanged 统一请求滚动，避免重复请求
        if (!changed)
        {
            ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    partial void OnAutoScrollChanged(bool value)
    {
        if (!value)
        {
            return;
        }

        PendingNewLines = 0;
        ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void ToggleAutoScroll()
    {
        if (AutoScroll)
        {
            AutoScroll = false;
        }
        else
        {
            ResumeAutoScroll();
        }
    }

    [RelayCommand]
    private void ScrollToLatest() => ResumeAutoScroll();

    // ---------- 搜索 ----------

    [RelayCommand]
    private void OpenSearch() => SearchVisible = true;

    [RelayCommand]
    private void CloseSearch()
    {
        SearchVisible = false;
        SearchText = string.Empty;
        Log.ClearSearch();
        UpdateSearchStatus();
    }

    [RelayCommand]
    private void SearchNext() => MoveToMatch(Log.MoveNextMatch());

    [RelayCommand]
    private void SearchPrevious() => MoveToMatch(Log.MovePreviousMatch());

    private void MoveToMatch(DisplayLine? line)
    {
        if (line is null)
        {
            return;
        }

        // 跳到命中位置时必须停止跟随，否则新数据会立刻把视野拉走
        PauseAutoScroll();
        ScrollToLineRequested?.Invoke(this, line);
        UpdateSearchStatus();
    }

    partial void OnSearchTextChanged(string value)
    {
        Log.SetSearch(value, SearchCaseSensitive);
        OnPropertyChanged(nameof(CanAddSearchFavorite));
    }

    partial void OnSearchCaseSensitiveChanged(bool value) => Log.SetSearch(SearchText, value);

    // ---------- 查找收藏 ----------

    /// <summary>已收藏的查找关键字：点一下填回搜索框，点标签上的 × 删除。</summary>
    public ObservableCollection<string> SearchFavorites { get; } = [];

    /// <summary>有没有收藏（决定收藏栏这一段是否出现）。</summary>
    public bool HasSearchFavorites => SearchFavorites.Count > 0;

    /// <summary>
    /// 日志右上角那块浮层（查找框 + 收藏栏）要不要显示。
    /// 只看搜索开没开：收藏栏是查找框下面的一段，搜索一关它就该跟着收起来——
    /// 以前它自己也能把浮层撑住，于是按 Esc 关掉查找后，收藏列表还留在日志上挡着文字。
    /// 收藏本来也是"查找时点一下填回关键字"的东西，入口跟着查找框走才对。
    /// </summary>
    public bool ShowSearchOverlay => SearchVisible;

    /// <summary>当前关键字能不能存成收藏（非空且还没收藏过）。</summary>
    public bool CanAddSearchFavorite
        => !string.IsNullOrWhiteSpace(SearchText) && !SearchFavoriteList.Contains(SearchFavorites, SearchText);

    /// <summary>把搜索框里的关键字存进收藏（已存在或为空则什么也不做）。</summary>
    [RelayCommand]
    private void AddSearchFavorite()
    {
        var updated = SearchFavoriteList.Add(SearchFavorites, SearchText, out var added);

        if (!added)
        {
            StatusDetail = "这个关键字已经在收藏里了。";
            return;
        }

        ReplaceSearchFavorites(updated);
        StatusDetail = $"已收藏查找关键字：{SearchText.Trim()}";
    }

    /// <summary>删除一条收藏（标签上的 × 调用）。</summary>
    [RelayCommand]
    private void RemoveSearchFavorite(string? text)
    {
        var updated = SearchFavoriteList.Remove(SearchFavorites, text, out var removed);

        if (!removed)
        {
            return;
        }

        ReplaceSearchFavorites(updated);
        StatusDetail = $"已删除查找收藏：{text?.Trim()}";
    }

    /// <summary>点收藏标签：打开搜索条、填入关键字并跳到第一处命中。</summary>
    [RelayCommand]
    private void ApplySearchFavorite(string? text)
    {
        var normalized = SearchFavoriteList.Normalize(text);

        if (normalized is null)
        {
            return;
        }

        SearchVisible = true;
        SearchText = normalized;
        StatusDetail = $"查找：{normalized}";

        // 命中为 0 时 MoveToMatch 会直接返回，状态文本改由这里补一次
        if (Log.MoveNextMatch() is { } line)
        {
            MoveToMatch(line);
        }
        else
        {
            UpdateSearchStatus();
        }
    }

    /// <summary>复制之后的反馈（走状态栏，不弹框）。</summary>
    /// <param name="what">复制了什么，例如"3 行日志"或"选中的文本（12 字）"。</param>
    public void ReportCopyResult(string what, bool success)
        => StatusDetail = success
            ? $"已复制{what}到剪贴板"
            : "复制失败：剪贴板被其它程序占用，请稍后重试";

    private void ReplaceSearchFavorites(IReadOnlyList<string> items)
    {
        SyncSearchFavorites(items);
        _settings.SearchFavorites = [.. SearchFavorites];
        NotifyFavoritesChanged();
    }

    /// <summary>
    /// 把收藏集合同步成 <paramref name="items"/>，只做增删移、不整体清空。
    ///
    /// 为什么不能图省事写 Clear() + 逐个 Add()：Clear() 会让集合发出 Reset，
    /// ItemsControl 收到 Reset 会把所有行容器丢掉重建，而自动化的那一棵树不会跟着重建——
    /// 实测加第二条收藏之后，第一条在 UIA 树里就只剩一个没有子元素的 DataItem，
    /// 读屏软件和自动化脚本都找不到它。增量更新还顺带保住了收藏栏的滚动位置。
    /// </summary>
    private void SyncSearchFavorites(IReadOnlyList<string> items)
    {
        // 1) 删掉目标列表里已经没有的（从后往前走，索引不会失效）
        for (var i = SearchFavorites.Count - 1; i >= 0; i--)
        {
            if (!items.Contains(SearchFavorites[i]))
            {
                SearchFavorites.RemoveAt(i);
            }
        }

        // 2) 按目标顺序补齐或归位
        for (var i = 0; i < items.Count; i++)
        {
            if (i >= SearchFavorites.Count)
            {
                SearchFavorites.Add(items[i]);
                continue;
            }

            if (string.Equals(SearchFavorites[i], items[i], StringComparison.Ordinal))
            {
                continue;
            }

            var existing = SearchFavorites.IndexOf(items[i]);
            if (existing > i)
            {
                SearchFavorites.Move(existing, i);
            }
            else
            {
                SearchFavorites.Insert(i, items[i]);
            }
        }
    }

    private void NotifyFavoritesChanged()
    {
        OnPropertyChanged(nameof(HasSearchFavorites));
        OnPropertyChanged(nameof(CanAddSearchFavorite));
        OnPropertyChanged(nameof(ShowSearchOverlay));
    }

    private void UpdateSearchStatus()
        => SearchStatusText = !Log.HasSearch
            ? "输入关键字开始查找"
            : Log.MatchCount == 0
                ? "无匹配"
                : $"第 {Log.CurrentMatchIndex + 1} / 共 {Log.MatchCount} 条";

    [RelayCommand]
    private async Task ChooseLogDirectoryAsync()
    {
        var folder = await _fileDialogs.AskFolderAsync("选择日志保存目录", LogDirectory);

        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        LogDirectory = folder;
        RestartLogging();
    }

    [RelayCommand]
    private void OpenLogDirectory()
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            Process.Start(new ProcessStartInfo { FileName = LogDirectory, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _notifier.ShowError("打开日志目录失败", ex.Message);
        }
    }

    // ---------- 日志落盘联动 ----------

    partial void OnSaveLogToFileChanged(bool value) => RestartLogging();

    partial void OnSaveRawLogChanged(bool value) => RestartLogging();

    partial void OnAutoReconnectChanged(bool value)
    {
        _reconnect.Enabled = value;
        if (!value) _ = _reconnect.StopAsync();
    }

    private void RestartLogging()
    {
        if (!_workspaceServicesStarted) return;
        StopLogging();

        if (!SaveLogToFile && !SaveRawLog)
        {
            LogStatusText = string.Empty;
            return;
        }

        try
        {
            var logger = new SessionLogger(new LogSessionOptions
            {
                Directory = string.IsNullOrWhiteSpace(LogDirectory) ? LogSessionOptions.DefaultDirectory : LogDirectory,
                TextEnabled = SaveLogToFile,
                RawEnabled = SaveRawLog,
                HexText = HexDisplay,
                EncodingName = SelectedEncodingName,
            });

            lock (_pipelineLock) _sessionLogger = logger;
            LogStatusText = $"正在记录到 {logger.Directory}";
            AddSystemLine($"开始保存日志到：{logger.Directory}");
        }
        catch (Exception ex)
        {
            _sessionLogger = null;
            LogStatusText = string.Empty;
            _sessionLogger = null;
            _notifier.ShowError("无法开始保存日志", ex.Message);
        }
    }

    private void StopLogging()
    {
        SessionLogger? logger;
        lock (_pipelineLock)
        {
            logger = _sessionLogger;
            _sessionLogger = null;
        }

        if (logger is null)
        {
            return;
        }

        // 释放会等待队列落盘，放到后台完成，避免界面卡住
        _closingLoggers.RemoveAll(task => task.IsCompleted);
        _closingLoggers.Add(logger.DisposeAsync().AsTask());
    }

    private void OnReconnectStatusChanged(object? sender, ReconnectEventArgs e)
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (_disposed) return;
            ReconnectStatusText = e.State == ReconnectState.Idle ? string.Empty : e.Message;

            if (!string.IsNullOrWhiteSpace(e.Message))
            {
                StatusDetail = e.Message;
            }

            if (e.State is ReconnectState.Reconnected or ReconnectState.GaveUp)
            {
                AddSystemLine(e.Message);
            }

            // 放弃重连才是真的没救了，这时必须强提示；重连成功不打扰用户
            if (e.State == ReconnectState.GaveUp)
            {
                _notifier.ShowError("自动重连已停止", e.Message);
            }
        });
    }

    // ---------- 终端模式（M5） ----------

    partial void OnTerminalModeChanged(bool value)
    {
        _terminalEchoBuffer.Clear();
        TerminalEchoText = string.Empty;

        // 终端模式下过滤 ANSI 转义序列，否则彩色/光标控制会把日志刷成乱码
        ApplyReceiveOptions();

        if (value)
        {
            AddSystemLine("已进入终端模式：键盘输入直接发送到串口（焦点在输入框时不生效）。");
        }
    }

    /// <summary>终端模式：敲入普通字符（立即发送，不等回车）。</summary>
    public async Task TerminalInputAsync(string text)
    {
        if (!TerminalMode || string.IsNullOrEmpty(text))
        {
            return;
        }

        await WriteTerminalBytesAsync(TerminalKeyEncoder.EncodeText(text, SelectedEncodingName)).ConfigureAwait(true);

        _terminalEchoBuffer.Append(text);
        TerminalEchoText = _terminalEchoBuffer.ToString();
    }

    /// <summary>终端模式：回车。本地回显时整行记成一条 Tx，避免一个字符一行把日志刷爆。</summary>
    public async Task TerminalEnterAsync()
    {
        if (!TerminalMode)
        {
            return;
        }

        var ending = TerminalKeyEncoder.EncodeEnter(SelectedLineEnding?.Value ?? LineEnding.CrLf);
        await WriteTerminalBytesAsync(ending).ConfigureAwait(true);

        if (TerminalLocalEcho)
        {
            var typed = TerminalKeyEncoder.EncodeText(_terminalEchoBuffer.ToString(), SelectedEncodingName);
            RecordTransmitted([.. typed, .. ending], DateTime.Now);
        }

        _terminalEchoBuffer.Clear();
        TerminalEchoText = string.Empty;
    }

    /// <summary>终端模式：退格。</summary>
    public async Task TerminalBackspaceAsync()
    {
        if (!TerminalMode)
        {
            return;
        }

        await WriteTerminalBytesAsync(TerminalKeyEncoder.EncodeBackspace(TerminalBackspaceSendsDel)).ConfigureAwait(true);

        if (_terminalEchoBuffer.Length > 0)
        {
            _terminalEchoBuffer.Length--;
            TerminalEchoText = _terminalEchoBuffer.ToString();
        }
    }

    /// <summary>终端模式：Ctrl + 字母（如 Ctrl+C → 0x03）。</summary>
    public async Task TerminalControlAsync(char letter)
    {
        if (!TerminalMode)
        {
            return;
        }

        await WriteTerminalBytesAsync(TerminalKeyEncoder.EncodeControl(letter)).ConfigureAwait(true);
    }

    /// <summary>终端模式：粘贴多行内容，逐行发送并补行尾。</summary>
    public async Task TerminalPasteAsync(string text)
    {
        if (!TerminalMode || string.IsNullOrEmpty(text))
        {
            return;
        }

        var ending = SelectedLineEnding?.Value ?? LineEnding.CrLf;
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

        foreach (var line in lines)
        {
            if (line.Length == 0)
            {
                continue;
            }

            var payload = TerminalKeyEncoder.EncodeText(line, SelectedEncodingName);
            await WriteTerminalBytesAsync(payload).ConfigureAwait(true);
            await WriteTerminalBytesAsync(TerminalKeyEncoder.EncodeEnter(ending)).ConfigureAwait(true);

            if (TerminalLocalEcho)
            {
                RecordTransmitted([.. payload, .. TerminalKeyEncoder.EncodeEnter(ending)], DateTime.Now);
            }
        }

        _terminalEchoBuffer.Clear();
        TerminalEchoText = string.Empty;
    }

    private async Task WriteTerminalBytesAsync(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return;
        }

        if (!IsOpen)
        {
            _notifier.ShowInfo("提示", "请先打开串口。");
            return;
        }

        try
        {
            await _transport.WriteAsync(bytes).ConfigureAwait(true);
            Interlocked.Add(ref _txBytes, bytes.Length);
        }
        catch (SerialLinkException ex)
        {
            _notifier.ShowError("发送失败", ex.Message);
        }
    }

    // ---------- 发送 ----------

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        if (!TryBuildSendPayload(out var payload, out var error))
        {
            _notifier.ShowError("发送内容不合法", error);
            return;
        }

        if (!IsOpen)
        {
            _notifier.ShowInfo("提示", "请先打开串口。");
            return;
        }

        try
        {
            var draft = CurrentSendDraft();
            await WriteAndRecordAsync(payload).ConfigureAwait(true);
            RememberSend(draft);
        }
        catch (Exception ex)
        {
            _notifier.ShowError("发送失败", ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(CanToggleTimedSend))]
    private void ToggleTimedSend()
    {
        if (!TimedSendEnabled)
        {
            if (!IsOpen)
            {
                _notifier.ShowInfo("提示", "请先打开串口。");
                return;
            }

            if (!TryBuildSendPayload(out _, out var contentError))
            {
                _notifier.ShowError("发送内容不合法", contentError);
                return;
            }

            if (!TryGetTimedSendInterval(out _, out var intervalError))
            {
                _notifier.ShowError("定时发送间隔不合法", intervalError);
                return;
            }
        }

        TimedSendEnabled = !TimedSendEnabled;
    }

    partial void OnTimedSendEnabledChanged(bool value)
    {
        _timedSendRevision++;
        NotifySendAvailability();
        if (value)
        {
            _timedSender.Interval = TimeSpan.FromSeconds(GetTimedSendSeconds());
            _timedSender.Start();
            AddSystemLine($"定时发送已开始：每 {_timedSender.Interval.TotalSeconds:0.##} 秒一次。");
            return;
        }

        _ = _timedSender.StopAsync();
        TimedSendStatusText = string.Empty;
        AddSystemLine("定时发送已停止。");
    }

    partial void OnTimedSendIntervalTextChanged(string value)
    {
        if (!TimedSendEnabled || !TryGetTimedSendInterval(out var seconds, out _))
        {
            return;
        }

        _ = RestartTimedSendAsync(seconds);
    }

    private async Task RestartTimedSendAsync(double seconds)
    {
        var revision = ++_timedSendRevision;
        await _timedSender.StopAsync().ConfigureAwait(true);
        if (_disposed || !TimedSendEnabled || !IsOpen || revision != _timedSendRevision) return;
        _timedSender.Interval = TimeSpan.FromSeconds(seconds);
        _timedSender.Start();
    }

    [RelayCommand(CanExecute = nameof(CanStartFileSend))]
    private async Task SendFileAsync()
    {
        if (IsSendingFile)
        {
            _sendFileCts?.Cancel();
            return;
        }

        if (!IsOpen)
        {
            _notifier.ShowInfo("提示", "请先打开串口。");
            return;
        }

        var path = await _fileDialogs.AskOpenFileAsync("所有文件 (*.*)|*.*", "选择要发送的文件");

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var fileName = Path.GetFileName(path);
        _sendFileCts = new CancellationTokenSource();
        IsSendingFile = true;
        SendFileProgress = 0;
        SendFileStatusText = $"正在发送 {fileName}…";

        try
        {
            await using var stream = File.OpenRead(path);

            var progress = new Progress<double>(ratio =>
            {
                if (!IsSendingFile) return;
                SendFileProgress = ratio * 100;
                SendFileStatusText = $"正在发送 {fileName}… {ratio * 100:0}%";
            });

            var sent = await StreamSendJob.SendAsync(
                stream,
                WriteFileChunkAsync,
                StreamSendJob.DefaultChunkSize,
                TimeSpan.Zero,
                progress,
                _sendFileCts.Token).ConfigureAwait(true);

            AddSystemLine($"文件发送完成：{fileName}（{sent} 字节）");
            SendFileStatusText = $"已发送 {sent} 字节";
        }
        catch (OperationCanceledException)
        {
            AddSystemLine($"文件发送已取消：{fileName}");
            SendFileStatusText = "已取消";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "发送文件失败");
            _notifier.ShowError("发送文件失败", ex.Message);
            SendFileStatusText = "发送失败";
        }
        finally
        {
            IsSendingFile = false;
            _sendFileCts?.Dispose();
            _sendFileCts = null;
        }
    }

    /// <summary>定时发送的发送动作（在后台线程执行，写日志时会自动切回界面线程）。</summary>
    private async ValueTask SendCurrentPayloadAsync(CancellationToken cancellationToken)
    {
        // Take a consistent snapshot on the UI thread: mode, content and encoding
        // may all be edited while the timer is running on a worker thread.
        var payload = await _dispatcher.EnqueueAsync(() =>
        {
            if (!TryBuildSendPayload(out var bytes, out var error)) throw new InvalidOperationException(error);
            return bytes;
        });

        await WriteAndRecordAsync(payload, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask WriteAndRecordAsync(byte[] payload, CancellationToken cancellationToken = default)
    {
        if (!IsOpen)
        {
            throw new InvalidOperationException("串口尚未打开。");
        }

        // 先取时间：回环时数据可能在本机写完成之前就回来了，
        // 用发送前的时刻记 Tx 行，日志顺序才符合直觉（Tx 在回显的 Rx 之前）
        var sentAt = DateTime.Now;

        await _transport.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        Interlocked.Add(ref _txBytes, payload.Length);
        RecordTransmitted(payload, sentAt);
    }

    /// <summary>发送文件时的分块写出。逐块写日志会瞬间刷屏，因此只在开始/结束时留系统提示。</summary>
    private async ValueTask WriteFileChunkAsync(byte[] chunk, CancellationToken cancellationToken)
    {
        await _transport.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
        Interlocked.Add(ref _txBytes, chunk.Length);
    }

    private bool TryBuildSendPayload(out byte[] payload, out string error)
        => SendPayloadBuilder.TryBuild(
            SendText,
            SendHex,
            SelectedLineEnding?.Value ?? LineEnding.CrLf,
            SelectedEncodingName,
            out payload,
            out error);

    private bool TryGetTimedSendInterval(out double seconds, out string error)
    {
        error = string.Empty;

        if (!SendInterval.TryParse(TimedSendIntervalText?.Trim(), out seconds))
        {
            seconds = 0;
            error = "间隔须为 0.05～86400 秒的有限数字，使用小数点。";
            return false;
        }

        return true;
    }

    private double GetTimedSendSeconds()
        => TryGetTimedSendInterval(out var seconds, out _) ? seconds : 1.0;

    private void OnTimedSendFailed(object? sender, Exception exception)
    {
        var revision = _timedSendRevision;
        _dispatcher.TryEnqueue(() =>
        {
            if (_disposed || revision != _timedSendRevision) return;
            if (TimedSendEnabled)
            {
                TimedSendEnabled = false;
            }

            var message = exception is SerialLinkException serial ? serial.Message : exception.Message;
            StatusDetail = "定时发送已停止。";
            AddSystemLine($"定时发送失败已停止：{message}");
            _notifier.ShowError("定时发送失败", message);
        });
    }

    // ---------- 接收设置联动 ----------

    partial void OnHexDisplayChanged(bool value) => ApplyReceiveOptions();

    partial void OnSelectedFramingChanged(Choice<FramingMode>? value) => ApplyReceiveOptions();

    partial void OnAutoFrameGapTextChanged(string value) => ScheduleReceiveOptionsApply();

    partial void OnDelimiterTextChanged(string value) => ScheduleReceiveOptionsApply();

    partial void OnSelectedEncodingNameChanged(string value)
    {
        ApplyReceiveOptions();
        UpdateSendPreview();
    }

    private void ScheduleReceiveOptionsApply()
    {
        _receiveOptionsDebounce.Stop();
        _receiveOptionsDebounce.Start();
    }

    private ReceiveOptions BuildReceiveOptions() => new()
    {
        Framing = SelectedFraming?.Value ?? FramingMode.Gap,
        AutoFrameGapMilliseconds = int.TryParse(AutoFrameGapText?.Trim(), out var gap) ? gap : 20,
        DelimiterText = DelimiterText,
        HexDisplay = HexDisplay,
        EncodingName = SelectedEncodingName,
        ShowTimestamp = ShowTimestamp,
        StripAnsi = TerminalMode,
    };

    private void ApplyReceiveOptions()
    {
        var options = BuildReceiveOptions();
        ReceiveValidationText = string.Empty;
        if (options.Framing == FramingMode.Gap && (!int.TryParse(AutoFrameGapText, out var gap) || gap < 1 || gap > 2000))
        {
            ReceiveValidationText = "间隔须为 1～2000 ms 的整数，当前继续使用上次有效设置。";
            return;
        }

        if (options.Framing == FramingMode.Delimiter
            && !BytePatternParser.TryParse(options.DelimiterText, out _, out var delimiterError))
        {
            ReceiveValidationText = $"{delimiterError} 当前继续使用上次有效设置。";
            return;
        }

        List<DisplayLine>? flushed = null;

        lock (_pipelineLock)
        {
            _scratch.Clear();
            _processor.ApplyOptions(options, DateTime.Now, _scratch);

            if (_scratch.Count > 0)
            {
                flushed = [.. _scratch];
                RecordLines(flushed);
            }
        }

        if (flushed is not null)
            PresentLines(flushed);

        // 只有显示方式变化才需要重刷历史行；断帧参数变化不影响已有内容
        var reformatNeeded = options.HexDisplay != _appliedOptions.HexDisplay
            || !string.Equals(options.EncodingName, _appliedOptions.EncodingName, StringComparison.OrdinalIgnoreCase);

        _appliedOptions = options;

        if (reformatNeeded)
        {
            _pausedReformatCount = _pausedBuffer.Count;
            Log.Reformat(_processor.Reformat);
        }
    }

    // ---------- 配置 ----------

    public bool TryBuildSettings(out SerialSettings settings, out string error)
    {
        settings = new SerialSettings();
        error = string.Empty;

        if (SelectedPort is null)
        {
            error = "请先选择串口。";
            return false;
        }

        if (!int.TryParse(BaudRateText?.Trim(), out var baudRate) || baudRate <= 0)
        {
            error = "波特率必须是大于 0 的整数。";
            return false;
        }

        settings = new SerialSettings
        {
            PortName = SelectedPort.PortName,
            BaudRate = baudRate,
            DataBits = DataBits,
            Parity = SelectedParity?.Value ?? Parity.None,
            StopBits = SelectedStopBits?.Value ?? StopBits.One,
            Handshake = SelectedHandshake?.Value ?? Handshake.None,
            DtrEnable = DtrEnable,
            RtsEnable = RtsEnable,
        };

        try
        {
            settings.Validate();
            return true;
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public void PersistSettings()
    {
        _settings.Theme = _themeService.Current;
        _settings.AutoScroll = AutoScroll;
        _settings.HexDisplay = HexDisplay;
        _settings.EncodingName = SelectedEncodingName;
        _settings.Framing = SelectedFraming?.Value ?? FramingMode.Gap;
        _settings.AutoFrameGapMilliseconds = int.TryParse(AutoFrameGapText?.Trim(), out var gap) ? gap : 20;
        _settings.DelimiterText = DelimiterText;
        _settings.SendHex = SendHex;
        _settings.SendDraft = SendText;
        _settings.SendHistory = [.. SendHistory];
        _settings.SendLineEnding = SelectedLineEnding?.Value ?? LineEnding.CrLf;
        _settings.TimedSendIntervalSeconds = GetTimedSendSeconds();
        _settings.ShowTimestamp = ShowTimestamp;
        _settings.LineWrap = LineWrap;
        _settings.LogFontSize = LogFontSize;
        _settings.LogFontFamily = LogFontFamily;
        _settings.LogBufferMiB = LogBufferMiB;
        _settings.ShowLogLineNumbers = ShowLogLineNumbers;
        _settings.KeepDisplayAwake = KeepDisplayAwake;

        _settings.AutoReconnect = AutoReconnect;
        _settings.AutoOpenOnStartup = AutoOpenOnStartup;
        _settings.McpEnabled = McpEnabled;
        _settings.McpPermission = Permission;
        _settings.BackgroundMode = BackgroundMode;
        _settings.GlassTransparency = GlassTransparency;
        _settings.GlassBlurLevel = GlassBlurLevel;
        _settings.BackgroundImagePath = BackgroundImagePath;
        _settings.BackgroundImageOpacity = BackgroundImageOpacity;
        _settings.BlurBackground = BackgroundMode == BackdropMode.Desktop;
        _settings.TerminalLocalEcho = TerminalLocalEcho;
        _settings.TerminalBackspaceSendsDel = TerminalBackspaceSendsDel;
        _settings.SaveLogToFile = SaveLogToFile;
        _settings.SaveRawLog = SaveRawLog;
        _settings.LogDirectory = LogDirectory;
        _settings.Presets = [.. Presets];
        _settings.SearchFavorites = [.. SearchFavorites];

        if (TryBuildSettings(out var serial, out _))
        {
            _settings.LastSerial = serial;
        }

        _settingsStore.Save(_settings);
    }

    private void ApplySettingsToUi(AppSettings settings)
    {
        var serial = settings.LastSerial;

        BaudRateText = serial.BaudRate.ToString();
        DataBits = DataBitOptions.Contains(serial.DataBits) ? serial.DataBits : 8;
        SelectedParity = ParityOptions.FirstOrDefault(o => o.Value == serial.Parity) ?? ParityOptions[0];
        SelectedStopBits = StopBitsOptions.FirstOrDefault(o => o.Value == serial.StopBits) ?? StopBitsOptions[0];
        SelectedHandshake = HandshakeOptions.FirstOrDefault(o => o.Value == serial.Handshake) ?? HandshakeOptions[0];
        DtrEnable = serial.DtrEnable;
        RtsEnable = serial.RtsEnable;

        HexDisplay = settings.HexDisplay;
        SelectedFraming = FramingOptions.FirstOrDefault(o => o.Value == settings.Framing) ?? FramingOptions[0];
        AutoFrameGapText = settings.AutoFrameGapMilliseconds.ToString();
        DelimiterText = settings.DelimiterText;
        SelectedEncodingName = EncodingOptions.Contains(settings.EncodingName) ? settings.EncodingName : "UTF-8";
        ShowTimestamp = settings.ShowTimestamp;
        AutoScroll = settings.AutoScroll;
        LineWrap = settings.LineWrap;
        LogFontSize = FontSizeOptions.Contains(settings.LogFontSize)
            ? settings.LogFontSize
            : FontSizeOptions.MinBy(size => Math.Abs(size - settings.LogFontSize));
        LogFontFamily = LogFontOptions.Any(option => option.Value == settings.LogFontFamily)
            ? settings.LogFontFamily : LogFontOptions[0].Value;
        LogBufferMiB = LogBufferOptions.Any(option => option.Value == settings.LogBufferMiB)
            ? settings.LogBufferMiB : 64;
        ShowLogLineNumbers = settings.ShowLogLineNumbers;
        KeepDisplayAwake = settings.KeepDisplayAwake;

        SendHex = settings.SendHex;
        SendText = settings.SendDraft;
        foreach (var item in settings.SendHistory) SendHistory.Add(item);
        SelectedLineEnding = LineEndingOptions.FirstOrDefault(o => o.Value == settings.SendLineEnding) ?? LineEndingOptions[0];
        TimedSendIntervalText = settings.TimedSendIntervalSeconds.ToString("0.##", CultureInfo.InvariantCulture);

        LogDirectory = string.IsNullOrWhiteSpace(settings.LogDirectory)
            ? LogSessionOptions.DefaultDirectory
            : settings.LogDirectory;
        SaveRawLog = settings.SaveRawLog;
        SaveLogToFile = settings.SaveLogToFile;

        AutoReconnect = settings.AutoReconnect;
        AutoOpenOnStartup = settings.AutoOpenOnStartup;

        // AI 接入：权限档位要在监听开始之前就位，否则刚启动那几秒的权限是错的
        McpFullPermission = settings.McpPermission == McpPermission.Full;
        McpEnabled = settings.McpEnabled;
        SelectedTheme = settings.Theme;
        BackgroundImagePath = settings.BackgroundImagePath;
        BackgroundImageOpacity = settings.BackgroundImageOpacity;
        GlassTransparency = settings.GlassTransparency;
        GlassBlurLevel = settings.GlassBlurLevel;
        BackgroundMode = settings.BackgroundMode ?? (settings.BlurBackground ? BackdropMode.Desktop : BackdropMode.Solid);
        TerminalLocalEcho = settings.TerminalLocalEcho;
        TerminalBackspaceSendsDel = settings.TerminalBackspaceSendsDel;

        // 预设只加载不套用：启动时的连接参数来自 LastSerial
        Presets.Clear();
        foreach (var preset in settings.Presets)
        {
            Presets.Add(preset);
        }

        // 收藏顺手清一遍脏数据（手改过配置文件时可能有空白项或重复项）
        SyncSearchFavorites(SearchFavoriteList.Sanitize(settings.SearchFavorites));
        _settings.SearchFavorites = [.. SearchFavorites];
        NotifyFavoritesChanged();
    }

    // ---------- 传输层事件 ----------

    private void OnBytesReceived(object? sender, BytesReceivedEventArgs e)
    {
        // 这里在串口读取线程上：只做计数与入管线，绝不碰 UI
        Interlocked.Add(ref _rxBytes, e.Length);

        bool queueFlush;
        lock (_pipelineLock)
        {
            _scratch.Clear();
            _processor.ProcessReceived(e.Data, e.Timestamp, DateTime.Now, _scratch);
            QueueReceivedLines(_scratch);

            queueFlush = !_disposed && !_flushQueued && _pendingLines.Count > 0
                && Stopwatch.GetElapsedTime(_lastLineFlushTimestamp) >= MinimumLogRefreshInterval;
            if (queueFlush)
                _flushQueued = true;
        }

        if (queueFlush)
            _dispatcher.TryEnqueue(DispatcherQueuePriority.Low, FlushReceivedLines);
    }

    private void OnTransportStateChanged(object? sender, TransportStateChangedEventArgs e)
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (_disposed) return;
            State = e.NewState;
            StatusText = e.NewState.ToDisplayText();
            if (e.NewState != TransportState.Open)
            {
                if (TimedSendEnabled) TimedSendEnabled = false;
                _sendFileCts?.Cancel();
            }
            if (e.NewState is TransportState.Closed or TransportState.Faulted)
            {
                lock (_pipelineLock)
                {
                    _scratch.Clear();
                    _processor.FlushAll(DateTime.Now, _scratch);
                    QueueReceivedLines(_scratch);
                    _processor.Reset();
                }
                FlushPendingLines();
            }

            if (!string.IsNullOrWhiteSpace(e.Message))
            {
                StatusDetail = e.Message.Split('\n')[0];
            }

            switch (e.NewState)
            {
                case TransportState.Faulted when !string.IsNullOrWhiteSpace(e.Message):
                    AddSystemLine($"链路中断：{StatusDetail}");

                    // 记下来给 AI 解释用：它读不到"界面上那行红字"，但可以读状态
                    Volatile.Write(ref _lastLinkError, new McpLinkError(e.Message, DateTime.Now));

                    // 自动重连会接管：只做非阻塞提示。
                    // 这里绝不能弹模态框——它挡住界面、也让用户以为程序卡死了，而他其实什么都不用做。
                    if (AutoReconnect)
                    {
                        AddSystemLine("已开启自动重连：设备插回后会自动重新打开串口。");
                    }
                    else
                    {
                        _notifier.ShowError("串口连接中断", e.Message);
                    }

                    break;

                case TransportState.Open:
                    // 重连成功也要把上一次的故障说明换掉，否则状态栏会停在"链路故障"的旧文案上
                    StatusDetail = _transport.CurrentSettings?.ToShortDescription() ?? StatusDetail;
                    Volatile.Write(ref _lastLinkError, null);
                    break;

                case TransportState.Closed when e.OldState != TransportState.Closed:
                    AddSystemLine("串口已关闭。");
                    break;
            }
        });
    }

    // ---------- 界面刷新 ----------

    // Caller holds _pipelineLock. Persist and publish before applying the UI-only backlog limit.
    private void QueueReceivedLines(List<DisplayLine> lines)
    {
        RecordLines(lines);
        foreach (var line in lines)
        {
            _pendingLines.Enqueue(line);
            _pendingMemoryBytes += PendingLineSize(line);
            while (_pendingLines.Count > MaxPendingLines || _pendingMemoryBytes > MaxPendingMemoryBytes)
            {
                _pendingMemoryBytes -= PendingLineSize(_pendingLines.Dequeue());
                _pendingDroppedLines++;
            }
        }
    }

    private static long PendingLineSize(DisplayLine line) => line.ByteLength + (long)line.Text.Length * sizeof(char) + 128;

    private void FlushReceivedLines()
    {
        try
        {
            FlushPendingLines();
        }
        finally
        {
            lock (_pipelineLock)
                _flushQueued = false;
        }
    }

    /// <summary>在界面线程按批处理新日志或补显示暂停期间的日志。</summary>
    private void FlushPendingLines()
    {
        if (_disposed) return;
        var replaying = !IsPaused && _pausedBuffer.Count > 0;
        List<DisplayLine> batch;
        long dropped;

        lock (_pipelineLock)
        {
            var now = Stopwatch.GetTimestamp();
            if (Stopwatch.GetElapsedTime(_lastLineFlushTimestamp, now) < MinimumLogRefreshInterval)
                return;

            if (_processor.Options.Framing == FramingMode.Gap && _processor.PendingByteCount > 0)
            {
                _scratch.Clear();
                _processor.FlushIdle(now, DateTime.Now, _scratch);
                QueueReceivedLines(_scratch);
            }

            var source = replaying ? _pausedBuffer : _pendingLines;
            if (source.Count == 0) return;

            batch = TakeLogBatch(source, HexDisplay && !LineWrap
                ? MaxUnwrappedHexCharactersPerFlush : MaxCharactersPerFlush);
            if (!replaying)
                foreach (var line in batch) _pendingMemoryBytes -= PendingLineSize(line);
            dropped = _pendingDroppedLines;
            _pendingDroppedLines = 0;
            _lastLineFlushTimestamp = now;
        }

        if (dropped > 0)
            AddSystemLine($"接收速度超过界面显示能力，显示队列淘汰 {dropped:N0} 行；原始日志以实际记录状态为准。");

        if (replaying)
        {
            foreach (var line in batch)
                _pausedBytes -= line.ByteLength;

            var reformatCount = Math.Min(_pausedReformatCount, batch.Count);
            for (var i = 0; i < reformatCount; i++)
                batch[i].Text = _processor.Reformat(batch[i]);
            _pausedReformatCount -= reformatCount;
            AppendToLog(batch);
        }
        else
        {
            PresentLines(batch);
        }
    }

    private static List<DisplayLine> TakeLogBatch(Queue<DisplayLine> source, int characterBudget)
    {
        var batch = new List<DisplayLine>(Math.Min(source.Count, MaxLinesPerFlush));
        var characters = 0;
        while (batch.Count < MaxLinesPerFlush && source.TryPeek(out var line))
        {
            // 包含时间戳与换行，过长的单行也要能单独取出。
            var length = line.Text.Length + 20;
            if (batch.Count > 0 && length > characterBudget - characters) break;
            characters += length;
            batch.Add(source.Dequeue());
        }
        return batch;
    }

    private void OnUiRefresh()
    {
        FlushPendingLines();
        UpdateTrafficRates();

        RxText = ByteSize.Format(Interlocked.Read(ref _rxBytes));
        TxText = ByteSize.Format(Interlocked.Read(ref _txBytes));

        if (TimedSendEnabled)
        {
            TimedSendStatusText = $"定时发送中：已发送 {_timedSender.SentCount} 次";
        }

        var logger = _sessionLogger;

        if (logger is not null)
        {
            var path = logger.TextFilePath ?? logger.RawFilePath;
            var name = path is null ? logger.Directory : Path.GetFileName(path);

            LogStatusText = logger.DroppedRecords > 0
                ? $"日志 {name}：已写入 {ByteSize.Format(logger.WrittenBytes)}，丢弃 {logger.DroppedRecords} 条（磁盘跟不上）"
                : $"日志 {name}：已写入 {ByteSize.Format(logger.WrittenBytes)}";
        }
    }

    private void AppendToLog(List<DisplayLine> lines)
    {
        Log.Append(lines);

        if (!AutoScroll)
        {
            PendingNewLines += lines.Count;
        }
    }

    private void PresentLines(List<DisplayLine> lines)
    {
        if (lines.Count == 0) return;

        if (!IsPaused && _pausedBuffer.Count == 0)
        {
            AppendToLog(lines);
            return;
        }

        foreach (var line in lines)
        {
            _pausedBuffer.Enqueue(line);
            _pausedBytes += line.ByteLength;
        }

        if (!IsPaused) return;

        while (_pausedBuffer.Count > MaxPausedBufferLines || _pausedBytes > 16L * 1024 * 1024)
        {
            _pausedBytes -= _pausedBuffer.Dequeue().ByteLength;
            if (_pausedReformatCount > 0) _pausedReformatCount--;
            _pausedDroppedLines++;
        }

        PausedHintText = $"已暂停显示 · {_pausedBuffer.Count:N0} 行待显示"
            + (_pausedDroppedLines > 0 ? $" · 显示缓冲已淘汰 {_pausedDroppedLines:N0} 行" : string.Empty);
    }

    private void RecordLines(List<DisplayLine> lines)
    {
        // The processor, journal order and logger's decoder share this lock across producer and UI.
        lock (_pipelineLock)
        {
            PublishToJournal(lines);
            foreach (var line in lines) _sessionLogger?.Log(line);
        }
    }

    private void RecordTransmitted(byte[] payload, DateTime sentAt)
    {
        // 定时发送在后台线程触发，而写日志要碰绑定到界面的集合，必须切回界面线程
        if (!_dispatcher.HasThreadAccess)
        {
            _dispatcher.TryEnqueue(() => RecordTransmitted(payload, sentAt));
            return;
        }

        List<DisplayLine> lines = [];

        lock (_pipelineLock)
        {
            _processor.ProcessTransmitted(payload, sentAt, lines);
            RecordLines(lines);
        }

        PresentLines(lines);
    }

    private void AddSystemLine(string message)
    {
        if (!_dispatcher.HasThreadAccess)
        {
            _dispatcher.TryEnqueue(() => AddSystemLine(message));
            return;
        }

        List<DisplayLine> lines = [];

        lock (_pipelineLock)
        {
            _processor.ProcessSystem(message, DateTime.Now, lines);
            RecordLines(lines);
        }

        PresentLines(lines);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _portRefreshTimer.Stop();
        _uiTimer.Stop();
        _receiveOptionsDebounce.Stop();
        _baudRateDebounce.Stop();
        _savedLogCopyTimer.Stop();
        _sendFileCts?.Cancel();

        // 先关控制面：退出过程中不该还有新的 AI 请求进来碰已经释放的传输层
        await ShutdownMcpAsync().ConfigureAwait(true);

        _timedSender.SendFailed -= OnTimedSendFailed;
        await _timedSender.DisposeAsync().ConfigureAwait(true);
        if (SendFileCommand.ExecutionTask is { IsCompleted: false } sendingFile)
            await sendingFile.ConfigureAwait(true);
        if (SendCommand.ExecutionTask is { IsCompleted: false } sending)
            await sending.ConfigureAwait(true);
        if (SaveLogCommand.ExecutionTask is { IsCompleted: false } saving)
            await saving.ConfigureAwait(true);

        _reconnect.StatusChanged -= OnReconnectStatusChanged;
        await _reconnect.DisposeAsync().ConfigureAwait(true);

        _transport.StateChanged -= OnTransportStateChanged;
        await _transport.CloseAsync().ConfigureAwait(true);
        _transport.BytesReceived -= OnBytesReceived;
        lock (_pipelineLock)
        {
            _scratch.Clear();
            _processor.FlushAll(DateTime.Now, _scratch);
            RecordLines(_scratch);
            _pendingLines.Clear();
            _pendingMemoryBytes = 0;
        }

        var logger = _sessionLogger;
        _sessionLogger = null;

        if (logger is not null)
        {
            await logger.DisposeAsync().ConfigureAwait(false);
        }
        await Task.WhenAll(_closingLoggers).ConfigureAwait(false);

        await _transport.DisposeAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}
