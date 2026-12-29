using System.Threading.Tasks;
using SpectroscopicAnalysis.Host.Compatibility;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SpectroscopicAnalysis.Host.LoggingAlarm;

namespace SpectroscopicAnalysis.Host.DeviceInterface.Abb;

/// <summary>
/// ABB 机器人 TCP 服务端实现（上位机 <see cref="TcpListener"/> 监听 AbbConnectionOptions.Host:Port，
/// 机器人侧 RAPID SocketConnect 主动接入；纯文本 UTF-8，换行分帧，收发均原文不做 JSON 封装）。
/// - 单机器人连接假设：新接入替换旧连接（旧连接先关闭），断开后继续监听等待重接；
/// - 收发各自串行化（发送 SemaphoreSlim；接收为单读循环）；报文经 logs/abb 独立通信日志留痕；
/// - 通信层心跳自动应答：收到纯文本 <see cref="AbbCommandIds.PingSignal"/>（Trim 后精确匹配）立即原文回
///   <see cref="AbbCommandIds.PongSignal"/>（内置应答不经事件消费方；PING 行仍照常留痕并触发原文行事件）；
/// - 解析失败/收发异常进错误链（错误码 4016），监听循环不崩溃。
/// 指令集（命令号）见 <see cref="AbbCommandIds"/>——占位草案，联调确认后接线 Workflow 编排。
/// </summary>
public sealed class AbbRobotServer : BackgroundService, IAbbRobotServer
{
    private const string LogFilePrefix = "abb";

    private readonly AbbConnectionOptions _options;
    private readonly IErrorCollector _errorCollector;
    private readonly ISystemLogCollector _systemLog;
    private readonly ILogger<AbbRobotServer> _logger;
    private readonly DeviceLogFileWriter _commLog;

    /// <summary>当前机器人连接（null=未接入）。</summary>
    private TcpClient? _robot;

    /// <summary>发送串行化（单连接顺序下发）。</summary>
    private readonly SemaphoreSlim _sendGate = new(1, 1);

    public AbbRobotServer(AbbConnectionOptions options, IErrorCollector errorCollector,
        ISystemLogCollector systemLog, ILogger<AbbRobotServer> logger)
    {
        _options = options;
        _errorCollector = errorCollector;
        _systemLog = systemLog;
        _logger = logger;
        _commLog = new DeviceLogFileWriter(
            Path.Combine(AppContext.BaseDirectory, "logs", LogFilePrefix),
            filePrefix: LogFilePrefix,
            retainedDays: DeviceLogFileWriterDefaults.RetainedDays,
            maxLines: DeviceLogFileWriterDefaults.MaxLines);
    }

    /// <inheritdoc />
    public bool IsRobotConnected => _robot?.Connected == true;

    /// <inheritdoc />
    public event EventHandler<AbbConnectionEventArgs>? ConnectionChanged;

    /// <inheritdoc />
    public event EventHandler<AbbRawLineReceivedEventArgs>? RawLineReceived;

