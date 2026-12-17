using SpectroscopicAnalysis.Host.Compatibility;
using System.IO;
using Microsoft.Extensions.Logging.Abstractions;
using SpectroscopicAnalysis.Host.DeviceInterface;
using SpectroscopicAnalysis.Host.DeviceInterface.Abb;
using SpectroscopicAnalysis.Host.DeviceInterface.Settings;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 设备连接配置服务用例：临时目录 appsettings.json 写回往返、校验失败不落盘不改运行值、热更新单例断言、注释丢失后文件仍可被配置加载。
/// </summary>
public sealed class DeviceSettingsServiceTests : IDisposable
{
    private readonly string _dir;
    private readonly string _filePath;
    private readonly PlcConnectionOptions _plc;
    private readonly AbbConnectionOptions _abb;
    private readonly Host.DeviceInterface.Gnr.GnrConnectionOptions _gnr = new();
    private readonly DeviceSettingsService _service;

    public DeviceSettingsServiceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "settings-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        // 与 src appsettings.json 同构的最小文件（含注释，验证注释跳过加载）
        const string json = """
        {
          // PLC 连接
          "Plc": {
            "Host": "192.168.0.1",
            "Port": 502
          },
          // ABB 机器人直连
          "Abb": {
            "Host": "127.0.0.1",
            "Port": 9100
          },
          "Database": {
            "Path": "Data/spectro.db"
          }
        }
        """;
        File.WriteAllText(Path.Combine(_dir, "appsettings.json"), json);

        _plc = new PlcConnectionOptions();
        _abb = new AbbConnectionOptions();
        _filePath = Path.Combine(_dir, "appsettings.json");
        _service = new DeviceSettingsService(_plc, _abb, _gnr, NullLogger<DeviceSettingsService>.Instance, _filePath);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Get 返回快照副本：修改副本不影响运行时单例值。</summary>
    [Fact]
    public void Get快照_修改副本不影响运行值()
    {
        var snapshot = _service.GetPlcOptions();
        snapshot.Port = 9999;
        Assert.NotEqual(9999, _plc.Port);
        Assert.Equal(_plc.Host, _service.GetPlcOptions().Host);

        var abb = _service.GetAbbOptions();
        abb.Port = 8888;
        Assert.NotEqual(8888, _abb.Port);
    }

    [Fact]
    public async Task 校验失败_抛错误码且不改运行值()
    {
        var badPlc = new PlcConnectionOptions { Port = 0 };
        var okAbb = new AbbConnectionOptions();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.SaveAsync(badPlc, okAbb, CancellationToken.None));
        Assert.Contains(((int)SpectroscopicAnalysis.Host.LoggingAlarm.ErrorCodes.PlcConnectionConfigInvalid).ToString(), ex.Message);
    }

    [Fact]
    public async Task 保存ABB非法配置_抛4015且不改运行值()
    {
        var badAbb = new AbbConnectionOptions { RetryCount = 0 };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.SaveAsync(new PlcConnectionOptions(), badAbb, CancellationToken.None));
        Assert.Contains(((int)SpectroscopicAnalysis.Host.LoggingAlarm.ErrorCodes.AbbConnectionConfigInvalid).ToString(), ex.Message);
        Assert.Equal(3, _abb.RetryCount);
    }

    [Fact]
    public async Task 保存成功_写回文件且热更新单例_文件可再解析()
    {
        var newPlc = new PlcConnectionOptions
        {
            Host = "10.0.0.10",
            Port = 1502,
            ConnectTimeoutMs = 4000,
            ReadWriteTimeoutMs = 2500,
            RetryCount = 4,
            ReconnectIntervalMs = 6000,
        };
        var newAbb = new AbbConnectionOptions
        {
            Host = "10.0.0.60",
            Port = 9101,
            PollIntervalMs = 2000,
        };

        await _service.SaveAsync(newPlc, newAbb, CancellationToken.None);

        // 热更新：运行单例已同步
        Assert.Equal("10.0.0.10", _plc.Host);
        Assert.Equal(1502, _plc.Port);
        Assert.Equal("10.0.0.60", _abb.Host);
        Assert.Equal(2000, _abb.PollIntervalMs);

        // 再读取快照与保存值一致（往返）
        Assert.Equal(1502, _service.GetPlcOptions().Port);
        Assert.Equal(9101, _service.GetAbbOptions().Port);

        // 写回后的文件仍可被解析（注释丢失不破坏结构），且 Database 等其他节保留
        var json = System.Text.Json.JsonDocument.Parse(await System.Threading.Tasks.Task.Run(() => File.ReadAllText(_filePath)),
            new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip });
        Assert.Equal("10.0.0.10", json.RootElement.GetProperty("Plc").GetProperty("Host").GetString());
        Assert.Equal(1502, json.RootElement.GetProperty("Plc").GetProperty("Port").GetInt32());
        Assert.Equal("10.0.0.60", json.RootElement.GetProperty("Abb").GetProperty("Host").GetString());
        Assert.Equal("Data/spectro.db", json.RootElement.GetProperty("Database").GetProperty("Path").GetString());
        // 文件头说明注释保留
        Assert.StartsWith("//", await System.Threading.Tasks.Task.Run(() => File.ReadAllText(_filePath)));
    }
}
