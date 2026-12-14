using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace SpectroscopicAnalysis.Host.Vision;

/// <summary>
/// 海康 VisionMaster SDK 运行时程序集与原生 DLL 解析器（.NET 10 兼容层）。
/// 官方 SDK 示例面向 .NET Framework 4.6.1 并依赖 Windows GAC，本工程运行在 net10.0-windows 不检索 GAC，
/// 因此需在主窗口构建前向 <see cref="AssemblyLoadContext.Default"/> 注册按安装目录探测的托管/原生解析回调，
/// 并将原生运行时目录追加至当前进程 PATH，以支持 VmRenderControl 及其传递依赖的按需加载。
/// </summary>
public static class VmSdkAssemblyResolver
{
    private static readonly object Gate = new();
    private static bool _registered;
    private static IReadOnlyList<string> _managedDirs = [];
    private static IReadOnlyList<string> _nativeDirs = [];

    /// <summary>计算托管程序集探测目录清单（按加载优先级排序；纯函数便于单元测试）。</summary>
    public static IReadOnlyList<string> GetManagedProbeDirectories(string? vmInstallDir)
    {
        if (string.IsNullOrWhiteSpace(vmInstallDir))
        {
            return [];
        }

        var root = vmInstallDir.Trim();
        return
        [
            Path.Combine(root, "Development", "V4.x", "ComControls", "Assembly"),
            Path.Combine(root, "Development", "V4.x", "ComControls", "Assembly", "3rdLib"),
            Path.Combine(root, "Development", "V4.x", "ComControls", "Assembly", "3rdLib", "Log4Net"),
            Path.Combine(root, "Applications", "PublicFile", "x64"),
            Path.Combine(root, "Applications", "myLibs"),
            Path.Combine(root, "MVDAlgorithmSDK", "ReferencedAssemblies", "VMControls"),
        ];
    }

    /// <summary>计算原生 C++/Qt/VTK 动态库探测目录清单（按优先级排序；纯函数便于单元测试）。</summary>
    public static IReadOnlyList<string> GetNativeProbeDirectories(string? vmInstallDir)
    {
        if (string.IsNullOrWhiteSpace(vmInstallDir))
        {
            return [];
        }

        var root = vmInstallDir.Trim();
        return
        [
            Path.Combine(root, "Applications", "PublicFile", "x64"),
            Path.Combine(root, "Development", "V4.x", "ComControls", "Libraries", "win64"),
            Path.Combine(root, "Development", "V4.x", "ComControls", "Assembly"),
            Path.Combine(root, "Applications"),
        ];
    }

    /// <summary>
    /// 注册海康 VM SDK 解析器（幂等；仅把磁盘实际存在的目录纳入解析，目录缺失时不抛异常）。
    /// 返回本次实际命中的有效托管探测目录数，便于启动日志留痕。
    /// </summary>
    public static int Register(string? vmInstallDir)
    {
        lock (Gate)
        {
            _managedDirs = GetManagedProbeDirectories(vmInstallDir)
                .Where(Directory.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            _nativeDirs = GetNativeProbeDirectories(vmInstallDir)
                .Where(Directory.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            AppendToProcessPath(_nativeDirs);

            if (!_registered)
            {
                AssemblyLoadContext.Default.Resolving += OnResolvingManaged;
                AssemblyLoadContext.Default.ResolvingUnmanagedDll += OnResolvingUnmanaged;
                _registered = true;
            }

            return _managedDirs.Count;
        }
    }

    /// <summary>将实际存在的原生库目录前置写入当前进程 PATH（去重），确保 LoadLibrary 能解析深层传递依赖。</summary>
    private static void AppendToProcessPath(IReadOnlyList<string> dirs)
    {
        if (dirs.Count == 0)
        {
            return;
        }

        var currentPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var existing = new HashSet<string>(
            currentPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries),
            StringComparer.OrdinalIgnoreCase);

        var toAdd = dirs.Where(d => !existing.Contains(d)).ToArray();
        if (toAdd.Length == 0)
        {
            return;
        }

        var updated = string.IsNullOrEmpty(currentPath)
            ? string.Join(Path.PathSeparator, toAdd)
            : $"{string.Join(Path.PathSeparator, toAdd)}{Path.PathSeparator}{currentPath}";
        Environment.SetEnvironmentVariable("PATH", updated);
    }

    private static Assembly? OnResolvingManaged(AssemblyLoadContext context, AssemblyName assemblyName)
    {
        if (string.IsNullOrEmpty(assemblyName.Name))
        {
            return null;
        }

        IReadOnlyList<string> dirs;
        lock (Gate)
        {
            dirs = _managedDirs;
        }

        var fileName = $"{assemblyName.Name}.dll";
        foreach (var dir in dirs)
        {
            var candidate = Path.Combine(dir, fileName);
            if (File.Exists(candidate))
            {
                return context.LoadFromAssemblyPath(candidate);
            }
        }

        return null;
    }

    private static IntPtr OnResolvingUnmanaged(Assembly requestingAssembly, string unmanagedDllName)
    {
        IReadOnlyList<string> dirs;
        lock (Gate)
        {
            dirs = _nativeDirs;
        }

        var fileName = unmanagedDllName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            ? unmanagedDllName
            : $"{unmanagedDllName}.dll";

        foreach (var dir in dirs)
        {
            var candidate = Path.Combine(dir, fileName);
            if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out var handle))
            {
                return handle;
            }
        }

        return IntPtr.Zero;
    }
}
