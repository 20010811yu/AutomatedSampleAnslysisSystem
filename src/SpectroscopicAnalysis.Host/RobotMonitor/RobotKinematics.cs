namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>
/// 机器人运动学（纯 C#，xUnit 可测）：法兰盘正解 FK + 工作姿态反解 IK。
/// 模型：串联关节链——每个关节绕自身装配位姿轴旋转，转轴随父关节变换累积
/// （与渲染视觉树的嵌套 Transform 层级一致，rig.json 定义装配位姿轴），单位 mm / 度。
/// 用途：工位/货位 Work/Transit/Pre 姿态由标记坐标精确反解（误差 < 0.001mm）；
/// J4/J6 可给定期望角（腕部三轴汇聚在法兰附近，装饰角由其余四轴迭代补偿，落点精度不变）。
/// </summary>
public static class RobotKinematics
{
    /// <summary>装配位姿（全零关节角）下的法兰盘中心（wrist_disk 中心，世界系 mm）。</summary>
    private static readonly double[] FlangeHome = [530.5, 0.0, 889.1];

    /// <summary>
    /// 底座 J1 限幅（度）：演示场景底座近固定（±5° 微调），侧向目标由大臂/小臂姿态协助到达。
    /// 本臂 J2–J5 同平面、J4/J6 仅滚转，侧向可达域 ≈ 530.5·sin(J1)，±5° 时约 ±46mm——
    /// 超出侧向范围的点位解算失败，由 <see cref="RobotStations"/> 自动丢弃并记录（不阻断启动）。
    /// </summary>
    public const double J1LimitDeg = 5.0;

    /// <summary>关节装配位姿轴定义：pivot 为转轴过点，direction 为转轴方向（与 rig.json 一致）。</summary>
    private static readonly (double[] Pivot, double[] Axis)[] Joints =
    [
        ([0.0, 0.0, 0.0], [0.0, 0.0, 1.0]),     // J1（基座回转，Z 轴）
        ([61.5, 0.0, 230.0], [0.0, 1.0, 0.0]),  // J2（大臂俯仰，Y 轴）
        ([10.0, 0.0, 470.0], [0.0, 1.0, 0.0]),  // J3（小臂俯仰，Y 轴）
        ([288.0, 0.0, 889.0], [1.0, 0.0, 0.0]), // J4（腕回转，X 轴）
        ([500.0, 0.0, 889.0], [0.0, 1.0, 0.0]), // J5（腕俯仰，Y 轴）
        ([528.0, 0.0, 889.0], [1.0, 0.0, 0.0]), // J6（法兰回转，X 轴）
    ];

    /// <summary>
    /// 法兰落点（世界系 mm）：串联关节链正解——每个关节绕"经父关节累积变换后的轴"旋转，
    /// 与渲染视觉树（嵌套 RotateTransform）完全一致。
    /// </summary>
    public static (double X, double Y, double Z) FlangePosition(in RobotPose pose)
    {
        var p = (double[])FlangeHome.Clone();
        var rot = new double[3, 3];   // 累积旋转（父→子），作用于装配位姿轴；初始为单位阵
        for (var i = 0; i < 3; i++)
        {
            rot[i, i] = 1.0;
        }
        for (var i = 0; i < 6; i++)
        {
            var ang = pose[i];
            var (pivot, axis) = Joints[i];
            if (ang != 0)
            {
                // 轴随父关节变换到当前世界位姿
                var pw = ApplyRot(rot, pivot);
                var aw = ApplyRot(rot, axis);
                Rotate(ref p, ang, pw, aw);
                AccumulateRotation(ref rot, ang, axis);
            }
        }

        return (p[0], p[1], p[2]);
    }

    /// <summary>用累积旋转矩阵变换向量。</summary>
    private static double[] ApplyRot(double[,] r, double[] v) =>
    [
        r[0, 0] * v[0] + r[0, 1] * v[1] + r[0, 2] * v[2],
        r[1, 0] * v[0] + r[1, 1] * v[1] + r[1, 2] * v[2],
        r[2, 0] * v[0] + r[2, 1] * v[1] + r[2, 2] * v[2],
    ];

