using System.IO;
using System.Windows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.Data;
using SpectroscopicAnalysis.Host.Data.Database;
using SpectroscopicAnalysis.Host.Data.Repositories;
// 命名空间尾段 Host 会遮蔽 M.E.Hosting 的 Host 类，起别名引用
using HostApp = Microsoft.Extensions.Hosting.Host;

namespace SpectroscopicAnalysis.Host;

/// <summary>
/// 应用入口：Generic Host + DI 骨架（开发计划 D1/D3）。
/// 依赖一律经构造注入；日志统一走 Serilog；数据库启动时自动建库（WAL + 外键）。
/// </summary>
public partial class App
{
    private readonly IHost _host;

    /// <summary>视图层服务访问入口（严格限定纯视觉行为使用，如视觉页挂接渲染控件；业务逻辑仍走 ViewModel 构造注入）。</summary>
    internal static T GetRequiredService<T>() where T : class
        => Current is App app ? app._host.Services.GetRequiredService<T>()
        : throw new InvalidOperationException("应用尚未初始化完成");

    /// <summary>
    /// 判断是否已有「可用」的上位机实例在运行：同名进程存在且拥有可见主窗口。
    /// 按窗口判断而非互斥体——强杀残留的僵尸进程（无窗口）不应阻止新实例启动。
    /// </summary>
    private static bool HasVisibleRunningInstance()
    {
        // net48 无 Environment.ProcessId/ProcessPath（原实现），改用 System.Diagnostics.Process
        using var currentProcess = System.Diagnostics.Process.GetCurrentProcess();
        var currentId = currentProcess.Id;
        var exeName = currentProcess.MainModule is { } module ? System.IO.Path.GetFileNameWithoutExtension(module.FileName) : null;

        // 只按进程名精确查询（Process.GetProcesses 全量枚举并逐个读 MainWindowHandle 非常慢，可达数秒，
        // 是启动期可感知的卡顿来源；同名进程通常只有个位数）
        var candidates = exeName != null
            ? System.Diagnostics.Process.GetProcessesByName(exeName)
            : System.Diagnostics.Process.GetProcesses()
                .Where(p => p.ProcessName.Contains("SpectroscopicAnalysis", StringComparison.OrdinalIgnoreCase))
                .ToArray();

        foreach (var process in candidates)
        {
            using (process)
            {
                if (process.Id != currentId && process.MainWindowHandle != IntPtr.Zero)
                {
                    return true;
                }
            }
        }

        return false;
    }

