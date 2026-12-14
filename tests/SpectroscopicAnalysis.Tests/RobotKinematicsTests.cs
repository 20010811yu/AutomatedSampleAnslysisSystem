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

    /// <summary>货架货位：2 货架 × 5 列 × 5 层 = 50 个，命名 A01–E05 / P01–P25，全部进入点位库。</summary>
    [Fact]
    public void RobotStations_货架货位_50个且命名正确()
    {
        var names = RobotStations.Points.Select(p => p.Name).ToList();
        Assert.Equal(50, RackLayout.ColumnCount * RackLayout.LevelCount * 2);
        foreach (var slot in RackLayout.Slots())
        {
            Assert.Contains(slot.Name, names);
            Assert.True(RobotStations.TryGet(slot.Name, out _), $"货位 {slot.Name} 未进入点位库");
        }

        Assert.Equal("A01", RackLayout.Slots().First().Name);
        Assert.Equal("P25", RackLayout.Slots().Last().Name);
        Assert.Equal(56, names.Count); // 6 工位 + 50 货位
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
        // 目标侧向 |y|≤137（底座 ±15° 限幅可达域，见 RobotKinematics.J1LimitDeg）
        var target = (X: 560.0, Y: 100.0, Z: 420.0);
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
        // |y|=180 超出底座 ±15° 限幅的侧向可达域（≈137mm），应拒绝而非解出超限姿态
        var pose = RobotKinematics.SolveReach(560.0, 180.0, 420.0, new RobotPose(0, 20, 10, 0, 30, 0));
        Assert.Null(pose);
    }

    /// <summary>底座限幅验收：全部点位工作/接近姿态 |J1| ≤ 15°（底座近固定，方位差异由其余关节补偿）。</summary>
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

    /// <summary>工作姿态应带腕部装饰角（J4/J6 非零）；个别不可达点允许零装饰角降级，但绝大多数工位应参与。</summary>
    [Fact]
    public void RobotStations_工作姿态_带腕部装饰角()
    {
        var total = 0;
        var articulated = 0;
        foreach (var station in RobotStations.Points)
        {
            if (station.MarkerX == 0 && station.MarkerY == 0 && station.MarkerZ == 0)
            {
                continue; // 原点
            }

            total++;
            if (Math.Abs(station.Work.J4) > 1e-6 && Math.Abs(station.Work.J6) > 1e-6)
            {
                articulated++;
            }
        }

        Assert.True(articulated >= total * 0.8, $"腕部参与姿态变换的点位 {articulated}/{total}，应 ≥80%");
    }
}