    /// <summary>累积旋转：rot ← R(axis, ang) · rot（R 为绕过原点轴的旋转矩阵）。</summary>
    private static void AccumulateRotation(ref double[,] rot, double ang, double[] axis)
    {
        var len = Math.Sqrt(axis[0] * axis[0] + axis[1] * axis[1] + axis[2] * axis[2]);
        var (ux, uy, uz) = (axis[0] / len, axis[1] / len, axis[2] / len);
        var a = ang * Math.PI / 180.0;
        var (c, s) = (Math.Cos(a), Math.Sin(a));
        // R
        var r = new double[3, 3];
        r[0, 0] = c + ux * ux * (1 - c);
        r[0, 1] = ux * uy * (1 - c) - uz * s;
        r[0, 2] = ux * uz * (1 - c) + uy * s;
        r[1, 0] = uy * ux * (1 - c) + uz * s;
        r[1, 1] = c + uy * uy * (1 - c);
        r[1, 2] = uy * uz * (1 - c) - ux * s;
        r[2, 0] = uz * ux * (1 - c) - uy * s;
        r[2, 1] = uz * uy * (1 - c) + ux * s;
        r[2, 2] = c + uz * uz * (1 - c);
        // rot ← R · rot
        var outm = new double[3, 3];
        for (var i = 0; i < 3; i++)
        {
            for (var j = 0; j < 3; j++)
            {
                for (var k = 0; k < 3; k++)
                {
                    outm[i, j] += r[i, k] * rot[k, j];
                }
            }
        }

        rot = outm;
    }

