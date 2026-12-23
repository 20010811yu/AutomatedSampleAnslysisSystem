using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace SpectroscopicAnalysis.Host.DeviceInterface;

/// <summary>
/// PLC 通信交互地址与发送数据表（单一来源：<see cref="AddressConfigFileName"/> 文件优先，缺失键/文件回退内置默认值）。
/// 现场变更：直接修改程序运行目录下的 plc-addresses.json 后重启程序，无需改代码重新编译——
/// 改地址改各键的 Address（或直接写字符串简写）；<b>向 PLC 发送的业务数据跟随在地址后侧</b>
/// （对象形式的数据字段，如相机灯 OnValue/OffValue、夹爪 OpenValue/CloseValue），同样只改文件。
/// 发送数据类型固定为 INT16（MB 区 INT，写入口径 IPlcMbInt16Access.WriteInt16Async）：
/// 文件中的数值须在 -32768..32767 内（数字或数字字符串均可），越界/非数字回退默认值。
/// 仅描述地址与内容语义，<b>不含任何具体数据值</b>。
/// 写入时机：<b>不在本阶段调用</b>——当前 Stub 网关未连真实 PLC；待 Modbus 真实现与实际 PLC
/// 连接成功后，由网关的连接成功回调调用 <see cref="WriteCsv"/>，在 PLC 日志目录
/// （logs\plc\）自动生成/更新「地址数据表.csv」（UTF-8 带 BOM，Excel 直接可读，反映当前生效地址与发送数据）。
/// </summary>
public static class PlcAddressTable
{
    // ===== 内置默认地址（plc-addresses.json 对应键缺失或留空时回退使用）=====
    private const string DefaultCommand = "命令寄存器 4xxxx（待现场确认）";
    private const string DefaultStatus = "状态寄存器 4xxxx（待现场确认）";
    private const string DefaultSafety = "MX1000.1";
    private const string DefaultHeartbeat = "MX1000.0";
    private const string DefaultCameraLight = "MB3008";
    private const string DefaultGripperCommand = "MB3003";
    private const string DefaultGripperFeedback = "MB3012";

    // ===== 内置默认发送数据（INT16；文件中对应数据字段缺失/非法时回退使用）=====
    private const short DefaultCameraLightOnValue = 1;
    private const short DefaultCameraLightOffValue = 0;
    private const short DefaultGripperOpenValue = 4;
    private const short DefaultGripperCloseValue = 5;

    /// <summary>PLC 地址配置文件名（位于程序运行目录；修改后重启程序生效）。</summary>
    public const string AddressConfigFileName = "plc-addresses.json";

    /// <summary>循环任务/测高命令寄存器（纯地址供解析器消费；说明文字仅在 Entries 条目中，待现场确认）。</summary>
    public static string AddrCommand { get; private set; } = DefaultCommand;
    /// <summary>任务状态/样品编号/测得厚度寄存器（纯地址供解析器消费；说明文字仅在 Entries 条目中，待现场确认）。</summary>
    public static string AddrStatus { get; private set; } = DefaultStatus;
    /// <summary>系统状态位（汇川 MX 位地址），1=系统正常。</summary>
    public static string AddrSafety { get; private set; } = DefaultSafety;
    /// <summary>心跳位（汇川 MX 位地址），上位机每周期翻转。</summary>
    public static string AddrHeartbeat { get; private set; } = DefaultHeartbeat;
    /// <summary>相机灯控制位：INT16，写 <see cref="CameraLightOnValue"/>=亮 / <see cref="CameraLightOffValue"/>=灭（设置页手动按钮）。</summary>
    public static string AddrCameraLight { get; private set; } = DefaultCameraLight;
    /// <summary>机器人夹爪控制：INT16，写 <see cref="GripperOpenValue"/>=开 / <see cref="GripperCloseValue"/>=闭（设置页手动按钮，地址由输入框填写，默认取本值）。</summary>
    public static string AddrGripperCommand { get; private set; } = DefaultGripperCommand;
    /// <summary>夹爪反馈：INT 类型，读到 2 表示夹爪到位，读到 4 表示夹爪故障（设置页开/闭后轮询，只读；故障走报警 4008）。</summary>
    public static string AddrGripperFeedback { get; private set; } = DefaultGripperFeedback;

