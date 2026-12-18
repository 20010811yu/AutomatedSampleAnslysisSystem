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
        public JointNode? Child { get; set; }
    }

    private JointNode? _chainHead;

    public Robot3DViewport()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 相机（Z 轴向上；机器人前方 +X，从右前上方观察，可鼠标左键旋转/滚轮缩放）。
        // 视线目标锁定机器人本体中心 (0,0,450)，距离按点位运动最大包络（半径 ~700mm、高 ~1100mm）外扩，
        // 保证任意姿态下机器人完整居中显示、不出画；2026-12-17 加入 CAD 场景周边部件后相机略拉远以覆盖工作台
        Viewport.Camera = new PerspectiveCamera
        {
            Position = new Point3D(2700, -2500, 1800),
            LookDirection = new Vector3D(-2000, 2200, -1200),
            UpDirection = new Vector3D(0, 0, 1),
            FieldOfView = 42,
            NearPlaneDistance = 10,
            FarPlaneDistance = 30000,
        };
        GroundGrid.Fill = (TryFindResource("Brush.Border.Default") as Brush) ?? Brushes.LightGray;

        if (DataContext is not RobotAnimationViewModel vm)
        {
            return;
        }

        // Loaded 在控件每次重新挂回视觉树时触发（页面/标签切换往返）：场景只构建一次，
        // 重复触发直接按当前关节角刷新，避免机器人/标记被重复叠加出现“两个机器人”
        if (_sceneReady)
        {
            ApplyJointAngles(vm.JointAngles);
            return;
        }

        _sceneReady = true; // 提前置位防并发重入（加载期间 Loaded 再次触发不会二次构建）
        vm.PropertyChanged += OnViewModelPropertyChanged;   // 订阅关节角逐帧刷新（姿态动画渲染）
        if (!await LoadRobotAsync())
        {
            _sceneReady = false; // 加载失败允许下次挂载时重试
            return;
        }

        // 加载完成立即应用当前关节角（VM 可能在加载期间已推进动画）
        ApplyJointAngles(vm.JointAngles);
    }

    /// <summary>场景（相机/标记/机器人模型）是否已构建完成（幂等加载守卫）。</summary>
    private bool _sceneReady;

    /// <summary>异步加载 rig.json 与各分件 STL（I/O 与网格解析在后台线程；组合在 UI 线程）。返回是否加载成功。</summary>
    private async Task<bool> LoadRobotAsync()
    {
        try
        {
            var assetsDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Robot");
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "robot3d_debug.log"),
                $"{DateTime.Now:HH:mm:ss.fff} load start\n");
            var (joints, partFiles) = await Task.Run(() => LoadRig(assetsDir));
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "robot3d_debug.log"),
                $"{DateTime.Now:HH:mm:ss.fff} rig ok: joints={joints.Count} parts={partFiles.Count}\n");
            // STL 解析在后台线程（几何逐件冻结解除线程亲和）；材质为 UI 资源，须在 UI 线程组装
            var loadedGeometries = await Task.Run(() => LoadPartGeometries(assetsDir, partFiles));
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "robot3d_debug.log"),
                $"{DateTime.Now:HH:mm:ss.fff} geoms ok: {loadedGeometries.Count}\n");
            var loadedModels = BuildPartModels(loadedGeometries);
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "robot3d_debug.log"),
                $"{DateTime.Now:HH:mm:ss.fff} models built\n");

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

            // 分件按所属关节挂进对应节点（joint=null → 静态根，不参与任何关节旋转）
            var robotRoot = new ModelVisual3D();
            var staticGroup = new Model3DGroup();
            foreach (var (model, joint) in loadedModels)
            {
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

            // 不清空 RobotRoot：场景由 _sceneReady 保证只构建一次
            RobotRoot.Children.Add(robotRoot);
            LoadingHint.Visibility = Visibility.Collapsed;
            return true;
        }
        catch (Exception ex)
        {
            // 资产缺失/损坏不阻断主控台：保留加载提示为错误文案（模型动画降级为不可用）
            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "robot3d_debug.log"),
                    $"{DateTime.Now:HH:mm:ss.fff} load FAIL: {ex.Message}\n");
            }
            catch
            {
            }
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

    /// <summary>VM 关节角变化 → 应用到关节链（每帧 6 次角度赋值，代价可忽略）。</summary>
    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is RobotAnimationViewModel vm && e.PropertyName == nameof(RobotAnimationViewModel.JointAngles))
        {
            ApplyJointAngles(vm.JointAngles);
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

    // ==================== rig.json 解析与 STL 加载（后台线程） ====================

    private sealed record RigJoint(string Id, Vector3D Axis, Point3D Pivot);

    private static (List<RigJoint> Joints, List<(string File, string? Joint)> Parts) LoadRig(string assetsDir)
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

        return (joints, parts);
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
    private List<(Model3D Model, string? Joint)> BuildPartModels(
        List<(MeshGeometry3D Mesh, string File, string? Joint)> geometries)
    {
        var result = new List<(Model3D, string?)>();
        foreach (var (mesh, file, joint) in geometries)
        {
            var body = new MaterialGroup();
            body.Children.Add(new DiffuseMaterial { Brush = MaterialBrushFor(file) });
            body.Children.Add(new SpecularMaterial
            {
                Brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEE, 0xEE, 0xEE)),
                SpecularPower = 40,
            });
            var model = new GeometryModel3D
            {
                Geometry = mesh,
                Material = body,
                BackMaterial = body,
            };
            result.Add((model, joint));
        }

        return result;
    }

    /// <summary>分件材质刷（只取主题资源键，禁止硬编码——开发规范 UI 规则 7；后台线程取自 App 级字典）。</summary>
    private static Brush MaterialBrushFor(string file)
    {
        var key = file.StartsWith("base", StringComparison.OrdinalIgnoreCase) ? "Brush.Robot.Base"
            : file.StartsWith("wrist", StringComparison.OrdinalIgnoreCase) ? "Brush.Robot.Wrist"
            : file.StartsWith("scene", StringComparison.OrdinalIgnoreCase) ? "Brush.Robot.Scene"
            : "Brush.Robot.Body";
        return System.Windows.Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;
    }
}
