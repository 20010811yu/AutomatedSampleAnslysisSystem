namespace SpectroscopicAnalysis.Host.LoggingAlarm;

/// <summary>
/// 统一错误码常量（开发规范 11.1；新码先在 docs/开发规范.md 11.1 表登记再使用，禁止数字 magic number）。
/// </summary>
public static class ErrorCodes
{
    // 1xxx 机器人/物料
    /// <summary>1002 样品未检测到（视觉表面识别/选点未检测到样品）。</summary>
    public const int SampleNotDetected = 1002;

    /// <summary>1004 归档盒/废料位已满（计数达到容量：更换空盒后到生产监控点「已清空」，不阻止继续放置）。</summary>
    public const int ArchiveBoxFull = 1004;

    // 5xxx 数据与业务校验
    /// <summary>[Deprecated] 5003 样品入库校验失败（表单校验/编号或架位重复/厚度约束）。
    /// 填写类错误属用户输入问题，不再进错误链（仅 UI 提示，2026-11-20）；保留码段防复用。</summary>
    [Obsolete("填写类错误不再报警，勿再使用；保留码段防复用")]
    public const int SampleRegisterRejected = 5003;

    /// <summary>5004 样品入库写库失败（SQLite 约束/I/O）。</summary>
    public const int SampleInsertFailed = 5004;

    /// <summary>5005 样品删除失败（SQLite 约束/I/O）。</summary>
    public const int SampleDeleteFailed = 5005;

    /// <summary>5006 SCT 标样维护写库失败（测高登记/阈值调整/启用禁用）。</summary>
    public const int SctSampleMaintainFailed = 5006;

    /// <summary>5007 生产样状态回写失败（跳过生产置待分析等状态更新写库失败）。</summary>
    public const int ProductionStatusUpdateFailed = 5007;

    /// <summary>5008 SCT 样品启动自查异常（需测高/过薄禁用样品，启动后一次性扫描进报警面板）。</summary>
    public const int SctSampleStartupCheck = 5008;

    // 51xx SCT 策略引擎
    /// <summary>5101 标准样选择无可用样品（报警暂停分析）。</summary>
    public const int SctSettingSampleUnavailable = 5101;

    /// <summary>5102 检查样超差闭环重测耗尽（报警暂停自动模式）。</summary>
    public const int SctRecheckExhausted = 5102;

    /// <summary>5103 控样无匹配（合金无对应标样）。</summary>
    public const int SctTypeStdUnavailable = 5103;

    /// <summary>5104 测高后厚度低于最小厚度（报废更换报警）。</summary>
    public const int SctThicknessBelowMinimum = 5104;

    /// <summary>5105 任务类型与样品类型不匹配（混用未勾选时 ControlCheck 须 Control 样、TypeStandardize 须 TypeStd 样）。</summary>
    public const int SctTaskSampleTypeMismatch = 5105;

    // 4xxx 通信（PLC/GNR/铣床）
    /// <summary>4005 PLC 连接配置非法（appsettings.json "Plc" 节校验失败：端口/超时/重试越界，启动快速失败）。</summary>
    public const int PlcConnectionConfigInvalid = 4005;

    /// <summary>4006 PLC 连接/通信失败（汇川 Modbus TCP 建连异常/拒绝、心跳写、状态读或进料有料标志读失败——
    /// 进料标志读失败同一故障期只报一次，期间三维监控进料放料位按无料显示）。</summary>
    public const int PlcConnectFailed = 4006;

    /// <summary>4007 PLC 心跳连续失败超阈值（心跳位 MX1000.0 连续写失败达 HeartbeatLostThreshold，触发 HeartbeatLost 进安全状态评估）。</summary>
    public const int PlcHeartbeatLost = 4007;

    /// <summary>4008 机器人夹爪故障（夹爪动作后轮询反馈地址读到故障值——plc-addresses.json 的 GripperFeedback.FaultValue，默认 4；
    /// 设置页手动开/闭与机器人 GRAB_READE 夹紧握手同口径，夹紧反馈等待超时亦按本码报警）。</summary>
    public const int PlcGripperFault = 4008;

    /// <summary>4014 GNR 连接配置非法（appsettings.json "Gnr" 节校验失败：端口/超时/重试越界，启动快速失败）。</summary>
    public const int GnrConnectionConfigInvalid = 4014;

    /// <summary>4015 ABB 连接配置非法（appsettings.json "Abb" 节校验失败：端口/超时/重试越界，启动/保存快速失败）。</summary>
    public const int AbbConnectionConfigInvalid = 4015;

    /// <summary>4016 ABB 机器人通信失败（TCP 服务端监听/收发/JSON 解析异常）。</summary>
    public const int AbbRobotCommFailed = 4016;

    /// <summary>4010 GNR 连接失败（TCP 建连异常/拒绝）。</summary>
    public const int GnrConnectFailed = 4010;

    /// <summary>4011 GNR 请求超时或重试耗尽（单命令超时上限取集中配置，耗尽走报警链路）。</summary>
    public const int GnrRequestTimeout = 4011;

    /// <summary>4012 GNR 响应解析失败（非 JSON/JSON 结构不符/命令号不匹配）。</summary>
    public const int GnrResponseParseFailed = 4012;

    /// <summary>4013 GNR 命令被拒绝（响应 RESPONSE ≠ 1：拒绝/未知样品/未知方法/未知标样/错误）。</summary>
    public const int GnrCommandRejected = 4013;

    // 4xxx 视觉（海康 VM）
    /// <summary>4020 视觉连接失败（海康 VM 方案不可用/在线状态异常）。</summary>
    public const int VisionConnectFailed = 4020;

    /// <summary>4021 视觉请求超时或重试耗尽（表面识别/激发点规划单次执行超时上限取集中配置）。</summary>
    public const int VisionRequestTimeout = 4021;

    /// <summary>4022 视觉方案加载失败（海康 VM 方案文件缺失/加载异常）。</summary>
    public const int VisionSolutionLoadFailed = 4022;

    /// <summary>4023 视觉结果解析失败（识别/选点结果结构不符或无有效点位）。</summary>
    public const int VisionResultParseFailed = 4023;

    // 9xxx 系统/急停
    /// <summary>9001 急停（按钮/PLC 信号/通信中断升级）。</summary>
    public const int EmergencyStop = 9001;

    /// <summary>9002 未捕获异常兜底。</summary>
    public const int UnhandledException = 9002;

    /// <summary>9003 EzCad2 自动启动失败（进程启动失败/等待超时）。</summary>
    public const int EzCad2LaunchFailed = 9003;

    /// <summary>9004 EzCad2 掉线（进程退出：Exited 事件/兜底轮询检测；主动关机与工程切换期间不报）。</summary>
    public const int EzCad2Offline = 9004;
}
