using System.IO;

namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>
/// 视线遮挡分析（纯几何，主要供测试用）：把静态场景分件的三角形按 XY 栅格分桶，
/// 从相机位置向机器人本体采样点（<see cref="RobotCollision.BodySamplePoints"/>）投射线段，
/// 用 Möller–Trumbore 求最先命中的分件——即从该相机看过去挡住机器人的设备。
/// 与渲染无关，不做任何显示变换（分件均为世界坐标原样）。
/// </summary>
public sealed class RobotVisibility
{
    /// <summary>全部三角形（按分件分段记录）。</summary>
    private readonly (string File, Vec3 A, Vec3 B, Vec3 C)[] _triangles;

    /// <summary>XY 栅格：格键 → 该格内的三角形下标。</summary>
    private readonly Dictionary<long, List<int>> _cells;

    /// <summary>栅格边长（mm）。</summary>
    private readonly double _cell;

    private RobotVisibility((string File, Vec3 A, Vec3 B, Vec3 C)[] triangles, Dictionary<long, List<int>> cells, double cell)
    {
        _triangles = triangles;
        _cells = cells;
        _cell = cell;
    }

    /// <summary>由多个二进制 STL（世界坐标静态场景分件）构建。文件不存在时跳过该分件。</summary>
    public static RobotVisibility FromSceneFiles(IEnumerable<(string File, string Path)> parts, double cellMillimeters = 100.0)
    {
        var triangles = new List<(string, Vec3, Vec3, Vec3)>();
        foreach (var (file, path) in parts)
        {
            if (!File.Exists(path))
            {
                continue;
            }

            foreach (var (a, b, c) in BinaryStl.ReadTriangles(path))
            {
                triangles.Add((file, a, b, c));
            }
        }

        var cells = new Dictionary<long, List<int>>();
        for (var i = 0; i < triangles.Count; i++)
        {
            var (_, a, b, c) = triangles[i];
            var x0 = (int)Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X)) / cellMillimeters);
            var x1 = (int)Math.Floor(Math.Max(a.X, Math.Max(b.X, c.X)) / cellMillimeters);
            var y0 = (int)Math.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y)) / cellMillimeters);
            var y1 = (int)Math.Floor(Math.Max(a.Y, Math.Max(b.Y, c.Y)) / cellMillimeters);
            for (var gx = x0; gx <= x1; gx++)
            {
                for (var gy = y0; gy <= y1; gy++)
                {
                    var key = CellKey(gx, gy);
                    if (!cells.TryGetValue(key, out var list))
                    {
                        cells[key] = list = new List<int>();
                    }

                    list.Add(i);
                }
            }
        }

        return new RobotVisibility(triangles.ToArray(), cells, cellMillimeters);
    }

    /// <summary>自 <paramref name="eye"/> 到 <paramref name="target"/> 的线段最先命中的分件与命中距离（mm）；
    /// 之间无任何三角形（目标可见）返回 null。命中须严格位于目标之前（留 1mm 余量排除目标贴面的情况）。</summary>
    public (string File, double Distance)? FirstHit(Vec3 eye, Vec3 target)
    {
        var direction = target - eye;
        var length = direction.Length;
        if (length < 1e-6)
        {
            return null;
        }

        direction /= length;

        // 沿线段的 XY 投影走过覆盖到的所有格（步长取半格保证不漏格），收集候选三角形
        var candidates = new HashSet<int>();
        var steps = (int)Math.Ceiling(length / (_cell / 2));
        for (var k = 0; k <= steps; k++)
        {
            var p = eye + direction * (length * k / steps);
            candidates.UnionWith(CellsNear(p.X, p.Y));
        }

        (string File, double Distance)? best = null;
        foreach (var i in candidates)
        {
            var t = HitParameter(eye, direction, _triangles[i].A, _triangles[i].B, _triangles[i].C);
            if (t is > 1e-6 and < double.MaxValue && t < length - 1.0 && (best is null || t < best.Value.Distance))
            {
                best = (_triangles[i].File, t.Value);
            }
        }

        return best;
    }

    /// <summary>某点所在格及（为容忍三角形跨格边界的）相邻一格内的三角形下标。</summary>
    private IEnumerable<int> CellsNear(double x, double y)
    {
        var gx = (int)Math.Floor(x / _cell);
        var gy = (int)Math.Floor(y / _cell);
        for (var dx = 0; dx <= 1; dx++)
        {
            for (var dy = 0; dy <= 1; dy++)
            {
                if (_cells.TryGetValue(CellKey(gx + dx, gy + dy), out var list))
                {
                    foreach (var i in list)
                    {
                        yield return i;
                    }
                }
            }
        }
    }

    /// <summary>Möller–Trumbore 射线-三角形求交（<paramref name="direction"/> 已单位化时返回值即距离 mm）；不相交返回 null。</summary>
    private static double? HitParameter(Vec3 origin, Vec3 direction, Vec3 a, Vec3 b, Vec3 c)
    {
        var e1 = b - a;
        var e2 = c - a;
        var p = Vec3.Cross(direction, e2);
        var det = Vec3.Dot(e1, p);
        if (Math.Abs(det) < 1e-12)
        {
            return null;
        }

        var inv = 1.0 / det;
        var t = origin - a;
        var u = Vec3.Dot(t, p) * inv;
        if (u < -1e-9 || u > 1 + 1e-9)
        {
            return null;
        }

        var q = Vec3.Cross(t, e1);
        var v = Vec3.Dot(direction, q) * inv;
        if (v < -1e-9 || u + v > 1 + 1e-9)
        {
            return null;
        }

        return Vec3.Dot(e2, q) * inv;
    }

    private static long CellKey(int gx, int gy) => ((long)gx << 32) | (uint)gy;
}
