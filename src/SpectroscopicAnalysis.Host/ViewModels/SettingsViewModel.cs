using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.DeviceInterface;
using SpectroscopicAnalysis.Host.DeviceInterface.Abb;
using SpectroscopicAnalysis.Host.DeviceInterface.Plc;
using SpectroscopicAnalysis.Host.DeviceInterface.Settings;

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
    private readonly IPlcCoilWriter _coilWriter;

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

    public SettingsViewModel(IDeviceSettingsService settingsService, IConnectionTester connectionTester, IPlcCoilWriter coilWriter)
    {
        _settingsService = settingsService;
        _connectionTester = connectionTester;
        _coilWriter = coilWriter;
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

    // ===== 相机灯手动控制（MX200.6：写 1 亮 / 0 灭，经 IPlcCoilWriter 下发）=====

    /// <summary>相机灯控制结果提示（写入成功含目标值与时间，失败含原因）。</summary>
    [ObservableProperty]
    private string _cameraLightStatus = string.Empty;

    /// <summary>相机灯开：向 MX200.6 写 1。</summary>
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
            await _coilWriter.WriteCoilAsync(PlcAddressTable.AddrCameraLight, value: true);
            CameraLightStatus = $"相机灯已开且回读确认（{PlcAddressTable.AddrCameraLight}=1，{DateTime.Now:HH:mm:ss}）";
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

    /// <summary>相机灯关：向 MX200.6 写 0。</summary>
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
            await _coilWriter.WriteCoilAsync(PlcAddressTable.AddrCameraLight, value: false);
            CameraLightStatus = $"相机灯已关且回读确认（{PlcAddressTable.AddrCameraLight}=0，{DateTime.Now:HH:mm:ss}）";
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
}
