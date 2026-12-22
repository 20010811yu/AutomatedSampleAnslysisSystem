using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using HelixToolkit.Wpf;
using SpectroscopicAnalysis.Host.RobotMonitor;
using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Host.Views;

/// <summary>
/// 机器人三维视口（纯视觉控件，开发规范 3.3：code-behind 仅纯视觉行为）。
/// 启动时异步加载 Assets/Robot 的 rig.json + STL 分件（tools/robot-assets 管线产物），
/// 按关节链构建嵌套 ModelVisual3D（FK 由 WPF 变换层级自然组合）；订阅 VM 关节角逐帧应用旋转（姿态动画渲染）。
/// </summary>
public partial class Robot3DViewport
{
    /// <summary>关节链节点（嵌套视觉树；变换实例缓存逐帧只改角度，避免分配）。</summary>
    private sealed class JointNode
    {
        public required string Id { get; init; }
        public required ModelVisual3D Visual { get; init; }
        public required AxisAngleRotation3D Rotation { get; init; }
        public required Point3D Pivot { get; init; }
        public JointNode? Child { get; set; }
    }

    private JointNode? _chainHead;

    /// <summary>关节链末端（J6，夹爪所在节点）：携带中的样品模型挂到其内容组，随腕部一起运动。</summary>
    private JointNode? _chainTail;

