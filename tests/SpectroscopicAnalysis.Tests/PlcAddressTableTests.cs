using SpectroscopicAnalysis.Host.Compatibility;
using System.IO;
using SpectroscopicAnalysis.Host.DeviceInterface;
using Xunit;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// PLC 地址数据表测试：CSV 生成（表头/行数/不含具体数据值）、注册表与网关地址常量一致性、
/// plc-addresses.json 加载（覆盖生效 / 留空与缺失回退默认 / 损坏文件不中断）。
/// 覆盖类测试只改 Command/Status/Heartbeat 键并均在 finally 恢复默认：这三项无其它并行测试类消费，避免静态状态竞态。
/// </summary>
public class PlcAddressTableTests
{
    /// <summary>生成一个不存在的临时文件路径（用于触发「文件不存在→恢复默认」分支）。</summary>
    private static string MissingFilePath() => Path.Combine(Path.GetTempPath(), $"plc-addr-missing-{Guid.NewGuid():N}.json");
    [Fact]
    public void WriteCsv_生成表头与全部条目行()
    {
        var dir = Path.Combine(Path.GetTempPath(), "plc-addr-table-tests", Guid.NewGuid().ToString("N"));
        try
        {
            PlcAddressTable.WriteCsv(dir);

            var path = Path.Combine(dir, "地址数据表.csv");
            Assert.True(File.Exists(path));
            var lines = File.ReadAllLines(path);
            // 表头 + 交互点（命令×2 / 状态 / 安全 / 心跳 / 相机灯 / 夹爪控制 / 夹爪反馈）
            Assert.Equal("PLC地址,方向,数据内容说明", lines[0]);
            Assert.Equal(PlcAddressTable.Entries.Count + 1, lines.Length);
            // 每条数据行均为三列：地址,方向(发送/接收),说明
            Assert.All(lines.Skip(1).ToArray(), l =>
            {
                var cols = l.Split(',');
                Assert.Equal(3, cols.Length);
                Assert.Contains(cols[1], new[] { PlcCommDirection.Send, PlcCommDirection.Receive });
            });
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Entries_只含地址方向与说明_不含具体数据值()
    {
        Assert.All(PlcAddressTable.Entries, e =>
        {
            Assert.False(string.IsNullOrWhiteSpace(e.Address));
            Assert.Contains(e.Direction, new[] { PlcCommDirection.Send, PlcCommDirection.Receive });
            Assert.False(string.IsNullOrWhiteSpace(e.Description));
            // 等号赋值是具体数据值的特征（表格只描述语义，不落数据）
            Assert.DoesNotContain("=", e.Description);
        });
    }

    [Fact]
    public void Entries_地址与网关使用的寄存器一致()
    {
        var addresses = Entries().Select(e => e.Address).ToHashSet();
        Assert.Equal(new[]
        {
            PlcAddressTable.AddrCommand, PlcAddressTable.AddrStatus,
            PlcAddressTable.AddrSafety, PlcAddressTable.AddrHeartbeat,
            PlcAddressTable.AddrCameraLight,
            PlcAddressTable.AddrGripperCommand, PlcAddressTable.AddrGripperFeedback,
        }.ToHashSet(), addresses);
        // 网关日志埋点引用的常量必须来自同一单一来源
        Assert.Equal("命令寄存器 4xxxx（待现场确认）", PlcAddressTable.AddrCommand);
        // 汇川真实地址：心跳位与系统状态位（纯地址，供解析器消费）
        Assert.Equal("MX1000.0", PlcAddressTable.AddrHeartbeat);
        Assert.Equal("MX1000.1", PlcAddressTable.AddrSafety);
        // 相机灯控制位（设置页手动开/关）
        Assert.Equal("MB3008", PlcAddressTable.AddrCameraLight); // 相机灯控制位已迁移到 MB 区（INT，1=亮/0=灭）
        // 机器人夹爪（设置页手动开/闭 + 反馈监听）：现场地址 MB3003 指令 / MB3012 反馈
        Assert.Equal("MB3003", PlcAddressTable.AddrGripperCommand);
        Assert.Equal("MB3012", PlcAddressTable.AddrGripperFeedback);
        // 发送数据默认值（INT16）：相机灯开/关、夹爪开/闭（plc-addresses.json 对应数据字段可覆盖）
        Assert.Equal((short)1, PlcAddressTable.CameraLightOnValue);
        Assert.Equal((short)0, PlcAddressTable.CameraLightOffValue);
        Assert.Equal((short)4, PlcAddressTable.GripperOpenValue);
        Assert.Equal((short)5, PlcAddressTable.GripperCloseValue);
        Assert.DoesNotContain("（", PlcAddressTable.AddrHeartbeat);
    }

    [Fact]
    public void Load_文件覆盖地址生效并体现在Entries()
    {
        var path = Path.Combine(Path.GetTempPath(), $"plc-addr-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """
            {
              // 行注释应被允许
              "Command": "MW9000",
              "Status": "MW9002",
            }
            """);
        var cameraLightBefore = PlcAddressTable.AddrCameraLight;
        try
        {
            PlcAddressTable.Load(path);

            Assert.Equal("MW9000", PlcAddressTable.AddrCommand);
            Assert.Equal("MW9002", PlcAddressTable.AddrStatus);
            Assert.Equal(cameraLightBefore, PlcAddressTable.AddrCameraLight); // 未覆盖的键保持原值
            Assert.Contains(PlcAddressTable.Entries, e => e.Address == "MW9000"); // Entries 反映当前生效地址
        }
        finally
        {
            File.Delete(path);
            PlcAddressTable.Load(MissingFilePath()); // 文件不存在 → 整体恢复内置默认
        }

        Assert.Equal("命令寄存器 4xxxx（待现场确认）", PlcAddressTable.AddrCommand);
        Assert.Equal("状态寄存器 4xxxx（待现场确认）", PlcAddressTable.AddrStatus);
    }

    [Fact]
    public void Load_留白键回退默认_键名大小写不敏感()
    {
        var path = Path.Combine(Path.GetTempPath(), $"plc-addr-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """
            {
              "cOmMaNd": "   ",
              "HEARTBEAT": "MX2000.0"
            }
            """);
        try
        {
            PlcAddressTable.Load(path);

            Assert.Equal("命令寄存器 4xxxx（待现场确认）", PlcAddressTable.AddrCommand); // 纯空白 = 默认
            Assert.Equal("MX2000.0", PlcAddressTable.AddrHeartbeat); // 键名大小写不敏感
        }
        finally
        {
            File.Delete(path);
            PlcAddressTable.Load(MissingFilePath());
        }

        Assert.Equal("MX1000.0", PlcAddressTable.AddrHeartbeat);
    }

    [Fact]
    public void Load_文件损坏不抛异常并整体回退默认()
    {
        var path = Path.Combine(Path.GetTempPath(), $"plc-addr-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "{ 这不是合法 JSON +++");
        try
        {
            PlcAddressTable.Load(path);

            Assert.Equal("MX1000.0", PlcAddressTable.AddrHeartbeat); // 解析失败 → 内置默认，不中断启动
        }
        finally
        {
            File.Delete(path);
            PlcAddressTable.Load(MissingFilePath());
        }
    }

    [Fact]
    public void ParseConfig_发送数据跟随地址_对象形式解析地址与INT16数据()
    {
        var config = PlcAddressTable.ParseConfig("""
            {
              "CameraLight": { "Address": "MB3018", "OnValue": 9, "OffValue": -1 },
              "GripperCommand": { "Address": "MB3020", "OpenValue": 7, "CloseValue": 8 },
              "GripperFeedback": "MB3022"
            }
            """);

        Assert.Equal("MB3018", config.CameraLight);
        Assert.Equal((short)9, config.CameraLightOnValue);
        Assert.Equal((short)-1, config.CameraLightOffValue);
        Assert.Equal("MB3020", config.GripperCommand);
        Assert.Equal((short)7, config.GripperOpenValue);
        Assert.Equal((short)8, config.GripperCloseValue);
        Assert.Equal("MB3022", config.GripperFeedback); // 字符串简写：仅地址
    }

    [Fact]
    public void ParseConfig_字符串简写仅改地址_发送数据保持默认()
    {
        var config = PlcAddressTable.ParseConfig("""{ "CameraLight": "MB3018", "GripperCommand": "MB3020" }""");

        Assert.Equal("MB3018", config.CameraLight);
        Assert.Null(config.CameraLightOnValue); // 未指定数据字段 = null = 应用时保持默认值
        Assert.Null(config.CameraLightOffValue);
        Assert.Equal("MB3020", config.GripperCommand);
        Assert.Null(config.GripperOpenValue);
        Assert.Null(config.GripperCloseValue);
    }

    [Fact]
    public void ParseConfig_发送数据类型约束_越界与非数字回退默认()
    {
        var config = PlcAddressTable.ParseConfig("""
            {
              "CameraLight": { "Address": "MB3018", "OnValue": 40000, "OffValue": "abc" },
              "GripperCommand": { "Address": "MB3020", "OpenValue": "6", "CloseValue": 3.5 }
            }
            """);

        // INT16 上界 32767：40000 越界、3.5 非整数、"abc" 非数字 → null（应用时保持默认）
        Assert.Null(config.CameraLightOnValue);
        Assert.Null(config.CameraLightOffValue);
        Assert.Null(config.GripperCloseValue);
        Assert.Equal((short)6, config.GripperOpenValue); // 数字字符串 "6" 按不变文化解析为 6
    }

    private static IReadOnlyList<(string Address, string Direction, string Description)> Entries() =>
        PlcAddressTable.Entries;
}
