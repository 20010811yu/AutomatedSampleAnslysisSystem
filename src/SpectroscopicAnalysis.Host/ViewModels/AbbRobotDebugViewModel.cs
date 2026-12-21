using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.DeviceInterface.Abb;
using SpectroscopicAnalysis.Host.DeviceInterface.Settings;
using SpectroscopicAnalysis.Host.Ui;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>
/// 调试页·机器人调试面板（ABB 机器人直连 TCP 服务端联调入口）。
/// 职责：连接配置（测试连接=配置校验/保存热更新/已接入时原文下发测试内容 + 接收数据显示）
/// + 收发报文监控。设备交互经 IAbbRobotServer/IDeviceSettingsService 接口，
/// VM 不持有 WPF 类型（开发规范 3.3），异常统一写 LastError 展示不吞异常。
/// </summary>
public sealed partial class AbbRobotDebugViewModel : ObservableObject
{
    private readonly IAbbRobotServer _abbServer;
    private readonly IDeviceSettingsService _settingsService;
    private readonly IUiDispatcher _ui;

    public AbbRobotDebugViewModel(IAbbRobotServer abbServer, IDeviceSettingsService settingsService,
        AbbConnectionOptions abbOptions, IUiDispatcher ui)
    {
        _abbServer = abbServer;
        _settingsService = settingsService;
        _ui = ui;

        // 服务端事件可在任意线程触发（机器人接入/断开、原文行上报），统一经 IUiDispatcher 切回
        _abbServer.ConnectionChanged += (_, e) => _ui.Invoke(() => IsRobotConnected = e.Connected);
        _abbServer.RawLineReceived += (_, e) => _ui.Invoke(() =>
        {
            ReceivedText += $"[{DateTime.Now:HH:mm:ss}] 收：{e.Line}\r\n";
            LastReceivedJson = e.Line;
            LastMessageTime = DateTime.Now.ToString("HH:mm:ss");
            AppendToPointRow(e.Line);
        });

        ReloadFromOptions();
    }

    // ===== 连接状态（服务端监听 + 机器人接入） =====

    /// <summary>机器人是否已接入（TCP 连接活跃；初始取当前值，随 ConnectionChanged 事件刷新）。</summary>
    [ObservableProperty]
    private bool _isRobotConnected;

    /// <summary>接入状态中文文本。</summary>
    public string ConnectionText => IsRobotConnected ? "已接入" : "未接入";

    /// <summary>监听地址文本（来自配置快照，只读展示）。</summary>
    public string ListenAddressText => $"{AbbHost}:{AbbPort}";

    /// <summary>最近一次收到机器人报文的时间（HH:mm:ss；null=尚未收到）。</summary>
    [ObservableProperty]
    private string? _lastMessageTime;

    partial void OnIsRobotConnectedChanged(bool value) => OnPropertyChanged(nameof(ConnectionText));

    // ===== 连接配置（appsettings.json "Abb" 节字段，保存热更新） =====

    /// <summary>TCP 服务端监听地址（0.0.0.0=监听所有网卡）。</summary>
    [ObservableProperty]
    private string _abbHost = string.Empty;

    /// <summary>TCP 服务端监听端口。</summary>
    [ObservableProperty]
    private int _abbPort;

    /// <summary>建立 TCP 连接超时（毫秒；服务端模式当前未使用，保留设置页完整性）。</summary>
    [ObservableProperty]
    private int _abbConnectTimeoutMs;

    /// <summary>单次收发超时（毫秒）。</summary>
    [ObservableProperty]
    private int _abbReadWriteTimeoutMs;

    /// <summary>通信失败重试上限。</summary>
    [ObservableProperty]
    private int _abbRetryCount;

    /// <summary>连接中断后重新监听间隔（毫秒）。</summary>
    [ObservableProperty]
    private int _abbReconnectIntervalMs;

    /// <summary>状态轮询周期（毫秒；机器人状态经上报推送，本值保留后续轮询场景）。</summary>
    [ObservableProperty]
    private int _abbPollIntervalMs;

