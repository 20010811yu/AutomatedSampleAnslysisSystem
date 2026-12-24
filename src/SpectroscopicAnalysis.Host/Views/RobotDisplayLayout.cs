using System.Text.Json;
using System.Windows.Media.Media3D;

namespace SpectroscopicAnalysis.Host.Views;

/// <summary>单个分件的显示覆盖（rig.json 分件的 display 节点）：Scale 覆盖根节点 partScale，Anchor 覆盖默认锚点，
/// Ghost 为执行哪些工位指令时该分件半透明（工位令牌 = <see cref="RobotMonitor.RobotStandbyGroup"/> 枚举名）；null = 沿用默认规则。</summary>
public sealed record RobotPartDisplay(double? Scale, Point3D? Anchor, ISet<string> Ghost)
{
    public RobotPartDisplay(double? Scale, Point3D? Anchor) : this(Scale, Anchor, new HashSet<string>()) { }
}

/// <summary>
/// 三维视口显示缩放配置（rig.json 根节点 display，2026-12-22）。仅影响显示：不改变任何关节轴心、库位/工位点、规划与碰撞数据。
/// PartScale：每个部件绕自身锚点等比放大（锚点即该部件必须保持不动的点位：关节轴心 / 工具中心点 / 库位中心 / 工位点）；
/// SpacingScale：整个场景绕相机注视点等比放大——点位不动的前提下结构间距只能这样整体放大（单独推远某台设备必然移动其作业点）。
/// 两值均为 1 时与加入前的显示完全一致（不挂任何 Transform）。
/// GhostOpacity / Ghost（2026-12-23）：执行某工位指令时把遮挡该工位的分件临时降为半透明（只改 Opacity，材质与颜色键不动）。
/// </summary>
public sealed record RobotDisplayOptions
{
    /// <summary>部件绕自身锚点的放大倍数（缺省 1.0）。</summary>
    public double PartScale { get; init; } = 1.0;

    /// <summary>整体间距放大倍数（缺省 1.0）。</summary>
    public double SpacingScale { get; init; } = 1.0;

    /// <summary>分件半透明时的不透明度（缺省 0.25）。</summary>
    public double GhostOpacity { get; init; } = 0.25;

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

    /// <summary>执行 <paramref name="station"/> 工位指令时分件是否半透明（分件 display.ghost 列出该工位令牌）。</summary>
    public bool IsGhosted(string file, string? station) =>
        station is not null
        && Parts.TryGetValue(NormalizeFile(file), out var part)
        && part.Ghost.Contains(station, StringComparer.Ordinal);

    /// <summary>
    /// 解析 rig.json 根节点（根 display + 各分件 display）；无 display 节点返回 Default。
    /// 倍数非正数/非数值、锚点不是三个有限数、ghostOpacity 不在 (0,1) 时回退默认值并经 <paramref name="warn"/> 说明原因——
    /// 显示参数写错只降级显示，不该让模型加载失败。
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
                    ReadAnchor(display, $"{file} 的 display.anchor", warn),
                    ReadGhost(display, $"{file} 的 display.ghost"));
            }
        }

        if (!root.TryGetProperty("display", out var rootDisplay) || rootDisplay.ValueKind != JsonValueKind.Object)
        {
            return parts.Count == 0 ? Default : new RobotDisplayOptions { Parts = parts };
        }

        var ghostOpacity = ReadScale(rootDisplay, "ghostOpacity", "display.ghostOpacity", warn);
        if (ghostOpacity is >= 1.0)
        {
            warn?.Invoke("rig.json display.ghostOpacity 须在 (0,1) 内，按默认值 0.25 处理");
            ghostOpacity = null;
        }

        return new RobotDisplayOptions
        {
            PartScale = ReadScale(rootDisplay, "partScale", "display.partScale", warn) ?? 1.0,
            SpacingScale = ReadScale(rootDisplay, "spacingScale", "display.spacingScale", warn) ?? 1.0,
            GhostOpacity = ghostOpacity ?? 0.25,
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

    /// <summary>读取工位令牌数组（display.ghost：执行哪些工位指令时该分件半透明）；缺省/非法项为空集。</summary>
    private static ISet<string> ReadGhost(JsonElement owner, string path)
    {
        if (!owner.TryGetProperty("ghost", out var element) || element.ValueKind != JsonValueKind.Array)
        {
            return new HashSet<string>();
        }

        var tokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(item.GetString()))
            {
                tokens.Add(item.GetString()!);
            }
        }

        return tokens;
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