    public App()
    {
        _host = HostApp.CreateDefaultBuilder()
            .ConfigureServices((context, services) =>
            {
                // 数据库文件路径：配置的相对路径基于应用基目录解析（Data/ 不入库，见 .gitignore）
                var dbPath = Path.Combine(AppContext.BaseDirectory,
                    context.Configuration["Database:Path"] ?? Path.Combine("Data", "spectro.db"));

                services.AddSingleton(new Db(dbPath));
                services.AddSingleton<DbInitializer>();
                services.AddSingleton<ISctSampleRepository, SctSampleRepository>();
                // SCT 样品启动自查（建库后一次性扫描需测高/过薄样品进报警面板）
                services.AddSingleton<SampleManager.SctSampleStartupSelfCheck>();
                services.AddSingleton<IProductionSampleRepository, ProductionSampleRepository>();
                // 子表仓储（样品档案页「切换数据表」；前两者可删除，后两者只读）
                services.AddSingleton<ISctCertifiedValueRepository, SctCertifiedValueRepository>();
                services.AddSingleton<IControlLimitRepository, ControlLimitRepository>();
                services.AddSingleton<ICorrectionCoefficientRepository, CorrectionCoefficientRepository>();
                services.AddSingleton<ISctOperationLogRepository, SctOperationLogRepository>();
                services.AddSingleton<IGradingStandardRepository, GradingStandardRepository>();
                // SCT 策略配置存取 + 策略引擎（纯决策：触发判断/选样/优先级队列/超差闭环/测高联动）
                services.AddSingleton<SctStrategy.ISctPolicyStore, SctStrategy.JsonSctPolicyStore>();
                services.AddSingleton<SctStrategy.ISctStrategyEngine, SctStrategy.SctStrategyEngine>();

                // 设备抽象 + Workflow 编排（Stub 网关；Modbus 真实现落地后仅替换本节注册）
                // PLC 数据交互日志（独立文件 logs/plc-YYYYMMDD.log，按天滚动保留 3 天）
                services.AddSingleton<DeviceInterface.IPlcCommLogger, DeviceInterface.PlcCommLogger>();
                // 海康VM专用日志（独立子文件夹 logs/hikvm/；预注册，海康视觉集成代码直接注入埋点）
                services.AddSingleton<Vision.IHikVisionLogger, Vision.HikVisionLogger>();
                // 海康 VisionMaster 视觉配置（appsettings.json "Vision" 节）+ 进程内视觉方案服务
                // （VisionMaster 4.4.0 SDK 仅支持 .NET Framework 进程内运行，宿主已回退 net48 x64，
                //   方案加载/流程执行在本进程完成，画面由视觉页挂接的 VmRenderControl 原生渲染；
                //   2026-12-17 起废弃 tools/VmVisionPanel 面板子进程 + 管道 + JPEG 自绘链路）
                var visionOptions = new Vision.VisionOptions();
                context.Configuration.GetSection("Vision").Bind(visionOptions);
                visionOptions.Validate();
                services.AddSingleton(visionOptions);
                services.AddSingleton<Vision.VmInProcessSolutionService>();
                services.AddHostedService(sp => sp.GetRequiredService<Vision.VmInProcessSolutionService>());
                services.AddSingleton<Vision.IVisionSolutionService>(sp => sp.GetRequiredService<Vision.VmInProcessSolutionService>());
                var workflowOptions = new Workflow.WorkflowOptions();
                context.Configuration.GetSection("Workflow").Bind(workflowOptions);
                services.AddSingleton(workflowOptions);
                // PLC 连接集中配置（appsettings.json "Plc" 节；Modbus 真实现落地后作为构造参数注入网关）
                var plcConnectionOptions = new DeviceInterface.PlcConnectionOptions();
                context.Configuration.GetSection("Plc").Bind(plcConnectionOptions);
                plcConnectionOptions.Validate();
                services.AddSingleton(plcConnectionOptions);
                // GNR 光谱仪协议客户端（协议 v1.3：JSON over TCP；OES 为服务器；含独立通信日志 logs/gnr/）
                // 独立于现有 StubDeviceGateway 的 ISpectrometer 注册——100 命令由下方 GnrHeartbeatService
                // 全局心跳固定周期轮询（在线状态检测），其余命令经调试页联调
                var gnrConnectionOptions = new DeviceInterface.Gnr.GnrConnectionOptions();
                context.Configuration.GetSection("Gnr").Bind(gnrConnectionOptions);
                gnrConnectionOptions.Validate();
                services.AddSingleton(gnrConnectionOptions);
                services.AddSingleton<DeviceInterface.Gnr.IGnrOesClient, DeviceInterface.Gnr.GnrOesClient>();
                // GNR 光谱仪全局心跳（100 STATUS_REQUEST 固定周期轮询 = 在线状态检测；随宿主启动），
                // 单实例三注册（托管服务 + IGnrSpectrometerStatus 状态视图 + IGnrHeartbeatControl 手动停止/恢复）：
                // 主界面状态点、流程激发等待与调试页「停止心跳」按钮消费
                services.AddSingleton<DeviceInterface.Gnr.GnrHeartbeatService>();
                services.AddHostedService(sp => sp.GetRequiredService<DeviceInterface.Gnr.GnrHeartbeatService>());
                services.AddSingleton<DeviceInterface.Gnr.IGnrSpectrometerStatus>(sp => sp.GetRequiredService<DeviceInterface.Gnr.GnrHeartbeatService>());
                services.AddSingleton<DeviceInterface.Gnr.IGnrHeartbeatControl>(sp => sp.GetRequiredService<DeviceInterface.Gnr.GnrHeartbeatService>());
                // ABB 机器人直连集中配置（TCP Socket + RAPID Socket；客户端后续接入时作构造注入；
                // 非法值启动即快速失败并报错误码 4015）
                var abbConnectionOptions = new DeviceInterface.Abb.AbbConnectionOptions();
                context.Configuration.GetSection("Abb").Bind(abbConnectionOptions);
                abbConnectionOptions.Validate();
                services.AddSingleton(abbConnectionOptions);
                // ABB 机器人 TCP 服务端（上位机监听，机器人主动接入；换行分帧 JSON；随宿主启动），
                // 单实例双注册（托管服务 + IAbbRobotServer 控制接口）；纯文本握手 CAMER_READY→CAMER_OK / GRAB_READE→GRAB_OK
                // 已由下方 RobotVisionCaptureService / RobotGripperClampService 接线，整型命令号指令集接线 Workflow 仍待机器人侧就绪
                services.AddSingleton<DeviceInterface.Abb.AbbRobotServer>();
                services.AddHostedService(sp => sp.GetRequiredService<DeviceInterface.Abb.AbbRobotServer>());
                services.AddSingleton<DeviceInterface.Abb.IAbbRobotServer>(sp => sp.GetRequiredService<DeviceInterface.Abb.AbbRobotServer>());
                // 设备连接配置服务（设置页保存：校验→写回 appsettings.json→热更新 PLC/ABB Options 单例）
                services.AddSingleton<DeviceInterface.Settings.IDeviceSettingsService, DeviceInterface.Settings.DeviceSettingsService>();
                // TCP 连通性测试（设置页"测试连接"：PLC/机器人共用，设备无关探测）
                services.AddSingleton<DeviceInterface.IConnectionTester, DeviceInterface.ConnectionTester>();
                services.AddSingleton<DeviceInterface.StubDeviceGateway>();
                services.AddSingleton<DeviceInterface.ISendTask>(sp => sp.GetRequiredService<DeviceInterface.StubDeviceGateway>());
                services.AddSingleton<DeviceInterface.IGetTaskStatus>(sp => sp.GetRequiredService<DeviceInterface.StubDeviceGateway>());
                services.AddSingleton<DeviceInterface.IGetSafetyStatus>(sp => sp.GetRequiredService<DeviceInterface.StubDeviceGateway>());
                services.AddSingleton<DeviceInterface.ISpectrometer>(sp => sp.GetRequiredService<DeviceInterface.StubDeviceGateway>());
                services.AddSingleton<DeviceInterface.IHeartbeat>(sp => sp.GetRequiredService<DeviceInterface.StubDeviceGateway>());
                services.AddSingleton<DeviceInterface.INotifyTaskEnd>(sp => sp.GetRequiredService<DeviceInterface.StubDeviceGateway>());
                // 铣床通信抽象的内存桩（任务清单 §二.3 预留流程：未接入返回跳过；真实铣床接入后仅替换本注册）
                services.AddSingleton<DeviceInterface.IMillingMachine, DeviceInterface.StubMillingMachine>();
                // 汇川 PLC Modbus TCP 真实客户端（本期仅心跳 MX1000.0 + 系统状态 MX1000.1；
                // 任务下发/状态/安全/光谱仪仍走上方 Stub——寄存器地址待现场确认后接入）
                // 单实例多接口注册（与 Stub 同模式）；随宿主启动为托管服务（自驱动心跳与轮询）
                services.AddSingleton<DeviceInterface.Plc.InovancePlcClient>();
                services.AddHostedService(sp => sp.GetRequiredService<DeviceInterface.Plc.InovancePlcClient>());
                services.AddSingleton<DeviceInterface.Plc.IPlcSystemStatus>(sp => sp.GetRequiredService<DeviceInterface.Plc.InovancePlcClient>());
                // PLC 在线状态视图（连接成功=在线 / 心跳丢失或通信异常=离线）：主界面顶栏状态点消费
                services.AddSingleton<DeviceInterface.Plc.IPlcConnectionStatus>(sp => sp.GetRequiredService<DeviceInterface.Plc.InovancePlcClient>());
                // PLC 线圈写入 + MB 区 INT16 读写（设置页相机灯手动控制，地址见 plc-addresses.json；与心跳/轮询共用同一连接与 IO 串行化）
                services.AddSingleton<DeviceInterface.Plc.IPlcCoilWriter>(sp => sp.GetRequiredService<DeviceInterface.Plc.InovancePlcClient>());
                services.AddSingleton<DeviceInterface.Plc.IPlcMbInt16Access>(sp => sp.GetRequiredService<DeviceInterface.Plc.InovancePlcClient>());
                // PLC 线圈读取（设置页地址监听 MX 位，BOOL 类型）
                services.AddSingleton<DeviceInterface.Plc.IPlcMxBoolAccess>(sp => sp.GetRequiredService<DeviceInterface.Plc.InovancePlcClient>());
                // PLC 进料位/进料带有料标志视图（连接成功后自动轮询 MB3016/3018/3020，变化经事件驱动三维监控进料放料位样品显示）
                services.AddSingleton<DeviceInterface.Plc.IPlcFeedMaterialStatus>(sp => sp.GetRequiredService<DeviceInterface.Plc.InovancePlcClient>());
                // 机器人触发视觉拍照握手（随宿主启动）：收到机器人纯文本 CAMER_READY → 开相机灯（PLC）→ 表面识别流程（VM）
                // → 保持 Vision:RobotCaptureLightHoldMs → 关灯 → 回 CAMER_OK；注册在 PLC 客户端之后，停机逆序先于 PLC 关灯收尾
                services.AddSingleton<Workflow.RobotVisionCaptureService>();
                services.AddHostedService(sp => sp.GetRequiredService<Workflow.RobotVisionCaptureService>());
                // 机器人触发夹爪夹紧握手（随宿主启动）：收到机器人纯文本 GRAB_READE → 夹爪控制地址写「闭」值（PLC，默认 MB3012=5）
                // → 轮询夹爪反馈地址读到「已夹紧」（默认 MB3014=3）→ 回 GRAB_OK；轮询间隔与等待上限取
                // Workflow:GripperClampPollIntervalMs / GripperClampFeedbackTimeoutMs；注册在 PLC 客户端之后，停机逆序先于 PLC 收尾
                services.AddSingleton<Workflow.RobotGripperClampService>();
                services.AddHostedService(sp => sp.GetRequiredService<Workflow.RobotGripperClampService>());
                services.AddSingleton<Workflow.IWorkflowOrchestrator, Workflow.WorkflowOrchestrator>();
                // 主控台分析流程设置（config/flow_settings.json；任务开始分析前由编排器读取快照）
                services.AddSingleton<Workflow.IFlowSettingsStore, Workflow.JsonFlowSettingsStore>();
                // 归档/废料放置计数存储（config/archive_counts.json：各归档盒与废料滑槽当前盒内数 + 满盒容量；
                // 三维演示与工作流两条放置路径均经其计数，生产监控面板展示）
                services.AddSingleton<Workflow.IArchiveCounterStore, Workflow.ArchiveCounterStore>();
                services.AddSingleton<SeedData>();

                // UI 层：调度抽象（MVVM 分层要求）+ 页面 ViewModel（单例，导航共享状态）
                services.AddSingleton<Ui.IUiDispatcher, Ui.UiDispatcher>();
                services.AddSingleton<LoggingAlarm.ISystemLogCollector, LoggingAlarm.SystemLogCollector>();
                services.AddSingleton<IErrorCollector, ErrorCollector>();
                services.AddSingleton<Ui.IDialogService, Ui.DialogService>();
                // 样品注册服务（样品档案页与主控台共用：校验/查重/入库；生产样自动入队、SCT 样仅入库即用）
                services.AddSingleton<SampleManager.ISampleRegistrationService, SampleManager.SampleRegistrationService>();
                services.AddSingleton<SampleManager.ISampleDataChangeNotifier, SampleManager.SampleDataChangeNotifier>();
                // SCT 样归档处置服务（机器人把货架A/B 的 SCT 样放入归档盒 / 废料滑槽后：级联删除档案与标准值/控制限，操作日志保留；
                // 由机器人三维监控 VM 在放置松开时调用）
                services.AddSingleton<SampleManager.ISctSampleArchiveService, SampleManager.SctSampleArchiveService>();
                // 校正计算引擎（纯计算：线性模型 + IEC 干扰迭代；干扰系数由调用方提供）
                services.AddSingleton<Correction.ICorrectionEngine, Correction.CorrectionEngine>();
                services.AddSingleton<ViewModels.ProductionMonitorViewModel>();
                services.AddSingleton<ViewModels.ConsoleViewModel>();
                services.AddSingleton<ViewModels.SamplesViewModel>();
                services.AddSingleton<ViewModels.SctViewModel>();
                services.AddSingleton<ViewModels.CoefficientsViewModel>();
                // 调试页·光谱仪调试面板（GNR 协议命令手动联调入口）
                services.AddSingleton<ViewModels.SpectrometerDebugViewModel>();
                // 调试页·机器人调试面板（ABB 直连 TCP 服务端联调入口）+ 调试页容器（光谱仪/机器人切换）
                services.AddSingleton<ViewModels.AbbRobotDebugViewModel>();
                services.AddSingleton<ViewModels.DebugViewModel>();
                services.AddSingleton<ViewModels.SettingsViewModel>();
                services.AddSingleton<ViewModels.LaserMarkingViewModel>();
                // 视觉页（海康 VM 对接：表面识别 + 激发点规划；真实互操作落地前由仿真实现承担）
                services.AddSingleton<Vision.IVisionService, Vision.VisionSimulator>();
                services.AddSingleton<ViewModels.VisionViewModel>();
                // 机器人三维监控（主控台子 VM：姿态动画 + 虚拟点位按钮，运动规则见 docs/ABB IRB1200 运动规则图解；渲染在 Robot3DViewport View 层）
                services.AddSingleton<ViewModels.RobotAnimationViewModel>();
                // 激光打标：打标文本内容读取服务（页面经接口消费，后续打标指令下发在同接口扩展）
                services.AddSingleton<Vision.ILaserMarkingService, Vision.LaserMarkingService>();
                services.AddSingleton<ViewModels.MainViewModel>();
                services.AddSingleton<MainWindow>();
                // 外部打标软件：随上位机启动自动拉起 EzCad2（最小化 + 不显示任务栏）
                // 单例双注册：既是托管服务（启动拉起/守护/退出联动关闭），又作为控制接口供打标方式切换调用
                services.AddSingleton<Vision.EzCad2Launcher>();
                services.AddHostedService(sp => sp.GetRequiredService<Vision.EzCad2Launcher>());
                services.AddSingleton<Vision.IEzCad2Controller>(sp => sp.GetRequiredService<Vision.EzCad2Launcher>());
            })
            .UseSerilog((context, loggerConfiguration) =>
            {
                loggerConfiguration
                    .MinimumLevel.Information()
                    .WriteTo.Console()
                    .WriteTo.File("logs/host-.log", rollingInterval: RollingInterval.Day);
            })
            .Build();
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 单实例保护：按「可见窗口」判断已有实例（僵尸进程无窗口不算），有实例时提示并退出
        if (HasVisibleRunningInstance())
        {
            MessageBox.Show("上位机已在运行中，请勿重复启动。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            Log.Information("检测到已有上位机实例运行，本次启动退出");
            Log.CloseAndFlush();
            Shutdown(0);
            return;
        }

        // 全局异常兜底（开发规范 11.2 最小版；完整错误链随 D9 落地）。
        // UI 线程异常标记 Handled 保活：工业上位机不能因一次局部渲染异常整体退出
        // （实测 2026-12-15 17:22 VMRender 工具栏 Tooltip 弹出时 String→Brush 转换异常直接杀死进程）；
        // 完整堆栈已 Fatal 留痕，界面异常时状态可能不完整，操作员可重启应用恢复。
        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Fatal(ex.Exception, "UI 线程未处理异常（已标记 Handled 保活，建议观察界面状态）");
            ex.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
        {
            Log.Fatal(ex.ExceptionObject as Exception, "非托管/后台线程未处理异常");
            Log.CloseAndFlush();
        };

        // 先显示窗口再启动宿主：视觉方案服务 StartAsync 会在 UI 线程同步加载 .sol 方案
        // （设备启动时序约束保留在宿主内部），若在窗口显示前 await Host.Start，
        // 这段加载时间里窗口不出现，表现为"双击后长时间无反应"
        var mainWindow = _host.Services.GetRequiredService<MainWindow>();
        mainWindow.DataContext = _host.Services.GetRequiredService<ViewModels.MainViewModel>();
        mainWindow.Show();

        // 在后台线程启动宿主：部分托管服务启动路径会经 UiDispatcher.Invoke 回 UI 线程
        // （如 EzCad2Launcher.Launch→SetOnline），若在 UI 线程同步 Start 则双方互等死锁，
        // 表现为窗口不出现、进程僵住；窗口已显示，UI 线程消息循环空闲，互等不会再发生
        await Task.Run(_host.Start);

        // 全流程日志开场：应用启动 + 设备网关模式（Stub；PLC/GNR 真实实现接入后自动为真实链路）
        var systemLog = _host.Services.GetRequiredService<LoggingAlarm.ISystemLogCollector>();
        systemLog.Log("应用", "上位机启动（Generic Host 就绪）");
        systemLog.Log("PLC连接", "汇川 Modbus TCP 客户端已随宿主启动（心跳 MX1000.0/系统状态 MX1000.1）；任务下发/状态/安全仍为 Stub 模拟器（寄存器地址待现场确认）", "Warning");
        // 视觉模块启动提示：方案由 VmInProcessSolutionService 随宿主在 UI 线程加载（VisionMaster SDK 仅支持 Framework 进程内运行）
        var visionOptions = _host.Services.GetRequiredService<Vision.VisionOptions>();
        var visionStartHint = visionOptions.AutoLoadOnStartup && !string.IsNullOrWhiteSpace(visionOptions.SolutionPath)
            ? $"海康 VM 视觉模块已接入（进程内承载），启动期同步加载方案（加载完成后才启动 PLC 连接）：{visionOptions.SolutionPath}"
            : "海康 VM 视觉模块已接入（进程内承载），可在左侧「视觉」页选择 .sol 方案并实时预览相机图像";
        systemLog.Log("海康VM", visionStartHint);

        // 建库（幂等，轻量）——失败记录并终止启动（启动期硬失败）
        var dbInitializer = _host.Services.GetRequiredService<DbInitializer>();
        dbInitializer.EnsureCreated();
        // 从数据库 Grading_Standard 表加载牌号判定标准快照（注册下拉/判级/超限标红/标准详情统一以此为准）
        var gradingStandards = _host.Services.GetRequiredService<IGradingStandardRepository>();
        Correction.CompositionStandards.LoadFrom(gradingStandards.GetAll());

        // SCT 样品启动自查：需测高/过薄禁用样品逐条进报警面板（附货架号；主窗口显示前收集，面板绑定即可见）
        var selfCheck = _host.Services.GetRequiredService<SampleManager.SctSampleStartupSelfCheck>();
        selfCheck.Run();

        // 满盒报警接线：放置计数达到容量时进报警面板（1004；不阻止继续放置，更换空盒后到主控台点「已清空」）
        var archiveCounter = _host.Services.GetRequiredService<Workflow.IArchiveCounterStore>();
        var errorCollector = _host.Services.GetRequiredService<IErrorCollector>();
        archiveCounter.BoxFull += (target, capacity) =>
            errorCollector.Collect(ErrorCodes.ArchiveBoxFull,
                $"{target} 已满（{capacity}/{capacity}）：请更换空盒后到主控台机器人三维监控卡归档计数点击「已清空」");

        // Workflow 状态机自检（转移表写错立即暴露，编排设计文档 §4）+ 主循环启动（Stub 设备）
        Workflow.TaskState.ValidateTransitions();
        _ = _host.Services.GetRequiredService<Workflow.IWorkflowOrchestrator>().StartAsync(CancellationToken.None);

        Log.Information("上位机启动完成");

        try
        {
            var seeded = _host.Services.GetRequiredService<SeedData>();
            await Task.Run(seeded.SeedIfEmpty);
            await Task.Run(seeded.SeedCoefficientsIfEmpty);
            Log.Information("数据库就绪（建表/种子幂等完成）");
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "种子数据写入失败，终止启动");
            Log.CloseAndFlush();
            Shutdown(-1);
            return;
        }
    }

