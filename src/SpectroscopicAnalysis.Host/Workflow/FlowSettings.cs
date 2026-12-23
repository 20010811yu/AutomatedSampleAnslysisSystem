using System.IO;
using System.Text.Json;
using SpectroscopicAnalysis.Host.Compatibility;

namespace SpectroscopicAnalysis.Host.Workflow;

/// <summary>
/// 主控台分析流程设置（生产样 / SCT 样两组可选步骤 + 归档去向）。任务开始分析前由编排器读取快照，
/// 执行期间不受中途修改影响；保存后对下一个开始分析的任务生效。
/// 六个步骤（测高/铣削/视觉选点/激发/打标/归档）均按勾选执行——视觉选点与激发默认勾选（历史必选语义），可取消。
/// </summary>
public sealed class FlowSettings
{
    /// <summary>当前设置结构版本（旧版本文件加载时迁移，见 <see cref="JsonFlowSettingsStore"/>）。</summary>
    public const int CurrentVersion = 1;

    /// <summary>归档盒总数（与 <c>RobotMonitor.RobotArchivePlanner.Boxes</c> 一致；Workflow 层不引用 RobotMonitor）。</summary>
    public const int ArchiveBoxCount = 6;

    /// <summary>生产样任务的可选流程步骤（默认勾选视觉选点与激发）。</summary>
    public SampleFlowStep ProductionSteps { get; set; } = SampleFlowStep.VisionSelect | SampleFlowStep.Spark;

    /// <summary>SCT 任务（标准化/控制检查/类型标准化/测高）的可选流程步骤（默认勾选视觉选点与激发）。</summary>
    public SampleFlowStep SctSteps { get; set; } = SampleFlowStep.VisionSelect | SampleFlowStep.Spark;

    /// <summary>合格料归档盒序号（1~6；生产样判定合格后的放置位置）。</summary>
    public int QualifiedArchiveBox { get; set; } = 1;

    /// <summary>生产样废料去向：0=废料位（废料滑槽，默认）；1~6=废料归档盒序号。</summary>
    public int ProductionWastePlacement { get; set; }

    /// <summary>SCT 样（过薄不合格）废料去向：0=废料位（废料滑槽，默认）；1~6=废料归档盒序号。</summary>
    public int SctWastePlacement { get; set; }

    /// <summary>设置结构版本（0=旧版本：JSON 反序列化缺省即旧文件，触发 <see cref="JsonFlowSettingsStore"/> 迁移；
    /// 内存新构造的默认 0 无影响——仅存取层使用，保存时恒写 <see cref="CurrentVersion"/>）。</summary>
    public int Version { get; set; }

    /// <summary>合格料放置位置描述（归档留痕 / ArchivePosition 回写共用）。</summary>
    public string QualifiedTarget => $"归档盒{QualifiedArchiveBox}";

    /// <summary>生产样废料放置位置描述。</summary>
    public string ProductionWasteTarget => ProductionWastePlacement == 0 ? "废料滑槽" : $"归档盒{ProductionWastePlacement}";

    /// <summary>SCT 样废料放置位置描述。</summary>
    public string SctWasteTarget => SctWastePlacement == 0 ? "废料滑槽" : $"归档盒{SctWastePlacement}";

    /// <summary>
    /// 归一化异常配置（Load 后调用）：序号越界收敛到合法区间；合格料盒、生产废料盒、SCT 废料盒
    /// 三者互不相同（选废料位不占盒、无冲突），冲突时按 合格料 → 生产废料 → SCT 废料 顺序把后冲突方调到空闲盒。
    /// </summary>
    public void Normalize()
    {
        QualifiedArchiveBox = CompatMath.Clamp(QualifiedArchiveBox, 1, ArchiveBoxCount);
        ProductionWastePlacement = CompatMath.Clamp(ProductionWastePlacement, 0, ArchiveBoxCount);
        SctWastePlacement = CompatMath.Clamp(SctWastePlacement, 0, ArchiveBoxCount);
        if (ProductionWastePlacement != 0 && ProductionWastePlacement == QualifiedArchiveBox)
        {
            ProductionWastePlacement = NextFreeBox(QualifiedArchiveBox, SctWastePlacement);
        }

        if (SctWastePlacement != 0
            && (SctWastePlacement == QualifiedArchiveBox || SctWastePlacement == ProductionWastePlacement))
        {
            SctWastePlacement = NextFreeBox(QualifiedArchiveBox, ProductionWastePlacement);
        }
    }

    /// <summary>首个未被占用的归档盒序号（occupied 中 0=废料位不占盒）。</summary>
    private static int NextFreeBox(params int[] occupied)
    {
        var used = occupied.Where(n => n != 0).ToHashSet();
        return Enumerable.Range(1, ArchiveBoxCount).First(n => !used.Contains(n));
    }
}

/// <summary>分析流程设置存取接口（仅配置持久化）。</summary>
public interface IFlowSettingsStore
{
    /// <summary>读取设置（含旧版本迁移与归一化）；文件不存在或损坏时返回默认值。</summary>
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
            Migrate(result);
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

        settings.Version = FlowSettings.CurrentVersion;
        File.WriteAllText(_filePath, JsonSerializer.Serialize(settings, _json));
    }

    /// <summary>
    /// 旧版本设置迁移：Version&lt;1 的存量文件把两组步骤 OR 上视觉选点/激发（此前两步为隐含必选，行为不变）；
    /// 旧单一废料去向字段（WastePlacement）随双去向拆分废弃——生产/SCT 废料去向重置为默认废料位。
    /// </summary>
    private static void Migrate(FlowSettings settings)
    {
        if (settings.Version >= FlowSettings.CurrentVersion)
        {
            return;
        }

        settings.ProductionSteps |= SampleFlowStep.VisionSelect | SampleFlowStep.Spark;
        settings.SctSteps |= SampleFlowStep.VisionSelect | SampleFlowStep.Spark;
        settings.Version = FlowSettings.CurrentVersion;
    }
}
