namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>
/// 货架布局定义（3D 示意与抓取点位共用，装配位姿世界系 mm）。
/// 两货架前后两排并列在机器人【正前方】小扇形内（列沿 Y 展开 ±50mm、深度沿 X 分两排），
/// 使全部货位方位角落在底座 J1 限幅窗口（±15°，见 <see cref="RobotKinematics.J1LimitDeg"/>）内：
/// 货架 1（A01–E05）近排（抓取点 x≈420）、货架 2（P01–P25）远排（抓取点 x≈580）。
/// 均为垂直立柱 + 水平悬臂托板 + 外端 U 形挡块，托板朝向机器人。
/// 抓取点位 = 托板中心上方（法兰末端贴合样品），由 <see cref="RobotKinematics.SolveReach"/> 精确反解。
/// </summary>
public static class RackLayout
{
    /// <summary>货架列数 / 层数。</summary>
    public const int ColumnCount = 5;
    public const int LevelCount = 5;

    /// <summary>货架 1（近排）立柱中心 X / 货架 2（远排）立柱中心 X（托板朝 -X 伸向机器人）。</summary>
    public const double PostXNear = 520.0;
    public const double PostXFar = 680.0;

    /// <summary>立柱高度（mm）。</summary>
    public const double PostHeight = 760.0;

    /// <summary>列间距（沿 Y，mm）：收拢到 ±50 保证方位角落在底座限幅窗口内。</summary>
    public const double ColumnPitch = 25.0;

    /// <summary>层间距（沿 Z，mm）。</summary>
    public const double LevelPitch = 115.0;

    /// <summary>最下层托板面高度（mm）。</summary>
    public const double BaseLevelZ = 150.0;

    /// <summary>托板尺寸：伸出长 × 宽 × 厚，mm。</summary>
    public const double PlateLengthX = 100.0;
    public const double PlateWidthY = 26.0;
    public const double PlateThickness = 8.0;

    /// <summary>抓取点距板面高度：以法兰末端为抓取点校位（末端贴合样品顶面）。</summary>
    public const double GraspHoverZ = 8.0;

    /// <summary>U 形挡块尺寸：厚（X）× 宽（Y）× 高（Z），立沿在托板外端，样品立插槽内。</summary>
    public const double BlockThicknessX = 36.0;
    public const double BlockHeightZ = 55.0;

    /// <summary>货架立柱中心 X（rack 0 = 近排货架 1，rack 1 = 远排货架 2）。</summary>
    public static double PostXAt(int rack) => rack == 0 ? PostXNear : PostXFar;

    /// <summary>标准朝向托板中心 X（立柱 - 板厚/2 - 伸出长/2）：近排 420 / 远排 580。</summary>
    public static double PlateCenterXAt(int rack) => PostXAt(rack) - 20.0 - PlateLengthX / 2.0;

    /// <summary>U 形挡块中心 X（托板外端内收 20mm，与视口渲染一致）。</summary>
    public static double BlockCenterXAt(int rack) => PlateCenterXAt(rack) - PlateLengthX / 2.0 + BlockThicknessX / 2.0;

    /// <summary>列的 Y 坐标：沿 Y 收拢展开 -90…+90（底座限幅窗口内的最大侧向跨度）。</summary>
    public static double ColumnY(int column) => -50.0 + column * ColumnPitch;

    /// <summary>第 level 层托板面高度 Z。</summary>
    public static double LevelZ(int level) => BaseLevelZ + level * LevelPitch;

    /// <summary>单个货位定义：名称 + 法兰抓取对位点（U 形挡块上方，世界系 mm）+ 预接近点（水平插入路径起点）。</summary>
    public sealed record SlotPoint(string Name, double X, double Y, double Z, double PreX, double PreY, double PreZ);

    /// <summary>枚举全部货位（货架 1：A01–E05 近排；货架 2：P01–P25 远排）。</summary>
    public static IEnumerable<SlotPoint> Slots()
    {
        for (var rack = 0; rack < 2; rack++)
        {
            var blockX = BlockCenterXAt(rack);
            for (var c = 0; c < ColumnCount; c++)
            {
                var cy = ColumnY(c);
                for (var l = 0; l < LevelCount; l++)
                {
                    // 抓取点 = U 形挡块顶面上方（样品立插 U 槽，法兰末端贴合样品顶）
                    var gz = LevelZ(l) + PlateThickness / 2.0 + BlockHeightZ + GraspHoverZ;
                    var name = rack == 0
                        ? $"{(char)('A' + l)}{c + 1:D2}"          // A01–E05（近排）
                        : $"P{l * ColumnCount + c + 1:D2}";       // P01–P25（远排）
                    // 抓取点/预接近点 = U 块中心与其内侧 60mm（挡块与立柱间隙，水平插入路径起点不碰立柱）
                    yield return new SlotPoint(name, blockX, cy, gz, blockX + 60.0, cy, gz + 30.0);
                }
            }
        }
    }
}