/// <summary>三维视口相机配置（rig.json 根节点 camera，2026-12-23）：把设计视角（视线方向 + 上方向 + 视场角）与自动取景参数写进资产，
/// 视口按窗口尺寸求相机位置——任意窗口尺寸/缩放档位下整个取景包围盒都落入画面。缺省（无 camera 节）沿用代码内置相机。</summary>
public sealed record RobotCameraOptions
{
    /// <summary>视线方向（世界坐标，指向被看物体；无需单位化）。</summary>
    public Vector3D LookDirection { get; init; } = new(3200, 3000, -1600);

    /// <summary>上方向（世界坐标；Z 轴向上）。</summary>
    public Vector3D UpDirection { get; init; } = new(0, 0, 1);

    /// <summary>水平视场角（度；WPF PerspectiveCamera.FieldOfView 即水平视场角）。</summary>
    public double FieldOfViewDegrees { get; init; } = 42;

    /// <summary>是否自动取景（按取景包围盒与窗口宽高比求相机距离）。</summary>
    public bool AutoFit { get; init; }

    /// <summary>取景包围盒最小角（世界坐标 mm；null = 不自动取景）。</summary>
    public Point3D? FocusMin { get; init; }

    /// <summary>取景包围盒最大角（世界坐标 mm）。</summary>
    public Point3D? FocusMax { get; init; }

    /// <summary>取景安全余量（画面比例，0~0.5：视锥再缩窄该比例，包围盒离画面边缘留出空隙）。</summary>
    public double MarginFraction { get; init; } = 0.05;

    /// <summary>结构上移量（mm，画面竖直方向，0 = 取景包围盒居中）：相机注视点沿画面竖直方向下移该距离，
    /// 整个结构在画面中随之上移（取景距离按平移后的包围盒重算，结构仍全部入画）。</summary>
    public double ShiftUpMm { get; init; }

    /// <summary>解析 rig.json 根节点 camera；无该节点返回 null（视口回退内置相机）。非法项告警后按缺省值。</summary>
    public static RobotCameraOptions? Parse(JsonElement root, Action<string>? warn = null)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("camera", out var camera)
            || camera.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var look = ReadVector(camera, "lookDirection", "camera.lookDirection", warn) ?? new Vector3D(3200, 3000, -1600);
        if (look.Length < 1e-6)
        {
            warn?.Invoke("rig.json camera.lookDirection 为零向量，按默认视线方向处理");
            look = new Vector3D(3200, 3000, -1600);
        }

        var up = ReadVector(camera, "up", "camera.up", warn) ?? new Vector3D(0, 0, 1);
        if (up.Length < 1e-6)
        {
            warn?.Invoke("rig.json camera.up 为零向量，按默认上方向处理");
            up = new Vector3D(0, 0, 1);
        }

        var fov = ReadNumber(camera, "fieldOfView", 42.0, warn);
        if (fov is <= 0 or >= 90)
        {
            warn?.Invoke($"rig.json camera.fieldOfView={fov} 须在 (0,90) 内，按默认值 42 处理");
            fov = 42.0;
        }

        Point3D? focusMin = null;
        Point3D? focusMax = null;
        if (camera.TryGetProperty("focus", out var focus) && focus.ValueKind == JsonValueKind.Object)
        {
            focusMin = ReadPoint(focus, "min", "camera.focus.min", warn);
            focusMax = ReadPoint(focus, "max", "camera.focus.max", warn);
        }

        var autoFit = camera.TryGetProperty("autoFit", out var fit) && fit.ValueKind == JsonValueKind.True;
        var margin = ReadNumber(camera, "margin", 0.05, warn);
        if (margin is <= 0 or >= 0.5)
        {
            warn?.Invoke($"rig.json camera.margin={margin} 须在 (0,0.5) 内，按默认值 0.05 处理");
            margin = 0.05;
        }

        var shiftUp = ReadNumber(camera, "shiftUp", 0.0, warn);
        if (shiftUp < 0)
        {
            warn?.Invoke($"rig.json camera.shiftUp={shiftUp} 须为非负数，按 0 处理");
            shiftUp = 0.0;
        }