    /// <summary>
    /// 工作姿态反解：Gauss-Newton 增广最小二乘数值解 (J1,J2,J3,J5) 使法兰精确落在 (x,y,z)，
    /// 正则项把解拉向 seed（锁定肘部构型分支，姿态自然）。
    /// J4/J6 由调用方给定期望角（默认 0；给定非零值时其余四轴由迭代补偿位置，
    /// 使腕部关节也参与姿态变换而落点精度不变）。
    /// 未收敛（含目标超出可达域）返回 null，调用方记录日志回退。
    /// </summary>
    public static RobotPose? SolveReach(double x, double y, double z, in RobotPose seed,
        double j4 = 0.0, double j6 = 0.0)
    {
        // 初值：J1 取 atan2(y,x) 夹取到限幅窗口（底座近固定，方位差由其余关节姿态补偿），其余取 seed
        const double flangeHomeX = 530.5;
        if (Math.Abs(y) > flangeHomeX)
        {
            return null;
        }

        // 快速拒绝：目标侧向超出限幅可达域（530.5·sin(J1Limit)≈137mm，留 5mm 裕量），避免落入慢速网格兜底
        if (Math.Abs(y) > flangeHomeX * Math.Sin(J1LimitDeg * Math.PI / 180.0) + 5.0)
        {
            return null;
        }

        var j1Base = Math.Clamp(Math.Atan2(y, x) * 180.0 / Math.PI, -J1LimitDeg, J1LimitDeg);
        // 多初值重试：J4/J6 非零时 Y 不只由 J1 决定，方位角估计可能偏离，多分支+seed 兜底
        double[] j1Candidates =
        [
            NormalizeAngle(j1Base),
            NormalizeAngle(seed.J1),
            NormalizeAngle(Math.Clamp(j1Base * 2.0, -J1LimitDeg, J1LimitDeg)),
            NormalizeAngle(-j1Base),
        ];
        var q = new[] { j1Base, seed.J2, seed.J3, seed.J5 };
        var seedQ = new[] { j1Base, seed.J2, seed.J3, seed.J5 };

        // 残差 7 行：[三轴位置误差, 四轴正则项]；位置权重 1，正则权重弱（仅定分支、不碍精度）
        double[] Residual(double[] qi, double wAngle)
        {
            var (fx, fy, fz) = FlangePosition(new RobotPose(qi[0], qi[1], qi[2], j4, qi[3], j6));
            return
            [
                fx - x,
                fy - y,
                fz - z,
                wAngle * (qi[0] - seedQ[0]),
                wAngle * (qi[1] - seedQ[1]),
                wAngle * (qi[2] - seedQ[2]),
                wAngle * (qi[3] - seedQ[3]),
            ];
        }

        // 阶段一（带正则，稳定收敛到 seed 附近构型）；阶段二（无正则，抛光到位置残差 ~0）
        bool Iterate(double wAngle, double positionTolMm, int maxIter, double damping)
        {
            for (var iter = 0; iter < maxIter; iter++)
            {
                var r = Residual(q, wAngle);
                if (Math.Abs(r[0]) < positionTolMm && Math.Abs(r[1]) < positionTolMm && Math.Abs(r[2]) < positionTolMm)
                {
                    return true;
                }

                // 数值雅可比（前向差分，步长 1e-4 度）：7 行 × 4 列
                const int varCount = 4;
                const int rowCount = 7;
                const double h = 1e-4;
                var jt = new double[rowCount, varCount];
                for (var c = 0; c < varCount; c++)
                {
                    var qp = (double[])q.Clone();
                    qp[c] += h;
                    var rp = Residual(qp, wAngle);
                    for (var k = 0; k < rowCount; k++)
                    {
                        jt[k, c] = (rp[k] - r[k]) / h;
                    }
                }

                // 解 (JᵀJ + λI) dq = Jᵀ r，q ← q − dq
                var jtj = new double[varCount, varCount];
                var jtr = new double[varCount];
                for (var i = 0; i < rowCount; i++)
                {
                    for (var c = 0; c < varCount; c++)
                    {
                        jtr[c] += jt[i, c] * r[i];
                        for (var k = 0; k < varCount; k++)
                        {
                            jtj[c, k] += jt[i, c] * jt[i, k];
                        }
                    }
                }

                // 相对阻尼：JᵀJ 对角元为数百量级（mm²/deg²），λ 必须按其尺度缩放才有实际阻尼作用
                var maxDiag = 0.0;
                for (var c = 0; c < varCount; c++)
                {
                    maxDiag = Math.Max(maxDiag, jtj[c, c]);
                }

                var dq = SolveLinearSystem(jtj, jtr, lambda: damping * Math.Max(maxDiag, 1.0));
                if (dq is null)
                {
                    return false; // 奇异：放弃本分支
                }

                // 步长限幅（防奇异附近过冲发散；阻尼大时按比例收敛）
                var step = Norm(dq);
                if (step > 20.0)
                {
                    for (var k = 0; k < varCount; k++)
                    {
                        dq[k] *= 20.0 / step;
                    }
                }

                for (var k = 0; k < varCount; k++)
                {
                    q[k] -= dq[k];
                }

                // J1 硬限幅：迭代投影回底座窗口（其余关节补偿姿态差异）
                q[0] = Math.Clamp(q[0], -J1LimitDeg, J1LimitDeg);
            }

            var final = Residual(q, wAngle);
            return Math.Abs(final[0]) < positionTolMm && Math.Abs(final[1]) < positionTolMm && Math.Abs(final[2]) < positionTolMm;
        }

        // 降级一（确定性）：J1 冻结在方位角（4 变量迭代在小 |y| 时收敛脆弱），只解 J2/J3/J5
        // （3 变量位置问题条件数好）。多种子依次尝试（调用方 seed + 常见弯曲构型模板），
        // 收敛即返回——收敛解落在所用 seed 的构型分支附近，避免坏分支。
        {
            var q3 = new[] { seed.J2, seed.J3, seed.J5 };
            var anchorJ2 = 0.0;
            var anchorJ3 = 0.0;
            var anchorJ5 = 0.0;
            double[] Residual3(double[] qi, double w)
            {
                var (fx, fy, fz) = FlangePosition(new RobotPose(j1Base, qi[0], qi[1], j4, qi[2], j6));
                return
                [
                    fx - x,
                    fy - y,
                    fz - z,
                    w * (qi[0] - anchorJ2),   // 正则锚回当前尝试的种子（勿引用 q3——它会随迭代漂移）
                    w * (qi[1] - anchorJ3),
                    w * (qi[2] - anchorJ5),
                ];
            }

            bool Iterate3(double w, double tol, int maxIter, double damping)
            {
                for (var iter = 0; iter < maxIter; iter++)
                {
                    var r = Residual3(q3, w);
                    if (Math.Abs(r[0]) < tol && Math.Abs(r[1]) < tol && Math.Abs(r[2]) < tol)
                    {
                        return true;
                    }

                    const int vc = 3;
                    const int rc = 6;
                    const double hh = 1e-4;
                    var jt = new double[rc, vc];
                    for (var c = 0; c < vc; c++)
                    {
                        var qp = (double[])q3.Clone();
                        qp[c] += hh;
                        var rp = Residual3(qp, w);
                        for (var k = 0; k < rc; k++)
                        {
                            jt[k, c] = (rp[k] - r[k]) / hh;
                        }
                    }

                    var jtj = new double[vc, vc];
                    var jtr = new double[vc];
                    for (var i = 0; i < rc; i++)
                    {
                        for (var c = 0; c < vc; c++)
                        {
                            jtr[c] += jt[i, c] * r[i];
                            for (var k = 0; k < vc; k++)
                            {
                                jtj[c, k] += jt[i, c] * jt[i, k];
                            }
                        }
                    }

                    var maxDiag = 0.0;
                    for (var c = 0; c < vc; c++)
                    {
                        maxDiag = Math.Max(maxDiag, jtj[c, c]);
                    }

                    var dq = SolveLinearSystem(jtj, jtr, lambda: damping * Math.Max(maxDiag, 1.0));
                    if (dq is null)
                    {
                        return false;
                    }

                    var step = Norm(dq);
                    if (step > 20.0)
                    {
                        for (var k = 0; k < vc; k++)
                        {
                            dq[k] *= 20.0 / step;
                        }
                    }

                    for (var k = 0; k < vc; k++)
                    {
                        q3[k] -= dq[k];
                    }
                }

                var final = Residual3(q3, 0.0);
                return Math.Abs(final[0]) < tol && Math.Abs(final[1]) < tol && Math.Abs(final[2]) < tol;
            }

            // 多种子依次尝试：调用方 seed 优先，其后常见弯曲构型模板；两阶段（带正则 → 无正则抛光）
            foreach (var (sj2, sj3, sj5) in new[]
                     {
                         (seed.J2, seed.J3, seed.J5),
                         (35.0, 20.0, 75.0),
                         (100.0, -60.0, 50.0),
                         (60.0, -30.0, 60.0),
                         (80.0, -60.0, 90.0),
                     })
            {
                anchorJ2 = sj2;
                anchorJ3 = sj3;
                anchorJ5 = sj5;
                q3[0] = sj2;
                q3[1] = sj3;
                q3[2] = sj5;
                Iterate3(0.01, 5e-3, 200, 1e-4);
                if (Iterate3(0.0, 1e-6, 60, 1e-6))
                {
                    return Canonicalize(new RobotPose(j1Base, q3[0], q3[1], j4, q3[2], j6));
                }
            }
        }

        // 各 J1 初值依次尝试（阶段一带正则把解拉到 seed 附近构型，不计成败；阶段二无正则抛光并判定）
        foreach (var j1Candidate in j1Candidates)
        {
            foreach (var damping in new[] { 1e-2, 1e-3, 1e-5, 1e-7, 1e-8 })
            {
                q[0] = j1Candidate;
                Iterate(0.01, 5e-3, 200, damping);
                if (Iterate(0.0, 1e-6, 60, damping))
                {
                    return Canonicalize(new RobotPose(q[0], q[1], q[2], j4, q[3], j6));
                }
            }
        }

        // 兜底：粗网格扫描（覆盖全部构型分支，含肘上/肘下/腕翻转）→ 最优点邻域细化 → 牛顿精修
        double bestErr = double.MaxValue;
        double[] bestQ = [0, 0, 0, 0];
        void ScanGrid(double step, double span)
        {
            for (var j1 = Math.Clamp(bestQ[0] - span, -J1LimitDeg, J1LimitDeg); j1 <= Math.Clamp(bestQ[0] + span, -J1LimitDeg, J1LimitDeg); j1 += step)
            {
                for (var j2 = bestQ[1] - span; j2 <= bestQ[1] + span; j2 += step)
                {
                    for (var j3 = bestQ[2] - span; j3 <= bestQ[2] + span; j3 += step)
                    {
                        for (var j5 = bestQ[3] - span; j5 <= bestQ[3] + span; j5 += step)
                        {
                            var rr = Residual([j1, j2, j3, j5], 0.0);
                            var err = rr[0] * rr[0] + rr[1] * rr[1] + rr[2] * rr[2];
                            if (err < bestErr)
                            {
                                bestErr = err;
                                bestQ = [j1, j2, j3, j5];
                            }
                        }
                    }
                }
            }
        }

        // 全域粗扫（步长 30°）一次 + 多轮渐进精修：宽窗口用粗步长（代价 ~ (2·span/step)^4，
        // 宽窗口细步长会到数十万次 FK 评估导致点位库初始化卡 UI 数十秒），逐级缩窗加密后立即牛顿精修，
        // 失败则进入下一轮（限幅后解空间窄，单轮网格+精修会有收敛空洞）
        ScanGrid(30.0, 180.0);
        foreach (var (refineStep, refineSpan) in new[] { (10.0, 60.0), (5.0, 20.0), (1.0, 5.0), (0.2, 1.0) })
        {
            ScanGrid(refineStep, refineSpan);

            // 把 q 重置为网格最优点再精修（否则用上一候选的陈旧 q 迭代，极易失败）
            q[0] = Math.Clamp(bestQ[0], -J1LimitDeg, J1LimitDeg);
            q[1] = bestQ[1];
            q[2] = bestQ[2];
            q[3] = bestQ[3];
            foreach (var damping in new[] { 1e-2, 1e-3, 1e-5, 1e-7 })
            {
                if (Iterate(0.0, 1e-6, 100, damping))
                {
                    return Canonicalize(new RobotPose(q[0], q[1], q[2], j4, q[3], j6));
                }
            }
        }

        return null;
    }

