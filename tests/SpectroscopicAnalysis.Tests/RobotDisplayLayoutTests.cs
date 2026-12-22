using System.IO;
using System.Text.Json;
using System.Windows.Media.Media3D;
using SpectroscopicAnalysis.Host.RobotMonitor;
using SpectroscopicAnalysis.Host.Views;
using Xunit;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 三维视口显示缩放（rig.json display）测试：缺省配置不产生任何变换；部件缩放以锚点为不动点；
/// 现用资产的锚点与规划器点位一致（"点位保持"的依据）；带缩放的携带样品偏移在夹住姿态下与库位中的显示重合、运动后跟随工具点。
/// </summary>
public sealed class RobotDisplayLayoutTests
{
    private const double Tolerance = 1e-6;

    [Fact]
    public void 显示配置_无display节点时全部缺省且不产生变换()
    {
        using var doc = JsonDocument.Parse("""{"joints":[],"parts":[{"file":"gripper.stl","joint":"J6"}]}""");
        var options = RobotDisplayOptions.Parse(doc.RootElement);

        Assert.Equal(1.0, options.PartScale);
        Assert.Equal(1.0, options.SpacingScale);
        Assert.Equal(1.0, options.ScaleOf("gripper.stl"));
        Assert.Null(options.AnchorOf("gripper.stl"));
        Assert.Null(RobotDisplayTransforms.ScaleAbout(new Point3D(1, 2, 3), options.PartScale));
        Assert.Null(RobotDisplayTransforms.SpacingAbout(new Point3D(200, 0, 600), options.SpacingScale));
    }

    [Theory]
    [InlineData("{\"partScale\":0}")]
    [InlineData("{\"partScale\":-1.5}")]
    [InlineData("{\"partScale\":\"big\"}")]
    [InlineData("{\"spacingScale\":0}")]
    public void 显示配置_非法倍数回退为1并告警(string displayJson)
    {
        using var doc = JsonDocument.Parse($"{{\"display\":{displayJson}}}");
        var warnings = new List<string>();
        var options = RobotDisplayOptions.Parse(doc.RootElement, warnings.Add);

        Assert.Equal(1.0, options.PartScale);
        Assert.Equal(1.0, options.SpacingScale);
        Assert.Single(warnings);
    }

    [Fact]
    public void 显示配置_分件display覆盖根节点_文件名分隔符与大小写无关()
    {
        using var doc = JsonDocument.Parse("""
        {
          "display": { "partScale": 1.3, "spacingScale": 1.1 },
          "parts": [
            { "file": "gripper.stl", "joint": "J6", "display": { "comment": "x", "anchor": [740.0, 0.0, 875.6] } },
            { "file": "scene/fenxi02.stl", "joint": null, "display": { "scale": 1.0 } },
            { "file": "scene/zujian.stl", "joint": null },
            { "file": "scene/bad.stl", "joint": null, "display": { "scale": 0, "anchor": "nope" } }
          ]
        }
        """);
        var warnings = new List<string>();
        var options = RobotDisplayOptions.Parse(doc.RootElement, warnings.Add);

        Assert.Equal(1.3, options.PartScale);
        Assert.Equal(1.1, options.SpacingScale);
        Assert.Equal(1.3, options.ScaleOf("gripper.stl"));
        Assert.Equal(new Point3D(740.0, 0.0, 875.6), options.AnchorOf("gripper.stl"));
        Assert.Equal(1.0, options.ScaleOf("scene/fenxi02.stl"));
        Assert.Null(options.AnchorOf("scene/fenxi02.stl"));
        Assert.Equal(1.3, options.ScaleOf("scene/zujian.stl"));
        Assert.Equal(1.0, options.ScaleOf(@"SCENE\FENXI02.STL"));
        // 清单里没有的分件沿用根节点倍数
        Assert.Equal(1.3, options.ScaleOf("scene/missing.stl"));
        // 非法分件配置：告警后回落根节点倍数 / 默认锚点
        Assert.Equal(1.3, options.ScaleOf("scene/bad.stl"));
        Assert.Null(options.AnchorOf("scene/bad.stl"));
        Assert.Equal(2, warnings.Count);
    }

    [Fact]
    public void 部件缩放_锚点不动_其余点相对锚点按倍数伸缩()
    {
        var anchor = new Point3D(740, 0, 875.6);
        var scale = RobotDisplayTransforms.ScaleAbout(anchor, 1.3)!;

        AssertPoint(anchor, scale.Transform(anchor));

        var p = new Point3D(600, 20, 900);
        var q = scale.Transform(p);
        Assert.Equal(anchor.X + 1.3 * (p.X - anchor.X), q.X, Tolerance);
        Assert.Equal(anchor.Y + 1.3 * (p.Y - anchor.Y), q.Y, Tolerance);
        Assert.Equal(anchor.Z + 1.3 * (p.Z - anchor.Z), q.Z, Tolerance);
    }

