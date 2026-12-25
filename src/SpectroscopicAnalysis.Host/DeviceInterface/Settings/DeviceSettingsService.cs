using System.Threading.Tasks;
using SpectroscopicAnalysis.Host.Compatibility;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace SpectroscopicAnalysis.Host.DeviceInterface.Settings;

/// <summary>
/// 设备连接配置读写实现：appsettings.json "Plc"/"Abb" 节的校验、持久化与运行时热更新。
/// 写回策略：JsonNode 解析（跳过注释）→ 更新目标节 → 重写文件并保留文件头说明注释（行内注释会丢失，文件头已说明各字段含义见 Options 类注释）。
/// </summary>
public sealed class DeviceSettingsService : IDeviceSettingsService
{
    /// <summary>appsettings.json 文件路径（与 Generic Host 内容根一致：应用基目录）。</summary>
    private readonly string _filePath;

    private readonly PlcConnectionOptions _plcOptions;
    private readonly Abb.AbbConnectionOptions _abbOptions;
    private readonly Gnr.GnrConnectionOptions _gnrOptions;
    private readonly ILogger<DeviceSettingsService> _logger;

    /// <summary>写回时保留的文件头说明注释（原文两行，行内注释丢失后仍能指路 Options 类）。</summary>
    private const string HeaderComment =
        "// 说明：本文件由 Microsoft.Extensions.Configuration 加载，支持 // 行注释与 /* */ 块注释（加载器自动跳过）。\n" +
        "// 各节属性含义见对应 Options 类中文注释；修改后重启程序生效（设置页保存的配置即时热更新）。";

    /// <summary>读写互斥（保存与未来并发读的竞争防护）。</summary>
    private readonly SemaphoreSlim _ioGate = new(1, 1);

    public DeviceSettingsService(PlcConnectionOptions plcOptions,
        Abb.AbbConnectionOptions abbOptions, Gnr.GnrConnectionOptions gnrOptions,
        ILogger<DeviceSettingsService> logger, string? filePath = null)
    {
        _plcOptions = plcOptions;
        _abbOptions = abbOptions;
        _gnrOptions = gnrOptions;
        _logger = logger;
        // 缺省为应用基目录下的 appsettings.json（与 Generic Host 内容根一致）；测试可注入临时路径
        _filePath = filePath ?? Path.Combine(AppContext.BaseDirectory, "appsettings.json");
    }

    /// <inheritdoc />
    public PlcConnectionOptions GetPlcOptions() => ClonePlc(_plcOptions);

    /// <inheritdoc />
    public Abb.AbbConnectionOptions GetAbbOptions() => CloneAbb(_abbOptions);

    /// <inheritdoc />
    public Gnr.GnrConnectionOptions GetGnrOptions() => CloneGnr(_gnrOptions);