    /// <summary>解算结果规范角度化：各关节角归一到 (−180,180]（串联链下 ±360° 等价，不改变位姿），
    /// 防止多圈解进入插值导致手臂绕整圈。</summary>
    private static RobotPose Canonicalize(in RobotPose pose) => new(
        NormalizeAngle(pose.J1),
        NormalizeAngle(pose.J2),
        NormalizeAngle(pose.J3),
        NormalizeAngle(pose.J4),
        NormalizeAngle(pose.J5),
        NormalizeAngle(pose.J6));

    /// <summary>绕过 pivot 的 axis 旋转点 p（Rodrigues 公式，与 fk_tool.py rotation_matrix 一致）。</summary>
    private static void Rotate(ref double[] p, double angleDeg, double[] pivot, double[] axis)
    {
        var len = Math.Sqrt(axis[0] * axis[0] + axis[1] * axis[1] + axis[2] * axis[2]);
        var (ux, uy, uz) = (axis[0] / len, axis[1] / len, axis[2] / len);
        var a = angleDeg * Math.PI / 180.0;
        var (c, s) = (Math.Cos(a), Math.Sin(a));

        // 平移到转轴坐标系：v = p - pivot
        var (vx, vy, vz) = (p[0] - pivot[0], p[1] - pivot[1], p[2] - pivot[2]);
        // Rodrigues：v' = c*v + s*(u×v) + (1-c)*(u·v)*u
        var dot = ux * vx + uy * vy + uz * vz;
        var cx = uy * vz - uz * vy;
        var cy = uz * vx - ux * vz;
        var cz = ux * vy - uy * vx;
        p[0] = pivot[0] + c * vx + s * cx + (1 - c) * dot * ux;
        p[1] = pivot[1] + c * vy + s * cy + (1 - c) * dot * uy;
        p[2] = pivot[2] + c * vz + s * cz + (1 - c) * dot * uz;
    }

