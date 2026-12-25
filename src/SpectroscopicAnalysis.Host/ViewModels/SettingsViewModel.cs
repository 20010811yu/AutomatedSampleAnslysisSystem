using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using SpectroscopicAnalysis.Host.DeviceInterface;
using SpectroscopicAnalysis.Host.DeviceInterface.Abb;
using SpectroscopicAnalysis.Host.DeviceInterface.Plc;
using SpectroscopicAnalysis.Host.DeviceInterface.Settings;
using SpectroscopicAnalysis.Host.LoggingAlarm;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>
/// 设置页 ViewModel：PLC（Modbus TCP）与 ABB 机器人（TCP 直连）连接配置的查看/编辑/保存/测试。
/// 校验/持久化经 IDeviceSettingsService（MVVM 分层：VM 不做文件 I/O 与配置解析），
/// 连通性测试经 IConnectionTester；提示文本为 string（UI 规范：VM 禁止 Brush/Color）。
/// 另承载相机灯手动控制（MX200.6 写 1 亮 / 0 灭，经 IPlcCoilWriter 下发）。
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly IDeviceSettingsService _settingsService;
    private readonly IConnectionTester _connectionTester;
    private readonly IPlcMbInt16Access _mbInt16;
    private readonly IErrorCollector _errors;

    // ===== PLC 配置（Modbus TCP，appsettings.json "Plc" 节字段）=====
    [ObservableProperty]
    private string _plcHost = string.Empty;

    [ObservableProperty]
    private int _plcPort;

    [ObservableProperty]
    private int _plcConnectTimeoutMs;

    [ObservableProperty]
    private int _plcReadWriteTimeoutMs;

    [ObservableProperty]
    private int _plcRetryCount;

    [ObservableProperty]
    private int _plcReconnectIntervalMs;

    // ===== ABB 机器人配置（TCP 直连，appsettings.json "Abb" 节字段）=====
    [ObservableProperty]
    private string _abbHost = string.Empty;

    [ObservableProperty]
    private int _abbPort;

    [ObservableProperty]
    private int _abbConnectTimeoutMs;

    [ObservableProperty]
    private int _abbReadWriteTimeoutMs;

    [ObservableProperty]
    private int _abbRetryCount;

    [ObservableProperty]
    private int _abbReconnectIntervalMs;

    [ObservableProperty]
    private int _abbPollIntervalMs;

    // ===== 状态提示 =====
    /// <summary>保存结果提示（供页面状态文本展示）。</summary>
    [ObservableProperty]
    private string _saveStatus = string.Empty;

    /// <summary>PLC 测试连接结果提示。</summary>
    [ObservableProperty]
    private string _plcTestStatus = string.Empty;

    /// <summary>机器人测试连接结果提示。</summary>
    [ObservableProperty]
    private string _abbTestStatus = string.Empty;

    /// <summary>任一操作执行中标志（测试/保存按钮统一禁用，防重入）。</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>IsBusy 反向绑定（按钮 IsEnabled 用）。</summary>
    public bool IsNotBusy => !IsBusy;

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(IsNotBusy));

    public SettingsViewModel(IDeviceSettingsService settingsService, IConnectionTester connectionTester, IPlcMbInt16Access mbInt16, IErrorCollector errors, IPlcMxBoolAccess mxBool, TimeSpan? gripperFeedbackPollInterval = null, TimeSpan? mbMonitorPollInterval = null)
    {
        _settingsService = settingsService;
        _connectionTester = connectionTester;
        _mbInt16 = mbInt16;
        _errors = errors;
        _gripperPollInterval = gripperFeedbackPollInterval ?? GripperFeedbackPollInterval;
        var monitorPollInterval = mbMonitorPollInterval ?? MbMonitorPollInterval;
        MbMonitors = new ObservableCollection<PlcMonitorItem>(
            Enumerable.Range(0, MbMonitorRowCount).Select(_ => PlcMonitorItem.ForMb(mbInt16, monitorPollInterval))
                .Append(PlcMonitorItem.ForMx(mxBool, monitorPollInterval)));
        StartGripperLivePoll(); // 夹爪反馈框常驻实时刷新（设置页单例：随应用全程轮询）
        ReloadFromOptions();
    }

    /// <summary>从运行时 Options 单例回填表单（进入页面/保存后调用，保持表单与生效值一致）。</summary>
    private void ReloadFromOptions()
    {
        var plc = _settingsService.GetPlcOptions();
        PlcHost = plc.Host;
        PlcPort = plc.Port;
        PlcConnectTimeoutMs = plc.ConnectTimeoutMs;
        PlcReadWriteTimeoutMs = plc.ReadWriteTimeoutMs;
        PlcRetryCount = plc.RetryCount;
        PlcReconnectIntervalMs = plc.ReconnectIntervalMs;

        var abb = _settingsService.GetAbbOptions();
        AbbHost = abb.Host;
        AbbPort = abb.Port;
        AbbConnectTimeoutMs = abb.ConnectTimeoutMs;
        AbbReadWriteTimeoutMs = abb.ReadWriteTimeoutMs;
        AbbRetryCount = abb.RetryCount;
        AbbReconnectIntervalMs = abb.ReconnectIntervalMs;
        AbbPollIntervalMs = abb.PollIntervalMs;
    }

    private PlcConnectionOptions CollectPlc() => new()
    {
        Host = PlcHost,
        Port = PlcPort,
        ConnectTimeoutMs = PlcConnectTimeoutMs,
        ReadWriteTimeoutMs = PlcReadWriteTimeoutMs,
        RetryCount = PlcRetryCount,
        ReconnectIntervalMs = PlcReconnectIntervalMs,
    };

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

    /// <summary>保存 PLC + 机器人配置：校验 → 写回 appsettings.json → 热更新运行值；结果写 SaveStatus。</summary>
    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        SaveStatus = "正在保存…";
        try
        {
            await _settingsService.SaveAsync(CollectPlc(), CollectAbb(), CancellationToken.None);
            SaveStatus = "已保存并生效（IP/端口类修改对已建立连接需重启后生效）";
            ReloadFromOptions();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 校验失败（带错误码）/写盘失败：表单保留用户输入，就地提示
            SaveStatus = $"保存失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>测试 PLC 连通性（TCP 建连探测，超时取表单 ConnectTimeoutMs）。</summary>
    [RelayCommand]
    private async Task TestPlcAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        PlcTestStatus = "正在测试…";
        try
        {
            var result = await _connectionTester.TestTcpAsync(PlcHost, PlcPort, PlcConnectTimeoutMs, CancellationToken.None);
            PlcTestStatus = result.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>测试机器人监听（上位机为 TCP 服务端：验证 Abb 端口可绑定，机器人侧主动接入）。</summary>
    [RelayCommand]
    private async Task TestAbbAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        AbbTestStatus = "正在测试…";
        try
        {
            var result = await _connectionTester.TestTcpListenerAsync(AbbPort, CancellationToken.None);
            AbbTestStatus = result.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ===== 相机灯手动控制（地址与开/关写入值均取 PlcAddressTable（plc-addresses.json 可改）：INT16，经 IPlcMbInt16Access 下发）=====

    /// <summary>相机灯控制结果提示（写入成功含目标值与时间，失败含原因）。</summary>
    [ObservableProperty]
    private string _cameraLightStatus = string.Empty;

    /// <summary>相机灯地址说明（当前生效地址与开/关写入值，来自 plc-addresses.json；设置页只读展示，改文件后重启）。</summary>
    public string CameraLightAddressInfo => $"{PlcAddressTable.AddrCameraLight}（INT，{PlcAddressTable.CameraLightOnValue}=亮 / {PlcAddressTable.CameraLightOffValue}=灭）";

    /// <summary>相机灯开按钮文字（含当前生效写入值）。</summary>
    public string CameraLightOnCaption => $"相机灯开（={PlcAddressTable.CameraLightOnValue}）";

    /// <summary>相机灯关按钮文字（含当前生效写入值）。</summary>
    public string CameraLightOffCaption => $"相机灯关（={PlcAddressTable.CameraLightOffValue}）";

    /// <summary>相机灯开：向相机灯地址写 CameraLightOnValue（INT16，来自 plc-addresses.json）。</summary>
    [RelayCommand]
    private async Task CameraLightOnAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        CameraLightStatus = "正在发送开灯指令…";
        try
        {
            await _mbInt16.WriteInt16Async(PlcAddressTable.AddrCameraLight, PlcAddressTable.CameraLightOnValue);
            CameraLightStatus = $"相机灯已开（{PlcAddressTable.AddrCameraLight}={PlcAddressTable.CameraLightOnValue}，{DateTime.Now:HH:mm:ss}）";
        }
        catch (Exception ex)
        {
            CameraLightStatus = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>相机灯关：向相机灯地址写 CameraLightOffValue（INT16，来自 plc-addresses.json）。</summary>
    [RelayCommand]
    private async Task CameraLightOffAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        CameraLightStatus = "正在发送关灯指令…";
        try
        {
            await _mbInt16.WriteInt16Async(PlcAddressTable.AddrCameraLight, PlcAddressTable.CameraLightOffValue);
            CameraLightStatus = $"相机灯已关（{PlcAddressTable.AddrCameraLight}={PlcAddressTable.CameraLightOffValue}，{DateTime.Now:HH:mm:ss}）";
        }
        catch (Exception ex)
        {
            CameraLightStatus = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ===== PLC 地址实时监听：三行 MB 地址（INT）+ 一行 MX 地址（BOOL），每行地址输入框 + 数值显示框 + 监听按钮（只读轮询，逻辑在 PlcMonitorItem）=====

    /// <summary>地址监听行数（与界面行数一致）。</summary>
    private const int MbMonitorRowCount = 3;

    /// <summary>地址监听轮询间隔（与夹爪反馈监听同量级，避免占用 IO 串行化锁）。</summary>
    private static readonly TimeSpan MbMonitorPollInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>地址监听行集合：前 MbMonitorRowCount 行为 MB（INT），末行为 MX（BOOL）。</summary>
    public ObservableCollection<PlcMonitorItem> MbMonitors { get; }

    // ===== 机器人夹爪手动控制（MB 地址由用户填写，经 IPlcMbInt16Access 下发 INT16：开/闭写入值取 plc-addresses.json）=====
    // 反馈框常驻实时刷新：构造即启动后台轮询夹爪反馈地址 AddrGripperFeedback（INT16），持续更新反馈框（只读）。
    // 点开/闭后进入「等待反馈」：读到本动作对应的反馈值（开对应已打开，闭对应已夹紧）或故障值即提示并结束等待，
    // 故障值另上报报警面板；其余取值（包括另一稳定状态，例如点开后夹爪仍处于已夹紧）说明动作尚未完成，继续等待。轮询本身不停止。

    /// <summary>夹爪反馈轮询间隔（与 PLC 既有轮询节奏同量级，避免占用 IO 串行化锁）。</summary>
    private static readonly TimeSpan GripperFeedbackPollInterval = TimeSpan.FromMilliseconds(200);

    private readonly TimeSpan _gripperPollInterval;

    /// <summary>夹爪反馈常驻轮询取消源（设置页为单例，随应用全程轮询）。</summary>
    private readonly CancellationTokenSource _gripperLiveCts = new();

    /// <summary>等待中的动作反馈（null = 无待确认动作）；引用类型保证 UI 线程写入与轮询线程读取间的赋值原子。</summary>
    private sealed record GripperPendingFeedback(short ExpectedValue, string Text);

    private GripperPendingFeedback? _gripperPending;

    /// <summary>夹爪控制的 PLC 寄存器地址（MB 字节地址；开/闭写入值取 plc-addresses.json）。默认取 AddrGripperCommand，可在界面修改。</summary>
    [ObservableProperty]
    private string _gripperAddress = PlcAddressTable.AddrGripperCommand;

    /// <summary>夹爪地址输入框提示（含当前默认地址与开/闭写入值，来自 plc-addresses.json）。</summary>
    public string GripperAddressToolTip => $"PLC 寄存器 MB 字节地址，默认 {PlcAddressTable.AddrGripperCommand}（INT 类型：开写 {PlcAddressTable.GripperOpenValue} / 闭写 {PlcAddressTable.GripperCloseValue}）";

    /// <summary>夹爪反馈显示：夹爪反馈地址的实时 INT 值（常驻轮询刷新；读失败时为「读取失败」）。</summary>
    [ObservableProperty]
    private string _gripperFeedback = string.Empty;

    /// <summary>夹爪反馈地址说明（当前生效地址与各取值含义，来自 plc-addresses.json）。</summary>
    public string GripperFeedbackAddressInfo => $"{PlcAddressTable.AddrGripperFeedback}（INT）：{PlcAddressTable.GripperOpenedValue} 已打开，{PlcAddressTable.GripperClampedValue} 已夹紧，{PlcAddressTable.GripperFaultValue} 故障报警";

    /// <summary>夹爪反馈输入框提示（含当前生效反馈地址与各取值含义，来自 plc-addresses.json）。</summary>
    public string GripperFeedbackToolTip => $"从 {PlcAddressTable.AddrGripperFeedback} 读取的 INT 值；读到 {PlcAddressTable.GripperOpenedValue} 表示夹爪已打开，读到 {PlcAddressTable.GripperClampedValue} 表示夹爪已夹紧，读到 {PlcAddressTable.GripperFaultValue} 表示夹爪故障";

    /// <summary>夹爪控制结果提示（写入成功含地址、目标值与时间，失败含原因；监听结果亦在此展示）。</summary>
    [ObservableProperty]
    private string _gripperStatus = string.Empty;

    /// <summary>夹爪开按钮文字（含当前生效写入值）。</summary>
    public string GripperOpenCaption => $"夹爪开（={PlcAddressTable.GripperOpenValue}）";

    /// <summary>夹爪闭按钮文字（含当前生效写入值）。</summary>
    public string GripperCloseCaption => $"夹爪闭（={PlcAddressTable.GripperCloseValue}）";

    /// <summary>夹爪开：向 GripperAddress 写 GripperOpenValue（INT16，来自 plc-addresses.json），随后等待反馈读到「已打开」值。</summary>
    [RelayCommand]
    private Task GripperOpenAsync() => WriteGripperAsync(PlcAddressTable.GripperOpenValue, "开", PlcAddressTable.GripperOpenedValue, "已打开");

    /// <summary>夹爪闭：向 GripperAddress 写 GripperCloseValue（INT16，来自 plc-addresses.json），随后等待反馈读到「已夹紧」值。</summary>
    [RelayCommand]
    private Task GripperCloseAsync() => WriteGripperAsync(PlcAddressTable.GripperCloseValue, "闭", PlcAddressTable.GripperClampedValue, "已夹紧");

    /// <summary>夹爪开/闭共用下发逻辑：地址未填写时就地提示，不发起 PLC 通讯；点击后开始监听夹爪反馈地址，
    /// 直到读到本动作对应的反馈值 expectedFeedback（如开→已打开 feedbackText）或故障值。</summary>
    private async Task WriteGripperAsync(short value, string actionName, short expectedFeedback, string feedbackText)
    {
        if (IsBusy)
        {
            return;
        }

        var address = GripperAddress.Trim();
        if (address.Length == 0)
        {
            GripperStatus = $"请先填写夹爪地址（如 {PlcAddressTable.AddrGripperCommand}）";
            return;
        }

        IsBusy = true;
        GripperStatus = $"正在发送夹爪{actionName}指令…";
        try
        {
            await _mbInt16.WriteInt16Async(address, value);
            GripperStatus = $"夹爪已{actionName}（{address}={value}，{DateTime.Now:HH:mm:ss}）";
        }
        catch (Exception ex)
        {
            GripperStatus = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }

        // 无论写入成败，都进入「等待反馈」状态（重新点击会重设等待目标）；反馈框本身常驻刷新，不依赖点击
        _gripperPending = new GripperPendingFeedback(expectedFeedback, feedbackText);
        GripperStatus += $"；等待反馈 {PlcAddressTable.AddrGripperFeedback} 变为 {expectedFeedback}（{feedbackText}）…";
    }

    /// <summary>启动夹爪反馈常驻轮询：构造时调用一次，随设置页单例贯穿应用全程（反馈框实时刷新）。</summary>
    private void StartGripperLivePoll() => _ = PollGripperFeedbackAsync(_gripperLiveCts.Token);

    /// <summary>常驻轮询夹爪反馈地址：每周期刷新反馈框；存在等待中的动作（_gripperPending）时，读到故障值上报报警、
    /// 读到本动作对应值提示动作完成——两者均结束该次等待（每次点击最多一条报警）；其余取值继续等待；
    /// 读失败仅更新反馈框（等待中才提示原因）并继续轮询。</summary>
    private async Task PollGripperFeedbackAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                short value;
                try
                {
                    value = await _mbInt16.ReadInt16Async(PlcAddressTable.AddrGripperFeedback, token);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    GripperFeedback = "读取失败";
                    if (_gripperPending != null)
                    {
                        GripperStatus = $"读取 {PlcAddressTable.AddrGripperFeedback} 失败：{ex.Message}";
                    }

                    await Task.Delay(_gripperPollInterval, token);
                    continue;
                }

                GripperFeedback = value.ToString();
                var pending = _gripperPending;
                if (pending != null)
                {
                    var faultValue = PlcAddressTable.GripperFaultValue;
                    if (value == faultValue)
                    {
                        // 夹爪故障：走报警链路（报警面板 + 运行日志），并结束本次等待
                        _gripperPending = null;
                        _errors.Collect(ErrorCodes.PlcGripperFault,
                            $"机器人夹爪故障：夹爪反馈 {PlcAddressTable.AddrGripperFeedback}={faultValue}");
                        GripperStatus = $"机器人夹爪故障（{PlcAddressTable.AddrGripperFeedback}={faultValue}，{DateTime.Now:HH:mm:ss}），等待结束";
                    }
                    else if (value == pending.ExpectedValue)
                    {
                        // 动作完成：反馈到达本动作对应的稳定状态（开→已打开 / 闭→已夹紧），结束本次等待
                        _gripperPending = null;
                        GripperStatus = $"夹爪{pending.Text}（{PlcAddressTable.AddrGripperFeedback}={value}，{DateTime.Now:HH:mm:ss}），等待结束";
                    }
                }

                await Task.Delay(_gripperPollInterval, token);
            }
        }
        catch (OperationCanceledException)
        {
            // 应用退出/停止轮询：正常结束
        }
    }
}
