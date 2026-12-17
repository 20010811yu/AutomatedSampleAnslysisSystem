using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using VM.Core;
using VM.PlatformSDKCS;

namespace VmVisionPanel;

/// <summary>
/// 视觉面板主窗口：承载 VmRenderControl，经命名管道接收宿主（.NET 10 上位机）JSON 命令，
/// 所有 VisionMaster SDK 调用在本窗口 STA 线程顺序执行（与官方示例一致的线程模型）。
/// </summary>
public partial class MainWindow : Window
{
    private string _pipeName = string.Empty;
    private NamedPipeClientStream? _pipe;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private CancellationTokenSource? _linkCts;

    public MainWindow()
    {
        InitializeComponent();
        _frameTimer.Tick += (_, _) =>
        {
            var procedure = _continuousProcedure ?? _boundProcedure;
            if (!string.IsNullOrWhiteSpace(procedure))
            {
                TrySendFrame(procedure!);
            }
        };
        SourceInitialized += (_, _) => StartLink();
        Closed += (_, _) => CleanupVm();
    }

    /// <summary>解析命令行（--pipe 名称 --ppid 宿主进程号）并建立管道链路。</summary>
    private void StartLink()
    {
        var args = Environment.GetCommandLineArgs();
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--pipe", StringComparison.OrdinalIgnoreCase))
            {
                _pipeName = args[i + 1];
            }
        }

        Dbg("args: " + string.Join(" ", args));

