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
/// 显示缩放（rig.json display：部件绕锚点放大 / 整体间距放大，见 RobotDisplayLayout）只加在分件与场景根上，不进入关节链、不改任何点位。
/// 设计视角（rig.json camera，2026-12-23）：按取景包围盒与窗口宽高比自动求相机距离——任意窗口尺寸/缩放档位下全部结构入画；
/// 用户鼠标旋转/缩放后停止自动取景，切回页面（Loaded 重入）恢复设计视角。
/// 运动可视化（同日）：VM 的活动工位 → 遮挡分件半透明（display.ghost）；规划轨迹/目标点/已走轨迹画在透明叠加视口上，任何结构件都挡不住。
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

    /// <summary>设计视角配置（rig.json camera；加载完成后生效，缺省回退内置相机）。</summary>
    private RobotCameraOptions? _camera;

    /// <summary>用户是否已用鼠标改过视角（旋转/缩放/平移后不再自动取景，避免覆盖用户操作）。</summary>
    private bool _userMovedCamera;

    /// <summary>可半透明的场景分件：按 rig.json display.ghost 与当前活动工位换装克隆的半透明材质（原件保存、退出工位时复原）。</summary>
    private sealed class GhostablePart
    {
        public required string File { get; init; }
        public required GeometryModel3D Model { get; init; }
        public required MaterialGroup Original { get; init; }
        public MaterialGroup? Ghost { get; set; }
    }

    private readonly List<GhostablePart> _sceneParts = new();

    public Robot3DViewport()
    {
        InitializeComponent();

        // 叠加层随主视口相机逐帧同步（轨道旋转/缩放/设计视角取景都会触发）
        Viewport.CameraChanged += (_, _) => SyncOverlayCamera();
        // 用户一旦手动改过视角就停止自动取景（Loaded 重入会重置回设计视角）
        Viewport.PreviewMouseLeftButtonDown += MarkUserCamera;
        Viewport.PreviewMouseRightButtonDown += MarkUserCamera;
        Viewport.PreviewMouseWheel += MarkUserCamera;
        Viewport.SizeChanged += (_, _) =>
        {
            if (!_userMovedCamera)
            {
                ApplyDesignCamera();   // 未动过视角：窗口尺寸/缩放档位变化时重新取景
            }
        };
        SetupMotionVisualBrushes();

        Loaded += OnLoaded;
    }

    private void MarkUserCamera(object sender, System.Windows.Input.MouseEventArgs e) => _userMovedCamera = true;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 每次挂回视觉树都恢复设计视角（页面/标签切换往返不保留用户的临时视角）
        _userMovedCamera = false;
        ApplyDesignCamera();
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
        ApplyStationGhost(vm.ActiveStation);
        ApplyPlannedVisuals(vm);
    }

    /// <summary>场景（相机/标记/机器人模型）是否已构建完成（幂等加载守卫）。</summary>
    private bool _sceneReady;

    /// <summary>最近一次应用的库位状态（携带样品变化时据此取材质并重新应用）。</summary>
    private Dictionary<string, string> _lastStates = new();

    /// <summary>携带中的样品模型（挂在 J6 内容组；null = 未携带）。</summary>
    private GeometryModel3D? _carriedModel;

    /// <summary>货架库位分件（D55X8 子结构；code → 模型与容器视觉，可见性/材质按样品状态切换；Center = 库位中心，显示缩放与携带样品的不动点）。
    /// Visual3D 无 Visibility 属性：空位=从场景容器摘除，有样=挂回。</summary>
    private readonly List<(string Code, GeometryModel3D Model, ModelVisual3D Visual, Point3D Center)> _slotParts = new();

    /// <summary>库位分件的挂载容器（LoadSlotPartsAsync 赋值；空位摘除/有样挂回操作目标）。</summary>
    private ModelVisual3D? _slotContainer;

    /// <summary>库位状态材质缓存（同状态复用同一 DiffuseMaterial，避免每次刷新分配）。</summary>
    private readonly Dictionary<string, DiffuseMaterial> _slotStateMaterials = new();

    /// <summary>机器人整体摆放位姿（rig.json basePlacement；来自 CAD 底座 COMPOUND404 全局 Placement）。</summary>
    private BasePlacement? _basePlacement;

    /// <summary>显示缩放配置（rig.json display：部件绕锚点放大 + 整体间距放大；缺省 1.0/1.0 与加入前显示一致）。仅影响显示，不改任何点位。</summary>
    private RobotDisplayOptions _display = RobotDisplayOptions.Default;

    /// <summary>解析 cad_rig.json（CAD 场景模式：枢轴为世界坐标父相对偏移；部件含 scene 静态与 Link 分件；display 节点同 rig.json）。</summary>
    private static (List<RigJoint> Joints, List<(string File, string? Joint)> Parts, BasePlacement? BasePlacement, RobotDisplayOptions Display) LoadCadRig(string path)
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

        return (joints, parts, null, RobotDisplayOptions.Parse(doc.RootElement, WarnDisplayConfig));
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
            var (joints, partFiles, basePlacement, display) = File.Exists(cadRigPath)
                ? await Task.Run(() => LoadCadRig(cadRigPath))
                : await Task.Run(() => LoadRig(assetsDir));
            _basePlacement = basePlacement;
            _display = display;
            _camera = await Task.Run(() => LoadCameraOptions(File.Exists(cadRigPath) ? cadRigPath : Path.Combine(assetsDir, "rig.json")));
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "robot3d_debug.log"),
                $"{DateTime.Now:HH:mm:ss.fff} rig: joints={joints.Count} parts={partFiles.Count} base={basePlacement?.Pos.ToString() ?? "null"} display: partScale={display.PartScale} spacingScale={display.SpacingScale}\n");
            // STL 解析在后台线程（几何逐件冻结解除线程亲和）；材质为 UI 资源，须在 UI 线程组装
            var loadedGeometries = await Task.Run(() => LoadPartGeometries(assetsDir, partFiles));
            foreach (var (mesh, file, _) in loadedGeometries)
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "robot3d_debug.log"),
                    $"{DateTime.Now:HH:mm:ss.fff} part {file}: tris={mesh.TriangleIndices.Count / 3} bounds={mesh.Bounds}\n");
            }
            var loadedModels = BuildPartModels(loadedGeometries, display, joints);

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
                    if (model is GeometryModel3D { Material: MaterialGroup material } geometry)
                    {
                        _sceneParts.Add(new GhostablePart { File = file, Model = geometry, Original = material });
                    }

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

            // 整体间距缩放（rig.json display.spacingScale）：整个场景绕相机注视点等比放大——机器人、库位样品、设备同步放大，
            // 各点位两两间距同比放大而相对关系不变，夹爪仍精确落在库位/工位上。注视点取相机视线上的目标点
            // （Position + LookDirection，不另设魔数），画面中心保持不动；倍数为 1 时不挂变换。
            // 叠加层根节点挂同一变换（各自实例）：轨迹线/目标标记与缩放后的场景保持重合
            if (Viewport.Camera is PerspectiveCamera camera)
            {
                var center = camera.Position + camera.LookDirection;
                if (RobotDisplayTransforms.SpacingAbout(center, display.SpacingScale) is { } spacing)
                {
                    RobotRoot.Transform = spacing;
                }

                if (RobotDisplayTransforms.SpacingAbout(center, display.SpacingScale) is { } overlaySpacing)
                {
                    OverlayRoot.Transform = overlaySpacing;
                }
            }

            // 设计视角配置已加载：按当前窗口尺寸取景替换 OnLoaded 时的临时相机
            ApplyDesignCamera();

            // 工具点标记常驻（其余运动可视化按 VM 状态显示）
            ToolBall.Visible = true;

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

    /// <summary>VM 关节角/库位状态/运动可视状态变化 → 应用到场景（每帧 6 次角度赋值，代价可忽略）。</summary>
    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not RobotAnimationViewModel vm)
        {
            return;
        }

        if (e.PropertyName == nameof(RobotAnimationViewModel.JointAngles))
        {
            ApplyJointAngles(vm.JointAngles);
            UpdateToolVisual(vm);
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
        else if (e.PropertyName == nameof(RobotAnimationViewModel.ActiveStation))
        {
            ApplyStationGhost(vm.ActiveStation);
        }
        else if (e.PropertyName == nameof(RobotAnimationViewModel.PlannedToolPath)
                 || e.PropertyName == nameof(RobotAnimationViewModel.TargetToolPoint))
        {
            ApplyPlannedVisuals(vm);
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

    // ==================== 设计视角（rig.json camera + 自动取景） ====================

    /// <summary>按配置应用设计视角相机：自动取景 = 沿配置视线方向退到取景包围盒全部入画的距离（随窗口宽高比变化）；
    /// 无 camera 配置时回退加入配置化视角前的内置相机。spacingScale 下场景绕注视点放大，取景距离同比放大。</summary>
    private void ApplyDesignCamera()
    {
        var camera = new PerspectiveCamera
        {
            UpDirection = _camera?.UpDirection ?? new Vector3D(0, 0, 1),
            FieldOfView = _camera?.FieldOfViewDegrees ?? 42,
            NearPlaneDistance = 10,
            FarPlaneDistance = 30000,
        };

        if (_camera is { LookDirection.Length: > 0 } options)
        {
            var look = options.LookDirection;
            look.Normalize();
            var spacing = Math.Max(_display.SpacingScale, 0.01);
            if (options.AutoFit && options.FocusMin is { } min && options.FocusMax is { } max)
            {
                var aspect = Viewport.ActualWidth > 0 && Viewport.ActualHeight > 0
                    ? Viewport.ActualWidth / Viewport.ActualHeight
                    : 3.0;   // 尚未量出尺寸（首次加载）时按主控台卡片的典型宽高比取景
                var distance = RobotViewpoint.FitDistance(min, max, look, options.FieldOfViewDegrees, aspect, options.MarginFraction) * spacing;
                var center = new Point3D((min.X + max.X) / 2, (min.Y + max.Y) / 2, (min.Z + max.Z) / 2);
                camera.Position = center - look * distance;
                camera.LookDirection = look * distance;
            }
            else
            {
                // 只配了方向没开自动取景：注视原设计目标点，距离取包络外推值
                var target = new Point3D(200, 0, 600);
                var distance = 4700.0 * spacing;
                camera.Position = target - look * distance;
                camera.LookDirection = look * distance;
            }
        }
        else
        {
            // 缺省（无 camera 节）：沿用加入配置化视角前的内置相机（2026-12-19 取景，见 git 历史）
            camera.Position = new Point3D(-3000, -3000, 2200);
            camera.LookDirection = new Vector3D(3200, 3000, -1600);
        }

        Viewport.Camera = camera;
        SyncOverlayCamera();
    }

    /// <summary>读取相机配置（与模型加载同一 rig 文件；缺 camera 节返回 null，视口回退内置相机）。</summary>
    private static RobotCameraOptions? LoadCameraOptions(string rigPath)
    {
        if (!File.Exists(rigPath))
        {
            return null;
        }

        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(rigPath));
        return RobotCameraOptions.Parse(doc.RootElement, WarnDisplayConfig);
    }

    /// <summary>叠加视口自己的相机（Viewport3D 无相机时的默认 PerspectiveCamera 是冻结只读的，不能复用）。</summary>
    private PerspectiveCamera? _overlayCamera;

    /// <summary>叠加视口相机与主视口逐帧同步（位置/朝向/视场一致），目标环朝向随视线翻转（始终正对相机）。</summary>
    private void SyncOverlayCamera()
    {
        if (Viewport.Camera is not PerspectiveCamera main)
        {
            return;
        }

        if (_overlayCamera is null)
        {
            OverlayViewport.Camera = _overlayCamera = new PerspectiveCamera();
        }

        var overlay = _overlayCamera;
        overlay.Position = main.Position;
        overlay.LookDirection = main.LookDirection;
        overlay.UpDirection = main.UpDirection;
        overlay.FieldOfView = main.FieldOfView;
        overlay.NearPlaneDistance = main.NearPlaneDistance;
        overlay.FarPlaneDistance = main.FarPlaneDistance;
        UpdateTargetRing();
    }

    /// <summary>按当前目标点与相机视线更新目标环/球：环面（TorusVisual3D 建于 XY 平面、法向 +Z）旋到正对相机再平移到目标点。</summary>
    private void UpdateTargetRing()
    {
        if (_targetPoint is not { } point)
        {
            TargetRing.Visible = false;
            TargetBall.Visible = false;
            return;
        }

        TargetRing.Visible = true;
        TargetBall.Visible = true;
        TargetBall.Center = point;

        var facing = Viewport.Camera is PerspectiveCamera { LookDirection.Length: > 1e-9 } camera
            ? -camera.LookDirection
            : new Vector3D(0, 0, 1);
        facing.Normalize();
        var group = new Transform3DGroup();
        var axis = Vector3D.CrossProduct(new Vector3D(0, 0, 1), facing);
        if (axis.Length > 1e-9)
        {
            axis.Normalize();
            var angle = Math.Acos(Math.Max(-1.0, Math.Min(1.0, facing.Z))) * 180.0 / Math.PI;
            group.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(axis, angle)));
        }

        group.Children.Add(new TranslateTransform3D(point.X, point.Y, point.Z));
        TargetRing.Transform = group;
    }

    // ==================== 运动可视化（工位半透明 + 轨迹线/目标标记/工具点，叠加层） ====================

    /// <summary>目标点（世界坐标；null = 无目标标记）。</summary>
    private Point3D? _targetPoint;

    /// <summary>给叠加层可视化配主题色（只取资源键；构造时一次）。材质 = 漫反射 + 自发光：任何角度都醒目。</summary>
    private void SetupMotionVisualBrushes()
    {
        PlannedLine.Color = ColorResource("Color.Robot.Trajectory.Planned");
        TraveledLine.Color = ColorResource("Color.Robot.Trajectory.Traveled");
        var target = BrushResource("Brush.Robot.Target");
        var traveled = BrushResource("Brush.Robot.Trajectory.Traveled");
        TargetRing.Material = EmissiveMaterialOf(target);
        TargetBall.Material = EmissiveMaterialOf(target);
        ToolBall.Material = EmissiveMaterialOf(traveled);

        // 初始隐藏（MeshElement3D.Visible）
        TargetRing.Visible = false;
        TargetBall.Visible = false;
        ToolBall.Visible = false;
    }

    /// <summary>漫反射 + 自发光组合材质（叠加层标记在任何光照角度下都醒目）。</summary>
    private static MaterialGroup EmissiveMaterialOf(Brush brush) => new()
    {
        Children = { new DiffuseMaterial { Brush = brush }, new EmissiveMaterial { Brush = brush } },
    };

    /// <summary>主题颜色资源（Color.* 键；取不到给中灰占位，不影响其余功能）。</summary>
    private static System.Windows.Media.Color ColorResource(string key) =>
        System.Windows.Application.Current.TryFindResource(key) is System.Windows.Media.Color color
            ? color
            : System.Windows.Media.Color.FromRgb(0x9C, 0xA3, 0xAF);

    /// <summary>主题画刷资源（Brush.* 键）。</summary>
    private static Brush BrushResource(string key) =>
        System.Windows.Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;

    /// <summary>按活动工位切换场景分件半透明（rig.json display.ghost / display.ghostOpacity）：执行该工位指令时遮挡它的分件换装
    /// 克隆的半透明材质，无工位/未列出的分件复原原件。克隆材质的画刷为深拷贝（不碰主题资源原件），颜色键与原材质不变（AGENTS.md 规则 13）。</summary>
    private void ApplyStationGhost(RobotStandbyGroup? station)
    {
        var token = station?.ToString();
        var ghosted = new List<string>();
        foreach (var part in _sceneParts)
        {
            if (!_display.IsGhosted(part.File, token))
            {
                part.Model.Material = part.Original;
                continue;
            }

            part.Ghost ??= CloneWithOpacity(part.Original, _display.GhostOpacity);
            part.Model.Material = part.Ghost;
            ghosted.Add(part.File);
        }

        if (ghosted.Count > 0 || token is not null)
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "robot3d_debug.log"),
                $"{DateTime.Now:HH:mm:ss.fff} ghost station={token ?? "无"} -> {string.Join(",", ghosted)}\n");
        }
    }

    /// <summary>深拷贝材质组并把其中漫反射画刷降为指定不透明度（SpecularMaterial 的白色高光原样保留）。</summary>
    private static MaterialGroup CloneWithOpacity(MaterialGroup source, double opacity)
    {
        var clone = new MaterialGroup();
        foreach (var child in source.Children)
        {
            if (child is DiffuseMaterial { Brush: not null } diffuse)
            {
                var material = diffuse.Clone();
                material.Brush = material.Brush!.Clone();
                material.Brush.Opacity = opacity;
                clone.Children.Add(material);
            }
            else
            {
                clone.Children.Add(child.Clone());
            }
        }

        return clone;
    }

    /// <summary>应用 VM 的规划轨迹与目标点（新指令/停止时触发）：新指令清空已走轨迹并以当前工具点起步；停止只清规划线与目标，已走轨迹保留。</summary>
    private void ApplyPlannedVisuals(RobotAnimationViewModel vm)
    {
        // 规划轨迹线：VM 世界坐标 → 叠加层点集（相邻点连成折线）
        var planned = PlannedLine.Points;
        planned.Clear();
        var path = vm.PlannedToolPath;
        for (var i = 1; i < path.Length; i++)
        {
            planned.Add(ToPoint3D(path[i - 1]));
            planned.Add(ToPoint3D(path[i]));
        }

        // 目标标记：有目标点才显示（环 + 球），环朝向随当前相机视线
        _targetPoint = vm.TargetToolPoint is { } target ? ToPoint3D(target) : null;
        UpdateTargetRing();

        // 新指令的规划轨迹非空 → 已走轨迹从头记（停止时规划轨迹为空，不清，已走轨迹保留）
        if (path.Length > 0)
        {
            TraveledLine.Points.Clear();
            if (_chainHead is not null && _basePlacement is not null)
            {
                TraveledLine.Points.Add(WorldToolPoint(vm.JointAngles));
            }
        }
    }

    /// <summary>逐帧更新工具点标记与已走轨迹（随 VM 关节角刷新）：工具点 = 正运动学 TCP 经整体摆放变换到世界坐标。</summary>
    private void UpdateToolVisual(RobotAnimationViewModel vm)
    {
        if (_chainHead is null || _basePlacement is null)
        {
            return;
        }

        var tool = WorldToolPoint(vm.JointAngles);
        ToolBall.Center = tool;
        if (vm.IsMoving)
        {
            // 运动中累积已走轨迹：离上一点足够远才记（避免停留段堆点）
            var points = TraveledLine.Points;
            if (points.Count == 0 || (points[^1] - tool).Length > 5)
            {
                points.Add(tool);
            }
        }
    }

    /// <summary>当前关节角下的工具点（世界坐标）：FK（RobotKinematics，与视觉树变换链同构）→ basePlacement 摆放。
    /// 显示缩放下关节轴心/TCP 均为不动点，该点与屏幕上夹爪位置始终一致。</summary>
    private Point3D WorldToolPoint(double[] angles)
    {
        var tcp = RobotKinematics.Forward(angles).Position;
        var placement = _basePlacement!;
        var rotated = new Vec3(
            tcp.X * Math.Cos(placement.RotZDeg * Math.PI / 180) - tcp.Y * Math.Sin(placement.RotZDeg * Math.PI / 180),
            tcp.X * Math.Sin(placement.RotZDeg * Math.PI / 180) + tcp.Y * Math.Cos(placement.RotZDeg * Math.PI / 180),
            tcp.Z);
        return new Point3D(placement.Pos.X + rotated.X, placement.Pos.Y + rotated.Y, placement.Pos.Z + rotated.Z);
    }

    private static Point3D ToPoint3D(Vec3 v) => new(v.X, v.Y, v.Z);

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

        // 后台线程：解析清单 + 逐件读取 STL（冻结几何解除线程亲和）；center 为库位中心（slots.json），显示缩放的不动点
        var loaded = await Task.Run(() =>
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifestPath));
            var result = new List<(string Code, MeshGeometry3D Mesh, Point3D? Center)>();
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
                    _ = TryReadPoint(slot, "center", out var center);
                    result.Add((code, mesh, center));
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

        // UI 线程：组装分件模型（初始不挂载=隐藏；材质在首次 ApplySlotStates 时按状态赋予）。
        // 库位样品绕库位中心显示缩放（rig.json display.partScale）：中心即抓取时的工具中心点，与绕 TCP 缩放的夹爪保持贴合；
        // 清单缺 center 时取包围盒中心；倍数为 1 时不挂变换
        _slotContainer = container;
        foreach (var (code, mesh, center) in loaded)
        {
            var anchor = center ?? BoundsCenter(mesh.Bounds);
            var model = new GeometryModel3D { Geometry = mesh, Material = new DiffuseMaterial() };
            if (RobotDisplayTransforms.ScaleAbout(anchor, _display.PartScale) is { } scale)
            {
                model.Transform = scale;
            }

            var visual = new ModelVisual3D { Content = model };
            _slotParts.Add((code, model, visual, anchor));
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
        foreach (var (code, model, visual, _) in _slotParts)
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

        // FirstOrDefault 未命中时为 default 元组，Model 为 null → 同样视为无网格
        var part = _slotParts.FirstOrDefault(p => p.Code == code);
        var mesh = part.Model?.Geometry;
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
            Transform = new MatrixTransform3D(CarriedSampleOffset(graspAngles, part.Center)),
        };
        group.Children.Add(_carriedModel);
    }

    /// <summary>
    /// 携带样品的偏移矩阵 = 库位显示变换（绕库位中心 <paramref name="slotCenter"/> 缩放，与挂在货架上时完全相同）·
    /// J6 内容坐标系到世界坐标系的变换（在夹住时的关节角下）的逆。
    /// 库位网格为世界坐标；经此变换后挂进 J6 内容组，在夹住姿态下与库位中的显示逐点重合（显示缩放下亦然），
    /// 随后的关节运动则由视觉树层级自然带出。
    /// 变换顺序与视觉树一致：J6 最先、J1 最后，再整体摆放（绕 Z 旋转 → 平移）。
    /// </summary>
    private Matrix3D CarriedSampleOffset(double[] graspAngles, Point3D slotCenter)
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

        // 显示缩放（rig.json display.partScale）：库位显示变换作用于世界坐标网格、在关节链变换之前，故前置到逆链上；
        // 倍数为 1 时不前置，与加入本功能前完全一致
        var scale = RobotDisplayTransforms.ScaleAbout(slotCenter, _display.PartScale);
        if (scale is not null)
        {
            chain.Prepend(scale.Value);
        }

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

    private static (List<RigJoint> Joints, List<(string File, string? Joint)> Parts, BasePlacement? BasePlacement, RobotDisplayOptions Display) LoadRig(string assetsDir)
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

        // 可选 display：显示缩放（部件绕锚点放大 + 整体间距放大），缺省 1.0/1.0
        return (joints, parts, basePlacement, RobotDisplayOptions.Parse(doc.RootElement, WarnDisplayConfig));
    }

    /// <summary>显示缩放配置告警（写入与模型加载同一调试日志）：参数写错只回退默认值，不阻断模型加载。</summary>
    private static void WarnDisplayConfig(string message) =>
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "robot3d_debug.log"),
            $"{DateTime.Now:HH:mm:ss.fff} display config: {message}\n");

    /// <summary>读取 JSON 数组 [x, y, z] 为点（非三个数值返回 false）。</summary>
    private static bool TryReadPoint(System.Text.Json.JsonElement owner, string name, out Point3D point)
    {
        point = default;
        if (!owner.TryGetProperty(name, out var el) || el.ValueKind != System.Text.Json.JsonValueKind.Array || el.GetArrayLength() != 3
            || el[0].ValueKind != System.Text.Json.JsonValueKind.Number || el[1].ValueKind != System.Text.Json.JsonValueKind.Number
            || el[2].ValueKind != System.Text.Json.JsonValueKind.Number)
        {
            return false;
        }

        point = new Point3D(el[0].GetDouble(), el[1].GetDouble(), el[2].GetDouble());
        return true;
    }

    /// <summary>包围盒中心（Rect3D 无 Center 属性）。</summary>
    private static Point3D BoundsCenter(Rect3D bounds) =>
        new(bounds.X + bounds.SizeX / 2, bounds.Y + bounds.SizeY / 2, bounds.Z + bounds.SizeZ / 2);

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

    /// <summary>UI 线程组装分件模型（材质取主题资源刷；文件名约定：base*→基座灰 / wrist*→腕部主色 / 其余→机身浅灰）。
    /// 同时按 rig.json display 给分件挂显示缩放（绕自身锚点等比放大，锚点即该部件必须保持不动的点位；倍数为 1 不挂变换）。</summary>
    private List<(Model3D Model, string File, string? Joint)> BuildPartModels(
        List<(MeshGeometry3D Mesh, string File, string? Joint)> geometries, RobotDisplayOptions display, List<RigJoint> joints)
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
            if (RobotDisplayTransforms.ScaleAbout(DisplayAnchorOf(file, joint, mesh.Bounds, display, joints), display.ScaleOf(file)) is { } scale)
            {
                model.Transform = scale;
            }

            result.Add((model, file, joint));
        }

        return result;
    }

    /// <summary>分件显示缩放的锚点（rig.json 分件 display.anchor 覆盖优先）：关节部件 = 所属关节轴心；机器人静态件（base_column）= J1 轴心；
    /// 其余（无作业点的场景件）= 网格包围盒中心。带作业点的设备由 rig.json 显式写锚点，View 层不引用规划器。</summary>
    private static Point3D DisplayAnchorOf(string file, string? joint, Rect3D bounds, RobotDisplayOptions display, List<RigJoint> joints)
    {
        if (display.AnchorOf(file) is { } anchor)
        {
            return anchor;
        }

        if (joint is not null)
        {
            var node = joints.Find(j => j.Id == joint);
            if (node is not null)
            {
                return node.Pivot;
            }
        }
        else if (!IsWorldScenePart(file) && joints.Count > 0)
        {
            return joints[0].Pivot;
        }

        return BoundsCenter(bounds);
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