    /// <summary>退出流程是否已启动（0=未开始，1=进行中；防 Closing/OnExit 双路径重入）。</summary>
    private static int _exitPhase;

    /// <summary>统一退出入口：后台线程完成宿主清理后内核级强杀进程（UI 线程立即返回，窗口可先 Hide）。
    /// 任何原生层（VM SDK Qt/D3D/EzCad2）挂死都不会留下后台进程——15 秒看门狗保根强杀兜底。</summary>
    internal static void RequestApplicationExit(int exitCode = 0)
    {
        if (Interlocked.Exchange(ref _exitPhase, 1) != 0)
        {
            return; // 已在退出流程中
        }

        var app = Current as App;
        if (app is null)
        {
            Environment.Exit(exitCode);
        }

        // 退出看门狗：15 秒后内核级强杀（TerminateProcess 不运行终结器与原生 atexit，无排队，必定退出）。
        // 实测 Environment.Exit 的进程终结管线跑 VM SDK 原生析构，常态 20~30 秒且偶发永久挂死。
        // 静态字段保根：局部引用的 Timer 在退出挂起期间会被 GC 回收导致看门狗失效。
        _exitWatchdog = new System.Threading.Timer(
            _ => KillCurrentProcess(exitCode), null, TimeSpan.FromSeconds(15), Timeout.InfiniteTimeSpan);

        var host = app._host;
        _ = Task.Run(() =>
        {
            // Host 停止限时 12 秒：足够 EzCad2 联动关闭等优雅清理走完；个别服务的 StopAsync 会经
            // IUiDispatcher 回 UI 线程（本路径不阻塞 UI 线程，无死锁），超时由看门狗强杀兜底
            try
            {
                host.StopAsync(TimeSpan.FromSeconds(12)).Wait(TimeSpan.FromSeconds(12));
            }
            catch (Exception)
            {
                // 停止异常由看门狗兜底强杀，不阻塞退出
            }

            try
            {
                host.Dispose();
            }
            catch
            {
                // 退出清理阶段忽略底层释放异常
            }

            try
            {
                Log.Information("上位机退出");
                Log.CloseAndFlush();
            }
            catch
            {
                // 日志 flush 失败不阻塞强杀
            }

            KillCurrentProcess(exitCode);
        });
    }

    /// <summary>退出看门狗定时器（静态字段保根：局部引用的 Timer 在退出挂起期间会被 GC 回收导致看门狗失效）。</summary>
    private static System.Threading.Timer? _exitWatchdog;

    protected override void OnExit(ExitEventArgs e)
    {
        // 所有退出路径（窗口关闭/系统关机/其他 Shutdown 调用）统一走后台清理+强杀，本方法立即返回；
        // 此后 WPF 若在原生析构中挂死（销毁 VmRenderControl 等），看门狗 15 秒兜底强杀
        RequestApplicationExit(e.ApplicationExitCode);
    }

    /// <summary>内核级终止当前进程（TerminateProcess 不运行终结器与原生 atexit，无排队，必定退出）。</summary>
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

    private static void KillCurrentProcess(int exitCode)
    {
        TerminateProcess(System.Diagnostics.Process.GetCurrentProcess().Handle, (uint)exitCode);
        // TerminateProcess 正常不返回；若极端情况下失败（句柄无效等），FailFast 立即崩溃退出兜底
        Environment.FailFast("TerminateProcess 失败，FailFast 兜底退出");
    }
}
