namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>
/// 机器人静态姿态库（依据 docs/ABB IRB1200机器人运动规则图解.docx 整理的 ABB IRB 1200 运动规则设计）。
/// 各轴限幅取自 ABB 官方规格书（3HAC081417-010 §1.10.1）：
/// 轴1 旋转 ±170° / 轴2 手臂 +135°~−100° / 轴3 手臂 +70°~−200° / 轴4 手腕 ±270° / 轴5 弯曲 ±130° / 轴6 转向 ±400°。
/// 两个虚拟目标点位均为六轴协作姿态（每轴相对原点均有位移），用于演示多关节联动。
/// </summary>
public static class RobotPoses
{
    /// <summary>轴限幅（度）：[下限, 上限]，索引 0–5 对应 J1–J6。</summary>
    public static readonly (double Min, double Max)[] Limits =
    [
        (-170, 170),   // J1 旋转动作
        (-100, 135),   // J2 手臂动作（肩）
        (-200, 70),    // J3 手臂动作（肘）
        (-270, 270),   // J4 手腕动作
        (-130, 130),   // J5 弯曲动作
        (-400, 400),   // J6 转向动作
    ];

    /// <summary>原点姿态（全零位）。</summary>
    public static readonly double[] Home = [0, 0, 0, 0, 0, 0];

    /// <summary>
    /// 点位A：右前高位伸展——底座右转 90°、大臂前抬、小臂下压、腕部拧转、俯仰低头、法兰回转 180°，
    /// 六轴同时偏离原点（多关节协作到位）。
    /// </summary>
    public static readonly double[] PointA = [90, 45, -60, 90, -30, 180];

    /// <summary>
    /// 点位B：左后低姿收拢——底座左转 60°、大臂后仰、小臂上折、腕部反向拧转、俯仰抬头、法兰反向回转，
    /// 六轴同时偏离原点且与点位A 各轴符号/幅度差异明显（往返演示联动效果）。
    /// </summary>
    public static readonly double[] PointB = [-60, -40, 50, -135, 60, -90];

    /// <summary>校验六轴角度是否全部落在 ABB 轴限幅内（长度须为 6）。</summary>
    public static bool IsWithinLimits(double[] angles)
    {
        if (angles.Length != Limits.Length)
        {
            return false;
        }

        for (var i = 0; i < angles.Length; i++)
        {
            if (angles[i] < Limits[i].Min || angles[i] > Limits[i].Max)
            {
                return false;
            }
        }

        return true;
    }
}
