using Microsoft.Extensions.Hosting;
using SpectroscopicAnalysis.Host.DeviceInterface;
using SpectroscopicAnalysis.Host.DeviceInterface.Abb;
using SpectroscopicAnalysis.Host.DeviceInterface.Plc;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.Vision;

namespace SpectroscopicAnalysis.Host.Workflow;

/// <summary>
/// 机器人触发视觉拍照握手（随宿主启动的托管服务）。
/// 收到机器人 RAPID 经 ABB TCP 通道发来的纯文本信号 <see cref="AbbCommandIds.CameraReadySignal"/> 后在后台执行：
/// 开相机灯（PLC 相机灯地址写 OnValue，地址/值取 <see cref="PlcAddressTable"/>）→ 单次执行表面识别流程
/// （与视觉页「表面识别」按钮同一解析规则）→ 流程返回后保持 <see cref="VisionOptions.RobotCaptureLightHoldMs"/>
/// → 关灯 → 原文回 <see cref="AbbCommandIds.CameraOkSignal"/>。
/// - 事件在 TCP 读循环线程触发，而 VM 流程执行是 UI 线程同步调用（Dispatcher.Invoke 阻塞到流程结束），
///   序列必须 Task.Run 卸载，否则会卡死机器人通道的读循环；
/// - 忙碌闸（Interlocked）保证同一时刻只有一条序列：进行中再收到 CAMER_READY 只记警告并忽略（机器人靠自身超时重发）；
/// - 关灯放在 finally 且不传停机令牌，保证流程失败/停机取消时灯仍能关；
/// - 流程或开灯失败不回 CAMER_OK，由机器人侧超时处理；错误全部走统一错误链（复用既有错误码，不新增）。
/// </summary>
public sealed class RobotVisionCaptureService : IHostedService
{
    /// <summary>系统日志类目（主控台「运行日志」面板）。</summary>
    private const string LogCategory = "机器人视觉拍照";

    /// <summary>表面识别流程名的关键字兜底匹配（与视觉页「表面识别」按钮一致）。</summary>
    private const string SurfaceKeyword = "表面";

    private readonly IAbbRobotServer _abb;
    private readonly IPlcMbInt16Access _plcLight;
    private readonly IVisionSolutionService _vision;
    private readonly VisionOptions _options;
    private readonly ISystemLogCollector _systemLog;
    private readonly IErrorCollector _errors;

    /// <summary>停机取消源：StopAsync 取消在途序列（保持期立即中断，finally 关灯）；StartAsync 重建。</summary>
    private CancellationTokenSource? _cts;

    /// <summary>忙碌闸：0=空闲，1=序列进行中。</summary>
    private int _busy;

    /// <summary>最近一次由 CAMER_READY 启动的序列任务（无在途序列时为已完成任务）。</summary>
    private Task _currentRun = Task.CompletedTask;

    /// <summary>最近一次启动的拍照序列任务（诊断/测试等待序列完成用；生产代码不消费）。</summary>
    public Task CurrentRun => _currentRun;

    public RobotVisionCaptureService(
        IAbbRobotServer abb,
        IPlcMbInt16Access plcLight,
        IVisionSolutionService vision,
        VisionOptions options,
        ISystemLogCollector systemLog,
        IErrorCollector errors)
    {
        _abb = abb;
        _plcLight = plcLight;
        _vision = vision;
        _options = options;
        _systemLog = systemLog;
        _errors = errors;
    }

