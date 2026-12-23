using System.IO;
using System.Text.Json;
using SpectroscopicAnalysis.Host.LoggingAlarm;

namespace SpectroscopicAnalysis.Host.Workflow;

/// <summary>
/// 归档/废料放置计数存储接口：各归档盒（「归档盒1」~「归档盒N」，N = <see cref="FlowSettings.ArchiveBoxCount"/>）与
/// 废料滑槽各记当前盒内数与满盒容量。计数 = 放置动作完成 +1、人工清空归 0（软件无法感知盒被拿走，清空由界面「已清空」触发）；
/// 容量 0 = 不限，达到容量经 <see cref="BoxFull"/> 报警但不阻止继续放置。
/// 三维演示放置（RobotAnimationViewModel 松开夹爪）与工作流归档放置指令（WorkflowOrchestrator）两条独立路径都经
/// <see cref="RecordPlacement"/> 计数，保证真实设备接入后不漏计。
/// </summary>
public interface IArchiveCounterStore
{
    /// <summary>计数 / 容量变化（放置、清空、改容量后触发；可能在非 UI 线程，订阅方自行切换）。</summary>
    event Action? Changed;

    /// <summary>放置后计数恰好达到容量（参数 (目标, 容量)；仅在跨过阈值的那一次放置触发，容量 0 不触发）。</summary>
    event Action<string, int>? BoxFull;

    /// <summary>取当前状态快照（深拷贝，含全部归档盒与废料滑槽键，缺失键已按 0 补齐）。</summary>
    ArchiveCounterState Load();

    /// <summary>放置计数 +1 并持久化；目标键非法时忽略并写系统日志（不阻断放置流程）。</summary>
    void RecordPlacement(string target);

    /// <summary>人工清空：计数归 0 并持久化。</summary>
    void Clear(string target);

    /// <summary>设置满盒容量（0 = 不限）并持久化。</summary>
    void SetCapacity(string target, int capacity);
}

/// <summary>计数状态（config/archive_counts.json 的内存映像）。</summary>
public sealed class ArchiveCounterState
{
    /// <summary>状态结构版本（仅存取层使用，保存时恒写 <see cref="ArchiveCounterStore.CurrentVersion"/>）。</summary>
    public int Version { get; set; }

    /// <summary>各放置目标的当前盒内数（key = 「归档盒1」~「归档盒N」/「废料滑槽」）。</summary>
    public Dictionary<string, int> Counts { get; set; } = new();

    /// <summary>各放置目标的满盒容量（0 = 不限；达到容量报警，不阻止继续放置）。</summary>
    public Dictionary<string, int> Capacities { get; set; } = new();
}

/// <summary>
/// 计数存储 JSON 实现（config/archive_counts.json，模式同 <see cref="JsonFlowSettingsStore"/>）：
/// 启动加载一次驻留内存，每次变更整文件覆盖写入（数据量小）；<see cref="_gate"/> 锁串行化两条放置路径的并发计数。
/// 读写盘异常不抛出（写系统日志留痕）——计数属辅助统计，损坏/丢失不得阻断放置流程（禁止吞异常：均留痕可追溯）。
/// </summary>
public sealed class ArchiveCounterStore : IArchiveCounterStore
{
    /// <summary>当前状态结构版本。</summary>
    public const int CurrentVersion = 1;

    /// <summary>废料滑槽目标键（与 <see cref="FlowSettings.ProductionWasteTarget"/> 等去向描述一致）。</summary>
    public const string WasteChuteTarget = "废料滑槽";

    /// <summary>归档盒目标键前缀（「归档盒N」，N = 1~<see cref="FlowSettings.ArchiveBoxCount"/>）。</summary>
    public const string ArchiveBoxTargetPrefix = "归档盒";

    private readonly string _filePath;
    private readonly ISystemLogCollector? _systemLog;
    private readonly JsonSerializerOptions _json = new() { WriteIndented = true };
    private readonly object _gate = new();
    private ArchiveCounterState _state;

    public event Action? Changed;
    public event Action<string, int>? BoxFull;

    /// <summary>默认写到程序目录下 config/archive_counts.json（与代码分离，目录约定见 AGENTS.md）。
    /// filePath 为必选参数的测试构造不会被 DI 选中（string 不可解析），容器落在本构造。</summary>
    public ArchiveCounterStore(ISystemLogCollector? systemLog = null)
        : this(Path.Combine(AppContext.BaseDirectory, "config", "archive_counts.json"), systemLog)
    {
    }