    public Robot3DViewport()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 相机（Z 轴向上；机器人前方 +X，从右前上方观察，可鼠标左键旋转/滚轮缩放）。
        // 视线目标 (200,0,600)：兼顾机器人本体中心与打标机 (890,10,1050) 同框——主控台卡片为宽扁视口
        // （aspect≈3，垂直半角仅 ~7-8°），目标锁定机器人中心时打标头恰好被裁出画面顶部（2026-12-19 修正）；
        // 距离按点位运动最大包络（半径 ~700mm、高 ~1100mm）外扩，保证任意姿态下机器人完整显示
        Viewport.Camera = new PerspectiveCamera
        {
            Position = new Point3D(-3000, -3000, 2200),
            LookDirection = new Vector3D(3200, 3000, -1600),
            UpDirection = new Vector3D(0, 0, 1),
            FieldOfView = 42,
            NearPlaneDistance = 10,
            FarPlaneDistance = 30000,
        };
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "robot3d_debug.log"),
            $"{DateTime.Now:HH:mm:ss.fff} OnLoaded camera set\n");

        if (DataContext is not RobotAnimationViewModel vm)
        {
            return;
        }

        // Loaded 在控件每次重新挂回视觉树时触发（页面/标签切换往返）：场景只构建一次，
        // 重复触发直接按当前关节角刷新，避免机器人/标记被重复叠加出现“两个机器人”
        if (_sceneReady)
        {
            ApplyJointAngles(vm.JointAngles);
            ApplyCarriedSample(vm);
            return;
        }

        _sceneReady = true; // 提前置位防并发重入（加载期间 Loaded 再次触发不会二次构建）
        vm.PropertyChanged += OnViewModelPropertyChanged;   // 订阅关节角逐帧刷新（姿态动画渲染）
        if (!await LoadRobotAsync())
        {
            _sceneReady = false; // 加载失败允许下次挂载时重试
            return;
        }

        // 加载完成立即应用当前关节角与库位状态（VM 可能在加载期间已推进动画/刷新档案）
        ApplyJointAngles(vm.JointAngles);
        ApplySlotStates(vm.SlotStates);
        ApplyCarriedSample(vm);
    }

    /// <summary>场景（相机/标记/机器人模型）是否已构建完成（幂等加载守卫）。</summary>
    private bool _sceneReady;

    /// <summary>最近一次应用的库位状态（携带样品变化时据此取材质并重新应用）。</summary>
    private Dictionary<string, string> _lastStates = new();

    /// <summary>携带中的样品模型（挂在 J6 内容组；null = 未携带）。</summary>
    private GeometryModel3D? _carriedModel;

    /// <summary>货架库位分件（D55X8 子结构；code → 模型与容器视觉，可见性/材质按样品状态切换）。
    /// Visual3D 无 Visibility 属性：空位=从场景容器摘除，有样=挂回。</summary>
    private readonly List<(string Code, GeometryModel3D Model, ModelVisual3D Visual)> _slotParts = new();

    /// <summary>库位分件的挂载容器（LoadSlotPartsAsync 赋值；空位摘除/有样挂回操作目标）。</summary>
    private ModelVisual3D? _slotContainer;

    /// <summary>库位状态材质缓存（同状态复用同一 DiffuseMaterial，避免每次刷新分配）。</summary>
    private readonly Dictionary<string, DiffuseMaterial> _slotStateMaterials = new();

    /// <summary>机器人整体摆放位姿（rig.json basePlacement；来自 CAD 底座 COMPOUND404 全局 Placement）。</summary>
    private BasePlacement? _basePlacement;

    /// <summary>解析 cad_rig.json（CAD 场景模式：枢轴为世界坐标父相对偏移；部件含 scene 静态与 Link 分件）。</summary>
    private static (List<RigJoint> Joints, List<(string File, string? Joint)> Parts, BasePlacement? BasePlacement) LoadCadRig(string path)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        var joints = new List<RigJoint>();
        foreach (var j in doc.RootElement.GetProperty("joints").EnumerateArray())
        {
            joints.Add(new RigJoint(
                j.GetProperty("id").GetString() ?? string.Empty,
                ToVector(j.GetProperty("axis")),
                ToPoint(j.GetProperty("pivot"))));
        }

        var parts = new List<(string, string?)>();
        foreach (var p in doc.RootElement.GetProperty("parts").EnumerateArray())
        {
            parts.Add((p.GetProperty("file").GetString() ?? string.Empty,
                p.TryGetProperty("joint", out var joint) && joint.ValueKind == System.Text.Json.JsonValueKind.String
                    ? joint.GetString()
                    : null));
        }

        return (joints, parts, null);
    }

    /// <summary>异步加载 rig.json 与各分件 STL（I/O 与网格解析在后台线程；组合在 UI 线程）。返回是否加载成功。</summary>
    private async Task<bool> LoadRobotAsync()
    {
        try
        {
            var assetsDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Robot");
            // CAD 模式：scene/cad_rig.json 存在时加载 CAD 场景装配（scene_static + 机器人 Link 分件，
            // 关节枢轴为世界坐标父相对偏移），程序原始 STL 分件不加载；否则回退程序 rig.json 模型
            var cadRigPath = Path.Combine(assetsDir, "scene", "cad_rig.json");
            var (joints, partFiles, basePlacement) = File.Exists(cadRigPath)
                ? await Task.Run(() => LoadCadRig(cadRigPath))
                : await Task.Run(() => LoadRig(assetsDir));
            _basePlacement = basePlacement;
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "robot3d_debug.log"),
                $"{DateTime.Now:HH:mm:ss.fff} rig: joints={joints.Count} parts={partFiles.Count} base={basePlacement?.Pos.ToString() ?? "null"}\n");
            // STL 解析在后台线程（几何逐件冻结解除线程亲和）；材质为 UI 资源，须在 UI 线程组装
            var loadedGeometries = await Task.Run(() => LoadPartGeometries(assetsDir, partFiles));
            foreach (var (mesh, file, _) in loadedGeometries)
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "robot3d_debug.log"),
                    $"{DateTime.Now:HH:mm:ss.fff} part {file}: tris={mesh.TriangleIndices.Count / 3} bounds={mesh.Bounds}\n");
            }
            var loadedModels = BuildPartModels(loadedGeometries);

            // ===== 构建嵌套关节链：J1 → J2 → … → J6（FK 由视觉树层级自然组合） =====
            JointNode? head = null;
            JointNode? tail = null;
            foreach (var j in joints)
            {
                var rotation = new AxisAngleRotation3D(j.Axis, 0);
                var node = new JointNode
                {
                    Id = j.Id,
                    Visual = new ModelVisual3D
                    {
                        Transform = new RotateTransform3D(rotation, j.Pivot),
                    },
                    Rotation = rotation,
                    Pivot = j.Pivot,
                };
                if (tail is null)
                {
                    head = node;
                }
                else
                {
                    tail.Visual.Children.Add(node.Visual);
                    tail.Child = node;   // 维护链引用：分件挂载与关节角应用都沿 Child 查找
                }

                tail = node;
            }

            _chainHead = head;
            _chainTail = tail;

            // 分件按所属关节挂进对应节点：
            // - scene/ 下的分件（scene_static / fenxi02 / dabiao / camera / conveyor_* / spectrometer_frame / zujian）为 CAD 世界坐标静态场景 → 挂场景根，不做任何变换；
            // - 其余 joint=null 分件（base_column）→ 机器人静态根，随机型整体摆放；
            // - 挂关节的分件 → 对应关节节点
            var robotRoot = new ModelVisual3D();
            var worldRoot = new ModelVisual3D();
            var staticGroup = new Model3DGroup();
            var worldGroup = new Model3DGroup();
            foreach (var (model, file, joint) in loadedModels)
            {
                if (joint is null && IsWorldScenePart(file))
                {
                    worldGroup.Children.Add(model);
                    continue;
                }

                var node = FindNode(head, joint);
                if (node is null)
                {
                    staticGroup.Children.Add(model);
                }
                else
                {
                    if (node.Visual.Content is not Model3DGroup group)
                    {
                        group = new Model3DGroup();
                        node.Visual.Content = group;
                    }

                    group.Children.Add(model);
                }
            }

            if (head is not null)
            {
                // 根 = 静态件 + J1 关节子树
                robotRoot.Children.Add(new ModelVisual3D { Content = staticGroup });
                robotRoot.Children.Add(head.Visual);
            }
            else
            {
                robotRoot.Content = staticGroup;
            }

            // 世界坐标场景（静态件 + 货架库位分件 D55X8 子结构）不做任何变换：STL 即 CAD 世界坐标
            worldRoot.Children.Add(new ModelVisual3D { Content = worldGroup });
            await LoadSlotPartsAsync(assetsDir, worldRoot);
            RobotRoot.Children.Add(worldRoot);

            // 机器人整体摆放位姿（rig.json basePlacement，来自 CAD 底座 COMPOUND404 全局 Placement）：
            // 先绕基座原点 Z 旋转对齐朝向，再平移到底座位置；缺省时与现状一致（原点、无旋转）。
            // 变换只作用于机器人本体——场景/库位已是世界坐标，不得随机型变换
            if (_basePlacement is not null)
            {
                var placement = new Transform3DGroup();
                placement.Children.Add(new RotateTransform3D(
                    new AxisAngleRotation3D(new Vector3D(0, 0, 1), _basePlacement.RotZDeg), new Point3D(0, 0, 0)));
                placement.Children.Add(new TranslateTransform3D(
                    _basePlacement.Pos.X, _basePlacement.Pos.Y, _basePlacement.Pos.Z));
                var wrapper = new ModelVisual3D { Transform = placement };
                wrapper.Children.Add(robotRoot); // Visual3D 容器嵌套（Content 只接受 Model3D）
                RobotRoot.Children.Add(wrapper);
            }
            else
            {
                RobotRoot.Children.Add(robotRoot);
            }

            LoadingHint.Visibility = Visibility.Collapsed;
            return true;
        }
        catch (Exception ex)
        {
            // 资产缺失/损坏不阻断主控台：保留加载提示为错误文案（模型动画降级为不可用）
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "robot3d_debug.log"),
                $"{DateTime.Now:HH:mm:ss.fff} LOAD FAILED: {ex.GetType().Name}: {ex.Message}\n");
            LoadingHint.Text = "机器人模型加载失败（资产缺失）";
            return false;
        }
    }

    /// <summary>沿关节链查找节点（joint=null 返回 null 表示静态）。</summary>
    private static JointNode? FindNode(JointNode? head, string? joint)
    {
        if (joint is null)
        {
            return null;
        }

        for (var node = head; node is not null; node = node.Child)
        {
            if (node.Id == joint)
            {
                return node;
            }
        }

        return null;
    }

    /// <summary>VM 关节角/库位状态变化 → 应用到场景（每帧 6 次角度赋值，代价可忽略）。</summary>
    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not RobotAnimationViewModel vm)
        {
            return;
        }

        if (e.PropertyName == nameof(RobotAnimationViewModel.JointAngles))
        {
            ApplyJointAngles(vm.JointAngles);
        }
        else if (e.PropertyName == nameof(RobotAnimationViewModel.SlotStates))
        {
            ApplySlotStates(vm.SlotStates);
        }
        else if (e.PropertyName == nameof(RobotAnimationViewModel.CarriedSampleCode)
                 || e.PropertyName == nameof(RobotAnimationViewModel.CarriedSampleAngles))
        {
            ApplyCarriedSample(vm);
            ApplySlotStates(_lastStates);
        }
    }

    private void ApplyJointAngles(double[] angles)
    {
        var i = 0;
        for (var node = _chainHead; node is not null && i < angles.Length; node = node.Child, i++)
        {
            node.Rotation.Angle = angles[i];
        }
    }

    // ==================== 货架库位分件（slots.json + 子结构 STL；状态着色/空位隐藏） ====================

    /// <summary>分件是否为 CAD 世界坐标静态场景件（scene/ 目录下的聚合分件；不参与机器人摆放变换）。</summary>
    private static bool IsWorldScenePart(string file) =>
        file.Replace('\\', '/').StartsWith("scene/", StringComparison.OrdinalIgnoreCase);

    /// <summary>异步加载货架库位分件（slots.json 映射 + 逐子结构 STL；I/O 与解析在后台线程）。
    /// 分件挂到世界坐标场景容器，初始隐藏（等首次 SlotStates 应用）。</summary>
    private async Task LoadSlotPartsAsync(string assetsDir, ModelVisual3D container)
    {
        var manifestPath = Path.Combine(assetsDir, "scene", "slots", "slots.json");
        if (!File.Exists(manifestPath))
        {
            return;
        }

        // 后台线程：解析清单 + 逐件读取 STL（冻结几何解除线程亲和）
        var loaded = await Task.Run(() =>
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifestPath));
            var result = new List<(string Code, MeshGeometry3D Mesh)>();
            var missing = new List<string>();
            foreach (var slot in doc.RootElement.GetProperty("slots").EnumerateArray())
            {
                var code = slot.GetProperty("positionCode").GetString() ?? string.Empty;
                var file = slot.GetProperty("file").GetString() ?? string.Empty;
                var path = Path.Combine(assetsDir, "scene", file);
                if (!File.Exists(path))
                {
                    missing.Add(file);
                    continue;
                }

                var reader = new StLReader();
                var group = reader.Read(path);
                if (group?.Children.Count == 1 &&
                    group.Children[0] is GeometryModel3D { Geometry: MeshGeometry3D mesh })
                {
                    mesh.Freeze();
                    result.Add((code, mesh));
                }
                else
                {
                    missing.Add(file + " (parse)");
                }
            }

            if (missing.Count > 0)
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "robot3d_debug.log"),
                    $"{DateTime.Now:HH:mm:ss.fff} slots missing/parse-fail: {string.Join(",", missing.Take(10))} (共{missing.Count})\n");
            }

            return result;
        });

        // UI 线程：组装分件模型（初始不挂载=隐藏；材质在首次 ApplySlotStates 时按状态赋予）
        _slotContainer = container;
        foreach (var (code, mesh) in loaded)
        {
            var model = new GeometryModel3D { Geometry = mesh, Material = new DiffuseMaterial() };
            var visual = new ModelVisual3D { Content = model };
            _slotParts.Add((code, model, visual));
        }
    }

    /// <summary>应用货架库位状态（UI 线程）：有样=挂回容器并按状态着色（可用绿/需测高黄/禁用过薄红），空位=摘除隐藏；
    /// 携带中的样品已随夹爪运动，其原库位同样摘除。</summary>
    private void ApplySlotStates(Dictionary<string, string> states)
    {
        var container = _slotContainer;
        if (container is null)
        {
            return;
        }

        _lastStates = states;
        var carried = (DataContext as RobotAnimationViewModel)?.CarriedSampleCode;
        foreach (var (code, model, visual) in _slotParts)
        {
            if (code != carried && states.TryGetValue(code, out var state))
            {
                if (!container.Children.Contains(visual))
                {
                    container.Children.Add(visual);
                }

                model.Material = MaterialForSlotState(state);
            }
            else
            {
                container.Children.Remove(visual);
            }
        }
    }

    /// <summary>库位状态 → 材质（只取主题资源键，后台组装线程取自 App 级字典；同状态缓存复用）。
    /// 配色与货架示意图/卡片图例完全同键：可用=绿（RackSlot.Info）/ 需测高=黄（RackSlot.Warning）/
    /// 过薄=红（RackSlot.Failed）/ 人工禁用=橙（RackSlot.ManualDisabled）；空位隐藏分件。
    /// 手动进料位 M01 的生产样=固定生产样色（Robot.ProductionSample），不随样品状态变化。</summary>
    private DiffuseMaterial MaterialForSlotState(string state)
    {
        var key = state switch
        {
            RackSlotItem.StateNormal => "Brush.RackSlot.Info.Bg",
            RackSlotItem.StateNeedMeasure => "Brush.RackSlot.Warning.Bg",
            RackSlotItem.StateDisabled => "Brush.RackSlot.Failed.Bg",
            RackSlotItem.StateManualDisabled => "Brush.RackSlot.ManualDisabled.Bg",
            RackSlotItem.StateProduction => "Brush.Robot.ProductionSample",
            _ => "Brush.Badge.Idle.Bg",
        };
        if (_slotStateMaterials.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var material = new DiffuseMaterial
        {
            Brush = System.Windows.Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray,
        };
        _slotStateMaterials[key] = material;
        return material;
    }

    // ==================== 携带中的样品（随 J6 运动） ====================

    /// <summary>
    /// 按 VM 的携带状态更新随夹爪运动的样品模型（UI 线程）：未携带=摘除；
    /// 携带=取该库位网格、按其状态着色，挂到 J6 内容组，并施加偏移变换使其在夹住时的关节角下恰好位于库位原位——
    /// 此后随关节链一起运动，即“样品从货架取走、随夹爪移动”。
    /// </summary>
    private void ApplyCarriedSample(RobotAnimationViewModel vm)
    {
        var tail = _chainTail;
        if (_carriedModel is not null && tail?.Visual.Content is Model3DGroup oldGroup)
        {
            oldGroup.Children.Remove(_carriedModel);
        }

        _carriedModel = null;
        var code = vm.CarriedSampleCode;
        if (tail is null || code is null || vm.CarriedSampleAngles is not { Length: 6 } graspAngles)
        {
            return;
        }

        var mesh = _slotParts.FirstOrDefault(p => p.Code == code).Model.Geometry;
        if (mesh is null)
        {
            return;
        }

        if (tail.Visual.Content is not Model3DGroup group)
        {
            group = new Model3DGroup();
            tail.Visual.Content = group;
        }

        var material = _lastStates.TryGetValue(code, out var state) ? MaterialForSlotState(state) : MaterialForSlotState(string.Empty);
        _carriedModel = new GeometryModel3D
        {
            Geometry = mesh,
            Material = material,
            Transform = new MatrixTransform3D(CarriedSampleOffset(graspAngles)),
        };
        group.Children.Add(_carriedModel);
    }

    /// <summary>
    /// 携带样品的偏移矩阵 = J6 内容坐标系到世界坐标系的变换（在夹住时的关节角下）的逆。
    /// 库位网格为世界坐标；经此变换后挂进 J6 内容组，在夹住姿态下位置不变，随后的关节运动则由视觉树层级自然带出。
    /// 变换顺序与视觉树一致：J6 最先、J1 最后，再整体摆放（绕 Z 旋转 → 平移）。
    /// </summary>
    private Matrix3D CarriedSampleOffset(double[] graspAngles)
    {
        var chain = Matrix3D.Identity;
        var i = graspAngles.Length - 1;
        for (var node = _chainTail; node is not null && i >= 0; node = Previous(node), i--)
        {
            chain.Append(new RotateTransform3D(
                new AxisAngleRotation3D(node.Rotation.Axis, graspAngles[i]), node.Pivot).Value);
        }

        if (_basePlacement is not null)
        {
            chain.Append(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 0, 1), _basePlacement.RotZDeg), new Point3D(0, 0, 0)).Value);
            chain.Append(new TranslateTransform3D(_basePlacement.Pos.X, _basePlacement.Pos.Y, _basePlacement.Pos.Z).Value);
        }

        chain.Invert();
        return chain;
    }

    /// <summary>关节链中 <paramref name="node"/> 的上一节点（J6 → J1 方向反向遍历）。</summary>
    private JointNode? Previous(JointNode node)
    {
        for (var candidate = _chainHead; candidate is not null && candidate.Child is not null; candidate = candidate.Child)
        {
            if (ReferenceEquals(candidate.Child, node))
            {
                return candidate;
            }
        }

        return null;
    }

    // ==================== rig.json 解析与 STL 加载（后台线程） ====================

    private sealed record RigJoint(string Id, Vector3D Axis, Point3D Pivot);

    /// <summary>机器人整体摆放位姿（rig.json basePlacement；来自 CAD 底座 COMPOUND404 全局 Placement）。</summary>
    private sealed record BasePlacement(Point3D Pos, double RotZDeg);

    private static (List<RigJoint> Joints, List<(string File, string? Joint)> Parts, BasePlacement? BasePlacement) LoadRig(string assetsDir)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(assetsDir, "rig.json")));
        var joints = new List<RigJoint>();
        foreach (var j in doc.RootElement.GetProperty("joints").EnumerateArray())
        {
            joints.Add(new RigJoint(
                j.GetProperty("id").GetString() ?? string.Empty,
                ToVector(j.GetProperty("axis")),
                ToPoint(j.GetProperty("pivot"))));
        }

        var parts = new List<(string, string?)>();
        foreach (var p in doc.RootElement.GetProperty("parts").EnumerateArray())
        {
            parts.Add((p.GetProperty("file").GetString() ?? string.Empty,
                p.TryGetProperty("joint", out var joint) && joint.ValueKind == System.Text.Json.JsonValueKind.String
                    ? joint.GetString()
                    : null));
        }

        // 可选 basePlacement：机器人整体摆放位姿（position + rotZDeg）
        BasePlacement? basePlacement = null;
        if (doc.RootElement.TryGetProperty("basePlacement", out var bp) && bp.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            var pos = ToPoint(bp.GetProperty("position"));
            var rotZ = bp.TryGetProperty("rotZDeg", out var rz) && rz.ValueKind == System.Text.Json.JsonValueKind.Number ? rz.GetDouble() : 0;
            basePlacement = new BasePlacement(pos, rotZ);
        }

        return (joints, parts, basePlacement);
    }

    private static Vector3D ToVector(System.Text.Json.JsonElement el) => new(
        el[0].GetDouble(), el[1].GetDouble(), el[2].GetDouble());

    private static Point3D ToPoint(System.Text.Json.JsonElement el) => new(
        el[0].GetDouble(), el[1].GetDouble(), el[2].GetDouble());

    /// <summary>后台线程逐件读取 STL（MeshGeometry3D 冻结解除线程亲和；失败分件跳过不阻断）。</summary>
    private static List<(MeshGeometry3D Mesh, string File, string? Joint)> LoadPartGeometries(
        string assetsDir, List<(string File, string? Joint)> parts)
    {
        var result = new List<(MeshGeometry3D, string, string?)>();
        foreach (var (file, joint) in parts)
        {
            var path = Path.Combine(assetsDir, file);
            if (!File.Exists(path))
            {
                continue;
            }

            var reader = new StLReader();
            var group = reader.Read(path);
            if (group is null)
            {
                continue;
            }

            foreach (var child in group.Children)
            {
                if (child is GeometryModel3D { Geometry: MeshGeometry3D mesh } gm)
                {
                    if (gm.Material is null)
                    {
                        gm.Material = new DiffuseMaterial();
                    }

                    mesh.Freeze();
                    result.Add((mesh, file, joint));
                    break;
                }
            }
        }

        return result;
    }

    /// <summary>UI 线程组装分件模型（材质取主题资源刷；文件名约定：base*→基座灰 / wrist*→腕部主色 / 其余→机身浅灰）。</summary>
    private List<(Model3D Model, string File, string? Joint)> BuildPartModels(
        List<(MeshGeometry3D Mesh, string File, string? Joint)> geometries)
    {
        var result = new List<(Model3D, string File, string? Joint)>();
        foreach (var (mesh, file, joint) in geometries)
        {
            var body = new MaterialGroup();
            body.Children.Add(new DiffuseMaterial { Brush = MaterialBrushFor(file) });
            body.Children.Add(new SpecularMaterial
            {
                Brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEE, 0xEE, 0xEE)),
                SpecularPower = 40,
            });
            // 所有 STL 均为封闭实体（CAD 实体导出），背面不可见——不设 BackMaterial，
            // 避免 WPF 3D 双面着色使逐三角形开销翻倍（动画期间 GPU 利用率的主要来源之一）
            var model = new GeometryModel3D
            {
                Geometry = mesh,
                Material = body,
            };
            result.Add((model, file, joint));
        }

        return result;
    }

    /// <summary>分件材质刷（只取主题资源键，禁止硬编码——开发规范 UI 规则 7；后台线程取自 App 级字典）。
    /// fenxi02（分析工位 fenxishebei-02-00 聚合分件）→ 浅灰；dabiao（激光打标机，CAD 模块 550-立柱+内罩(1)）→ 道奇蓝；
    /// camera（三维监控相机结构，CAD 模块「视场镜件」）→ 深灰黑；
    /// conveyor_a / conveyor_b（传送带A/B，放置进料生产样）→ 亮绿；conveyor_frame（传送带其余结构）→ 浅灰；
    /// zujian（光谱仪内放置清理激发态的结构装置）→ 米色；spark_stand（激发台压紧夹具）→ 深橙；spectrometer_frame（光谱仪整体其余结构）→ 浅灰；
    /// scene_static（CAD 场景静态件）→ 场景灰；
    /// gripper（法兰夹爪）→ 深灰；link6/腕部 → 主色蓝；基座/其余 → 机身灰。</summary>
    private static Brush MaterialBrushFor(string file)
    {
        var key = file.Contains("dabiao", StringComparison.OrdinalIgnoreCase) ? "Brush.Robot.Marker"
            : file.Contains("camera", StringComparison.OrdinalIgnoreCase) ? "Brush.Robot.Camera"
            : file.Contains("zujian", StringComparison.OrdinalIgnoreCase) ? "Brush.Robot.Zujian"
            : file.Contains("spark_stand", StringComparison.OrdinalIgnoreCase) ? "Brush.Robot.SparkStand"
            : file.Contains("spark_head", StringComparison.OrdinalIgnoreCase) ? "Brush.Robot.LightGray"
            : file.Contains("spectrometer", StringComparison.OrdinalIgnoreCase) ? "Brush.Robot.LightGray"
            : file.Contains("conveyor_a", StringComparison.OrdinalIgnoreCase) || file.Contains("conveyor_b", StringComparison.OrdinalIgnoreCase) ? "Brush.Robot.Conveyor"
            : file.Contains("conveyor_frame", StringComparison.OrdinalIgnoreCase) ? "Brush.Robot.LightGray"
            : file.Contains("fenxi02", StringComparison.OrdinalIgnoreCase) ? "Brush.Robot.LightGray"
            : file.Contains("scene_static", StringComparison.OrdinalIgnoreCase) ? "Brush.Robot.Scene"
            : file.Contains("gripper", StringComparison.OrdinalIgnoreCase) ? "Brush.Robot.Gripper"
            : file.Contains("link6", StringComparison.OrdinalIgnoreCase) || file.StartsWith("wrist", StringComparison.OrdinalIgnoreCase) ? "Brush.Robot.Wrist"
            : file.Contains("base", StringComparison.OrdinalIgnoreCase) || file.StartsWith("base", StringComparison.OrdinalIgnoreCase) ? "Brush.Robot.Base"
            : "Brush.Robot.Body";
        return System.Windows.Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;
    }
}