    /// <summary>启动：建立取消源并订阅机器人原文行事件（匹配到 CAMER_READY 即启动序列）。</summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _cts = new CancellationTokenSource();
        _abb.RawLineReceived += OnRawLineReceived;
        _systemLog.Log(LogCategory,
            $"机器人视觉拍照握手就绪：收到 {AbbCommandIds.CameraReadySignal} 后开相机灯 → 执行表面识别流程 → 保持 {_options.RobotCaptureLightHoldMs}ms → 关灯 → 回复 {AbbCommandIds.CameraOkSignal}");
        return Task.CompletedTask;
    }

    /// <summary>停机：退订事件 → 取消在途序列 → 等其收尾（finally 关灯）→ 释放取消源（顺序不可倒置，见错误库 2.10）。
    /// 宿主在后台线程调用本方法（UI 线程空闲），在途序列等待 UI 线程执行 VM 流程不会互等。</summary>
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
            // 在途序列被停机取消：预期路径，灯已在 finally 关闭
        }
        catch (Exception ex)
        {
            // 序列收尾异常不阻断宿主停机；错误链已在序列内部记录
            _systemLog.Log(LogCategory, $"停机时等待在途拍照序列收尾异常：{ex.Message}", "Warning");
        }

        _cts?.Dispose();
        _cts = null;
    }

    /// <summary>机器人原文行入口：整行 Trim 后与 CAMER_READY 精确匹配才启动序列（RAPID 不发换行符时服务端整段上报也能命中）。</summary>
    private void OnRawLineReceived(object? sender, AbbRawLineReceivedEventArgs e)
    {
        if (!string.Equals(e.Line.Trim(), AbbCommandIds.CameraReadySignal, StringComparison.Ordinal))
        {
            return; // 其他报文（状态上报 JSON 等）不属本握手
        }

        var cts = _cts;
        if (cts is null)
        {
            return; // 停机中（已退订，但读循环仍可能有在途事件）
        }

        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            _systemLog.Log(LogCategory,
                $"收到 {AbbCommandIds.CameraReadySignal}，但上一轮拍照序列仍在进行，本次忽略（机器人侧超时可重发）", "Warning");
            return;
        }

        var ct = cts.Token;
        // 必须卸载：VM 流程执行在 UI 线程同步阻塞到结束，在读循环线程上等待会卡死机器人通道收包
        _currentRun = Task.Run(() => CaptureAsync(ct));
    }

    /// <summary>拍照序列主体：预检 → 开灯 → 执行流程 → 保持 → 关灯（finally）→ 回复 CAMER_OK。</summary>
    private async Task CaptureAsync(CancellationToken ct)
    {
        try
        {
            _systemLog.Log(LogCategory, $"收到 {AbbCommandIds.CameraReadySignal}，开始视觉拍照序列");

            // 预检：方案未加载 / 无可用流程 → 不开灯、不执行、不回复（机器人侧超时处理）
            var procedure = _vision.IsLoaded
                ? VisionProcedureResolver.Resolve(_vision.Procedures, _options.SurfaceProcedureName, SurfaceKeyword)
                : null;
            if (procedure is null)
            {
                _errors.Collect(ErrorCodes.VisionConnectFailed,
                    $"机器人请求拍照失败：视觉方案未加载或方案内无可用流程，无法响应 {AbbCommandIds.CameraReadySignal}");
                return;
            }

            // 开灯失败则不执行流程（无照明拍照无意义）。PLC 写入不传停机令牌：由 PLC 客户端自身的超时/重试上限约束，
            // 保证停机时灯也能可靠开关（net48 取消只是"放弃等待"，可能写成功却不自知）
            try
            {
                await _plcLight.WriteInt16Async(PlcAddressTable.AddrCameraLight, PlcAddressTable.CameraLightOnValue, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _errors.Collect(ErrorCodes.PlcConnectFailed,
                    $"机器人请求拍照失败：相机灯开启失败（{PlcAddressTable.AddrCameraLight}={PlcAddressTable.CameraLightOnValue}）：{ex.Message}",
                    exception: ex);
                return;
            }

            _systemLog.Log(LogCategory,
                $"相机灯已开（{PlcAddressTable.AddrCameraLight}={PlcAddressTable.CameraLightOnValue}），执行流程「{procedure}」");

            try
            {
                var result = await _vision.RunOnceAsync(procedure, ct);
                if (!result.Success)
                {
                    _errors.Collect(ErrorCodes.VisionResultParseFailed,
                        $"机器人请求拍照失败：流程「{procedure}」执行失败：{result.Message}");
                    return; // finally 关灯；不回复，机器人侧超时处理
                }

                _systemLog.Log(LogCategory, $"流程「{procedure}」执行完成，相机灯保持 {_options.RobotCaptureLightHoldMs}ms");
                await Task.Delay(_options.RobotCaptureLightHoldMs, ct);
            }
            finally
            {
                await TurnLightOffAsync();
            }

            // 关灯失败只报警、仍回复：照片已拍完，机器人不必因灯未关而卡住
            try
            {
                await _abb.SendRawAsync(AbbCommandIds.CameraOkSignal, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _errors.Collect(ErrorCodes.AbbRobotCommFailed,
                    $"视觉拍照完成但回复 {AbbCommandIds.CameraOkSignal} 失败：{ex.Message}", exception: ex);
                return;
            }

            _systemLog.Log(LogCategory, $"已回复 {AbbCommandIds.CameraOkSignal}，视觉拍照序列完成");
        }
        catch (OperationCanceledException)
        {
            // 停机取消（保持期中断 / 回复前被取消）：预期路径，灯已在 finally 关闭，不报警
            _systemLog.Log(LogCategory, "视觉拍照序列因停机取消，未回复机器人", "Warning");
        }
        catch (Exception ex)
        {
            // 兜底：未预期异常也走错误链，避免 Task.Run 的无人等待任务静默丢失
            _errors.Collect(ErrorCodes.VisionConnectFailed, $"机器人视觉拍照序列异常终止：{ex.Message}", exception: ex);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    /// <summary>关灯（最佳努力：失败报警但不抛出）。</summary>
    private async Task TurnLightOffAsync()
    {
        try
        {
            await _plcLight.WriteInt16Async(PlcAddressTable.AddrCameraLight, PlcAddressTable.CameraLightOffValue, CancellationToken.None);
            _systemLog.Log(LogCategory, $"相机灯已关（{PlcAddressTable.AddrCameraLight}={PlcAddressTable.CameraLightOffValue}）");
        }
        catch (Exception ex)
        {
            _errors.Collect(ErrorCodes.PlcConnectFailed,
                $"机器人视觉拍照序列：相机灯关闭失败（{PlcAddressTable.AddrCameraLight}={PlcAddressTable.CameraLightOffValue}）：{ex.Message}",
                exception: ex);
        }
    }
}