    /// <summary>测试/自定义路径注入。</summary>
    public ArchiveCounterStore(string filePath, ISystemLogCollector? systemLog = null)
    {
        _filePath = filePath;
        _systemLog = systemLog;
        _state = ReadFile() ?? DefaultState();
        Normalize(_state);
    }

    /// <inheritdoc />
    public ArchiveCounterState Load()
    {
        lock (_gate)
        {
            return Snapshot(_state);
        }
    }

    /// <inheritdoc />
    public void RecordPlacement(string target)
    {
        string? fullTarget = null;
        var fullCapacity = 0;
        lock (_gate)
        {
            if (!IsValidTarget(target))
            {
                _systemLog?.Log("设备操作", $"归档计数忽略未知放置目标：{target}");
                return;
            }

            _state.Counts.TryGetValue(target, out var count);
            count++;
            _state.Counts[target] = count;
            _state.Capacities.TryGetValue(target, out var capacity);
            _state.Version = CurrentVersion;
            Save();
            if (capacity > 0 && count == capacity)
            {
                fullTarget = target;
                fullCapacity = capacity;
            }
        }

        // 事件在锁外触发：订阅方（界面刷新/满盒报警）可能回调 Load，锁内触发虽同线程重入安全但易埋隐患
        Changed?.Invoke();
        if (fullTarget is not null)
        {
            BoxFull?.Invoke(fullTarget, fullCapacity);
        }
    }

    /// <inheritdoc />
    public void Clear(string target)
    {
        lock (_gate)
        {
            if (!IsValidTarget(target))
            {
                return;   // 清空来自界面按钮，目标键恒合法；防御性忽略
            }

            _state.Counts[target] = 0;
            _state.Version = CurrentVersion;
            Save();
        }

        Changed?.Invoke();
    }

    /// <inheritdoc />
    public void SetCapacity(string target, int capacity)
    {
        lock (_gate)
        {
            if (!IsValidTarget(target))
            {
                return;
            }

            _state.Capacities[target] = Math.Max(0, capacity);
            _state.Version = CurrentVersion;
            Save();
        }

        Changed?.Invoke();
    }

    /// <summary>目标键是否合法：「归档盒N」（N = 1~盒总数）或「废料滑槽」。</summary>
    public static bool IsValidTarget(string target) =>
        target == WasteChuteTarget
        || (target.StartsWith(ArchiveBoxTargetPrefix, StringComparison.Ordinal)
            && int.TryParse(target[ArchiveBoxTargetPrefix.Length..], out var number)
            && number >= 1 && number <= FlowSettings.ArchiveBoxCount);

    private static IEnumerable<string> AllTargets() =>
        Enumerable.Range(1, FlowSettings.ArchiveBoxCount)
            .Select(n => $"{ArchiveBoxTargetPrefix}{n}")
            .Append(WasteChuteTarget);

    private static ArchiveCounterState DefaultState() => new() { Version = CurrentVersion };

    /// <summary>补齐缺失键并收敛负值；未知键保留（盒数将来扩展时不丢历史计数）。</summary>
    private static void Normalize(ArchiveCounterState state)
    {
        foreach (var target in AllTargets())
        {
            state.Counts.TryGetValue(target, out var count);
            state.Counts[target] = Math.Max(0, count);
            state.Capacities.TryGetValue(target, out var capacity);
            state.Capacities[target] = Math.Max(0, capacity);
        }
    }

    private static ArchiveCounterState Snapshot(ArchiveCounterState state) => new()
    {
        Version = state.Version,
        Counts = new Dictionary<string, int>(state.Counts),
        Capacities = new Dictionary<string, int>(state.Capacities),
    };

    /// <summary>读文件（不存在/损坏/不可读返回 null 由调用方回退默认值；留痕系统日志）。</summary>
    private ArchiveCounterState? ReadFile()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return null;
            }

            return JsonSerializer.Deserialize<ArchiveCounterState>(File.ReadAllText(_filePath));
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            _systemLog?.Log("设备操作", $"归档计数文件读取失败，已回退默认值（{_filePath}）：{ex.Message}", "Error");
            return null;
        }
    }

    /// <summary>整文件覆盖写入（目录不存在则创建）；失败留痕系统日志并返回 false，不向调用方抛出。</summary>
    private bool Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(_filePath, JsonSerializer.Serialize(_state, _json));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _systemLog?.Log("设备操作", $"归档计数写入失败（{_filePath}），重启后该次计数可能丢失：{ex.Message}", "Error");
            return false;
        }
    }
}