    /// <summary>主循环：监听 → 接入机器人 → 读循环 → 断开后按间隔重新监听（服务端模式不存在退避重连客户端）。</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _systemLog.Log("机器人通信", $"ABB TCP 服务端启动（监听 {_options.Host}:{_options.Port}，换行分帧 JSON）");
        while (!stoppingToken.IsCancellationRequested)
        {
            TcpListener? listener = null;
            try
            {
                listener = new TcpListener(IPAddress.Parse(_options.Host.Trim()), _options.Port);
                listener.Start();
                _systemLog.Log("机器人通信", $"ABB TCP 服务端就绪，等待机器人接入（{_options.Host}:{_options.Port}）");
                _logger.LogInformation("ABB TCP 服务端监听中：{Host}:{Port}", _options.Host, _options.Port);

                while (!stoppingToken.IsCancellationRequested)
                {
                    var robot = await AcceptAsync(listener, stoppingToken);
                    if (robot is null)
                    {
                        continue;
                    }

                    ReplaceRobot(robot);
                    ConnectionChanged?.Invoke(this, new AbbConnectionEventArgs(true));
                    _systemLog.Log("机器人通信", $"机器人已接入（{robot.Client.RemoteEndPoint}）");
                    _commLog.Write($"[连接 {DateTime.Now:HH:mm:ss.fff}] 机器人接入 {robot.Client.RemoteEndPoint}");

                    await ReadLoopAsync(robot, stoppingToken);
                    // ReadLoop 返回即机器人断开
                    ConnectionChanged?.Invoke(this, new AbbConnectionEventArgs(false));
                    _systemLog.Log("机器人通信", "机器人连接断开，继续监听等待重接", "Warning");
                    _commLog.Write($"[断开 {DateTime.Now:HH:mm:ss.fff}] 机器人连接断开");
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _errorCollector.Collect(ErrorCodes.AbbRobotCommFailed,
                    $"ABB TCP 服务端异常，将于 {_options.ReconnectIntervalMs}ms 后重新监听：{ex.Message}", exception: ex);
                try
                {
                    await Task.Delay(_options.ReconnectIntervalMs, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            finally
            {
                listener?.Stop();
            }
        }
        CloseRobot();
    }

    /// <summary>接受机器人连接（响应停机取消；取消返回 null）。</summary>
    private static async Task<TcpClient?> AcceptAsync(TcpListener listener, CancellationToken ct)
    {
        try
        {
            return await listener.AcceptTcpClientAsync().WithCancellationNet48(ct);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>新机器人接入：替换旧连接（关闭旧的，保留最新）。</summary>
    private void ReplaceRobot(TcpClient robot)
    {
        var old = _robot;
        _robot = robot;
        robot.SendTimeout = robot.ReceiveTimeout = _options.ReadWriteTimeoutMs;
        robot.NoDelay = true; // 禁用 Nagle：小报文立即出网，避免与机器人侧延迟确认叠加造成秒级收发延迟
        if (old is not null)
        {
            try
            {
                old.Dispose();
            }
            catch
            {
                // 旧连接释放失败不影响新连接服务
            }
        }
    }

    /// <summary>
    /// 读循环：按到达字节读取，遇换行切一行；机器人侧（RAPID SocketSend）可能不发换行符，
    /// 未换行的残留内容每次读到即原样上报（纯文本通信，不做 JSON 解析）；流结束返回。
    /// </summary>
    private async Task ReadLoopAsync(TcpClient robot, CancellationToken ct)
    {
        var stream = robot.GetStream();
        var buffer = new byte[4096];
        var pending = new StringBuilder();
        while (!ct.IsCancellationRequested)
        {
            var n = await stream.ReadAsync(buffer, 0, buffer.Length, ct);
            if (n <= 0)
            {
                DispatchLine(pending.ToString()); // 对端关闭：残留未换行内容也作为一行处理
                return;
            }
            pending.Append(Encoding.UTF8.GetString(buffer, 0, n));
            // 按换行切出完整行
            var text = pending.ToString();
            int index;
            while ((index = text.IndexOf('\n')) >= 0)
            {
                var line = text[..index].TrimEnd('\r');
                text = text[(index + 1)..];
                DispatchLine(line);
            }
            pending.Clear();
            pending.Append(text);
            // 无换行的残留内容立即上报（机器人侧不发换行符时保证数据可见）
            if (pending.Length > 0)
            {
                DispatchLine(pending.ToString());
                pending.Clear();
            }
        }
    }

    /// <summary>单行分发：空行跳过，其余写通信日志并触发原文行事件；
    /// 整行为 <see cref="AbbCommandIds.PingSignal"/> 时先自动回 <see cref="AbbCommandIds.PongSignal"/>（通信层心跳应答）。</summary>
    private void DispatchLine(string line)
    {
        if (line.Length == 0)
        {
            return;
        }
        _commLog.Write($"[接收 {DateTime.Now:HH:mm:ss.fff}] {Truncate(line)}");
        // PING 心跳自动应答：机器人周期探测上位机在线，收到即回 PONG（Trim 精确匹配，大小写敏感；
        // fire-and-forget 不阻塞读循环，PING 行照常上报事件保持报文可见）
        if (string.Equals(line.Trim(), AbbCommandIds.PingSignal, StringComparison.Ordinal))
        {
            _ = ReplyPongAsync();
        }
        RawLineReceived?.Invoke(this, new AbbRawLineReceivedEventArgs(line));
    }

    /// <summary>PING 心跳应答：原文回 <see cref="AbbCommandIds.PongSignal"/>（经发送闸与任务下发串行化）。
    /// 不传停机令牌：应答尽量发出（读循环停止后不会再收到 PING，无泄漏风险）；
    /// 失败走 4016 错误链——fire-and-forget 任务外抛将无人等待而静默丢失。</summary>
    private async Task ReplyPongAsync()
    {
        try
        {
            await SendRawAsync(AbbCommandIds.PongSignal, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _errorCollector.Collect(ErrorCodes.AbbRobotCommFailed,
                $"机器人心跳应答失败：收到 {AbbCommandIds.PingSignal} 后回 {AbbCommandIds.PongSignal} 异常：{ex.Message}", exception: ex);
        }
    }

    /// <inheritdoc />
    public async Task SendAsync(AbbMessage message, CancellationToken ct)
    {
        var robot = _robot;
        if (robot?.Connected != true)
        {
            throw new InvalidOperationException(
                $"[{ErrorCodes.AbbRobotCommFailed}] 机器人未接入，无法下发（命令号 {message.IdCommand}）");
        }

        var line = message.ToLine();
        await _sendGate.WaitAsync(ct);
        try
        {
            var stream = robot.GetStream();
            var bytes = Encoding.UTF8.GetBytes(line + "\n");
            await stream.WriteAsync(bytes, 0, bytes.Length, ct);
            await stream.FlushAsync(ct);
            _commLog.Write($"[发送] id_command={message.IdCommand} data={message.Data}");
        }
        finally
        {
            _sendGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task SendRawAsync(string line, CancellationToken ct)
    {
        var robot = _robot;
        if (robot?.Connected != true)
        {
            throw new InvalidOperationException(
                $"[{ErrorCodes.AbbRobotCommFailed}] 机器人未接入，无法原文下发");
        }

        await _sendGate.WaitAsync(ct);
        try
        {
            var stream = robot.GetStream();
            var bytes = Encoding.UTF8.GetBytes(line + "\n");
            await stream.WriteAsync(bytes, 0, bytes.Length, ct);
            await stream.FlushAsync(ct);
            _commLog.Write($"[发送-原文 {DateTime.Now:HH:mm:ss.fff}] {Truncate(line)}");
        }
        finally
        {
            _sendGate.Release();
        }
    }

    /// <summary>关闭当前机器人连接（幂等）。</summary>
    private void CloseRobot()
    {
        try
        {
            _robot?.Dispose();
        }
        catch
        {
            // 释放失败不影响停机
        }
        _robot = null;
    }

    /// <summary>日志截断（超长负载只留前 200 字符，防日志膨胀）。</summary>
    private static string Truncate(string line) =>
        line.Length <= 200 ? line : line[..200] + "…";

    /// <summary>停机：关闭机器人连接。</summary>
    public override Task StopAsync(CancellationToken cancellationToken)
    {
        CloseRobot();
        return base.StopAsync(cancellationToken);
    }
}
