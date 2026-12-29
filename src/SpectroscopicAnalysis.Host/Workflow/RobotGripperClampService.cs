using Microsoft.Extensions.Hosting;
using SpectroscopicAnalysis.Host.DeviceInterface;
using SpectroscopicAnalysis.Host.DeviceInterface.Abb;
using SpectroscopicAnalysis.Host.DeviceInterface.Plc;
using SpectroscopicAnalysis.Host.LoggingAlarm;

namespace SpectroscopicAnalysis.Host.Workflow;

/// <summary>
/// 机器人触发夹爪夹紧握手（随宿主启动的托管服务）。
/// 收到机器人 RAPID 经 ABB TCP 通道发来的纯文本信号 <see cref="AbbCommandIds.GrabReadySignal"/> 后在后台执行：
/// 向夹爪控制地址写「闭」值（地址/值取 <see cref="PlcAddressTable"/>，默认 MB3012=5）→
/// 按 <see cref="WorkflowOptions.GripperClampPollIntervalMs"/> 轮询夹爪反馈地址（默认 MB3014）——
/// 读到「已夹紧」值（默认 3）原文回 <see cref="AbbCommandIds.GrabOkSignal"/>；写指令失败（4006）、
/// 读反馈失败（4006）、读到「故障」值（4008）、超时未夹紧（4008，上限 <see cref="WorkflowOptions.GripperClampFeedbackTimeoutMs"/>）
/// 一律不回复，由机器人侧超时处理。
/// - 事件在 TCP 读循环线程触发，序列必须 Task.Run 卸载（与 RobotVisionCaptureService 同因：避免卡死读循环收包）；
/// - 忙碌闸（Interlocked）保证同一时刻只有一条序列：进行中再收到 GRAB_READE 只记警告并忽略（机器人靠自身超时重发）；
/// - 写「闭」值不传停机令牌（与视觉拍照开/关灯同口径：net48 取消只是"放弃等待"，可能写成功却不自知）；
///   反馈轮询传停机令牌（等待期间可被停机打断，未确认夹紧即不回复）；
/// - 错误全部走统一错误链（复用既有错误码 4006/4008/4016，不新增）。
/// </summary>
public sealed class RobotGripperClampService : IHostedService
{
    /// <summary>系统日志类目（主控台「运行日志」面板）。</summary>
    private const string LogCategory = "机器人夹爪夹紧";

    private readonly IAbbRobotServer _abb;
    private readonly IPlcMbInt16Access _plc;
    private readonly WorkflowOptions _options;
    private readonly ISystemLogCollector _systemLog;
    private readonly IErrorCollector _errors;

    /// <summary>停机取消源：StopAsync 取消在途序列（反馈等待立即中断）；StartAsync 重建。</summary>
    private CancellationTokenSource? _cts;

    /// <summary>忙碌闸：0=空闲，1=序列进行中。</summary>
    private int _busy;

    /// <summary>最近一次由 GRAB_READE 启动的序列任务（无在途序列时为已完成任务）。</summary>
    private Task _currentRun = Task.CompletedTask;

    /// <summary>最近一次启动的夹紧序列任务（诊断/测试等待序列完成用；生产代码不消费）。</summary>
    public Task CurrentRun => _currentRun;

    public RobotGripperClampService(
        IAbbRobotServer abb,
        IPlcMbInt16Access plc,
        WorkflowOptions options,
        ISystemLogCollector systemLog,
        IErrorCollector errors)
    {
        _abb = abb;
        _plc = plc;
        _options = options;
        _systemLog = systemLog;
        _errors = errors;
    }