    /// <inheritdoc />
    public async Task SaveGnrAsync(Gnr.GnrConnectionOptions gnr, CancellationToken ct)
    {
        // 先校验（不通过直接抛错误码异常，不落盘、不热更新）
        gnr.Validate();

        await _ioGate.WaitAsync(ct);
        try
        {
            await SaveGnrCoreAsync(gnr, ct);
            // 文件落盘成功后热更新运行时单例（POCO 可变属性逐项赋值，全链即时生效）
            CopyGnr(gnr, _gnrOptions);
            _logger.LogInformation("GNR 光谱仪连接配置已保存并热更新（{Host}:{Port}）", gnr.Host, gnr.Port);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(PlcConnectionOptions plc, Abb.AbbConnectionOptions abb, CancellationToken ct)
    {
        // 先校验（不通过直接抛错误码异常，不落盘、不热更新）
        plc.Validate();
        abb.Validate();

        await _ioGate.WaitAsync(ct);
        try
        {
            await SaveCoreAsync(plc, abb, ct);
            // 文件落盘成功后热更新运行时单例（POCO 可变属性逐项赋值，全链即时生效）
            CopyPlc(plc, _plcOptions);
            CopyAbb(abb, _abbOptions);
            _logger.LogInformation("设备连接配置已保存并热更新（PLC {PlcHost}:{PlcPort}，ABB {AbbHost}:{AbbPort}）",
                plc.Host, plc.Port, abb.Host, abb.Port);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    /// <summary>解析当前文件 → 更新 Gnr 节 → 原子写回（与 PLC/Abb 写回同策略）。</summary>
    private async Task SaveGnrCoreAsync(Gnr.GnrConnectionOptions gnr, CancellationToken ct)
    {
        var parseOptions = new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        string text;
        //（读入内存后立即关闭句柄——后续替换目标文件时句柄若未释放会锁住旧文件）
        using (var stream = File.OpenRead(_filePath))
        using (var reader = new StreamReader(stream))
        {
            text = await reader.ReadToEndAsync().WithCancellationNet48(ct);
        }
        var root = JsonNode.Parse(text, documentOptions: parseOptions)
            ?? throw new InvalidOperationException("appsettings.json 解析结果为空，无法写回配置");

        root["Gnr"] = ToGnrNode(gnr);

        var options = new JsonSerializerOptions { WriteIndented = true };
        // 先在内存组装完整内容，再原子替换（先删目标再换名，避免 Windows 文件锁）
        var header = HeaderComment + Environment.NewLine;
        var body = root.ToJsonString(options);
        var tmpPath = _filePath + ".tmp";
        await System.Threading.Tasks.Task.Run(() => File.WriteAllText(tmpPath, header + body), ct);
        if (File.Exists(_filePath))
        {
            File.Delete(_filePath);
        }
        File.Move(tmpPath, _filePath);
    }

    /// <summary>解析当前文件 → 更新 Plc/Abb 两节 → 原子写回（临时文件 + File.Replace，避免写一半损坏配置）。</summary>
    private async Task SaveCoreAsync(PlcConnectionOptions plc, Abb.AbbConnectionOptions abb, CancellationToken ct)
    {
        var parseOptions = new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        string text;
        //（读入内存后立即关闭句柄——后续替换目标文件时句柄若未释放会锁住旧文件）
        using (var stream = File.OpenRead(_filePath))
        using (var reader = new StreamReader(stream))
        {
            text = await reader.ReadToEndAsync().WithCancellationNet48(ct);
        }
        var root = JsonNode.Parse(text, documentOptions: parseOptions)
            ?? throw new InvalidOperationException("appsettings.json 解析结果为空，无法写回配置");

        root["Plc"] = ToNode(plc);
        root["Abb"] = ToNode(abb);

        var options = new JsonSerializerOptions { WriteIndented = true };
        // 先在内存组装完整内容，再原子替换（避免写一半损坏配置；不用临时文件 Replace——句柄释放时序在 Windows 上易踩锁）
        var header = HeaderComment + Environment.NewLine;
        var body = root.ToJsonString(options);
        var tmpPath = _filePath + ".tmp";
        await System.Threading.Tasks.Task.Run(() => File.WriteAllText(tmpPath, header + body), ct);
        // Windows 上 File.Move(overwrite) 对已存在目标可能抛 UnauthorizedAccessException，先删目标再换名
        if (File.Exists(_filePath))
        {
            File.Delete(_filePath);
        }
        File.Move(tmpPath, _filePath);
    }

    private static JsonObject ToNode(PlcConnectionOptions o) => new()
    {
        ["Host"] = o.Host,
        ["Port"] = o.Port,
        ["ConnectTimeoutMs"] = o.ConnectTimeoutMs,
        ["ReadWriteTimeoutMs"] = o.ReadWriteTimeoutMs,
        ["RetryCount"] = o.RetryCount,
        ["ReconnectIntervalMs"] = o.ReconnectIntervalMs,
        // 以下为汇川真实链路参数（设置页暂不暴露表单，写回时保留运行值防丢）
        ["UnitId"] = o.UnitId,
        ["AddressOffset"] = o.AddressOffset,
        ["HeartbeatIntervalMs"] = o.HeartbeatIntervalMs,
        ["StatusPollIntervalMs"] = o.StatusPollIntervalMs,
        ["HeartbeatLostThreshold"] = o.HeartbeatLostThreshold,
        ["FeedMaterialPollIntervalMs"] = o.FeedMaterialPollIntervalMs,
    };

    private static JsonObject ToNode(Abb.AbbConnectionOptions o) => new()
    {
        ["Host"] = o.Host,
        ["Port"] = o.Port,
        ["ConnectTimeoutMs"] = o.ConnectTimeoutMs,
        ["ReadWriteTimeoutMs"] = o.ReadWriteTimeoutMs,
        ["RetryCount"] = o.RetryCount,
        ["ReconnectIntervalMs"] = o.ReconnectIntervalMs,
        ["PollIntervalMs"] = o.PollIntervalMs,
    };

    private static void CopyPlc(PlcConnectionOptions from, PlcConnectionOptions to)
    {
        to.Host = from.Host;
        to.Port = from.Port;
        to.ConnectTimeoutMs = from.ConnectTimeoutMs;
        to.ReadWriteTimeoutMs = from.ReadWriteTimeoutMs;
        to.RetryCount = from.RetryCount;
        to.ReconnectIntervalMs = from.ReconnectIntervalMs;
        to.UnitId = from.UnitId;
        to.AddressOffset = from.AddressOffset;
        to.HeartbeatIntervalMs = from.HeartbeatIntervalMs;
        to.StatusPollIntervalMs = from.StatusPollIntervalMs;
        to.HeartbeatLostThreshold = from.HeartbeatLostThreshold;
        to.FeedMaterialPollIntervalMs = from.FeedMaterialPollIntervalMs;
    }

    private static void CopyAbb(Abb.AbbConnectionOptions from, Abb.AbbConnectionOptions to)
    {
        to.Host = from.Host;
        to.Port = from.Port;
        to.ConnectTimeoutMs = from.ConnectTimeoutMs;
        to.ReadWriteTimeoutMs = from.ReadWriteTimeoutMs;
        to.RetryCount = from.RetryCount;
        to.ReconnectIntervalMs = from.ReconnectIntervalMs;
        to.PollIntervalMs = from.PollIntervalMs;
    }

    private static JsonObject ToGnrNode(Gnr.GnrConnectionOptions o) => new()
    {
        ["Host"] = o.Host,
        ["Port"] = o.Port,
        ["ConnectTimeoutMs"] = o.ConnectTimeoutMs,
        ["ReadWriteTimeoutMs"] = o.ReadWriteTimeoutMs,
        ["RetryCount"] = o.RetryCount,
        ["ReconnectIntervalMs"] = o.ReconnectIntervalMs,
        ["PollIntervalMs"] = o.PollIntervalMs,
        ["HeartbeatLostThreshold"] = o.HeartbeatLostThreshold,
    };

    private static void CopyGnr(Gnr.GnrConnectionOptions from, Gnr.GnrConnectionOptions to)
    {
        to.Host = from.Host;
        to.Port = from.Port;
        to.ConnectTimeoutMs = from.ConnectTimeoutMs;
        to.ReadWriteTimeoutMs = from.ReadWriteTimeoutMs;
        to.RetryCount = from.RetryCount;
        to.ReconnectIntervalMs = from.ReconnectIntervalMs;
        to.PollIntervalMs = from.PollIntervalMs;
        to.HeartbeatLostThreshold = from.HeartbeatLostThreshold;
    }

    private static Gnr.GnrConnectionOptions CloneGnr(Gnr.GnrConnectionOptions o) => new()
    {
        Host = o.Host,
        Port = o.Port,
        ConnectTimeoutMs = o.ConnectTimeoutMs,
        ReadWriteTimeoutMs = o.ReadWriteTimeoutMs,
        RetryCount = o.RetryCount,
        ReconnectIntervalMs = o.ReconnectIntervalMs,
        PollIntervalMs = o.PollIntervalMs,
        HeartbeatLostThreshold = o.HeartbeatLostThreshold,
    };

    private static PlcConnectionOptions ClonePlc(PlcConnectionOptions o) => new()
    {
        Host = o.Host,
        Port = o.Port,
        ConnectTimeoutMs = o.ConnectTimeoutMs,
        ReadWriteTimeoutMs = o.ReadWriteTimeoutMs,
        RetryCount = o.RetryCount,
        ReconnectIntervalMs = o.ReconnectIntervalMs,
        UnitId = o.UnitId,
        AddressOffset = o.AddressOffset,
        HeartbeatIntervalMs = o.HeartbeatIntervalMs,
        StatusPollIntervalMs = o.StatusPollIntervalMs,
        HeartbeatLostThreshold = o.HeartbeatLostThreshold,
        FeedMaterialPollIntervalMs = o.FeedMaterialPollIntervalMs,
    };

    private static Abb.AbbConnectionOptions CloneAbb(Abb.AbbConnectionOptions o) => new()
    {
        Host = o.Host,
        Port = o.Port,
        ConnectTimeoutMs = o.ConnectTimeoutMs,
        ReadWriteTimeoutMs = o.ReadWriteTimeoutMs,
        RetryCount = o.RetryCount,
        ReconnectIntervalMs = o.ReconnectIntervalMs,
        PollIntervalMs = o.PollIntervalMs,
    };
}
