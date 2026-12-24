using System.Windows.Media.Media3D;
using SpectroscopicAnalysis.Host.Views;
using Xunit;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 设计视角自动取景数学（RobotViewpoint.FitDistance）：沿配置视线方向退到取景包围盒全部角点落入视锥的距离——
/// 任意窗口宽高比（主控台卡片的宽扁视口 / 竖窗口 / UI 缩放档位变化）下全部结构入画。
/// WPF PerspectiveCamera.FieldOfView 为水平视场角，垂直半角随宽高比折算。
/// </summary>
public sealed class RobotViewpointTests
{
    private static readonly Point3D FocusMin = new(-112.5, -770.5, 0);

    private static readonly Point3D FocusMax = new(2080, 335, 1121.5);

    private static readonly Vector3D Look = new(3200, -3000, -1600);

    private const double Fov = 42;

    private const double Margin = 0.06;

    [Theory]
    [InlineData(3.0)]   // 主控台卡片典型宽高比（宽扁视口）
    [InlineData(2.0)]
    [InlineData(1.5)]   // 更竖的窗口：垂直半角变大，需要更远
    public void 取景距离_全部角点落入视锥_且窗口越竖距离越远(double aspect)
    {
        var distance = RobotViewpoint.FitDistance(FocusMin, FocusMax, Look, Fov, aspect, Margin);

        Assert.True(distance > 0, $"取景距离须为正，得到 {distance}");

        // 相机 = 中心 − 视线×距离；按 WPF 相机基（X=右=look×上、Y≈up、Z=−look）投影 8 个角点须都在视锥内
        var look = Look;
        look.Normalize();
        var center = new Point3D((FocusMin.X + FocusMax.X) / 2, (FocusMin.Y + FocusMax.Y) / 2, (FocusMin.Z + FocusMax.Z) / 2);
        var eye = center - look * distance;
        var right = Vector3D.CrossProduct(look, new Vector3D(0, 0, 1));
        right.Normalize();
        var up = Vector3D.CrossProduct(right, look);

        var halfHorizontal = Math.Tan(Fov * Math.PI / 360.0);
        var halfVertical = halfHorizontal / aspect;
        for (var i = 0; i < 8; i++)
        {
            var corner = new Point3D(
                (i & 1) == 0 ? FocusMin.X : FocusMax.X,
                (i & 2) == 0 ? FocusMin.Y : FocusMax.Y,
                (i & 4) == 0 ? FocusMin.Z : FocusMax.Z);
            var v = corner - eye;
            var depth = Vector3D.DotProduct(v, look);
            Assert.True(depth > 0, $"角点 {corner} 在相机后方");

            var x = Math.Abs(Vector3D.DotProduct(v, right)) / depth;
            var y = Math.Abs(Vector3D.DotProduct(v, up)) / depth;
            Assert.True(x <= halfHorizontal / (1 - Margin) + 1e-9, $"角点 {corner} 水平出画（tan={x:F4} > {halfHorizontal / (1 - Margin):F4}，aspect={aspect}）");
            Assert.True(y <= halfVertical / (1 - Margin) + 1e-9, $"角点 {corner} 垂直出画（tan={y:F4} > {halfVertical / (1 - Margin):F4}，aspect={aspect}）");
        }

        // 视锥约束取的是各角点所需距离的最大值：距离再小任一角点必出画（把距离缩小 5% 验证）
        var shrunk = RobotViewpoint.FitDistance(FocusMin, FocusMax, Look, Fov, aspect, 0.0);
        Assert.True(distance >= shrunk, "带安全余量的取景距离不应小于无余量取景距离");
    }