    /// <summary>相机灯「开」写入值（INT16，写往相机灯地址；文件 CameraLight.OnValue 可改）。</summary>
    public static short CameraLightOnValue { get; private set; } = DefaultCameraLightOnValue;
    /// <summary>相机灯「关」写入值（INT16，写往相机灯地址；文件 CameraLight.OffValue 可改）。</summary>
    public static short CameraLightOffValue { get; private set; } = DefaultCameraLightOffValue;
    /// <summary>夹爪「开」写入值（INT16，写往夹爪控制地址；文件 GripperCommand.OpenValue 可改）。</summary>
    public static short GripperOpenValue { get; private set; } = DefaultGripperOpenValue;
    /// <summary>夹爪「闭」写入值（INT16，写往夹爪控制地址；文件 GripperCommand.CloseValue 可改）。</summary>
    public static short GripperCloseValue { get; private set; } = DefaultGripperCloseValue;

    static PlcAddressTable() => Load(Path.Combine(AppContext.BaseDirectory, AddressConfigFileName));

    /// <summary>重新加载程序运行目录下的默认地址文件（一般无需调用：地址在进程启动时加载一次，改文件后重启程序生效）。</summary>
    public static void LoadDefaultFile() => Load(Path.Combine(AppContext.BaseDirectory, AddressConfigFileName));

    /// <summary>
    /// 从指定 JSON 文件加载地址与发送数据覆盖：键/字段缺失、留空、非法或文件不存在、解析失败一律回退内置默认值
    /// （不抛异常，保证启动不被配置问题阻断；键名与字段名大小写不敏感，未知键/字段忽略）。支持 // 行注释。
    /// </summary>
    /// <param name="filePath">地址文件路径；文件不存在时仅恢复默认值。</param>
    public static void Load(string filePath)
    {
        ResetDefaults();
        try
        {
            if (!File.Exists(filePath))
            {
                return;
            }

            Apply(ParseConfig(File.ReadAllText(filePath)));
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            ResetDefaults(); // 文件损坏/读取失败：整体回退默认值，地址错误在首次通信时暴露
        }
    }

    /// <summary>
    /// 解析地址文件文本（纯函数，不改动当前生效值；供 <see cref="Load"/> 与单元测试使用）。
    /// 条目支持两种写法：字符串（仅地址）或对象（"Address" + 发送数据字段，数据须为 INT16 范围整数）。
    /// </summary>
    /// <exception cref="JsonException">文本不是合法 JSON。</exception>
    public static PlcAddressConfig ParseConfig(string jsonText)
    {
        using var doc = JsonDocument.Parse(jsonText, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip, // 现场可在文件中加注释说明
            AllowTrailingCommas = true,
        });

        string? command = null, status = null, safety = null, heartbeat = null;
        string? cameraLight = null, gripperCommand = null, gripperFeedback = null;
        short? cameraLightOn = null, cameraLightOff = null, gripperOpen = null, gripperClose = null;

