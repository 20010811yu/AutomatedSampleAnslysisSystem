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

/// <summary>三维监控场景数据：机器人摆放位姿 + 货架库位世界坐标（库位号 → 中心点，mm）。</summary>
public sealed record RobotScene(RobotBasePlacement? Placement, IReadOnlyDictionary<string, Vec3> Slots);

/// <summary>
/// 机器人三维资产中的场景数据读取（rig.json basePlacement + scene/slots/slots.json 库位中心）。
/// 只读小型清单文件，进程内缓存一次；资产缺失时返回空场景（抓取功能降级为不可用，不影响其余监控）。
/// </summary>
public static class RobotSceneAssets
{
    private static readonly Lazy<RobotScene> Loaded = new(Load);

    /// <summary>当前场景数据（首次访问时读取输出目录 Assets/Robot）。</summary>
    public static RobotScene Current => Loaded.Value;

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

            return new RobotScene(placement, slots);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // 资产缺失/损坏：返回空场景，抓取功能不可用；调用方按"无可达解"提示
            return new RobotScene(null, new Dictionary<string, Vec3>());
        }
    }

    private static Vec3 ReadVec3(JsonElement el) =>
        new(el[0].GetDouble(), el[1].GetDouble(), el[2].GetDouble());
}
