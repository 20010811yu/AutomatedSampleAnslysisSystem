using System.Text.Json;
using System.Windows.Media.Media3D;

namespace SpectroscopicAnalysis.Host.Views;

/// <summary>单个分件的显示缩放覆盖（rig.json 分件的 display 节点）：Scale 覆盖根节点 partScale，Anchor 覆盖默认锚点；null = 沿用默认规则。</summary>
public sealed record RobotPartDisplay(double? Scale, Point3D? Anchor);

/// <summary>
/// 三维视口显示缩放配置（rig.json 根节点 display，2026-12-22）。仅影响显示：不改变任何关节轴心、库位/工位点、规划与碰撞数据。
/// PartScale：每个部件绕自身锚点等比放大（锚点即该部件必须保持不动的点位：关节轴心 / 工具中心点 / 库位中心 / 工位点）；
/// SpacingScale：整个场景绕相机注视点等比放大——点位不动的前提下，结构间距只能这样整体放大（单独推远某台设备必然移动其作业点）。
/// 两值均为 1 时与加入前的显示完全一致（不挂任何 Transform）。
/// </summary>
public sealed record RobotDisplayOptions
{
    /// <summary>部件绕自身锚点的放大倍数（缺省 1.0）。</summary>
    public double PartScale { get; init; } = 1.0;

    /// <summary>整体间距放大倍数（缺省 1.0）。</summary>
    public double SpacingScale { get; init; } = 1.0;

    /// <summary>分件显示覆盖（键为 rig.json 的 file，'/' 分隔、不区分大小写）。</summary>
    public IReadOnlyDictionary<string, RobotPartDisplay> Parts { get; init; } = new Dictionary<string, RobotPartDisplay>();

    /// <summary>无 display 节点时的配置（全部 1.0，即加入本功能前的显示）。</summary>
    public static RobotDisplayOptions Default { get; } = new();

    /// <summary>分件的显示缩放倍数：分件 display.scale 优先，否则 partScale。</summary>
    public double ScaleOf(string file) =>
        Parts.TryGetValue(NormalizeFile(file), out var part) && part.Scale is { } scale ? scale : PartScale;

    /// <summary>分件的锚点覆盖（未配置为 null，由视口按默认规则取锚点）。</summary>
    public Point3D? AnchorOf(string file) =>
        Parts.TryGetValue(NormalizeFile(file), out var part) ? part.Anchor : null;

    /// <summary>
    /// 解析 rig.json 根节点（根 display + 各分件 display）；无 display 节点返回 Default。
    /// 倍数非正数/非数值、锚点不是三个有限数时回退默认值并经 <paramref name="warn"/> 说明原因——显示参数写错只降级显示，不该让模型加载失败。
    /// </summary>
    public static RobotDisplayOptions Parse(JsonElement root, Action<string>? warn = null)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return Default;
        }

        var parts = new Dictionary<string, RobotPartDisplay>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("parts", out var partArray) && partArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var part in partArray.EnumerateArray())
            {
                if (part.ValueKind != JsonValueKind.Object
                    || !part.TryGetProperty("file", out var fileElement) || fileElement.ValueKind != JsonValueKind.String
                    || !part.TryGetProperty("display", out var display) || display.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var file = fileElement.GetString() ?? string.Empty;
                parts[NormalizeFile(file)] = new RobotPartDisplay(
                    ReadScale(display, "scale", $"{file} 的 display.scale", warn),
                    ReadAnchor(display, $"{file} 的 display.anchor", warn));
            }
        }

        if (!root.TryGetProperty("display", out var rootDisplay) || rootDisplay.ValueKind != JsonValueKind.Object)
        {
            return parts.Count == 0 ? Default : new RobotDisplayOptions { Parts = parts };
        }

        return new RobotDisplayOptions
        {
            PartScale = ReadScale(rootDisplay, "partScale", "display.partScale", warn) ?? 1.0,
            SpacingScale = ReadScale(rootDisplay, "spacingScale", "display.spacingScale", warn) ?? 1.0,
            Parts = parts,
        };
    }

    /// <summary>读取倍数：缺省 null；非法值（非数值 / 非正数 / 非有限）告警后按缺省处理。</summary>
    private static double? ReadScale(JsonElement owner, string name, string path, Action<string>? warn)
    {
        if (!owner.TryGetProperty(name, out var element))
        {
            return null;
        }

        if (TryGetFiniteNumber(element, out var value) && value > 0)
        {
            return value;
        }

        warn?.Invoke($"rig.json {path} 非法（须为正数），按默认值 1.0 处理");
        return null;
    }

    /// <summary>读取锚点 [x, y, z]：缺省 null；不是三个有限数时告警后按默认锚点处理。</summary>
    private static Point3D? ReadAnchor(JsonElement owner, string path, Action<string>? warn)
    {
        if (!owner.TryGetProperty("anchor", out var element))
        {
            return null;
        }

        if (element.ValueKind == JsonValueKind.Array && element.GetArrayLength() == 3
            && TryGetFiniteNumber(element[0], out var x)
            && TryGetFiniteNumber(element[1], out var y)
            && TryGetFiniteNumber(element[2], out var z))
        {
            return new Point3D(x, y, z);
        }

        warn?.Invoke($"rig.json {path} 非法（须为 [x, y, z] 三个数），按默认锚点处理");
        return null;
    }

    private static bool TryGetFiniteNumber(JsonElement element, out double value)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out value)
            && !double.IsNaN(value) && !double.IsInfinity(value))
        {
            return true;
        }

        value = 0;
        return false;
    }

    private static string NormalizeFile(string file) => file.Replace('\\', '/');
}

/// <summary>三维视口显示缩放的变换构造（纯视觉数学，供 Robot3DViewport 组装场景时使用）。</summary>
public static class RobotDisplayTransforms
{
    /// <summary>倍数与 1 视为相等的判据：配置里 1 / 1.0 写法与浮点尾差不该让场景挂上恒等变换。</summary>
    private const double UnityTolerance = 1e-9;

    /// <summary>倍数是否视为 1（即不挂变换）。</summary>
    public static bool IsUnity(double scale) => Math.Abs(scale - 1.0) < UnityTolerance;

    /// <summary>绕 <paramref name="anchor"/> 等比缩放 <paramref name="scale"/> 的变换；倍数为 1 时返回 null（不挂 Transform，保持加入本功能前的渲染路径）。</summary>
    public static ScaleTransform3D? ScaleAbout(Point3D anchor, double scale) =>
        IsUnity(scale) ? null : new ScaleTransform3D(scale, scale, scale, anchor.X, anchor.Y, anchor.Z);

    /// <summary>绕 <paramref name="center"/> 整体等比缩放（平移到原点 → 缩放 → 平移回去）；倍数为 1 时返回 null。</summary>
    public static Transform3D? SpacingAbout(Point3D center, double scale)
    {
        if (IsUnity(scale))
        {
            return null;
        }

        var group = new Transform3DGroup();
        group.Children.Add(new TranslateTransform3D(-center.X, -center.Y, -center.Z));
        group.Children.Add(new ScaleTransform3D(scale, scale, scale));
        group.Children.Add(new TranslateTransform3D(center.X, center.Y, center.Z));
        return group;
    }
}