        foreach (var property in doc.RootElement.EnumerateObject())
        {
            var key = property.Name.Trim();
            string? address = null;
            var data = property.Value;
            if (property.Value.ValueKind == JsonValueKind.String)
            {
                address = property.Value.GetString()?.Trim();
            }
            else if (property.Value.ValueKind == JsonValueKind.Object)
            {
                // 发送数据跟随地址：对象形式，Address 后跟数据字段
                address = GetStringProperty(data, "Address");
            }
            else
            {
                continue; // 其它 JSON 类型忽略（保持默认）
            }

            if (string.IsNullOrEmpty(address))
            {
                continue; // 留空 = 保持默认
            }

            if (key.Equals("Command", StringComparison.OrdinalIgnoreCase)) command = address;
            else if (key.Equals("Status", StringComparison.OrdinalIgnoreCase)) status = address;
            else if (key.Equals("Safety", StringComparison.OrdinalIgnoreCase)) safety = address;
            else if (key.Equals("Heartbeat", StringComparison.OrdinalIgnoreCase)) heartbeat = address;
            else if (key.Equals("CameraLight", StringComparison.OrdinalIgnoreCase))
            {
                cameraLight = address;
                cameraLightOn = GetInt16Property(data, "OnValue");
                cameraLightOff = GetInt16Property(data, "OffValue");
            }
            else if (key.Equals("GripperCommand", StringComparison.OrdinalIgnoreCase))
            {
                gripperCommand = address;
                gripperOpen = GetInt16Property(data, "OpenValue");
                gripperClose = GetInt16Property(data, "CloseValue");
            }
            else if (key.Equals("GripperFeedback", StringComparison.OrdinalIgnoreCase)) gripperFeedback = address;
        }