    /// <summary>测试连接结果文本（null 隐藏）。</summary>
    [ObservableProperty]
    private string? _abbTestStatus;

    /// <summary>保存结果文本（成功时显示，null 隐藏）。</summary>
    [ObservableProperty]
    private string? _abbSaveStatus;

    /// <summary>保存/命令失败红字提示（null 隐藏）。</summary>
    [ObservableProperty]
    private string? _lastError;

    /// <summary>测试连接时向客户端（机器人）原文下发的内容。</summary>
    [ObservableProperty]
    private string _testSendText = string.Empty;

    /// <summary>接收客户端（机器人）数据显示区（原文行 + 时间戳，持续追加）。</summary>
    [ObservableProperty]
    private string _receivedText = string.Empty;

    /// <summary>任一操作执行中标志（按钮统一禁用，防重入）。</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>IsBusy 反向绑定（按钮 IsEnabled 用）。</summary>
    public bool IsNotBusy => !IsBusy;

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(IsNotBusy));

    partial void OnAbbHostChanged(string value) => OnPropertyChanged(nameof(ListenAddressText));

    partial void OnAbbPortChanged(int value) => OnPropertyChanged(nameof(ListenAddressText));

    /// <summary>从 Options 单例快照填充配置表单（构造与保存成功后调用）。</summary>
    private void ReloadFromOptions()
    {
        var abb = _settingsService.GetAbbOptions();
        AbbHost = abb.Host;
        AbbPort = abb.Port;
        AbbConnectTimeoutMs = abb.ConnectTimeoutMs;
        AbbReadWriteTimeoutMs = abb.ReadWriteTimeoutMs;
        AbbRetryCount = abb.RetryCount;
        AbbReconnectIntervalMs = abb.ReconnectIntervalMs;
        AbbPollIntervalMs = abb.PollIntervalMs;
        IsRobotConnected = _abbServer.IsRobotConnected;
    }

    /// <summary>收集配置表单为 Options 对象（交由设置服务校验与写回）。</summary>
    private AbbConnectionOptions CollectAbb() => new()
    {
        Host = AbbHost,
        Port = AbbPort,
        ConnectTimeoutMs = AbbConnectTimeoutMs,
        ReadWriteTimeoutMs = AbbReadWriteTimeoutMs,
        RetryCount = AbbRetryCount,
        ReconnectIntervalMs = AbbReconnectIntervalMs,
        PollIntervalMs = AbbPollIntervalMs,
    };

    /// <summary>
    /// 测试连接：配置校验快速失败（4015）+ 当前接入状态展示；机器人已接入时将测试发送内容原文下发。
    /// 服务端模式<b>不做真实 TCP 拨号</b>——测试客户端会被 AbbRobotServer 当作机器人接入，污染单连接状态。
    /// </summary>
    [RelayCommand]
    private async Task TestAbbConnectionAsync(CancellationToken ct)
    {
        AbbTestStatus = null;
        LastError = null;
        try
        {
            CollectAbb().Validate();
            var baseStatus = $"配置校验通过；服务端监听 {ListenAddressText}，机器人{ConnectionText}";
            if (!IsRobotConnected)
            {
                AbbTestStatus = baseStatus;
                return;
            }

            var line = TestSendText.ReplaceLineEndings("").Trim();
            if (line.Length == 0)
            {
                AbbTestStatus = baseStatus + "；未接入发送内容，跳过下发";
                return;
            }

            await _abbServer.SendRawAsync(line, ct);
            LastSentJson = line;
            LastMessageTime = DateTime.Now.ToString("HH:mm:ss");
            AbbTestStatus = baseStatus + $"；已原文下发：{line}";
        }
        catch (Exception ex)
        {
            LastError = $"测试连接失败：{ex.Message}";
        }
    }

    /// <summary>保存连接配置（PLC 节原样传回，接口双节写回；校验失败就地红字提示不落盘；成功热更新）。</summary>
    [RelayCommand]
    private async Task SaveAbbAsync(CancellationToken ct)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        AbbSaveStatus = null;
        LastError = null;
        try
        {
            await _settingsService.SaveAsync(_settingsService.GetPlcOptions(), CollectAbb(), ct);
            AbbSaveStatus = "已保存（监听地址/端口在下一次重新监听时生效）";
            ReloadFromOptions();
        }
        catch (Exception ex)
        {
            LastError = $"保存失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ===== 手动命令·点位调试（每点位一行：标签 + 输入框 + 发送，原文直发机器人） =====

    /// <summary>单个点位调试行（点位名 + 待发送内容；内容为空时发送按钮就地红字提示）。</summary>
    public sealed partial class AbbPointItem : ObservableObject
    {
        /// <summary>点位显示名（进料带A/视觉检测点/激发点位等）。</summary>
        [ObservableProperty]
        private string _name = string.Empty;

        /// <summary>该点位待发送的内容（原文直发，不经 JSON 信封）。</summary>
        [ObservableProperty]
        private string _sendText = string.Empty;

        /// <summary>该点位最近一次发送后收到的机器人原文行（时间戳 + 内容，持续追加）；下次发送时清空。</summary>
        [ObservableProperty]
        private string _receivedText = string.Empty;

        public AbbPointItem(string name) => _name = name;
    }

    /// <summary>最近一次发送成功的点位行：其后收到的机器人原文行（心跳 100 除外）记到该行的接收框。</summary>
    private AbbPointItem? _activePoint;

    /// <summary>把收到的原文行记到当前点位行（见 <see cref="_activePoint"/>）；100 状态上报为周期心跳，不记入。</summary>
    private void AppendToPointRow(string line)
    {
        if (_activePoint is null || IsStatusReport(line))
        {
            return;
        }

        _activePoint.ReceivedText += $"[{DateTime.Now:HH:mm:ss}] 收：{line}\r\n";
    }

    /// <summary>该原文行是否为 100 机器人状态上报（心跳）：无法按 JSON 解析时视为非心跳。</summary>
    private static bool IsStatusReport(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("id_command", out var id)
                && id.ValueKind == JsonValueKind.Number
                && id.GetInt32() == AbbCommandIds.StatusReport;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>手动命令点位集合（进料带/视觉/测高/激发/铣床/打标/货架）。</summary>
    public ObservableCollection<AbbPointItem> DebugPoints { get; } =
    [
        new("进料带A"),
        new("进料带B"),
        new("视觉检测点"),
        new("测高点"),
        new("激发台清理点"),
        new("激发点位"),
        new("铣床"),
        new("激光打标点"),
        new("货架A"),
        new("货架B"),
    ];

    /// <summary>
    /// 点位发送：将该点位输入框内容经 SendRawAsync 原文直发机器人（未接入走 4016 错误链）。
    /// 发送成功后同步更新报文监控的"最近发送"与收发时间，并把该行设为当前点位：此后收到的原文行显示在该行右侧接收框。
    /// </summary>
    [RelayCommand]
    private async Task SendPointAsync(AbbPointItem? point, CancellationToken ct)
    {
        if (point is null)
        {
            return;
        }

        var line = point.SendText.ReplaceLineEndings("").Trim();
        if (line.Length == 0)
        {
            LastError = $"[{point.Name}] 发送内容为空，请先输入要下发的命令";
            return;
        }

        try
        {
            await _abbServer.SendRawAsync(line, ct);
            LastError = null;
            LastSentJson = $"[{point.Name}] {line}";
            LastMessageTime = DateTime.Now.ToString("HH:mm:ss");
            point.ReceivedText = string.Empty;
            _activePoint = point;
        }
        catch (Exception ex)
        {
            LastError = $"[{point.Name}] 发送失败：{ex.Message}";
        }
    }

    // ===== 报文监控 =====

    /// <summary>最近一次发送的报文 JSON 原文（含信封；与 logs/abb/ 通信日志一致）。</summary>
    [ObservableProperty]
    private string _lastSentJson = string.Empty;

    /// <summary>最近一次收到的机器人原文行（纯文本通信，经 RawLineReceived 事件刷新）。</summary>
    [ObservableProperty]
    private string _lastReceivedJson = string.Empty;
}
