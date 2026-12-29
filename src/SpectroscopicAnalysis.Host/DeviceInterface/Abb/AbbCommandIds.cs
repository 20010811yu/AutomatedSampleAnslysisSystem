namespace SpectroscopicAnalysis.Host.DeviceInterface.Abb;

/// <summary>
/// ABB 机器人通信命令号单一来源（换行分帧 JSON；与 GNR 协议风格对齐）。
/// <b>命令号为占位草案，最终指令集以机器人侧 RAPID 程序联调确认为准</b>——新增/调整先在本表登记再使用。
/// 方向约定：机器人→上位机为上报（Report），上位机→机器人为下发（Dispatch）。
/// 另登记少量<b>纯文本握手信号</b>（不走 JSON 信封，整行即信号名；RAPID 侧一行 SocketSend/SocketReceive 即可）。
/// </summary>
public static class AbbCommandIds
{
    // —— 机器人 → 上位机（上报） ——
    /// <summary>100 机器人状态上报（运行模式/任务号/位姿摘要；兼作机器人侧存活心跳）。</summary>
    public const int StatusReport = 100;

    /// <summary>101 任务完成上报（任务号 + 执行结果）。</summary>
    public const int TaskFinishedReport = 101;

    /// <summary>102 测高结果上报（任务号 + 测得厚度）。</summary>
    public const int HeightMeasuredReport = 102;

    // —— 上位机 → 机器人（下发） ——
    /// <summary>200 任务下发（任务号/类型 1生产 2标准化 3检查样 + 样品编号 + 抓取高度）。</summary>
    public const int TaskDispatch = 200;

    /// <summary>201 测高指令下发（任务号 + 样品编号）。</summary>
    public const int MeasureHeightDispatch = 201;

    /// <summary>202 任务取消下发（任务号）。</summary>
    public const int TaskCancelDispatch = 202;

    // —— 纯文本握手信号（整行原文即信号名，不经 AbbMessage 信封；视觉拍照握手见 Workflow/RobotVisionCaptureService） ——

    /// <summary>机器人→上位机：样品已到视觉点位、请求拍照。上位机收到后开相机灯 → 执行表面识别流程 → 保持 3 秒 → 关灯 → 回 <see cref="CameraOkSignal"/>。</summary>
    public const string CameraReadySignal = "CAMER_READY";

    /// <summary>上位机→机器人：拍照完成（流程成功且灯已关；流程/开灯失败不回复，由机器人侧超时处理）。</summary>
    public const string CameraOkSignal = "CAMER_OK";

    /// <summary>机器人→上位机：样品已到抓取工位、请求夹爪夹紧。上位机收到后向夹爪控制地址写「闭」值
    /// （plc-addresses.json 的 GripperCommand，默认 MB3012=5）→ 轮询夹爪反馈地址（默认 MB3014）读到「已夹紧」值（默认 3）
    /// → 回 <see cref="GrabOkSignal"/>（握手见 Workflow/RobotGripperClampService）。信号文本 GRAB_READE 以机器人侧 RAPID 发送原文为准。</summary>
    public const string GrabReadySignal = "GRAB_READE";

    /// <summary>上位机→机器人：夹爪已夹紧（反馈读到已夹紧值；写指令失败/反馈故障/等待超时不回复，由机器人侧超时处理）。</summary>
    public const string GrabOkSignal = "GRAB_OK";

    /// <summary>机器人→上位机：通信链路存活心跳探测（机器人周期整行发送，检测上位机在线）。
    /// 上位机收到后由 <see cref="AbbRobotServer"/> 通信层立即自动原文回 <see cref="PongSignal"/>（内置应答，不经事件消费方）；PING 行仍照常留痕并上报原文行事件。</summary>
    public const string PingSignal = "PING";

    /// <summary>上位机→机器人：心跳应答（收到 <see cref="PingSignal"/> 后自动回复；机器人侧超时未收到判上位机离线）。</summary>
    public const string PongSignal = "PONG";
}
