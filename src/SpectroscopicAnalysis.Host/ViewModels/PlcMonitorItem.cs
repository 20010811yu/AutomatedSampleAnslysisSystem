using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.DeviceInterface.Plc;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>
/// 设置页 PLC 地址实时监听行：地址输入框 + 数值显示框 + 监听按钮（MB 地址读 INT / MX 地址读 BOOL）。
/// 点击按钮后按固定间隔轮询该地址（只读），再次点击停止；不向 PLC 写入任何数据。
/// </summary>
public sealed partial class PlcMonitorItem : ObservableObject
{
    private readonly Func<string, CancellationToken, Task<string>> _read;
    private readonly string _addressToolTip;
    private readonly TimeSpan _pollInterval;
    private CancellationTokenSource? _listenCts;
    private Task _listenTask = Task.CompletedTask;

    private PlcMonitorItem(Func<string, CancellationToken, Task<string>> read, string addressToolTip, TimeSpan pollInterval)
    {
        _read = read;
        _addressToolTip = addressToolTip;
        _pollInterval = pollInterval;
    }

    /// <summary>MB 字节地址监听行：读取 INT16，显示整数。</summary>
    public static PlcMonitorItem ForMb(IPlcMbInt16Access mbInt16, TimeSpan pollInterval) =>
        new(async (address, token) => (await mbInt16.ReadInt16Async(address, token)).ToString(),
            "PLC 寄存器 MB 字节地址（INT 类型，如 MB3008）", pollInterval);

    /// <summary>MX 位地址监听行：读取线圈，显示 1 / 0。</summary>
    public static PlcMonitorItem ForMx(IPlcMxBoolAccess mxBool, TimeSpan pollInterval) =>
        new(async (address, token) => (await mxBool.ReadBoolAsync(address, token)) ? "1" : "0",
            "PLC 线圈 MX 位地址（BOOL 类型，如 MX200.6）", pollInterval);

    /// <summary>待监听的 PLC 地址（MB 字节地址 / MX 位地址，用户填写）。</summary>
    [ObservableProperty]
    private string _address = string.Empty;

    /// <summary>数值显示：从该地址读到的值（MB 为 INT / MX 为 1|0；监听中尚未读到时为提示文字）。</summary>
    [ObservableProperty]
    private string _value = string.Empty;

    /// <summary>是否监听中（监听中地址输入框禁用）。</summary>
    [ObservableProperty]
    private bool _isListening;

    /// <summary>监听按钮文字。</summary>
    public string ListenCaption => IsListening ? "停止监听" : "开始监听";

    /// <summary>地址输入框提示。</summary>
    public string AddressToolTip => _addressToolTip;

    /// <summary>地址输入框可用（未监听时才允许修改地址）。</summary>
    public bool IsAddressEditable => !IsListening;

    partial void OnIsListeningChanged(bool value)
    {
        OnPropertyChanged(nameof(ListenCaption));
        OnPropertyChanged(nameof(IsAddressEditable));
        ToggleListenCommand.NotifyCanExecuteChanged();
    }

    /// <summary>开始/停止监听：地址为点击时刻输入框中的值；未填写时就地提示，不发起 PLC 通讯。</summary>
    [RelayCommand(CanExecute = nameof(CanToggleListen))]
    private void ToggleListen()
    {
        if (IsListening)
        {
            StopListening();
            return;
        }

        var address = Address.Trim();
        if (address.Length == 0)
        {
            Value = "请先填写地址";
            return;
        }

        _listenCts?.Cancel();
        _listenCts = new CancellationTokenSource();
        Value = "监听中…";
        IsListening = true;
        _listenTask = ListenAsync(address, _listenCts.Token);
    }

    private bool CanToggleListen() => !string.IsNullOrWhiteSpace(Address) || IsListening;

    partial void OnAddressChanged(string value) => ToggleListenCommand.NotifyCanExecuteChanged();

    /// <summary>轮询地址并刷新数值；读失败显示原因并继续轮询，直到停止监听。</summary>
    private async Task ListenAsync(string address, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    Value = await _read(address, token);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Value = $"读取失败：{ex.Message}";
                }

                await Task.Delay(_pollInterval, token);
            }
        }
        catch (OperationCanceledException)
        {
            // 停止监听：正常结束
        }
    }

    /// <summary>停止监听（数值保留最后一次读到的内容）。</summary>
    public void StopListening()
    {
        _listenCts?.Cancel();
        IsListening = false;
    }
}