        if (string.IsNullOrWhiteSpace(_pipeName))
        {
            // 独立自检模式：无 --pipe 即进入（支持双击直启）——不经宿主，窗口直接显示在屏幕上，
            // 自行加载方案并对首个流程连续运行，用于隔离排查 VmRenderControl 自身渲染问题。
            // 方案路径取 --sol 参数；缺省时回退读宿主 appsettings.json 的 Vision:SolutionPath（exe 位于宿主输出目录的 VmVisionPanel 子目录）。
            for (var i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], "--sol", StringComparison.OrdinalIgnoreCase))
                {
                    _standaloneSolutionPath = args[i + 1];
                }
            }

            if (string.IsNullOrWhiteSpace(_standaloneSolutionPath))
            {
                _standaloneSolutionPath = ReadDefaultSolutionPathFromHostConfig();
            }

            if (string.IsNullOrWhiteSpace(_standaloneSolutionPath) || !File.Exists(_standaloneSolutionPath))
            {
                Dbg("standalone: no solution path resolved, exit");
                Application.Current.Shutdown(1);
                return;
            }

            // 注意：XAML 中 Left/Top=-32000（供嵌入前隐藏出生），窗口句柄创建时即已生效，
            // 此处改 WindowStartupLocation 不会重新定位，必须显式覆盖 Left/Top
            Left = (SystemParameters.WorkArea.Width - 1280) / 2;
            Top = (SystemParameters.WorkArea.Height - 720) / 2;
            Width = 1280;
            Height = 720;
            WindowState = WindowState.Normal;
            Activate();
            _ = RunStandaloneAsync(_standaloneSolutionPath!);
            return;
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        _ = Task.Run(() => LinkLoopAsync(hwnd));
        _ = Task.Run(ParentWatchLoopAsync);
    }

    /// <summary>轻量链路追踪：面板是独立进程且窗口隐藏，SDK 加载失败/命令异常无法经 UI 暴露，
    /// 落盘到 %TEMP%\vmpanel_debug.log 供排查（异常兜底与关键命令保留）。</summary>
    internal static void Dbg(string message)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(Path.GetTempPath(), "vmpanel_debug.log"),
                DateTime.Now.ToString("HH:mm:ss.fff") + " " + message + "\n");
        }
        catch
        {
            // 诊断日志失败不影响主链路
        }
    }

    /// <summary>回退读取宿主 appsettings.json 的 Vision:SolutionPath（独立自检缺省方案路径）。</summary>
    private static string? ReadDefaultSolutionPathFromHostConfig()
    {
        try
        {
            // exe 位于宿主输出目录的 VmVisionPanel 子目录，宿主 appsettings.json 在上一级
            var configPath = Path.Combine(AppContext.BaseDirectory, "..", "appsettings.json");
            if (!File.Exists(configPath))
            {
                return null;
            }

            // 复用工程已引用的 System.Text.Json（net48 兼容包），原生支持剥离 // 注释
            using var doc = System.Text.Json.JsonDocument.Parse(
                File.ReadAllText(configPath),
                new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var vision = doc.RootElement.TryGetProperty("Vision", out var v) ? v : default;
            var path = vision.ValueKind == System.Text.Json.JsonValueKind.Object
                && vision.TryGetProperty("SolutionPath", out var p)
                && p.ValueKind == System.Text.Json.JsonValueKind.String
                ? p.GetString() : null;
            if (!string.IsNullOrWhiteSpace(path))
            {
                return path;
            }
        }
        catch (Exception ex)
        {
            Dbg("standalone read config error: " + ex.Message);
        }

        return null;
    }

    /// <summary>独立自检：加载方案并连续运行首个流程（画面直接显示在本窗口，不经管道与宿主）。</summary>
    private async Task RunStandaloneAsync(string path)
    {
        try
        {
            await Task.Delay(500); // 等窗口完成首次布局
            Dbg("standalone: load " + path);
            VmSolution.Load(path, string.Empty);
            _solutionLoaded = true;
            var list = VmSolution.Instance.GetAllProcedureList();
            if (list.nNum > 0 && VmSolution.Instance[list.astProcessInfo[0].strProcessName] is VmProcedure proc)
            {
                Render.ModuleSource = proc;
                Render.InitViewSize();
                proc.ContinuousRunEnable = true;
                Dbg("standalone: continuous run " + list.astProcessInfo[0].strProcessName);
            }
        }
        catch (Exception ex)
        {
            Dbg("standalone error: " + Describe(ex));
            Title = "自检失败：" + Describe(ex);
        }
    }

    private string? _standaloneSolutionPath;

    /// <summary>连接宿主管道并循环处理命令（断开即退出进程，由宿主负责生命周期）。</summary>
    private async Task LinkLoopAsync(IntPtr hwnd)
    {
        try
        {
            _pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            // 宿主先创建服务端再拉起本进程，正常应立即连上；保留短重试以规避时序抖动
            for (var attempt = 0; attempt < 10 && !_pipe.IsConnected; attempt++)
            {
                try
                {
                    await _pipe.ConnectAsync(1000);
                }
                catch (TimeoutException)
                {
                    // 服务端尚未就绪，短暂等待后重试
                }
                catch (Exception ex)
                {
                    Dbg("connect error " + attempt + ": " + ex.GetType().Name + " " + ex.Message);
                }
            }

            if (!_pipe.IsConnected)
            {
                Application.Current.Shutdown(2);
                return;
            }

            _reader = new StreamReader(_pipe, Encoding.UTF8);
            _writer = new StreamWriter(_pipe, Encoding.UTF8) { AutoFlush = true };
            _linkCts = new CancellationTokenSource();

            await SendAsync(new { ev = "ready", hwnd = hwnd.ToInt64() });

            while (!_linkCts.IsCancellationRequested)
            {
                var line = await _reader.ReadLineAsync();
                if (line is null)
                {
                    break;
                }

                try
                {
                    await Dispatcher.InvokeAsync(() => HandleCommand(line));
                }
                catch (Exception ex)
                {
                    await SendAsync(new { ev = "error", message = "命令处理异常：" + ex.Message });
                }
            }
        }
        catch (Exception)
        {
            // 管道链路异常：宿主已退出/关闭，面板随宿主退出
        }
        finally
        {
            try
            {
                await Dispatcher.InvokeAsync(() => Application.Current.Shutdown(0));
            }
            catch
            {
                // 调度器已关闭时的正常路径，忽略
            }
        }
    }

    /// <summary>宿主进程退出监控：宿主消失后面板自行退出，避免残留进程。</summary>
    private async Task ParentWatchLoopAsync()
    {
        var ppid = 0;
        var args = Environment.GetCommandLineArgs();
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--ppid", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(args[i + 1], out var parsed))
            {
                ppid = parsed;
            }
        }

        if (ppid <= 0)
        {
            return;
        }

        while (true)
        {
            await Task.Delay(2000);
            try
            {
                using var p = System.Diagnostics.Process.GetProcessById(ppid);
                if (p.HasExited)
                {
                    break;
                }
            }
            catch (ArgumentException)
            {
                // GetProcessById 抛出即宿主进程已不存在
                break;
            }
        }

        Environment.Exit(0);
    }

    /// <summary>分发宿主命令（在面板 UI/STA 线程执行，VM SDK 调用串行化）。</summary>
    private async void HandleCommand(string line)
    {
        var msg = PanelProtocol.Parse(line);
        if (msg is null)
        {
            return;
        }

        Dbg("cmd=" + msg.Cmd);
        switch (msg.Cmd)
        {
            case "load":
                await HandleLoadAsync(msg.Str("path"), msg.Str("password"), msg.StrList("imageKeys"));
                break;
            case "closeSolution":
                await HandleCloseAsync();
                break;
            case "bind":
                // 自绘显示模式：绑定仅作为运行目标记录，渲染控件不再承载显示
                _boundProcedure = msg.Str("procedure");
                _ = SendAsync(new { ev = "bindResult", ok = true, message = "流程绑定成功：" + _boundProcedure });
                break;
            case "runOnce":
                await HandleRunOnceAsync(msg.Str("procedure"), msg.StrList("valueKeys"));
                break;
            case "startContinuous":
                await HandleStartContinuousAsync(msg.Str("procedure"));
                break;
            case "stopContinuous":
                await HandleStopContinuousAsync();
                break;
            case "exit":
                Application.Current.Shutdown(0);
                break;
        }
    }

    private async Task HandleLoadAsync(string? path, string? password, List<string>? imageKeys = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            await SendAsync(new { ev = "loadResult", ok = false, message = "视觉方案文件不存在：" + path });
            return;
        }

        // 自绘显示：流程输出图像候选键名单（宿主随 load 下发；缺省回退默认单键）
        _frameImageKeys = imageKeys is { Count: > 0 } ? imageKeys : ["ImageData"];

        try
        {
            // 与官方示例一致：STA UI 线程直接调用；重复加载前先关闭旧方案
            if (_solutionLoaded)
            {
                HandleStopContinuous();
                VmSolution.Instance.CloseSolution();
                _solutionLoaded = false;
            }

            VmSolution.Load(path, password ?? string.Empty);
            _solutionLoaded = true;

            var names = new System.Collections.Generic.List<string>();
            var list = VmSolution.Instance.GetAllProcedureList();
            for (var i = 0; i < list.nNum; i++)
            {
                var name = list.astProcessInfo[i].strProcessName;
                if (!string.IsNullOrWhiteSpace(name))
                {
                    names.Add(name);
                }
            }

            VmSolution.Instance.DisableModulesCallback();
            await SendAsync(new { ev = "loaded", ok = true, message = "方案加载成功", path, procedures = names });
        }
        catch (Exception ex)
        {
            _solutionLoaded = false;
            await SendAsync(new { ev = "loadResult", ok = false, message = Describe(ex) });
        }
    }

    private async Task HandleCloseAsync()
    {
        try
        {
            if (_solutionLoaded)
            {
                HandleStopContinuous();
                Render.ModuleSource = null;
                Render.ClearDisplayView();
                VmSolution.Instance.CloseSolution();
                _solutionLoaded = false;
            }

            await SendAsync(new { ev = "closeResult", ok = true, message = "方案已关闭" });
        }
        catch (Exception ex)
        {
            await SendAsync(new { ev = "closeResult", ok = false, message = Describe(ex) });
        }
    }

    private void HandleBind(string? procedure)
    {
        try
        {
            if (!_solutionLoaded)
            {
                // 宿主 BindProcedureAsync 等待 bindResult 应答（10s 超时），失败也必须回执
                _ = SendAsync(new { ev = "bindResult", ok = false, message = "方案未加载，无法绑定流程" });
                return;
            }

            if (string.IsNullOrWhiteSpace(procedure))
            {
                Render.ModuleSource = null;
                Render.ClearDisplayView();
                _ = SendAsync(new { ev = "bindResult", ok = true, message = "已清除流程绑定" });
                return;
            }

            if (VmSolution.Instance[procedure] is VMControls.Interface.IVmModule module)
            {
                Render.ModuleSource = module;
                Render.InitViewSize();
                _ = SendAsync(new { ev = "bindResult", ok = true, message = "流程绑定成功：" + procedure });
            }
            else
            {
                _ = SendAsync(new { ev = "bindResult", ok = false, message = "方案中未找到流程：" + procedure });
            }
        }
        catch (Exception ex)
        {
            _ = SendAsync(new { ev = "bindResult", ok = false, message = "绑定流程渲染源失败：" + Describe(ex) });
        }
    }

    private async Task HandleRunOnceAsync(string? procedure, List<string>? valueKeys = null)
    {
        if (!_solutionLoaded)
        {
            await SendAsync(new { ev = "runOnceResult", ok = false, message = "尚未加载视觉方案" });
            return;
        }

        try
        {
            if (VmSolution.Instance[procedure] is VmProcedure proc)
            {
                proc.EnableResultCallback();
                proc.Run();
                await SendAsync(new { ev = "runOnceResult", ok = true, message = $"流程「{procedure}」单次执行完成" });
                TrySendFrame(procedure!); // 自绘显示：单次执行后回传一帧结果图像
                TrySendOutputValues(procedure!, proc, valueKeys); // 输出值回传（激发点规划坐标展示）
            }
            else
            {
                await SendAsync(new { ev = "runOnceResult", ok = false, message = $"未找到流程「{procedure}」" });
            }
        }
        catch (Exception ex)
        {
            await SendAsync(new { ev = "runOnceResult", ok = false, message = Describe(ex) });
        }
    }

    /// <summary>按宿主下发的键名单逐个尝试取流程输出值并回传 runOnceValues（键值对均为文本；
    /// 数值输出按 float→int→string 顺序尝试，单键失败不影响其余键；方案未配置该输出属正常）。</summary>
    private void TrySendOutputValues(string procedure, VmProcedure proc, List<string>? valueKeys)
    {
        var values = new System.Collections.Generic.Dictionary<string, string>();
        foreach (var key in valueKeys ?? [])
        {
            if (string.IsNullOrWhiteSpace(key) || proc.ModuResult is null)
            {
                continue;
            }

            try
            {
                var text = TryGetOutputValueText(proc.ModuResult, key);
                if (!string.IsNullOrEmpty(text))
                {
                    values[key] = text;
                }
            }
            catch (Exception keyEx)
            {
                Dbg($"value[{key}] skip: " + Describe(keyEx));
            }
        }

        _ = SendAsync(new { ev = "runOnceValues", procedure, values });
    }

    /// <summary>按 float→int→string 顺序尝试读取流程输出值并格式化为文本（均失败返回空串；
    /// ModuResult 为 ProcedureResult，SDK 无统一 object 取值 API，只能按类型逐个尝试）。</summary>
    private static string TryGetOutputValueText(VM.Core.ProcedureResult moduResult, string key)
    {
        try
        {
            var f = moduResult.GetOutputFloat(key);
            return Convert.ToString(f, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        }
        catch
        {
            // 该键不是浮点输出，继续尝试其他类型
        }

        try
        {
            var i = moduResult.GetOutputInt(key);
            return Convert.ToString(i, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        }
        catch
        {
            // 该键不是整数输出，继续尝试字符串
        }

        try
        {
            // GetOutputString 返回 StringDataArray（SDK 自定义字符串结构），其 ToString 即文本内容
            return moduResult.GetOutputString(key).ToString() ?? string.Empty;
        }
        catch
        {
            return string.Empty; // 三类取值均失败：方案未配置该输出键
        }
    }

    private async Task HandleStartContinuousAsync(string? procedure)
    {
        if (!_solutionLoaded)
        {
            await SendAsync(new { ev = "continuousState", running = false, message = "尚未加载视觉方案" });
            return;
        }

        try
        {
            HandleStopContinuous();
            if (VmSolution.Instance[procedure] is VmProcedure proc)
            {
                proc.EnableResultCallback();
                proc.ContinuousRunEnable = true;
                _continuousProcedure = procedure;
                _frameTimer.Start(); // 自绘显示：连续运行期间周期回传最新帧
                await SendAsync(new { ev = "continuousState", running = true, procedure, message = "连续采图已启动" });
            }
            else
            {
                await SendAsync(new { ev = "continuousState", running = false, message = $"未找到流程「{procedure}」" });
            }
        }
        catch (Exception ex)
        {
            await SendAsync(new { ev = "continuousState", running = false, message = Describe(ex) });
        }
    }

    private async Task HandleStopContinuousAsync()
    {
        HandleStopContinuous();
        await SendAsync(new { ev = "continuousState", running = false, message = "连续采图已停止" });
    }

    private void HandleStopContinuous()
    {
        _frameTimer.Stop();
        if (string.IsNullOrWhiteSpace(_continuousProcedure))
        {
            return;
        }

        try
        {
            if (VmSolution.Instance[_continuousProcedure] is VmProcedure proc)
            {
                proc.ContinuousRunEnable = false;
            }
        }
        catch (Exception)
        {
            // 停止连续运行失败不阻塞后续操作（方案可能已关闭）
        }
        finally
        {
            _continuousProcedure = null;
        }
    }

    private void CleanupVm()
    {
        try
        {
            HandleStopContinuous();
            if (_solutionLoaded)
            {
                VmSolution.Instance?.CloseSolution();
            }
            Render.ModuleSource = null;
            VmSolution.Instance?.Dispose();
        }
        catch (Exception)
        {
            // 退出清理阶段忽略底层释放异常
        }
        finally
        {
            _solutionLoaded = false;
            _linkCts?.Cancel();
        }
    }

    private async Task SendAsync(object payload)
    {
        var line = PanelProtocol.Serialize(payload);
        await _writeLock.WaitAsync();
        try
        {
            if (_writer is not null)
            {
                await _writer.WriteLineAsync(line);
            }
        }
        catch (Exception)
        {
            // 管道写入失败说明宿主链路已断开，LinkLoop 将退出进程
        }
        finally
        {
            _writeLock.Release();
        }
    }

    internal static string Describe(Exception ex)
    {
        if (ex is VmException vmEx)
        {
            return $"VM 错误码 0x{vmEx.errorCode:X8}（{vmEx.Message}）";
        }

        try
        {
            var unwrapped = VmSolution.GetVmException(ex);
            if (unwrapped is not null)
            {
                return $"VM 错误码 0x{unwrapped.errorCode:X8}（{unwrapped.Message}）";
            }
        }
        catch
        {
            // VM.Core 不可用时退回原始异常信息
        }

        return ex.InnerException is not null ? $"{ex.Message}（{ex.InnerException.Message}）" : ex.Message;
    }

    private bool _solutionLoaded;
    private string? _continuousProcedure;
    private string? _boundProcedure;
    private List<string> _frameImageKeys = ["ImageData"];

    /// <summary>连续运行帧回传定时器（UI 线程轮询流程最新输出图像，300ms ≈ 3fps，控制管道带宽）。</summary>
    private readonly DispatcherTimer _frameTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(300),
    };

    /// <summary>取流程输出图像 → 限宽缩放 → JPEG → frame 事件（宿主自绘显示，失败仅记日志不打断流程）。
    /// 多路输出：按候选键名单逐个尝试 GetOutputImageV2，取到几路回传几路（各帧带 key）。</summary>
    private void TrySendFrame(string procedure)
    {
        try
        {
            if (!_solutionLoaded
                || VmSolution.Instance[procedure] is not VmProcedure proc
                || proc.ModuResult is null)
            {
                return;
            }

            var sentAny = false;
            var triedKeys = new List<string>();
            // 候选键 = 配置名单 + 常见默认名（方案输出名各异时提高命中率；重复键自动去重）
            var candidates = new List<string>(_frameImageKeys);
            foreach (var common in new[] { "ImageData", "ImageData1", "Image", "输出图像", "输出图像1" })
            {
                if (!candidates.Contains(common))
                {
                    candidates.Add(common);
                }
            }

            foreach (var key in candidates)
            {
                try
                {
                    var imageBase = proc.ModuResult.GetOutputImageV2(key);
                    if (imageBase is null)
                    {
                        triedKeys.Add(key + "(null)");
                        continue;
                    }

                    using var bitmap = imageBase.ToBitmap();
                    SendScaledFrame(procedure, key, bitmap);
                    triedKeys.Add(key + "(OK)");
                    sentAny = true;
                }
                catch (Exception keyEx)
                {
                    // 单键失败不影响其他输出键（方案未配置该输出属正常）
                    triedKeys.Add(key + "(缺)");
                    Dbg($"frame[{key}] skip: " + Describe(keyEx));
                }
            }

            if (!sentAny)
            {
                Dbg("frame: no output image, tried: " + string.Join(",", triedKeys));
            }
        }
        catch (Exception ex)
        {
            Dbg("frame error: " + Describe(ex));
        }
    }

    /// <summary>位图限宽 1600 缩放后编码发送。</summary>
    private void SendScaledFrame(string procedure, string key, Bitmap bitmap)
    {
        if (bitmap.Width > 1600)
        {
            // 2448 宽原图整帧 JPEG 约 1MB+，限宽 1600 控制管道带宽（显示用途足够）
            using var scaled = new Bitmap(1600, (int)(bitmap.Height * 1600.0 / bitmap.Width));
            using var g = Graphics.FromImage(scaled);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
            g.DrawImage(bitmap, 0, 0, scaled.Width, scaled.Height);
            SendFramePayload(procedure, key, scaled);
        }
        else
        {
            SendFramePayload(procedure, key, bitmap);
        }
    }

    /// <summary>位图编码 JPEG（质量 80）并经管道发送 frame 事件。</summary>
    private void SendFramePayload(string procedure, string key, Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        var encoder = ImageCodecInfo.GetImageEncoders()[GetJpegEncoderIndex()];
        var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 80L);
        bitmap.Save(stream, encoder, parameters);
        var jpegBytes = stream.ToArray();

        // 诊断：最新帧落盘（覆盖写），供排查图像内容（编码黑屏等问题时对比源数据）
        try
        {
            File.WriteAllBytes(Path.Combine(Path.GetTempPath(), "vmpanel_last_frame.jpg"), jpegBytes);
        }
        catch (Exception dumpEx)
        {
            Dbg("frame dump fail: " + dumpEx.Message);
        }

        _ = SendAsync(new { ev = "frame", procedure, key, data = Convert.ToBase64String(jpegBytes) });
    }

    private static int GetJpegEncoderIndex()
    {
        for (var i = 0; i < ImageCodecInfo.GetImageEncoders().Length; i++)
        {
            if (ImageCodecInfo.GetImageEncoders()[i].FormatID == ImageFormat.Jpeg.Guid)
            {
                return i;
            }
        }

        return 0;
    }
}
