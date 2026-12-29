namespace SpectroscopicAnalysis.Host.DeviceInterface.Abb;

/// <summary>机器人 TCP 连接状态变化事件参数（true=机器人已接入，false=断开）。</summary>
public sealed class AbbConnectionEventArgs(bool connected) : EventArgs
{
    /// <summary>当前是否已接入。</summary>
    public bool Connected { get; } = connected;
}

/// <summary>收到机器人原文行事件参数（纯文本通信，一行一条；未做任何封装解析）。</summary>
public sealed class AbbRawLineReceivedEventArgs(string line) : EventArgs
{
    /// <summary>原文行内容。</summary>
    public string Line { get; } = line;
}

/// <summary>
/// ABB 机器人 TCP 服务端抽象（上位机监听，机器人 RAPID SocketConnect 主动接入；
/// 换行分帧 JSON，收发串行化）。Workflow 编排接入机器人通道时经本接口消费，
/// TCP 监听细节不外泄（AGENTS 规则 2 设备抽象同款要求）。
/// 纯文本心跳为服务端内置应答：收到 <see cref="AbbCommandIds.PingSignal"/> 自动回
/// <see cref="AbbCommandIds.PongSignal"/>，不经本接口事件消费方（PING 行仍会触发 <see cref="RawLineReceived"/>）。
/// </summary>
public interface IAbbRobotServer
{
    /// <summary>机器人是否已接入（有活跃 TCP 连接）。</summary>
    bool IsRobotConnected { get; }

    /// <summary>下发 JSON 报文给机器人（单连接；未接入抛 InvalidOperationException 走错误链 4016）。</summary>
    Task SendAsync(AbbMessage message, CancellationToken ct);

    /// <summary>
    /// 调试用原文直发：输入内容不加 JSON 信封，按 UTF-8 编码 + 换行分帧下发
    /// （单连接；未接入抛 InvalidOperationException 走错误链 4016）。
    /// </summary>
    Task SendRawAsync(string line, CancellationToken ct);

    /// <summary>机器人接入/断开事件（可在任意线程触发，消费方自行经 IUiDispatcher 切换）。</summary>
    event EventHandler<AbbConnectionEventArgs>? ConnectionChanged;

    /// <summary>收到机器人原文行事件（纯文本通信；可在任意线程触发，消费方自行经 IUiDispatcher 切换）。</summary>
    event EventHandler<AbbRawLineReceivedEventArgs>? RawLineReceived;
}
