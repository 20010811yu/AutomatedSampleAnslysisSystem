using System.IO;
using System.Text.Json;
using SpectroscopicAnalysis.Host.Compatibility;

namespace SpectroscopicAnalysis.Host.Workflow;

/// <summary>
/// 主控台分析流程设置（生产样 / SCT 样两组可选步骤 + 归档去向）。任务开始分析前由编排器读取快照，
/// 执行期间不受中途修改影响；保存后对下一个开始分析的任务生效。
/// </summary>
public sealed class FlowSettings
{
    /// <summary>归档盒总数（与 <c>RobotMonitor.RobotArchivePlanner.Boxes</c> 一致；Workflow 层不引用 RobotMonitor）。</summary>
    public const int ArchiveBoxCount = 6;

    /// <summary>生产样任务的可选流程步骤。</summary>
    public SampleFlowStep ProductionSteps { get; set; } = SampleFlowStep.None;

    /// <summary>SCT 任务（标准化/控制检查/类型标准化/测高）的可选流程步骤。</summary>
    public SampleFlowStep SctSteps { get; set; } = SampleFlowStep.None;

    /// <summary>合格料归档盒序号（1~6；生产样判定合格后的放置位置）。</summary>
    public int QualifiedArchiveBox { get; set; } = 1;

    /// <summary>废料去向：0=废料位（废料滑槽，默认）；1~6=废料归档盒序号。不可与合格料归档盒相同。</summary>
    public int WastePlacement { get; set; }

    /// <summary>合格料放置位置描述（归档留痕 / ArchivePosition 回写共用）。</summary>
    public string QualifiedTarget => $"归档盒{QualifiedArchiveBox}";

    /// <summary>废料放置位置描述。</summary>
    public string WasteTarget => WastePlacement == 0 ? "废料滑槽" : $"归档盒{WastePlacement}";

    /// <summary>
    /// 归一化异常配置（Load 后调用）：序号越界收敛到合法区间；废料去向与合格料盒相同时，
    /// 合格料盒自动调到其他盒（归档盒不可同时承接合格料与废料）。
    /// </summary>
    public void Normalize()
    {
        QualifiedArchiveBox = CompatMath.Clamp(QualifiedArchiveBox, 1, ArchiveBoxCount);
        WastePlacement = CompatMath.Clamp(WastePlacement, 0, ArchiveBoxCount);
        if (WastePlacement != 0 && WastePlacement == QualifiedArchiveBox)
        {
            QualifiedArchiveBox = WastePlacement == 1 ? 2 : 1;
        }
    }
}

/// <summary>分析流程设置存取接口（仅配置持久化）。</summary>
public interface IFlowSettingsStore
{
    /// <summary>读取设置；文件不存在或损坏时返回默认值。</summary>
    FlowSettings Load();

    /// <summary>保存设置（覆盖写入）。</summary>
    void Save(FlowSettings settings);
}

/// <summary>
/// 分析流程设置 JSON 存储（config/flow_settings.json）。独立于 sct_policy.json——
/// SCT 管理页「保存策略」会用表单旧值整体回写策略文件，合并存放会被覆盖丢失。
/// </summary>
public sealed class JsonFlowSettingsStore : IFlowSettingsStore
{
    private readonly string _filePath;
    private readonly JsonSerializerOptions _json = new() { WriteIndented = true };

    /// <summary>默认写到程序目录下 config/flow_settings.json（与代码分离，目录约定见 AGENTS.md）。</summary>
    public JsonFlowSettingsStore()
        : this(Path.Combine(AppContext.BaseDirectory, "config", "flow_settings.json"))
    {
    }

    /// <summary>测试/自定义路径注入。</summary>
    public JsonFlowSettingsStore(string filePath) => _filePath = filePath;

    /// <inheritdoc />
    public FlowSettings Load()
    {
        try
        {
            FlowSettings? settings = null;
            if (File.Exists(_filePath))
            {
                settings = JsonSerializer.Deserialize<FlowSettings>(File.ReadAllText(_filePath));
            }

            var result = settings ?? new FlowSettings();
            result.Normalize();
            return result;
        }
        catch (JsonException)
        {
            // 配置损坏时回退默认值（不阻断启动；留待下次保存覆盖）
            return new FlowSettings();
        }
    }

    /// <inheritdoc />
    public void Save(FlowSettings settings)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(_filePath, JsonSerializer.Serialize(settings, _json));
    }
}
