namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>三维向量（机器人运动学内部类型，单位 mm；不引用任何 WPF 类型）。</summary>
public readonly record struct Vec3(double X, double Y, double Z)
{
    public static readonly Vec3 Zero = new(0, 0, 0);

    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static Vec3 operator -(Vec3 a) => new(-a.X, -a.Y, -a.Z);

    public static Vec3 operator *(Vec3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);

    public static Vec3 operator *(double k, Vec3 a) => a * k;

    /// <summary>点积。</summary>
    public static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    /// <summary>叉积。</summary>
    public static Vec3 Cross(Vec3 a, Vec3 b) => new(
        a.Y * b.Z - a.Z * b.Y,
        a.Z * b.X - a.X * b.Z,
        a.X * b.Y - a.Y * b.X);

    public static Vec3 operator /(Vec3 a, double k) => new(a.X / k, a.Y / k, a.Z / k);

    public double Length => Math.Sqrt(Dot(this, this));

    /// <summary>单位化（零向量原样返回）。</summary>
    public Vec3 Normalized()
    {
        var len = Length;
        return len < 1e-12 ? this : this / len;
    }
}

/// <summary>3×3 旋转矩阵（行主序；列向量为刚体坐标轴在参考系中的方向）。右手系。</summary>
public readonly struct Mat3
{
    private readonly double _m0, _m1, _m2, _m3, _m4, _m5, _m6, _m7, _m8;

    private Mat3(double m0, double m1, double m2, double m3, double m4, double m5, double m6, double m7, double m8)
    {
        _m0 = m0; _m1 = m1; _m2 = m2;
        _m3 = m3; _m4 = m4; _m5 = m5;
        _m6 = m6; _m7 = m7; _m8 = m8;
    }

    public static readonly Mat3 Identity = new(1, 0, 0, 0, 1, 0, 0, 0, 1);

    public double this[int row, int col] => (row, col) switch
    {
        (0, 0) => _m0, (0, 1) => _m1, (0, 2) => _m2,
        (1, 0) => _m3, (1, 1) => _m4, (1, 2) => _m5,
        (2, 0) => _m6, (2, 1) => _m7, (2, 2) => _m8,
        _ => throw new IndexOutOfRangeException(),
    };

    /// <summary>由三个列向量（X/Y/Z 轴方向）构造。</summary>
    public static Mat3 FromColumns(Vec3 x, Vec3 y, Vec3 z) => new(
        x.X, y.X, z.X,
        x.Y, y.Y, z.Y,
        x.Z, y.Z, z.Z);

    /// <summary>绕 X 轴右手旋转（度）。</summary>
    public static Mat3 Rx(double deg)
    {
        var (s, c) = SinCos(deg);
        return new Mat3(1, 0, 0, 0, c, -s, 0, s, c);
    }

    /// <summary>绕 Y 轴右手旋转（度）。</summary>
    public static Mat3 Ry(double deg)
    {
        var (s, c) = SinCos(deg);
        return new Mat3(c, 0, s, 0, 1, 0, -s, 0, c);
    }

    /// <summary>绕 Z 轴右手旋转（度）。</summary>
    public static Mat3 Rz(double deg)
    {
        var (s, c) = SinCos(deg);
        return new Mat3(c, -s, 0, s, c, 0, 0, 0, 1);
    }

    /// <summary>绕单位轴右手旋转（ Rodrigues 公式，度）。</summary>
    public static Mat3 AxisAngle(Vec3 axis, double deg)
    {
        var k = axis.Normalized();
        var (s, c) = SinCos(deg);
        var v = 1 - c;
        return new Mat3(
            c + k.X * k.X * v, k.X * k.Y * v - k.Z * s, k.X * k.Z * v + k.Y * s,
            k.Y * k.X * v + k.Z * s, c + k.Y * k.Y * v, k.Y * k.Z * v - k.X * s,
            k.Z * k.X * v - k.Y * s, k.Z * k.Y * v + k.X * s, c + k.Z * k.Z * v);
    }

    private static (double Sin, double Cos) SinCos(double deg)
    {
        var rad = deg * Math.PI / 180.0;
        return (Math.Sin(rad), Math.Cos(rad));
    }

    public static Mat3 operator *(Mat3 a, Mat3 b)
    {
        return new Mat3(
            a[0, 0] * b[0, 0] + a[0, 1] * b[1, 0] + a[0, 2] * b[2, 0],
            a[0, 0] * b[0, 1] + a[0, 1] * b[1, 1] + a[0, 2] * b[2, 1],
            a[0, 0] * b[0, 2] + a[0, 1] * b[1, 2] + a[0, 2] * b[2, 2],
            a[1, 0] * b[0, 0] + a[1, 1] * b[1, 0] + a[1, 2] * b[2, 0],
            a[1, 0] * b[0, 1] + a[1, 1] * b[1, 1] + a[1, 2] * b[2, 1],
            a[1, 0] * b[0, 2] + a[1, 1] * b[1, 2] + a[1, 2] * b[2, 2],
            a[2, 0] * b[0, 0] + a[2, 1] * b[1, 0] + a[2, 2] * b[2, 0],
            a[2, 0] * b[0, 1] + a[2, 1] * b[1, 1] + a[2, 2] * b[2, 1],
            a[2, 0] * b[0, 2] + a[2, 1] * b[1, 2] + a[2, 2] * b[2, 2]);
    }

    /// <summary>变换向量（旋转）。</summary>
    public Vec3 Apply(Vec3 v) => new(
        _m0 * v.X + _m1 * v.Y + _m2 * v.Z,
        _m3 * v.X + _m4 * v.Y + _m5 * v.Z,
        _m6 * v.X + _m7 * v.Y + _m8 * v.Z);

    public static Vec3 operator *(Mat3 m, Vec3 v) => m.Apply(v);

    /// <summary>转置（即逆）。</summary>
    public Mat3 Transpose() => new(_m0, _m3, _m6, _m1, _m4, _m7, _m2, _m5, _m8);

    public bool Equals(Mat3 other) =>
        Math.Abs(_m0 - other._m0) < 1e-9 && Math.Abs(_m1 - other._m1) < 1e-9 && Math.Abs(_m2 - other._m2) < 1e-9
        && Math.Abs(_m3 - other._m3) < 1e-9 && Math.Abs(_m4 - other._m4) < 1e-9 && Math.Abs(_m5 - other._m5) < 1e-9
        && Math.Abs(_m6 - other._m6) < 1e-9 && Math.Abs(_m7 - other._m7) < 1e-9 && Math.Abs(_m8 - other._m8) < 1e-9;

    public override bool Equals(object? obj) => obj is Mat3 m && Equals(m);

    public override int GetHashCode() => 0;
}

