using SpectroscopicAnalysis.Host.RobotMonitor;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 机器人运动学测试：FK 基准（与 fk_tool.py 模型一致）+ 工位落点精度断言
/// （每个工位 Work 法兰精确落在标记、Transit 悬停在标记正上方 140mm，误差 < 0.001mm）。
/// </summary>
public class RobotKinematicsTests
{
    /// <summary>落点精度阈值（mm）：双精度牛顿迭代收敛后应远小于该值。</summary>
    private const double ToleranceMm = 0.001;

    /// <summary>货架货位：2 货架 × 5 列 × 5 层 = 50 个定义，命名 A01–E05 / P01–P25；
    /// 底座 ±5° 限幅下最外侧列（|y|=50 超出侧向可达域 ≈46mm）解算失败自动丢弃，其余入库；
    /// 总数守恒：可用 + 丢弃 = 56（6 工位 + 50 货位）。</summary>
    [Fact]
    public void RobotStations_货架货位_定义50个_限幅内全部入库()
    {
        var names = RobotStations.Points.Select(p => p.Name).ToList();
        Assert.Equal(50, RackLayout.ColumnCount * RackLayout.LevelCount * 2);

        // 必备工位（|y|≈0 中线，在限幅可达域内）必须全部可用
        foreach (var must in new[] { "原点", "抓取位", "铣削位", "光谱仪位", "SCT放置位", "归档位", "A02", "A03", "A04", "P02", "P03", "P04" })
        {
            Assert.True(RobotStations.TryGet(must, out _), $"点位 {must} 应在限幅可达域内可用");
        }

        Assert.True(RobotStations.FailedPoints.Count > 0, "外侧列 |y|=50 应有不可达丢弃");
        Assert.Equal(56, RobotStations.Points.Count + RobotStations.FailedPoints.Count);
    }

    [Fact]
    public void FlangePosition_Home_装配位姿法兰中心()
    {
        var (x, y, z) = RobotKinematics.FlangePosition(RobotPose.Home);
        Assert.Equal(530.5, x, 6);
        Assert.Equal(0.0, y, 6);
        Assert.Equal(889.1, z, 6);
    }

    [Fact]
    public void SolveReach_可达点_法兰精确落在目标()
    {
        // 目标侧向 |y|≤46（底座 ±5° 限幅可达域，见 RobotKinematics.J1LimitDeg）
        var target = (X: 560.0, Y: 0.0, Z: 420.0);
        var pose = RobotKinematics.SolveReach(target.X, target.Y, target.Z, new RobotPose(0, 20, 10, 0, 30, 0));
        Assert.NotNull(pose);

        var (fx, fy, fz) = RobotKinematics.FlangePosition(pose.Value);
        Assert.InRange(fx - target.X, -ToleranceMm, ToleranceMm);
        Assert.InRange(fy - target.Y, -ToleranceMm, ToleranceMm);
        Assert.InRange(fz - target.Z, -ToleranceMm, ToleranceMm);
    }

    [Fact]
    public void SolveReach_不可达点_返回Null()
    {
        // 半径 3000mm 远超模型可达域，应解算失败而非给出错位姿态
        var pose = RobotKinematics.SolveReach(3000.0, 0.0, 500.0, RobotPose.Home);
        Assert.Null(pose);
    }

    [Fact]
    public void SolveReach_侧向超出底座限幅_返回Null()
    {
        // |y|=100 超出底座 ±5° 限幅的侧向可达域（≈46mm），应拒绝而非解出超限姿态
        var pose = RobotKinematics.SolveReach(560.0, 100.0, 420.0, new RobotPose(0, 20, 10, 0, 30, 0));
        Assert.Null(pose);
    }

    /// <summary>底座限幅验收：全部可用点位工作/接近姿态 |J1| ≤ ±5°（常量阈值）（底座近固定，方位差异由其余关节补偿）。</summary>
    [Fact]
    public void RobotStations_全部点位_底座J1不超限幅()
    {
        foreach (var station in RobotStations.Points)
        {
            if (station.MarkerX == 0 && station.MarkerY == 0 && station.MarkerZ == 0)
            {
                continue; // 原点
            }

            Assert.True(Math.Abs(station.Work.J1) <= RobotKinematics.J1LimitDeg + 1e-6,
                $"工位 {station.Name} Work J1={station.Work.J1:F2}° 超出 ±{RobotKinematics.J1LimitDeg}° 限幅");
            Assert.True(Math.Abs(station.Transit.J1) <= RobotKinematics.J1LimitDeg + 1e-6,
                $"工位 {station.Name} Transit J1={station.Transit.J1:F2}° 超出 ±{RobotKinematics.J1LimitDeg}° 限幅");
            if (station.Pre is not null)
            {
                Assert.True(Math.Abs(station.Pre.Value.J1) <= RobotKinematics.J1LimitDeg + 1e-6,
                    $"工位 {station.Name} Pre J1={station.Pre.Value.J1:F2}° 超出 ±{RobotKinematics.J1LimitDeg}° 限幅");
            }
        }
    }

    /// <summary>核心验收：全部工位的工作/接近姿态法兰落点与标记（含悬停高度）误差 < 0.001mm。</summary>
    [Fact]
    public void RobotStations_全部工位_法兰精确落在标记点位()
    {
        foreach (var station in RobotStations.Points)
        {
            var isHome = station.MarkerX == 0 && station.MarkerY == 0 && station.MarkerZ == 0;
            if (isHome)
            {
                continue; // 原点无作业语义
            }

            var work = RobotKinematics.FlangePosition(station.Work);
            Assert.InRange(work.Item1 - station.MarkerX, -ToleranceMm, ToleranceMm);
            Assert.InRange(work.Item2 - station.MarkerY, -ToleranceMm, ToleranceMm);
            Assert.InRange(work.Item3 - station.MarkerZ, -ToleranceMm, ToleranceMm);

            var transit = RobotKinematics.FlangePosition(station.Transit);
            Assert.InRange(transit.Item1 - station.MarkerX, -ToleranceMm, ToleranceMm);
            Assert.InRange(transit.Item2 - station.MarkerY, -ToleranceMm, ToleranceMm);
            Assert.InRange(transit.Item3 - (station.MarkerZ + RobotStations.TransitHoverHeight), -ToleranceMm, ToleranceMm);
        }
    }

    /// <summary>姿态有效性验收：全部可用点位的工作姿态为明显弯曲构型（相对 Home 有可见关节行程，
    /// 底座限幅后主视觉由 J2/J3/J5 承担）。</summary>
    [Fact]
    public void RobotStations_全部点位_工作姿态有明显关节行程()
    {
        foreach (var station in RobotStations.Points)
        {
            if (station.MarkerX == 0 && station.MarkerY == 0 && station.MarkerZ == 0)
            {
                continue; // 原点
            }

            Assert.True(station.Work.MaxDelta(RobotPose.Home) > 10.0,
                $"工位 {station.Name} Work 姿态相对 Home 行程 {station.Work.MaxDelta(RobotPose.Home):F1}° 过小");
        }
    }}
