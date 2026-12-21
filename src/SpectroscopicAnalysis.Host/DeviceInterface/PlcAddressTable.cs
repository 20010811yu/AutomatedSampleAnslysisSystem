using System.IO;
using System.Text;

namespace SpectroscopicAnalysis.Host.DeviceInterface;

/// <summary>
/// PLC 通信交互地址数据表（单一来源：寄存器地址常量 + 各地址收发方向与数据内容说明）。
/// 仅描述地址与内容语义，<b>不含任何具体数据值</b>。
/// 写入时机：<b>不在本阶段调用</b>——当前 Stub 网关未连真实 PLC；待 Modbus 真实现与实际 PLC
/// 连接成功后，由网关的连接成功回调调用 <see cref="WriteCsv"/>，在 PLC 日志目录
/// （logs\plc\）自动生成/更新「地址数据表.csv」（UTF-8 带 BOM，Excel 直接可读）。
/// </summary>
public static class PlcAddressTable
{
    /// <summary>逻辑寄存器地址（汇川 MX 位地址，纯地址供解析器消费；说明文字仅在 Entries 条目中）。</summary>
    public const string AddrCommand = "命令寄存器 4xxxx（待现场确认）";
    public const string AddrStatus = "状态寄存器 4xxxx（待现场确认）";
    public const string AddrSafety = "MX1000.1"; // 系统状态位，1=系统正常
    public const string AddrHeartbeat = "MX1000.0"; // 心跳位
    public const string AddrCameraLight = "MB3001"; // 相机灯控制位：INT 类型，写 1=亮 / 0=灭（设置页手动按钮，协议寄存器=MB÷2=1500）
    public const string AddrGripperCommand = "MB3003"; // 机器人夹爪控制：INT 类型，写 4=开 / 5=闭（设置页手动按钮，地址由输入框填写，现场使用 MB3003）
    public const string AddrGripperFeedback = "MB3004"; // 夹爪反馈：INT 类型，读到 2 表示夹爪到位，读到 4 表示夹爪故障（设置页开/闭后轮询，只读；故障走报警 4008）

    /// <summary>生成目标文件名（位于 PLC 日志目录 logs\plc\ 下）。</summary>
    private const string FileName = "地址数据表.csv";

    /// <summary>
    /// 地址交互条目注册表：每个交互点的地址、方向（发送/接收）、数据内容说明。
    /// 上位机→PLC 写为「发送」，PLC→上位机 读为「接收」。
    /// </summary>
    public static IReadOnlyList<(string Address, string Direction, string Description)> Entries { get; } =
    [
        (AddrCommand, PlcCommDirection.Send, "循环任务下发：命令字(1生产/2标准化/3检查样)+样品编号+抓取高度"),
        (AddrCommand, PlcCommDirection.Send, "测高指令：命令字+样品编号"),
        (AddrStatus, PlcCommDirection.Receive, "任务状态轮询：任务状态/样品编号/测得厚度"),
        (AddrSafety, PlcCommDirection.Receive, "系统状态位轮询：MX1000.1（1 为系统正常，汇川 MX 线圈区，功能码 01）"),
        (AddrHeartbeat, PlcCommDirection.Send, "心跳位翻转：MX1000.0，上位机每周期翻转一次（功能码 05），PLC 监测上位机存活"),
        (AddrCameraLight, PlcCommDirection.Send, "相机灯控制：MB3001 INT，写 1 亮 / 0 灭（设置页手动按钮，功能码 06）"),
        (AddrGripperCommand, PlcCommDirection.Send, "机器人夹爪控制：MB3003 INT，写 4 开 / 5 闭（设置页手动按钮，地址由输入框填写，功能码 06）"),
        (AddrGripperFeedback, PlcCommDirection.Receive, "机器人夹爪反馈：MB3004 INT，读到 2 表示夹爪到位，读到 4 表示夹爪故障并报警（设置页点击夹爪开/闭后轮询，只读，功能码 03）"),
    ];

    /// <summary>
    /// 在 PLC 日志目录下生成/覆盖地址数据表 CSV。由 Modbus 真实现网关在连接成功时调用，
    /// 表格内容随地址常量更新而自动同步。
    /// </summary>
    /// <param name="plcLogDir">PLC 日志目录（logs\plc\），不存在则自动创建。</param>
    public static void WriteCsv(string plcLogDir)
    {
        Directory.CreateDirectory(plcLogDir);
        var sb = new StringBuilder();
        sb.AppendLine("PLC地址,方向,数据内容说明");
        foreach (var entry in Entries)
        {
            sb.Append(entry.Address).Append(',')
              .Append(entry.Direction).Append(',')
              .AppendLine(entry.Description);
        }
        // UTF-8 带 BOM：保证 Excel 直接打开中文不乱码
        File.WriteAllText(Path.Combine(plcLogDir, FileName), sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }
}