/// <summary>
/// 机器人运动学（ABB IRB1200 装配；关节轴与轴心与 Assets/Robot/rig.json 一致，单位 mm / 度，右手系）。
/// 结构：J1 竖轴回转 + J2/J3 平行横轴两连杆臂 + J4/J5/J6 球形腕（J4 与 J6 共线，J5 垂直，三轴交于腕心）。
/// 正运动学与三维视口的嵌套 RotateTransform3D 变换链等价（由 RobotKinematicsTests 对照 WPF 变换验证）。
/// </summary>
public static class RobotKinematics
{
    /// <summary>J1–J6 轴心（机器人自身坐标系、零位）。</summary>
    public static readonly Vec3[] Pivots =
    [
        new(0, 0, 0), new(0, 0, 400), new(20, 0, 880), new(288, 0, 889), new(449, 0, 889), new(528, 0, 889),
    ];

    /// <summary>J1–J6 轴向（机器人自身坐标系）。</summary>
    public static readonly Vec3[] Axes =
    [
        new(0, 0, 1), new(0, 1, 0), new(0, 1, 0), new(1, 0, 0), new(0, 1, 0), new(1, 0, 0),
    ];

    /// <summary>零位腕心（J4/J5/J6 三轴交点）：由腕部关节圆柱（wrist_tilt 回转体 x 402–498、半径 46）的轴心拟合而得。
    /// 2026-12-21 修正：原取法兰面 x=500，偏离真实 J5 轴心 51mm，导致 J5 大角度弯折时腕部关节圆柱甩出腕壳、看起来脱开。</summary>
    public static readonly Vec3 WristCenterHome = new(449, 0, 889);