    [Fact]
    public void 间距缩放_注视点不动_任意两点间距按倍数放大()
    {
        var center = new Point3D(200, 0, 600);
        var spacing = RobotDisplayTransforms.SpacingAbout(center, 1.5)!;

        AssertPoint(center, spacing.Transform(center));

        var a = new Point3D(110, 0, 0);
        var b = new Point3D(886.6, 150, 366.6);
        var fa = spacing.Transform(a);
        var fb = spacing.Transform(b);
        Assert.Equal(1.5 * (b - a).Length, (fb - fa).Length, Tolerance);
        Assert.Equal(1.5 * (a - center).Length, (fa - center).Length, Tolerance);
    }

    [Fact]
    public void 现用资产_显示锚点与点位一致_多点位整体件不随部件倍数放大()
    {
        var options = LoadRigOptions();
        var slots = RobotSceneAssets.Current.Slots;

        AssertPoint(RobotKinematics.ToolCenterHome, options.AnchorOf("gripper.stl"));
        AssertPoint(RobotMarkPlanner.CenterWorld, options.AnchorOf("scene/dabiao.stl"));
        AssertPoint(RobotVisionPlanner.CenterWorld, options.AnchorOf("scene/camera.stl"));
        AssertPoint(RobotSparkPlanner.CenterWorld, options.AnchorOf("scene/spectrometer_frame.stl"));
        AssertPoint(RobotSparkPlanner.CenterWorld, options.AnchorOf("scene/spark_stand.stl"));
        AssertPoint(slots["CA"], options.AnchorOf("scene/conveyor_a.stl"));
        AssertPoint(slots["CB"], options.AnchorOf("scene/conveyor_b.stl"));

        // 关节部件与无作业点的场景件未写锚点：由视口按默认规则取关节轴心 / 包围盒中心
        Assert.Null(options.AnchorOf("upper_arm.stl"));
        Assert.Null(options.AnchorOf("scene/zujian.stl"));

        // 多点位整体件固定 1.0：等比缩放必然移动其上的库位/工位点
        Assert.Equal(1.0, options.ScaleOf("scene/fenxi02.stl"));
        Assert.Equal(1.0, options.ScaleOf("scene/scene_static.stl"));
        Assert.Equal(1.0, options.ScaleOf("scene/conveyor_frame.stl"));
    }

    [Fact]
    public void 携带样品_带显示缩放_夹住时与库位显示重合_运动后跟随工具点()
    {
        // 与视口 CarriedSampleOffset 同构：偏移 = 库位显示变换（绕库位中心缩放，世界系）· J6 内容系→世界系变换
        // （J6 最先、J1 最后、再整体摆放，夹住姿态下）的逆；库位显示变换在关节链之前作用，故前置到逆链上
        const double partScale = 1.3;
        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement!;
        var slot = scene.Slots["A13"];
        var q0 = RobotGraspPlanner.Plan(slot, "A13", placement, RobotPoses.Home)!.Grasp;
        var q1 = RobotPoses.Home;
        Matrix3D Chain(double[] q)
        {
            var m = Matrix3D.Identity;
            for (var i = 5; i >= 0; i--)
            {
                var pivot = RobotKinematics.Pivots[i];
                var axis = RobotKinematics.Axes[i];
                m.Append(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(axis.X, axis.Y, axis.Z), q[i]), pivot.X, pivot.Y, pivot.Z).Value);
            }

            m.Append(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 0, 1), placement.RotZDeg), 0, 0, 0).Value);
            m.Append(new TranslateTransform3D(placement.Position.X, placement.Position.Y, placement.Position.Z).Value);
            return m;
        }

        var center = ToPoint(slot);
        var rim = center + new Vector3D(27.5, 0, 0);   // D55 样品边缘一点
        var inSlot = RobotDisplayTransforms.ScaleAbout(center, partScale)!.Value;   // 挂在货架上时的显示变换
        var offset = Chain(q0);
        offset.Invert();
        offset.Prepend(inSlot);

        // 夹住姿态：与库位中的显示逐点重合（中心不动，尺寸 ×k）
        var atGraspCenter = center * offset * Chain(q0);
        var atGraspRim = rim * offset * Chain(q0);
        AssertPoint(center, atGraspCenter);
        AssertPoint(rim * inSlot, atGraspRim);
        Assert.Equal(partScale * 27.5, (atGraspRim - atGraspCenter).Length, Tolerance);

        // 运动后：样品中心跟随真实工具点，尺寸保持（刚体随动）
        var movedCenter = center * offset * Chain(q1);
        var movedRim = rim * offset * Chain(q1);
        AssertPoint(placement.ToWorld(RobotKinematics.Forward(q1).Position), movedCenter);
        Assert.Equal(partScale * 27.5, (movedRim - movedCenter).Length, Tolerance);
    }

    private static RobotDisplayOptions LoadRigOptions()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Robot", "rig.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return RobotDisplayOptions.Parse(doc.RootElement);
    }

    private static Point3D ToPoint(Vec3 v) => new(v.X, v.Y, v.Z);

    private static void AssertPoint(Vec3 expected, Point3D? actual) => AssertPoint(ToPoint(expected), actual);

    private static void AssertPoint(Point3D expected, Point3D? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.X, actual!.Value.X, 6);
        Assert.Equal(expected.Y, actual.Value.Y, 6);
        Assert.Equal(expected.Z, actual.Value.Z, 6);
    }
}
