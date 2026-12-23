using System.IO;
using System.Text.Json;
using SpectroscopicAnalysis.Host.RobotMonitor;
using SpectroscopicAnalysis.Host.Views;
using Xunit;
using Xunit.Abstractions;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 设计视角下的遮挡基线与半透明清单闸门（rig.json display.ghost，2026-12-23）：
/// 从设计视角相机向各指令序列路径上的机器人本体采样点（<see cref="RobotCollision.BodySamplePoints"/>，与碰撞胶囊链同一点集）
/// 投射线段，最先命中的场景分件即遮挡物。闸门：全部指令路径不被**非半透明**分件遮挡——
/// 遮挡某工位的分件必须列进该工位的 display.ghost（执行该工位指令时临时半透明）。
/// 相机位置由 rig.json camera + 取景包围盒按 RobotViewpoint.FitDistance 求得（宽高比取主控台卡片典型值 3.0；
/// 宽高比越大相机越近、遮挡越少，3.0 为最保守档）。碰撞环境取空（无障碍）：路径与实际运行一致或更直，采样代表性不变。
/// </summary>
public sealed class RobotVisibilityTests
{
    private readonly ITestOutputHelper _output;

    public RobotVisibilityTests(ITestOutputHelper output)
    {
        _output = output;
    }

    /// <summary>全部静态场景分件的遮挡索引（一次构建，测试类内共享）。</summary>
    private static readonly Lazy<RobotVisibility> Scene = new(() => RobotVisibility.FromSceneFiles(
        RobotSceneAssets.Current.StaticSceneFiles
            .Select(f => (f, Path.Combine(AppContext.BaseDirectory, "Assets", "Robot", f.Replace('/', Path.DirectorySeparatorChar))))
            .ToArray()));

    private static RobotDisplayOptions DisplayOptions()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Robot", "rig.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return RobotDisplayOptions.Parse(doc.RootElement);
    }

    /// <summary>设计视角相机位置（世界坐标）：取景包围盒中心沿配置视线反方向退 FitDistance。</summary>
    private static Vec3 DesignEye()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Robot", "rig.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var camera = RobotCameraOptions.Parse(doc.RootElement);
        Assert.NotNull(camera);
        Assert.NotNull(camera!.FocusMin);
        Assert.NotNull(camera.FocusMax);

        var look = camera.LookDirection;
        look.Normalize();
        var min = camera.FocusMin!.Value;
        var max = camera.FocusMax!.Value;
        var distance = RobotViewpoint.FitDistance(min, max, camera.LookDirection, camera.FieldOfViewDegrees, 3.0, camera.MarginFraction);
        return new Vec3(
            (min.X + max.X) / 2 - look.X * distance,
            (min.Y + max.Y) / 2 - look.Y * distance,
            (min.Z + max.Z) / 2 - look.Z * distance);
    }

    /// <summary>代表性指令（覆盖货架A 各列 / 货架B / 进料位 / 各工位）：名称、工位令牌与规划序列。</summary>
    private static IEnumerable<(string Name, string Station, GraspSequence Sequence)> PlanCommands()
    {
        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement!;
        var context = new CollisionContext(null, []);
        foreach (var code in new[] { "A01", "A05", "A13", "A21", "A25", "B01", "B16", "B32", "M01", "CA", "CB" })
        {
            var station = RobotStandby.ForSlot(code).ToString();
            var slot = scene.Slots[code];
            yield return ($"取出 {code}", station,
                RobotGraspPlanner.PlanPick(slot, code, code, placement, RobotPoses.Home, context, scene.Slots)!);
            yield return ($"放回 {code}", station,
                RobotGraspPlanner.PlanReturn(slot, code, code, placement, RobotPoses.Home, context, scene.Slots)!);
        }

        yield return ("归档盒2", nameof(RobotStandbyGroup.Archive), RobotArchivePlanner.Plan(RobotArchivePlanner.Box(2)!, placement, RobotPoses.Home, context)!);
        yield return ("归档盒5", nameof(RobotStandbyGroup.Archive), RobotArchivePlanner.Plan(RobotArchivePlanner.Box(5)!, placement, RobotPoses.Home, context)!);
        yield return ("激发", nameof(RobotStandbyGroup.Spark), RobotSparkPlanner.Plan(placement, RobotPoses.Home, context)!);
        yield return ("测厚", nameof(RobotStandbyGroup.Thickness), RobotThicknessPlanner.Plan(placement, RobotPoses.Home, context)!);
        yield return ("激光打标", nameof(RobotStandbyGroup.Mark), RobotMarkPlanner.Plan(placement, RobotPoses.Home, context)!);
        yield return ("视觉拍照", nameof(RobotStandbyGroup.Camera), RobotVisionPlanner.Plan(placement, RobotPoses.Home, context)!);
        yield return ("废料放置", nameof(RobotStandbyGroup.Waste), RobotWastePlanner.Plan(placement, RobotPoses.Home, context)!);
    }

    [Fact]
    public void 遮挡基线_按指令报告遮挡分件与遮挡比例()
    {
        var eye = DesignEye();
        var placement = RobotSceneAssets.Current.Placement!;
        var scene = Scene.Value;

        foreach (var (name, station, sequence) in PlanCommands())
        {
            var samples = 0;
            var occluded = new Dictionary<string, int>();
            foreach (var step in sequence.Steps)
            {
                foreach (var point in RobotCollision.BodySamplePoints(step.Angles, placement))
                {
                    samples++;
                    if (scene.FirstHit(eye, point) is { } hit)
                    {
                        occluded[hit.File] = occluded.GetValueOrDefault(hit.File) + 1;
                    }
                }
            }

            var detail = occluded.Count == 0
                ? "无遮挡"
                : string.Join("，", occluded.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key}×{kv.Value}"));
            _output.WriteLine($"{name}（{station}，采样 {samples}）：{detail}");
        }
    }

    [Fact]
    public void 设计视角_指令路径不被非半透明分件遮挡()
    {
        var options = DisplayOptions();
        var eye = DesignEye();
        var placement = RobotSceneAssets.Current.Placement!;
        var scene = Scene.Value;

        var violations = new List<string>();
        foreach (var (name, station, sequence) in PlanCommands())
        {
            foreach (var step in sequence.Steps)
            {
                foreach (var point in RobotCollision.BodySamplePoints(step.Angles, placement))
                {
                    if (scene.FirstHit(eye, point) is { } hit && !options.IsGhosted(hit.File, station))
                    {
                        violations.Add($"「{name}」被 {hit.File} 遮挡（采样点 {point}）");
                    }
                }
            }
        }

        Assert.True(violations.Count == 0,
            $"非半透明分件遮挡 {violations.Count} 处（遮挡工位的分件须列入 rig.json display.ghost）：\n{string.Join("\n", violations.Distinct().Take(20))}");
    }
}