    /// <summary>零位工具中心点 TCP（夹爪两指中点、指面前端；由 gripper.stl 指尖包围盒 717.5–742.5 / ±12.5 / 871.6–879.6 取定）。
    /// 工具坐标系与零位机器人坐标系同向：+X 为进给方向（指向夹指尖），+Y 为两指开合方向，+Z 指向夹爪上方。</summary>
    public static readonly Vec3 ToolCenterHome = new(740, 0, 875.6);

    /// <summary>机器人末端位姿。</summary>
    public readonly record struct Pose(Vec3 Position, Mat3 Orientation);

    /// <summary>正运动学：由六轴角求工具中心点位置与工具姿态（各轴角，度）。
    /// 与视口的嵌套关节链同构：姿态 R = R1·R2·…·R6；位置上 J6 为最内层，故从 J6 到 J1 依次绕各轴心旋转。</summary>
    public static Pose Forward(IReadOnlyList<double> angles)
    {
        var rotations = new Mat3[6];
        var r = Mat3.Identity;
        for (var i = 0; i < 6; i++)
        {
            rotations[i] = Mat3.AxisAngle(Axes[i], angles[i]);
            r = r * rotations[i];
        }

        var p = ToolCenterHome;
        for (var i = 5; i >= 0; i--)
        {
            p = Pivots[i] + rotations[i] * (p - Pivots[i]);
        }

        return new Pose(p, r);
    }

    /// <summary>把角度归一到 (−180, 180]。</summary>
    public static double NormalizeDegrees(double deg)
    {
        var a = deg % 360.0;
        if (a <= -180.0)
        {
            a += 360.0;
        }
        else if (a > 180.0)
        {
            a -= 360.0;
        }

        return a;
    }

    /// <summary>
    /// 连杆上一点的位置：把零位机器人坐标系中的点 <paramref name="point"/> 经 J(firstJoint+1)…J(lastJoint+1) 的关节变换
    /// （最内层先变换）映射到当前基座坐标系。用于碰撞模型取关节位置：肩点只随 J1，肘点随 J1–J2，腕心随 J1–J3。
    /// </summary>
    public static Vec3 TransformPoint(IReadOnlyList<double> angles, Vec3 point, int firstJoint = 0, int lastJoint = 5)
    {
        var p = point;
        for (var i = lastJoint; i >= firstJoint; i--)
        {
            var rot = Mat3.AxisAngle(Axes[i], angles[i]);
            p = Pivots[i] + rot * (p - Pivots[i]);
        }

        return p;
    }

    /// <summary>
    /// 逆运动学全部解：由工具中心点位置与工具姿态求落在 ABB 轴限幅内的所有六轴角（肘上/肘下 × 腕部两组，最多 4 组）。
    /// 不可达返回空表。
    /// </summary>
    public static IReadOnlyList<double[]> InverseAll(Vec3 toolPosition, Mat3 toolOrientation)
    {
        // 腕心 = 工具点沿工具 X 轴（进给方向）回退 (TCP − 腕心) 的零位偏移
        var wrist = toolPosition - toolOrientation * (ToolCenterHome - WristCenterHome);
        var solutions = new List<double[]>();

        foreach (var elbowUp in new[] { true, false })
        {
            var arm = SolveArm(wrist, elbowUp);
            if (arm is null)
            {
                continue;
            }

            var (q1, q2, q3) = arm.Value;

            // 腕部：R_arm·Rx(q4)·Ry(q5)·Rx(q6) = R_t → X-Y-X 欧拉角分解（在 J1 坐标系内）。
            //   列 0：M·e1 = (cos b, sin a·sin b, −cos a·sin b)；行 0：e1ᵀ·M = (cos b, sin b·sin c, sin b·cos c)
            //   b 取 [0°,180°]；等价第二解 (a+180°, −b, c+180°)，两者都可能落在 J5 ±130° 限幅内
            var rt = Mat3.Rz(-q1) * toolOrientation;
            var m = Mat3.Ry(-(q2 + q3)) * rt;
            double a;
            double b;
            double c;
            var sinB = Math.Sqrt(m[1, 0] * m[1, 0] + m[2, 0] * m[2, 0]);
            if (sinB < 1e-9)
            {
                // 退化（J5 = 0° 或 180°）：Rx(a)Ry(b)Rx(c) 只取决于 a±c；取 a = c = 0，
                // b = 0° 时为有效解，b = 180° 超出 J5 限幅（±130°）由限幅筛选自然剔除
                a = 0;
                b = m[0, 0] > 0 ? 0.0 : 180.0;
                c = 0;
            }
            else
            {
                a = ToDeg(Math.Atan2(m[1, 0], -m[2, 0]));
                b = ToDeg(Math.Atan2(sinB, m[0, 0]));
                c = ToDeg(Math.Atan2(m[0, 1], m[0, 2]));
            }

            foreach (var flip in new[] { false, true })
            {
                var q = new[]
                {
                    NormalizeDegrees(q1),
                    NormalizeDegrees(q2),
                    NormalizeDegrees(q3),
                    NormalizeDegrees(flip ? a + 180.0 : a),
                    NormalizeDegrees(flip ? -b : b),
                    NormalizeDegrees(flip ? c + 180.0 : c),
                };
                if (RobotPoses.IsWithinLimits(q))
                {
                    solutions.Add(q);
                }
            }
        }

        return solutions;
    }

