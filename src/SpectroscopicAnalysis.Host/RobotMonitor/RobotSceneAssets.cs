using System.IO;
using System.Text.Json;

namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>机器人整体在场景（CAD 世界坐标）中的摆放位姿：先绕基座原点 Z 旋转 RotZDeg，再平移到 Position。
/// 与三维视口的 basePlacement 变换一致。</summary>
public sealed record RobotBasePlacement(Vec3 Position, double RotZDeg)
{
    /// <summary>世界坐标点 → 机器人自身坐标。</summary>
    public Vec3 ToRobotFrame(Vec3 world) => Mat3.Rz(-RotZDeg) * (world - Position);

    /// <summary>世界坐标姿态 → 机器人自身坐标。</summary>
    public Mat3 ToRobotFrame(Mat3 world) => Mat3.Rz(-RotZDeg) * world;

    /// <summary>机器人自身坐标点 → 世界坐标。</summary>
    public Vec3 ToWorld(Vec3 robot) => Position + Mat3.Rz(RotZDeg) * robot;
}

/// <summary>三维监控场景数据：机器人摆放位姿 + 货架库位世界坐标（库位号 → 中心点，mm）+ 静态场景分件（rig.json 中不挂关节的 scene/ 文件，相对 Assets/Robot）。</summary>
public sealed record RobotScene(RobotBasePlacement? Placement, IReadOnlyDictionary<string, Vec3> Slots, IReadOnlyList<string> StaticSceneFiles);

/// <summary>
/// 机器人三维资产中的场景数据读取（rig.json basePlacement + scene/slots/slots.json 库位中心）。
/// 只读小型清单文件，进程内缓存一次；资产缺失时返回空场景（抓取功能降级为不可用，不影响其余监控）。
/// </summary>
public static class RobotSceneAssets
{
    private static readonly Lazy<RobotScene> Loaded = new(Load);

    /// <summary>当前场景数据（首次访问时读取输出目录 Assets/Robot）。</summary>
    public static RobotScene Current => Loaded.Value;

    private static readonly Lazy<Task<ObstacleHeightMap?>> Obstacles = new(() => Task.Run(LoadObstacleMap));

    /// <summary>场景静态障碍高度图（后台构建并缓存；资产缺失时为 null，碰撞避让自动降级为不检测）。</summary>
    public static Task<ObstacleHeightMap?> ObstacleMap => Obstacles.Value;

    private static ObstacleHeightMap? LoadObstacleMap()
    {
        try
        {
            // 静态场景分件（scene_static / fenxi02 / dabiao / camera / conveyor_* …）全部计入障碍
            var paths = Current.StaticSceneFiles
                .Select(f => Path.Combine(AppContext.BaseDirectory, "Assets", "Robot", f.Replace('/', Path.DirectorySeparatorChar)))
                .Where(File.Exists)
                .ToArray();
            return paths.Length == 0 ? null : ObstacleHeightMap.FromStl(paths, Current.Slots.Values);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // 障碍数据缺失/损坏：不做碰撞检测（仅失去避让，不影响运动）
            return null;
        }
    }

    private static RobotScene Load()
    {
        try
        {
            var assetsDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Robot");
            RobotBasePlacement? placement = null;
            var rigPath = Path.Combine(assetsDir, "rig.json");
            if (File.Exists(rigPath))
            {
                using var rig = JsonDocument.Parse(File.ReadAllText(rigPath));
                if (rig.RootElement.TryGetProperty("basePlacement", out var bp) && bp.ValueKind == JsonValueKind.Object)
                {
                    placement = new RobotBasePlacement(ReadVec3(bp.GetProperty("position")),
                        bp.TryGetProperty("rotZDeg", out var rz) && rz.ValueKind == JsonValueKind.Number ? rz.GetDouble() : 0);
                }
            }

            var slots = new Dictionary<string, Vec3>(StringComparer.Ordinal);
            var slotsPath = Path.Combine(assetsDir, "scene", "slots", "slots.json");
            if (File.Exists(slotsPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(slotsPath));
                foreach (var slot in doc.RootElement.GetProperty("slots").EnumerateArray())
                {
                    var code = slot.GetProperty("positionCode").GetString();
                    if (!string.IsNullOrEmpty(code) && slot.TryGetProperty("center", out var center))
                    {
                        slots[code] = ReadVec3(center);
                    }
                }
            }

            return new RobotScene(placement, slots, StaticSceneFilesOf(rigPath));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // 资产缺失/损坏：返回空场景，抓取功能不可用；调用方按"无可达解"提示
            return new RobotScene(null, new Dictionary<string, Vec3>(), Array.Empty<string>());
        }
    }

    /// <summary>rig.json 中不挂关节的 scene/ 分件（CAD 世界坐标静态场景）。</summary>
    private static IReadOnlyList<string> StaticSceneFilesOf(string rigPath)
    {
        if (!File.Exists(rigPath))
        {
            return Array.Empty<string>();
        }

        using var rig = JsonDocument.Parse(File.ReadAllText(rigPath));
        var files = new List<string>();
        foreach (var part in rig.RootElement.GetProperty("parts").EnumerateArray())
        {
            var file = part.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
            var onJoint = part.TryGetProperty("joint", out var joint) && joint.ValueKind == JsonValueKind.String;
            if (!onJoint && file?.StartsWith("scene/", StringComparison.OrdinalIgnoreCase) == true)
            {
                files.Add(file);
            }
        }

        return files;
    }

    private static Vec3 ReadVec3(JsonElement el) =>
        new(el[0].GetDouble(), el[1].GetDouble(), el[2].GetDouble());
}