        return new PlcAddressConfig
        {
            Command = command,
            Status = status,
            Safety = safety,
            Heartbeat = heartbeat,
            CameraLight = cameraLight,
            CameraLightOnValue = cameraLightOn,
            CameraLightOffValue = cameraLightOff,
            GripperCommand = gripperCommand,
            GripperOpenValue = gripperOpen,
            GripperCloseValue = gripperClose,
            GripperFeedback = gripperFeedback,
        };
    }

    /// <summary>将解析结果应用到当前生效值（null 字段 = 未指定，保持当前值不覆盖）。</summary>
    private static void Apply(PlcAddressConfig config)
    {
        if (!string.IsNullOrEmpty(config.Command)) AddrCommand = config.Command;
        if (!string.IsNullOrEmpty(config.Status)) AddrStatus = config.Status;
        if (!string.IsNullOrEmpty(config.Safety)) AddrSafety = config.Safety;
        if (!string.IsNullOrEmpty(config.Heartbeat)) AddrHeartbeat = config.Heartbeat;
        if (!string.IsNullOrEmpty(config.CameraLight)) AddrCameraLight = config.CameraLight;
        if (!string.IsNullOrEmpty(config.GripperCommand)) AddrGripperCommand = config.GripperCommand;
        if (!string.IsNullOrEmpty(config.GripperFeedback)) AddrGripperFeedback = config.GripperFeedback;
        if (config.CameraLightOnValue is { } onValue) CameraLightOnValue = onValue;
        if (config.CameraLightOffValue is { } offValue) CameraLightOffValue = offValue;
        if (config.GripperOpenValue is { } openValue) GripperOpenValue = openValue;
        if (config.GripperCloseValue is { } closeValue) GripperCloseValue = closeValue;
    }

    /// <summary>恢复全部内置默认地址与发送数据。</summary>
    private static void ResetDefaults()
    {
        AddrCommand = DefaultCommand;
        AddrStatus = DefaultStatus;
        AddrSafety = DefaultSafety;
        AddrHeartbeat = DefaultHeartbeat;
        AddrCameraLight = DefaultCameraLight;
        AddrGripperCommand = DefaultGripperCommand;
        AddrGripperFeedback = DefaultGripperFeedback;
        CameraLightOnValue = DefaultCameraLightOnValue;
        CameraLightOffValue = DefaultCameraLightOffValue;
        GripperOpenValue = DefaultGripperOpenValue;
        GripperCloseValue = DefaultGripperCloseValue;
    }

    /// <summary>从对象条目读字符串属性（属性名大小写不敏感；非字符串/不存在返回 null）。</summary>
    private static string? GetStringProperty(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Trim().Equals(name, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.String)
            {
                return property.Value.GetString()?.Trim();
            }
        }

        return null;
    }

    /// <summary>
    /// 从对象条目读 INT16 数据属性（属性名大小写不敏感）。类型约束：JSON 数字经 64 位整数解析后须落在
    /// -32768..32767；数字字符串按不变文化解析同校验；越界/非数字/非对象条目一律返回 null（= 保持默认）。
    /// </summary>
    private static short? GetInt16Property(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (!property.Name.Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return property.Value.ValueKind switch
            {
                JsonValueKind.Number => property.Value.TryGetInt64(out var number)
                    && number is >= short.MinValue and <= short.MaxValue ? (short)number : null,
                JsonValueKind.String => short.TryParse(property.Value.GetString()?.Trim(),
                    NumberStyles.Integer, CultureInfo.InvariantCulture, out var text) ? text : null,
                _ => null,
            };
        }

        return null;
    }

    /// <summary>生成目标文件名（位于 PLC 日志目录 logs\plc\ 下）。</summary>
    private const string CsvFileName = "地址数据表.csv";

    /// <summary>
    /// 地址交互条目注册表：每个交互点的当前生效地址、方向（发送/接收）、数据内容说明（发送条目含当前生效写入值）。
    /// 上位机→PLC 写为「发送」，PLC→上位机 读为「接收」。每次访问按当前值重建（反映文件覆盖）。
    /// </summary>
    public static IReadOnlyList<(string Address, string Direction, string Description)> Entries =>
    [
        (AddrCommand, PlcCommDirection.Send, "循环任务下发：命令字(1生产/2标准化/3检查样)+样品编号+抓取高度"),
        (AddrCommand, PlcCommDirection.Send, "测高指令：命令字+样品编号"),
        (AddrStatus, PlcCommDirection.Receive, "任务状态轮询：任务状态/样品编号/测得厚度"),
        (AddrSafety, PlcCommDirection.Receive, $"系统状态位轮询：{AddrSafety}（1 为系统正常，汇川 MX 线圈区，功能码 01）"),
        (AddrHeartbeat, PlcCommDirection.Send, $"心跳位翻转：{AddrHeartbeat}，上位机每周期翻转一次（功能码 05），PLC 监测上位机存活"),
        (AddrCameraLight, PlcCommDirection.Send, $"相机灯控制：{AddrCameraLight} INT16，写 {CameraLightOnValue} 亮 / {CameraLightOffValue} 灭（设置页手动按钮，功能码 06）"),
        (AddrGripperCommand, PlcCommDirection.Send, $"机器人夹爪控制：{AddrGripperCommand} INT16，写 {GripperOpenValue} 开 / {GripperCloseValue} 闭（设置页手动按钮，地址由输入框填写，功能码 06）"),
        (AddrGripperFeedback, PlcCommDirection.Receive, $"机器人夹爪反馈：{AddrGripperFeedback} INT，读到 2 表示夹爪到位，读到 4 表示夹爪故障并报警（设置页点击夹爪开/闭后轮询，只读，功能码 03）"),
    ];

    /// <summary>
    /// 在 PLC 日志目录下生成/覆盖地址数据表 CSV。由 Modbus 真实现网关在连接成功时调用，
    /// 表格内容随当前生效地址与发送数据（含 plc-addresses.json 覆盖）自动同步。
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
        File.WriteAllText(Path.Combine(plcLogDir, CsvFileName), sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }
}

/// <summary>plc-addresses.json 解析结果（null = 文件未指定，应用时保持当前/默认值）。地址字段为字符串，发送数据字段已按 INT16 校验。</summary>
public sealed record PlcAddressConfig
{
    public string? Command { get; init; }
    public string? Status { get; init; }
    public string? Safety { get; init; }
    public string? Heartbeat { get; init; }
    public string? CameraLight { get; init; }
    public short? CameraLightOnValue { get; init; }
    public short? CameraLightOffValue { get; init; }
    public string? GripperCommand { get; init; }
    public short? GripperOpenValue { get; init; }
    public short? GripperCloseValue { get; init; }
    public string? GripperFeedback { get; init; }
}