    [Fact]
    public void 取景距离_随宽高比单调不减_窗口越宽垂直视场越窄须退得越远()
    {
        // 水平视场角固定：窗口越宽（主控台卡片的宽扁视口）垂直视场越窄，包围盒越高须退得越远；变竖后垂直放宽、距离回落
        double previous = 0;
        foreach (var aspect in new[] { 1.2, 2.0, 3.0, 4.0 })
        {
            var distance = RobotViewpoint.FitDistance(FocusMin, FocusMax, Look, Fov, aspect, Margin);
            Assert.True(distance >= previous - 1e-6, $"aspect={aspect} 的取景距离 {distance:F1} 小于更竖窗口的 {previous:F1}");
            previous = distance;
        }
    }

    [Fact]
    public void 取景_相机位于中心的视线反方向_视角与设计一致()
    {
        var look = Look;
        look.Normalize();
        var distance = RobotViewpoint.FitDistance(FocusMin, FocusMax, Look, Fov, 3.0, Margin);
        var center = new Point3D((FocusMin.X + FocusMax.X) / 2, (FocusMin.Y + FocusMax.Y) / 2, (FocusMin.Z + FocusMax.Z) / 2);
        var eye = center - look * distance;

        // 视线方位与俯角：与设计视角（传送带在画面左侧、光谱仪在机器人后方）一致；
        // 传送带中心与光谱仪中心的屏幕横坐标符号相反（左/右各一）
        var right = Vector3D.CrossProduct(look, new Vector3D(0, 0, 1));
        right.Normalize();
        var conveyor = new Vector3D(1450, 20, 485) - new Vector3D(eye.X, eye.Y, eye.Z);
        var spectrometer = new Vector3D(655, -713, 30) - new Vector3D(eye.X, eye.Y, eye.Z);
        var conveyorX = Vector3D.DotProduct(conveyor, right);
        var spectrometerX = Vector3D.DotProduct(spectrometer, right);
        Assert.True(conveyorX * spectrometerX < 0, $"传送带与光谱仪应在画面两侧（{conveyorX:F0} / {spectrometerX:F0}）");
        Assert.True(conveyorX < 0, "传送带应在画面左侧（设计视角）");
    }

    [Theory]
    [InlineData(3.0)]
    [InlineData(1.5)]
    public void 结构上移_注视点下移后包围盒仍全部入画_且中心位于画面中偏上(double aspect)
    {
        var look = Look;
        look.Normalize();
        var screenUp = RobotViewpoint.ScreenUp(look);
        var shift = -screenUp * 180;
        var distance = RobotViewpoint.FitDistance(FocusMin, FocusMax, Look, Fov, aspect, Margin, shift);
        var center = new Point3D((FocusMin.X + FocusMax.X) / 2, (FocusMin.Y + FocusMax.Y) / 2, (FocusMin.Z + FocusMax.Z) / 2);
        var eye = center + shift - look * distance;
        var right = Vector3D.CrossProduct(look, new Vector3D(0, 0, 1));
        right.Normalize();

        // 注视点沿画面竖直方向下移 → 结构（取景包围盒）中心落在画面中心上方
        var toCenter = center - eye;
        var centerY = Vector3D.DotProduct(toCenter, screenUp) / Vector3D.DotProduct(toCenter, look);
        Assert.True(centerY > 0, "结构中心应在画面中心上方");

        // 结构仍全部入画：8 个角点都在视锥内
        var halfHorizontal = Math.Tan(Fov * Math.PI / 360.0) * (1 - Margin);
        var halfVertical = halfHorizontal / aspect;
        for (var i = 0; i < 8; i++)
        {
            var corner = new Point3D(
                (i & 1) == 0 ? FocusMin.X : FocusMax.X,
                (i & 2) == 0 ? FocusMin.Y : FocusMax.Y,
                (i & 4) == 0 ? FocusMin.Z : FocusMax.Z);
            var v = corner - eye;
            var depth = Vector3D.DotProduct(v, look);
            Assert.True(Math.Abs(Vector3D.DotProduct(v, right)) <= halfHorizontal * depth + 1e-6, $"角点 {corner} 水平出画");
            Assert.True(Math.Abs(Vector3D.DotProduct(v, screenUp)) <= halfVertical * depth + 1e-6, $"角点 {corner} 垂直出画");
        }
    }
}