    /// <summary>3 维向量模长。</summary>
    private static double Norm(double[] v)
    {
        var s = 0.0;
        foreach (var x in v)
        {
            s += x * x;
        }

        return Math.Sqrt(s);
    }

    /// <summary>带 Tikhonov 阻尼的 3×3 线性方程组求解（高斯消元，奇异返回 null）。</summary>
    private static double[]? SolveLinearSystem(double[,] a, double[] b, double lambda)
    {
        var n = a.GetLength(0);
        var m = new double[n, n + 1];
        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j < n; j++)
            {
                m[i, j] = a[i, j] + (i == j ? lambda : 0.0);
            }

            m[i, n] = b[i];
        }

        for (var col = 0; col < n; col++)
        {
            var piv = col;
            for (var r = col + 1; r < n; r++)
            {
                if (Math.Abs(m[r, col]) > Math.Abs(m[piv, col]))
                {
                    piv = r;
                }
            }

            if (Math.Abs(m[piv, col]) < 1e-12)
            {
                return null;
            }

            for (var j = 0; j <= n; j++)
            {
                (m[col, j], m[piv, j]) = (m[piv, j], m[col, j]);
            }

            for (var r = 0; r < n; r++)
            {
                if (r == col)
                {
                    continue;
                }

                var f = m[r, col] / m[col, col];
                for (var j = col; j <= n; j++)
                {
                    m[r, j] -= f * m[col, j];
                }
            }
        }

        var x = new double[n];
        for (var i = 0; i < n; i++)
        {
            x[i] = m[i, n] / m[i, i];
        }

        return x;
    }

    /// <summary>角度归一到 (−180, 180]，避免方位角超出主值区间。</summary>
    private static double NormalizeAngle(double deg)
    {
        var a = deg % 360.0;
        if (a > 180.0)
        {
            a -= 360.0;
        }

        return a;
    }
}