    /// <summary>
    /// 逆运动学：由工具中心点位置与工具姿态求六轴角（机器人自身坐标系）。
    /// 在全部限幅内解中，取相对 <paramref name="reference"/> 最大轴行程最小的一组；不可达或全部超限时返回 null。
    /// </summary>
    public static double[]? Inverse(Vec3 toolPosition, Mat3 toolOrientation, IReadOnlyList<double>? reference = null)
    {
        var best = default(double[]);
        var bestTravel = double.MaxValue;
        foreach (var q in InverseAll(toolPosition, toolOrientation))
        {
            var travel = 0.0;
            if (reference is { Count: 6 })
            {
                for (var i = 0; i < 6; i++)
                {
                    travel = Math.Max(travel, Math.Abs(NormalizeDegrees(q[i] - reference[i])));
                }
            }

            if (travel < bestTravel)
            {
                bestTravel = travel;
                best = q;
            }
        }

        return best;
    }

    /// <summary>臂部两连杆平面解（在含 J1 竖轴的平面内，r 为到竖轴的径向距离）：返回 (q1, q2, q3)，不可达返回 null。</summary>
    private static (double Q1, double Q2, double Q3)? SolveArm(Vec3 wrist, bool elbowUp)
    {
        var q1 = ToDeg(Math.Atan2(wrist.Y, wrist.X));
        var r = Math.Sqrt(wrist.X * wrist.X + wrist.Y * wrist.Y);
        var z = wrist.Z;

        // 零位几何：肩 S=(0,400)、肘 E0=(20,880)、腕 W0=(500,889)（平面坐标 x=径向, z）
        const double sx = 0, sz = 400, ex = 20, ez = 880, wx = 449, wz = 889;   // 腕 = WristCenterHome
        var l1 = Math.Sqrt((ex - sx) * (ex - sx) + (ez - sz) * (ez - sz));
        var l2 = Math.Sqrt((wx - ex) * (wx - ex) + (wz - ez) * (wz - ez));
        var d = Math.Sqrt(r * r + (z - sz) * (z - sz));
        if (d < 1e-6 || d > l1 + l2 + 1e-6 || d < Math.Abs(l1 - l2) - 1e-6)
        {
            return null;
        }

        var cosAlpha = (l1 * l1 + d * d - l2 * l2) / (2 * l1 * d);
        var alpha = Math.Acos(Math.Max(-1.0, Math.Min(1.0, cosAlpha)));
        var beta = Math.Atan2(z - sz, r);

        // 平面内角度以 +r 方向为 0、朝 +z 为正；绕 +Y 轴右手旋转使该角度减小 q
        var thetaUpper = beta + (elbowUp ? alpha : -alpha);
        var q2 = ToDeg(Math.Atan2(ez - sz, ex - sx) - thetaUpper);

        var elbowX = sx + l1 * Math.Cos(thetaUpper);
        var elbowZ = sz + l1 * Math.Sin(thetaUpper);
        var thetaFore = Math.Atan2(z - elbowZ, r - elbowX);
        var q3 = ToDeg(Math.Atan2(wz - ez, wx - ex) - thetaFore) - q2;

        return (q1, q2, q3);
    }

    private static double ToDeg(double rad) => rad * 180.0 / Math.PI;
}