    /// <summary>启动：建立取消源并订阅机器人原文行事件（匹配到 GRAB_READE 即启动序列）。</summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _cts = new CancellationTokenSource();
        _abb.RawLineReceived += OnRawLineReceived;
        _systemLog.Log(LogCategory,
            $"机器人夹爪夹紧握手就绪：收到 {AbbCommandIds.GrabReadySignal} 后夹爪写「闭」（{PlcAddressTable.AddrGripperCommand}={PlcAddressTable.GripperCloseValue}）" +
            $" → 轮询 {PlcAddressTable.AddrGripperFeedback} 读到 {PlcAddressTable.GripperClampedValue}（已夹紧）→ 回复 {AbbCommandIds.GrabOkSignal}；" +
            $"轮询间隔 {_options.GripperClampPollIntervalMs}ms，等待上限 {_options.GripperClampFeedbackTimeoutMs}ms");
        return Task.CompletedTask;
    }

    /// <summary>停机：退订事件 → 取消在途序列 → 等其收尾 → 释放取消源（顺序不可倒置，见错误库 2.10）。
    /// 宿主在后台线程调用本方法（UI 线程空闲），在途序列不阻塞 UI 线程，不会互等。</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _abb.RawLineReceived -= OnRawLineReceived;

        try
        {
            _cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 宿主 StopAsync 交叉重复调用时取消源可能已释放：停机路径，忽略即可
        }

        try
        {
            await _currentRun;
        }
        catch (OperationCanceledException)
        {
            // 在途序列被停机取消：预期路径（未确认夹紧即不回复）
        }
        catch (Exception ex)
        {
            // 序列收尾异常不阻断宿主停机；错误链已在序列内部记录
            _systemLog.Log(LogCategory, $"停机时等待在途夹紧序列收尾异常：{ex.Message}", "Warning");
        }

        _cts?.Dispose();
        _cts = null;
    }

    /// <summary>机器人原文行入口：整行 Trim 后与 GRAB_READE 精确匹配才启动序列（RAPID 不发换行符时服务端整段上报也能命中）。</summary>
    private void OnRawLineReceived(object? sender, AbbRawLineReceivedEventArgs e)
    {
        if (!string.Equals(e.Line.Trim(), AbbCommandIds.GrabReadySignal, StringComparison.Ordinal))
        {
            return; // 其他报文（CAMER_READY/PING/状态上报 JSON 等）不属本握手
        }

        var cts = _cts;
        if (cts is null)
        {
            return; // 停机中（已退订，但读循环仍可能有在途事件）
        }

        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            _systemLog.Log(LogCategory,
                $"收到 {AbbCommandIds.GrabReadySignal}，但上一轮夹紧序列仍在进行，本次忽略（机器人侧超时可重发）", "Warning");
            return;
        }

        var ct = cts.Token;
        // 必须卸载：反馈轮询在 TCP 读循环线程上等待会卡死机器人通道收包
        _currentRun = Task.Run(() => ClampAsync(ct));
    }

    /// <summary>夹紧序列主体：写「闭」值 → 轮询反馈到「已夹紧」（读到故障值/超时/读写失败中断）→ 回复 GRAB_OK。</summary>
    private async Task ClampAsync(CancellationToken ct)
    {
        try
        {
            _systemLog.Log(LogCategory, $"收到 {AbbCommandIds.GrabReadySignal}，开始夹爪夹紧序列");

            // 写「闭」值失败则不轮询反馈、不回复（未下发指令无从谈夹紧）。PLC 写入不传停机令牌：
            // 由 PLC 客户端自身的超时/重试上限约束，保证停机时指令也能可靠下发（与视觉拍照开/关灯同口径）
            try
            {
                await _plc.WriteInt16Async(PlcAddressTable.AddrGripperCommand, PlcAddressTable.GripperCloseValue, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _errors.Collect(ErrorCodes.PlcConnectFailed,
                    $"机器人请求夹紧失败：夹爪闭指令写入失败（{PlcAddressTable.AddrGripperCommand}={PlcAddressTable.GripperCloseValue}）：{ex.Message}",
                    exception: ex);
                return;
            }

            _systemLog.Log(LogCategory,
                $"夹爪闭指令已下发（{PlcAddressTable.AddrGripperCommand}={PlcAddressTable.GripperCloseValue}），" +
                $"开始监听反馈 {PlcAddressTable.AddrGripperFeedback}，等待读到 {PlcAddressTable.GripperClampedValue}（已夹紧）");

            var clamped = await WaitForClampedAsync(ct);
            if (!clamped)
            {
                return; // 失败原因已进错误链（写/读失败、故障值、超时），不回复由机器人侧超时处理
            }

            _systemLog.Log(LogCategory,
                $"夹爪已夹紧（{PlcAddressTable.AddrGripperFeedback}={PlcAddressTable.GripperClampedValue}），回复 {AbbCommandIds.GrabOkSignal}");

            try
            {
                await _abb.SendRawAsync(AbbCommandIds.GrabOkSignal, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _errors.Collect(ErrorCodes.AbbRobotCommFailed,
                    $"夹爪已夹紧但回复 {AbbCommandIds.GrabOkSignal} 失败：{ex.Message}", exception: ex);
                return;
            }

            _systemLog.Log(LogCategory, $"已回复 {AbbCommandIds.GrabOkSignal}，夹爪夹紧序列完成");
        }
        catch (OperationCanceledException)
        {
            // 停机取消（反馈等待中 / 回复前被取消）：预期路径，未确认夹紧即不回复，不报警
            _systemLog.Log(LogCategory, "夹爪夹紧序列因停机取消，未回复机器人", "Warning");
        }
        catch (Exception ex)
        {
            // 兜底：未预期异常也走错误链，避免 Task.Run 的无人等待任务静默丢失
            _errors.Collect(ErrorCodes.PlcGripperFault, $"机器人夹爪夹紧序列异常终止：{ex.Message}", exception: ex);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    /// <summary>
    /// 轮询夹爪反馈地址直到读到「已夹紧」值并返回 true：读到「故障」值按 4008 返回 false；反馈读取失败按 4006 返回 false；
    /// 等待超 <see cref="WorkflowOptions.GripperClampFeedbackTimeoutMs"/> 毫秒未夹紧按 4008 返回 false——均不回复，由机器人侧超时处理。
    /// 超时与停机共用取消通道，以 ct 是否已取消区分（StopAsync 取消优先，抛 OCE 走停机路径不报警）。
    /// </summary>
    private async Task<bool> WaitForClampedAsync(CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(_options.GripperClampFeedbackTimeoutMs));

        try
        {
            while (true)
            {
                short feedback;
                try
                {
                    feedback = await _plc.ReadInt16Async(PlcAddressTable.AddrGripperFeedback, timeoutCts.Token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // PLC 客户端内部已按集中配置超时/重试，异常上抛即通信不可用：中断不回复
                    _errors.Collect(ErrorCodes.PlcConnectFailed,
                        $"机器人请求夹紧失败：读取夹爪反馈失败（{PlcAddressTable.AddrGripperFeedback}）：{ex.Message}",
                        exception: ex);
                    return false;
                }

                if (feedback == PlcAddressTable.GripperClampedValue)
                {
                    return true; // 已夹紧
                }

                if (feedback == PlcAddressTable.GripperFaultValue)
                {
                    // 夹爪反馈报故障：与设置页手动开/闭同口径走 4008
                    _errors.Collect(ErrorCodes.PlcGripperFault,
                        $"机器人请求夹紧失败：夹爪故障（{PlcAddressTable.AddrGripperFeedback}={PlcAddressTable.GripperFaultValue}）");
                    return false;
                }

                // 其余取值（如「已打开」/动作进行中）说明尚未夹紧，继续等待下一轮询
                await Task.Delay(_options.GripperClampPollIntervalMs, timeoutCts.Token);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // 停机取消：交外层按预期路径提示，不报警
        }
        catch (OperationCanceledException)
        {
            // 等待超时：未确认夹紧即不回复，按夹爪故障口径 4008 走报警链
            _errors.Collect(ErrorCodes.PlcGripperFault,
                $"机器人请求夹紧失败：等待夹爪反馈超时（{_options.GripperClampFeedbackTimeoutMs}ms 内" +
                $" {PlcAddressTable.AddrGripperFeedback} 未读到 {PlcAddressTable.GripperClampedValue} 已夹紧值）");
            return false;
        }
    }
}