        return new RobotCameraOptions
        {
            LookDirection = look,
            UpDirection = up,
            FieldOfViewDegrees = fov,
            AutoFit = autoFit,
            FocusMin = focusMin,
            FocusMax = focusMax,
            MarginFraction = margin,
            ShiftUpMm = shiftUp,
        };
    }

    private static Vector3D? ReadVector(JsonElement owner, string name, string path, Action<string>? warn)
    {
        if (!owner.TryGetProperty(name, out var element))
        {
            return null;
        }

        if (element.ValueKind == JsonValueKind.Array && element.GetArrayLength() == 3
            && TryFinite(element[0], out var x) && TryFinite(element[1], out var y) && TryFinite(element[2], out var z))
        {
            return new Vector3D(x, y, z);
        }

        warn?.Invoke($"rig.json {path} 非法（须为 [x, y, z] 三个数），按默认值处理");
        return null;
    }

    private static Point3D? ReadPoint(JsonElement owner, string name, string path, Action<string>? warn)
    {
        var v = ReadVector(owner, name, path, warn);
        return v is null ? null : new Point3D(v.Value.X, v.Value.Y, v.Value.Z);
    }

    private static double ReadNumber(JsonElement owner, string name, double fallback, Action<string>? warn)
    {
        if (owner.TryGetProperty(name, out var element) && TryFinite(element, out var value))
        {
            return value;
        }

        if (element.ValueKind != JsonValueKind.Undefined)
        {
            warn?.Invoke($"rig.json camera.{name} 非法（须为数值），按默认值 {fallback} 处理");
        }

        return fallback;
    }

    private static bool TryFinite(JsonElement element, out double value)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out value)
            && !double.IsNaN(value) && !double.IsInfinity(value))
        {
            return true;
        }

        value = 0;
        return false;
    }
}

/// <summary>设计视角取景数学（纯几何）：给定取景包围盒、视线方向与画面参数，求把包围盒全部角点收进视锥的相机距离。</summary>
    public static class RobotViewpoint
    {
    /// <summary>画面竖直向上的单位方向（<paramref name="lookDirection"/> 无需单位化）：与 <see cref="FitDistance"/> 的取景基一致。</summary>
    public static Vector3D ScreenUp(Vector3D lookDirection)
    {
        var look = lookDirection;
        look.Normalize();
        var right = Vector3D.CrossProduct(look, new Vector3D(0, 0, 1));
        if (right.Length < 1e-9)
        {
            right = new Vector3D(1, 0, 0);
        }

        right.Normalize();
        var up = Vector3D.CrossProduct(right, look);
        up.Normalize();
        return up;
    }

    /// <summary>求相机到注视点的距离（mm）：沿 −<paramref name="lookDirection"/>（已单位化）退到包围盒 8 个角点
    /// 全部落入水平视场 <paramref name="fovDegrees"/> × 画面宽高比 <paramref name="aspect"/> 的视锥内（再按
    /// <paramref name="marginFraction"/> 缩窄视锥留边）。视线与上方向须近似正交（WPF 相机会自行正交化，此处按正交处理）。
    /// <paramref name="aimShift"/> = 注视点相对包围盒中心的偏移（缺省零 = 居中）。</summary>
    public static double FitDistance(Point3D focusMin, Point3D focusMax, Vector3D lookDirection, double fovDegrees, double aspect, double marginFraction,
        Vector3D aimShift = default)
    {
        var look = lookDirection;
        look.Normalize();
        var right = Vector3D.CrossProduct(look, new Vector3D(0, 0, 1));
        if (right.Length < 1e-9)
        {
            // 视线竖直（正对上/下）：任取水平轴作右方向
            right = new Vector3D(1, 0, 0);
        }

        right.Normalize();
        var up = Vector3D.CrossProduct(right, look);


        // WPF FieldOfView 为水平视场角；垂直半角按宽高比折算
        var keep = 1.0 - marginFraction;
        var halfHorizontal = Math.Tan(fovDegrees * Math.PI / 360.0) * keep;
        var halfVertical = halfHorizontal / Math.Max(aspect, 1e-6);

        var center = new Point3D((focusMin.X + focusMax.X) / 2, (focusMin.Y + focusMax.Y) / 2, (focusMin.Z + focusMax.Z) / 2);
        var distance = 0.0;
        for (var i = 0; i < 8; i++)
        {
            var corner = new Point3D(
                (i & 1) == 0 ? focusMin.X : focusMax.X,
                (i & 2) == 0 ? focusMin.Y : focusMax.Y,
                (i & 4) == 0 ? focusMin.Z : focusMax.Z);
            var v = corner - center - aimShift;

            // 相机在 center + aimShift − d·look：角点深度 = d + v·look，要求 |v·right| ≤ 半水平·深度、|v·up| ≤ 半垂直·深度
            var depth = Vector3D.DotProduct(v, look);
            var x = Math.Abs(Vector3D.DotProduct(v, right));
            var y = Math.Abs(Vector3D.DotProduct(v, up));
            distance = Math.Max(distance, x / halfHorizontal - depth);
            distance = Math.Max(distance, y / halfVertical - depth);
        }

        return distance;
    }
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
