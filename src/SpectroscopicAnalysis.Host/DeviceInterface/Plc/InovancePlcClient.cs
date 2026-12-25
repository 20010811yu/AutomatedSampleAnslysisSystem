using System.Threading.Tasks;
using SpectroscopicAnalysis.Host.Compatibility;
using System.IO;
using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NModbus;
using SpectroscopicAnalysis.Host.LoggingAlarm;

namespace SpectroscopicAnalysis.Host.DeviceInterface.Plc;

/// <summary>
/// 汇川 PLC Modbus TCP 真实客户端（本期范围：心跳 + 系统状态 + 在线状态；任务下发/状态/安全/光谱仪仍走 StubDeviceGateway）。
/// - 心跳 MX1000.0（线圈，功能码 05）：上位机每 <see cref="PlcConnectionOptions.HeartbeatIntervalMs"/> 翻转一次写，PLC 监测上位机存活；
///   连续写失败达 <see cref="PlcConnectionOptions.HeartbeatLostThreshold"/> 触发 <see cref="IHeartbeat.HeartbeatLost"/>（错误码 4007）。
/// - 系统状态 MX1000.1（线圈，功能码 01）：周期读轮询 + 变化检测，1=系统正常，变化触发 <see cref="IPlcSystemStatus.SystemStatusChanged"/>。
/// - 在线状态：连接成功=在线，心跳连续写失败达阈值或通信异常=离线，恢复/重连成功回在线，翻转触发 <see cref="IPlcConnectionStatus.ConnectionStateChanged"/>。
/// - 断线按 <see cref="PlcConnectionOptions.ReconnectIntervalMs"/> 自动重连；MX 地址换算与偏移见 <see cref="MxAddressParser"/>。
/// - 进料有料标志 MB3016/MB3018/MB3020（MB 区 INT16，功能码 03，地址取 PlcAddressTable 可改）：连接成功后按
///   <see cref="PlcConnectionOptions.FeedMaterialPollIntervalMs"/> 轮询 + 变化检测，读到有料值=有料，变化触发
///   <see cref="IPlcFeedMaterialStatus.FeedMaterialChanged"/>（离线/读取失败置未知），驱动三维监控进料放料位样品显示。
/// </summary>
public sealed class InovancePlcClient : BackgroundService, IHeartbeat, IPlcSystemStatus, IPlcConnectionStatus, IPlcCoilWriter, IPlcMbInt16Access, IPlcMxBoolAccess, IPlcFeedMaterialStatus
{
    private readonly PlcConnectionOptions _options;
    private readonly IPlcCommLogger _commLog;
    private readonly IErrorCollector _errorCollector;
    private readonly ISystemLogCollector _systemLog;
    private readonly ILogger<InovancePlcClient> _logger;

    /// <summary>IO 串行化（心跳写与状态读共用一条 TCP 连接，禁止并发报文）。</summary>
    private readonly SemaphoreSlim _ioGate = new(1, 1);

    /// <summary>心跳位当前值（每周期翻转）。</summary>
    private bool _heartbeatValue;

    /// <summary>心跳连续失败计数（成功写清零；达阈值触发一次 HeartbeatLost）。</summary>
    private int _heartbeatFailures;

    /// <summary>心跳丢失已触发标志（同一中断期只触发一次；重连成功后复位）。</summary>
    private bool _heartbeatLostRaised;

    private TcpClient? _tcpClient;
    private IModbusMaster? _master;

    /// <inheritdoc />
    public event EventHandler<HeartbeatLostEventArgs>? HeartbeatLost;

    /// <inheritdoc />
    public event EventHandler<PlcSystemStatusEventArgs>? SystemStatusChanged;

    /// <inheritdoc />
    public event EventHandler<PlcConnectionStateChangedEventArgs>? ConnectionStateChanged;

    /// <inheritdoc />
    public event EventHandler<PlcFeedMaterialEventArgs>? FeedMaterialChanged;

    /// <summary>最近一次系统状态（变化检测基准；启动期 null 不触发事件）。</summary>
    private bool? _lastSystemStatus;

    /// <summary>最近一次进料有料状态（变化检测基准；null = 未知，未知期间不重复触发事件）。</summary>
    private PlcFeedMaterialState? _lastFeedMaterial;

    /// <summary>进料有料标志读失败已报警标志（同一故障期只报一次 4006；读成功后复位重新武装）。</summary>
    private bool _feedMaterialFaultRaised;

    /// <summary>当前在线状态（启动初始离线；仅翻转时触发 ConnectionStateChanged）。</summary>
    private bool _isOnline;

    /// <inheritdoc />
    public bool IsOnline => _isOnline;

    /// <inheritdoc />
    public PlcFeedMaterialState? Last => _lastFeedMaterial;

    /// <summary>更新在线状态：仅翻转时触发 ConnectionStateChanged（reason 面向日志/展示）。</summary>
    private void SetOnline(bool online, string reason)
    {
        if (_isOnline == online)
        {
            return;
        }

        _isOnline = online;
        _systemLog.Log("PLC连接", $"PLC {(online ? "上线" : "离线")}：{reason}", online ? "Information" : "Warning");
        if (!online)
        {
            // 离线：进料有料状态置未知（三维监控按无料隐藏三处样品；恢复读到标志后再按值显示）
            SetFeedMaterialUnknown($"PLC 离线：{reason}");
        }

        ConnectionStateChanged?.Invoke(this, new PlcConnectionStateChangedEventArgs(online, reason));
    }

    public InovancePlcClient(PlcConnectionOptions options, IPlcCommLogger commLog,
        IErrorCollector errorCollector, ISystemLogCollector systemLog,
        ILogger<InovancePlcClient> logger)
    {
        _options = options;
        _commLog = commLog;
        _errorCollector = errorCollector;
        _systemLog = systemLog;
        _logger = logger;
    }

    /// <summary>主循环：建连 → 连接成功回写地址数据表 → 心跳写 + 状态读轮询 → 异常断线按重连间隔重试。</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _systemLog.Log("PLC连接", $"汇川 Modbus TCP 客户端启动（{_options.Host}:{_options.Port}，心跳 MX1000.0 / 系统状态 MX1000.1）");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConnectAsync(stoppingToken);
                // 连接成功：生成/更新地址数据表 CSV（PlcAddressTable 设计约定）
                PlcAddressTable.WriteCsv(Path.Combine(AppContext.BaseDirectory, "logs", "plc"));
                _systemLog.Log("PLC连接", $"汇川 PLC 连接成功（{_options.Host}:{_options.Port}）");
                SetOnline(true, $"Modbus TCP 连接成功（{_options.Host}:{_options.Port}）");
                await RunPollLoopAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _errorCollector.Collect(ErrorCodes.PlcConnectFailed,
                    $"PLC 通信异常，将于 {_options.ReconnectIntervalMs}ms 后重连：{ex.Message}", exception: ex);
                SetOnline(false, $"通信异常待重连：{ex.Message}");
            }
            DisposeConnection();
            try
            {
                await Task.Delay(_options.ReconnectIntervalMs, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
        DisposeConnection();
    }

    /// <summary>建立 TCP 连接并创建 Modbus 主站（重试上限取集中配置；超时取 ConnectTimeoutMs）。</summary>
    private async Task ConnectAsync(CancellationToken ct)
    {
        for (var attempt = 1; attempt <= _options.RetryCount; attempt++)
        {
            try
            {
                DisposeConnection();
                var client = new TcpClient();
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(_options.ConnectTimeoutMs);
                await client.ConnectAsync(_options.Host, _options.Port).WithCancellationNet48(timeoutCts.Token);
                client.SendTimeout = client.ReceiveTimeout = _options.ReadWriteTimeoutMs;

                var master = new ModbusFactory().CreateMaster(client);
                _tcpClient = client;
                _master = master;
                _logger.LogInformation("汇川 PLC 已连接：{Host}:{Port}（UnitId={UnitId}，AddressOffset={Offset}）",
                    _options.Host, _options.Port, _options.UnitId, _options.AddressOffset);
                return;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                _logger.LogWarning("汇川 PLC 建连超时（第 {Attempt}/{Total} 次）：{Host}:{Port}",
                    attempt, _options.RetryCount, _options.Host, _options.Port);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "汇川 PLC 建连失败（第 {Attempt}/{Total} 次）：{Host}:{Port}",
                    attempt, _options.RetryCount, _options.Host, _options.Port);
            }
        }
        throw new InvalidOperationException(
            $"[{ErrorCodes.PlcConnectFailed}] 汇川 PLC 建连失败（重试 {_options.RetryCount} 次耗尽）：{_options.Host}:{_options.Port}");
    }

    /// <summary>轮询主循环：心跳写 MX1000.0 + 系统状态读 MX1000.1 + 进料有料标志读（各按独立周期，共用 IO 锁）。</summary>
    private async Task RunPollLoopAsync(CancellationToken ct)
    {
        var lastHeartbeat = DateTime.MinValue;
        var lastStatusPoll = DateTime.MinValue;
        var lastFeedMaterialPoll = DateTime.MinValue;
        while (!ct.IsCancellationRequested && _master is not null)
        {
            var now = DateTime.UtcNow;
            var heartbeatDue = (now - lastHeartbeat).TotalMilliseconds >= _options.HeartbeatIntervalMs;
            var statusDue = (now - lastStatusPoll).TotalMilliseconds >= _options.StatusPollIntervalMs;
            var feedMaterialDue = (now - lastFeedMaterialPoll).TotalMilliseconds >= _options.FeedMaterialPollIntervalMs;

            if (heartbeatDue)
            {
                lastHeartbeat = now;
                await WriteHeartbeatAsync(ct);
            }
            if (statusDue)
            {
                lastStatusPoll = now;
                await PollSystemStatusAsync(ct);
            }
            if (feedMaterialDue)
            {
                lastFeedMaterialPoll = now;
                // 心跳连续失败期间跳过：同一断链故障期无须再压 IO 锁（离线转未知已由 SetOnline 置位）
                if (_heartbeatFailures == 0)
                {
                    await PollFeedMaterialAsync(ct);
                }
            }

            // 20ms 粒度休眠（周期均 ≥100ms，误差可忽略；保证停机令牌及时响应）
            await Task.Delay(20, ct);
        }
    }

    /// <summary>心跳：翻转 MX1000.0 并写线圈（功能码 05）；失败计连续次数，达阈值触发 HeartbeatLost（一次/中断期）。</summary>
    private async Task WriteHeartbeatAsync(CancellationToken ct)
    {
        await _ioGate.WaitAsync(ct);
        try
        {
            var master = _master ?? throw new InvalidOperationException("Modbus 主站未连接");
            _heartbeatValue = !_heartbeatValue;
            var coil = MxAddressParser.ParseCoil(PlcAddressTable.AddrHeartbeat, _options.AddressOffset);
            await master.WriteSingleCoilAsync(_options.UnitId, (ushort)coil, _heartbeatValue);
            _commLog.Log(PlcCommDirection.Send, PlcAddressTable.AddrHeartbeat,
                $"心跳位={( _heartbeatValue ? 1 : 0)}（协议地址 {coil}）");
            // 写成功：计数清零；同一中断期结束，复位触发标志；若此前被判离线（心跳丢失/瞬时断线），恢复在线
            _heartbeatFailures = 0;
            _heartbeatLostRaised = false;
            SetOnline(true, "心跳写恢复成功");
        }
        catch (Exception ex)
        {
            _heartbeatFailures++;
            _commLog.Log(PlcCommDirection.Send, PlcAddressTable.AddrHeartbeat,
                $"心跳写失败（第 {_heartbeatFailures}/{_options.HeartbeatLostThreshold} 次）：{ex.Message}");
            if (_heartbeatFailures >= _options.HeartbeatLostThreshold && !_heartbeatLostRaised)
            {
                _heartbeatLostRaised = true;
                var reason = $"心跳位 MX1000.0 连续 {_heartbeatFailures} 次写失败：{ex.Message}";
                _errorCollector.Collect(ErrorCodes.PlcHeartbeatLost, reason, exception: ex);
                _systemLog.Log("PLC连接", reason, "Failed");
                SetOnline(false, reason);
                HeartbeatLost?.Invoke(this, new HeartbeatLostEventArgs(reason));
            }
        }
        finally
        {
            _ioGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> ReadSystemStatusAsync(CancellationToken ct)
    {
        await _ioGate.WaitAsync(ct);
        try
        {
            var master = _master ?? throw new InvalidOperationException("Modbus 主站未连接");
            var coil = MxAddressParser.ParseCoil(PlcAddressTable.AddrSafety, _options.AddressOffset);
            var coils = await master.ReadCoilsAsync(_options.UnitId, (ushort)coil, 1);
            var normal = coils.Length > 0 && coils[0];
            _commLog.Log(PlcCommDirection.Receive, PlcAddressTable.AddrSafety,
                $"系统状态={(normal ? 1 : 0)}（协议地址 {coil}）");
            return normal;
        }
        finally
        {
            _ioGate.Release();
        }
    }

    /// <summary>轮询系统状态：变化检测后触发 SystemStatusChanged；读失败进错误链（不中断轮询，交由重连机制兜底）。</summary>
    private async Task PollSystemStatusAsync(CancellationToken ct)
    {
        try
        {
            var normal = await ReadSystemStatusAsync(ct);
            if (_lastSystemStatus is null || _lastSystemStatus != normal)
            {
                _lastSystemStatus = normal;
                _systemLog.Log("PLC连接", $"系统状态变化：{(normal ? "正常" : "异常")}（MX1000.1={(normal ? 1 : 0)}）", normal ? "Information" : "Warning");
                SystemStatusChanged?.Invoke(this, new PlcSystemStatusEventArgs(normal));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _commLog.Log(PlcCommDirection.Receive, PlcAddressTable.AddrSafety, $"系统状态读取失败：{ex.Message}");
            _errorCollector.Collect(ErrorCodes.PlcConnectFailed, $"系统状态位 MX1000.1 读取失败：{ex.Message}", exception: ex);
        }
    }

    /// <summary>轮询进料位/进料带有料标志（手动进料位/进料带B/进料带A，地址取 PlcAddressTable）：
    /// 首次读到与读到的值变化时记通信日志并触发 FeedMaterialChanged；读失败置未知并进错误链
    /// （同一故障期只报一次 4006，不中断轮询，交由重连机制兜底）。</summary>
    private async Task PollFeedMaterialAsync(CancellationToken ct)
    {
        try
        {
            var state = await ReadFeedMaterialStateAsync(ct);
            _feedMaterialFaultRaised = false; // 读成功：重新武装故障报警（同一故障期只报一次）
            if (_lastFeedMaterial is null || _lastFeedMaterial != state)
            {
                _lastFeedMaterial = state;
                _commLog.Log(PlcCommDirection.Receive, PlcAddressTable.AddrFeedMaterialManual,
                    $"进料有料标志：手动进料位={(state.ManualFeed ? 1 : 0)} 进料带A={(state.FeedBeltA ? 1 : 0)} 进料带B={(state.FeedBeltB ? 1 : 0)}（有料值 {PlcAddressTable.FeedMaterialPresentValue}）");
                _systemLog.Log("PLC连接",
                    $"进料有料标志变化：手动进料位{(state.ManualFeed ? "有料" : "无料")}、进料带A{(state.FeedBeltA ? "有料" : "无料")}、进料带B{(state.FeedBeltB ? "有料" : "无料")}");
                FeedMaterialChanged?.Invoke(this, new PlcFeedMaterialEventArgs(state));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedMaterialUnknown($"进料有料标志读取失败：{ex.Message}", ex);
        }
    }

    /// <summary>进料有料状态置未知：只在「已知 → 未知」翻转时触发一次事件（重复失败不再打扰消费方）；
    /// 同一故障期只进一次错误链（4006）。离线路径由 SetOnline 调用（ex 为 null，不再重复报建连类报警）。</summary>
    private void SetFeedMaterialUnknown(string reason, Exception? ex = null)
    {
        var wasKnown = _lastFeedMaterial is not null;
        _lastFeedMaterial = null;
        if (wasKnown)
        {
            FeedMaterialChanged?.Invoke(this, new PlcFeedMaterialEventArgs(null));
        }

        if (!_feedMaterialFaultRaised && ex is not null)
        {
            _feedMaterialFaultRaised = true;
            _commLog.Log(PlcCommDirection.Receive, PlcAddressTable.AddrFeedMaterialManual, $"进料有料标志读取失败：{ex.Message}");
            _errorCollector.Collect(ErrorCodes.PlcConnectFailed, $"{reason}（三维监控进料放料位按无料显示，恢复后自动更新）", exception: ex);
        }
    }

    /// <summary>读进料有料标志（内部按 IO 锁串行化）：三个地址均为偶数 MB 且协议寄存器连续时合并为一帧
    /// 功能码 03（默认 MB3016/3018/3020 → 寄存器 1508..1510），否则逐地址读。</summary>
    private async Task<PlcFeedMaterialState> ReadFeedMaterialStateAsync(CancellationToken ct)
    {
        await _ioGate.WaitAsync(ct);
        try
        {
            var master = _master ?? throw new InvalidOperationException("PLC 未连接，无法读取");
            return await ReadFeedMaterialCoreAsync(master);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    /// <summary>读进料有料标志核心（调用方须已持有 IO 锁）：读到 <see cref="PlcAddressTable.FeedMaterialPresentValue"/> 记有料。</summary>
    private async Task<PlcFeedMaterialState> ReadFeedMaterialCoreAsync(IModbusMaster master)
    {
        var manual = ParseMb(PlcAddressTable.AddrFeedMaterialManual);
        var beltA = ParseMb(PlcAddressTable.AddrFeedMaterialBeltA);
        var beltB = ParseMb(PlcAddressTable.AddrFeedMaterialBeltB);
        var present = PlcAddressTable.FeedMaterialPresentValue;

        // 相邻偶地址：一帧批量读（占锁时间=单帧超时，缩短与心跳/状态轮询的相互等待）
        if (TryPlanContiguousBatch(manual, beltA, beltB) is { } batch)
        {
            var block = await master.ReadHoldingRegistersAsync(_options.UnitId, (ushort)batch.StartRegister, (ushort)batch.Count);
            bool Present(int register) => (short)block[register - batch.StartRegister] == present;
            return new PlcFeedMaterialState(Present(manual.Register), Present(beltA.Register), Present(beltB.Register));
        }

        // 地址不相邻或含奇地址：逐地址读（与 ReadInt16Async 同规则）
        return new PlcFeedMaterialState(
            ReadMbInt16(master, manual) == present,
            ReadMbInt16(master, beltA) == present,
            ReadMbInt16(master, beltB) == present);
    }

    /// <summary>尝试把若干 MB 槽位规划为一次连续保持寄存器批量读（功能码 03 一帧）：
    /// 全部为偶地址且协议寄存器连续时返回（起始寄存器, 个数），否则返回 null（调用方逐地址读）。纯函数，供单元测试。</summary>
    public static (int StartRegister, int Count)? TryPlanContiguousBatch(params (int Register, int ByteInWord)[] slots)
    {
        if (slots.Length == 0 || slots.Any(s => s.ByteInWord != 0))
        {
            return null;
        }

        var start = slots.Min(s => s.Register);
        var end = slots.Max(s => s.Register);
        return end - start == slots.Length - 1 ? (start, slots.Length) : null;
    }

    /// <inheritdoc />
    /// <summary>按 MX 位地址读单个线圈（功能码 01）：与心跳/轮询共用 IO 锁串行化，协议地址由 MxAddressParser 统一叠加偏移。</summary>
    public async Task<bool> ReadBoolAsync(string mxAddress, CancellationToken cancellationToken = default)
    {
        await _ioGate.WaitAsync(cancellationToken);
        try
        {
            var master = _master ?? throw new InvalidOperationException("PLC 未连接，无法读取（请稍后重试或先在上方测试连接）");
            var coil = MxAddressParser.ParseCoil(mxAddress, _options.AddressOffset);
            var coils = await master.ReadCoilsAsync(_options.UnitId, (ushort)coil, 1);
            var value = coils.Length > 0 && coils[0];
            _commLog.Log(PlcCommDirection.Receive, mxAddress, $"BOOL 读取={(value ? 1 : 0)}（协议地址 {coil}）");
            return value;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException($"读取 {mxAddress} 失败：{ex.Message}", ex);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    /// <inheritdoc />
    /// <summary>按 MX 位地址写单线圈（功能码 05，如相机灯 MX200.6 亮/灭）：
    /// 与心跳/轮询共用 IO 锁串行化；写入后<b>立即回读验证</b>——发送失败或 PLC 未保持该值（回读不一致，
    /// 典型原因：地址映射不符或 PLC 程序扫描覆盖）均抛异常（消息面向界面展示）。</summary>
    public async Task<bool> WriteCoilAsync(string mxAddress, bool value, CancellationToken cancellationToken = default)
    {
        await _ioGate.WaitAsync(cancellationToken);
        try
        {
            var master = _master ?? throw new InvalidOperationException("PLC 未连接，无法写入（请稍后重试或先在上方测试连接）");
            var coil = MxAddressParser.ParseCoil(mxAddress, _options.AddressOffset);
            await master.WriteSingleCoilAsync(_options.UnitId, (ushort)coil, value);
            _commLog.Log(PlcCommDirection.Send, mxAddress,
                $"线圈写入={(value ? 1 : 0)}（协议地址 {coil}）");

            // 回读验证：功能码 05 发送成功≠PLC 保持该值，回读不一致说明数据没真正落到位（地址映射/程序覆盖）
            var readBack = await master.ReadCoilsAsync(_options.UnitId, (ushort)coil, 1);
            var kept = readBack.Length > 0 && readBack[0];
            _commLog.Log(PlcCommDirection.Receive, mxAddress,
                $"线圈回读={(kept ? 1 : 0)}（协议地址 {coil}，写入值 {(value ? 1 : 0)}）");
            if (kept != value)
            {
                throw new InvalidOperationException(
                    $"已向 {mxAddress} 发送 {(value ? 1 : 0)}，但 PLC 回读为 {(kept ? 1 : 0)}：值未被保持" +
                    "（可能原因：该位被 PLC 程序扫描覆盖，或 MX 地址映射与实际不符，请用 PLC 软件监视确认）");
            }

            return kept;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            _commLog.Log(PlcCommDirection.Send, mxAddress, $"线圈写入失败：{ex.Message}");
            throw new InvalidOperationException($"向 {mxAddress} 写入{(value ? " 1" : " 0")}失败：{ex.Message}", ex);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    /// <inheritdoc />
    /// <summary>按 MB 字节地址写 INT16（协议寄存器 = MB ÷ 2）。
    /// 偶数地址：INT16 即完整的一个协议寄存器（EVO521 实测：MB4000 写 INT 100 落在协议地址 2000），整字写入。
    /// 奇数地址：INT16 跨两个协议寄存器（MB 地址处放低字节、MB+1 处放高字节）——用读-改-写保留寄存器内相邻字节。
    /// 写入后回读验证，不一致抛异常（消息面向界面展示）。</summary>
    public async Task WriteInt16Async(string mbAddress, short value, CancellationToken cancellationToken = default)
    {
        var (register, byteInWord) = ParseMb(mbAddress);
        var vLow = (ushort)value & 0xFF; // INT16 低字节 → MB 地址处
        var vHigh = ((ushort)value >> 8) & 0xFF; // INT16 高字节 → MB+1 处
        await _ioGate.WaitAsync(cancellationToken);
        try
        {
            var master = _master ?? throw new InvalidOperationException("PLC 未连接，无法写入（请稍后重试或先在上方测试连接）");

            short readBack;
            if (byteInWord == 0)
            {
                // 偶数地址：整字写入单个寄存器，不触碰相邻寄存器
                await master.WriteSingleRegisterAsync(_options.UnitId, (ushort)register, (ushort)value);
                _commLog.Log(PlcCommDirection.Send, mbAddress, $"INT16 写入={value}（协议寄存器 {register}={(ushort)value}）");
                readBack = (short)ReadHoldingRegister(master, register);
            }
            else
            {
                var regB = register + 1; // 高字节所在寄存器（MB+1 字节）

                // 读-改-写：仅替换目标字节，保留每个寄存器内相邻字节
                var oldA = ReadHoldingRegister(master, register);
                var oldB = ReadHoldingRegister(master, regB);
                var newA = (oldA & 0x00FF) | (vLow << 8);
                var newB = (oldB & 0xFF00) | vHigh;
                await master.WriteSingleRegisterAsync(_options.UnitId, (ushort)register, (ushort)newA);
                await master.WriteSingleRegisterAsync(_options.UnitId, (ushort)regB, (ushort)newB);

                _commLog.Log(PlcCommDirection.Send, mbAddress, $"INT16 写入={value}（协议寄存器 {register}={newA}, {regB}={newB}）");

                // 回读验证：从两个寄存器取目标字节拼回 INT16
                var rA = ReadHoldingRegister(master, register);
                var rB = ReadHoldingRegister(master, regB);
                readBack = (short)(((rA >> 8) & 0xFF) | ((rB & 0xFF) << 8));
            }

            _commLog.Log(PlcCommDirection.Receive, mbAddress, $"INT16 回读={readBack}（写入值 {value}）");
            if (readBack != value)
            {
                throw new InvalidOperationException(
                    $"已向 {mbAddress} 发送 {value}，但 PLC 回读为 {readBack}：值未被保持" +
                    "（可能被 PLC 程序扫描覆盖，请确认该地址未被程序驱动）");
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            _commLog.Log(PlcCommDirection.Send, mbAddress, $"INT16 写入失败：{ex.Message}");
            throw new InvalidOperationException($"向 {mbAddress} 写入 {value} 失败：{ex.Message}", ex);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    /// <inheritdoc />
    /// <summary>按 MB 字节地址读 INT16（协议寄存器 = MB ÷ 2）。偶数地址取整个寄存器；
    /// 奇数地址跨两个寄存器：MB 地址处低字节、MB+1 处高字节。</summary>
    public async Task<short> ReadInt16Async(string mbAddress, CancellationToken cancellationToken = default)
    {
        var slot = ParseMb(mbAddress);
        await _ioGate.WaitAsync(cancellationToken);
        try
        {
            var master = _master ?? throw new InvalidOperationException("PLC 未连接，无法读取");
            var result = ReadMbInt16(master, slot);
            _commLog.Log(PlcCommDirection.Receive, mbAddress, $"INT16 读取={result}");
            return result;
        }
        finally
        {
            _ioGate.Release();
        }
    }

    /// <summary>读单个 MB 槽位的 INT16（调用方须已持有 IO 锁）：偶地址取整个寄存器；
    /// 奇地址跨两个寄存器：MB 地址处低字节、MB+1 处高字节。</summary>
    private short ReadMbInt16(IModbusMaster master, (int Register, int ByteInWord) slot)
    {
        if (slot.ByteInWord == 0)
        {
            return (short)ReadHoldingRegister(master, slot.Register);
        }

        var a = ReadHoldingRegister(master, slot.Register);
        var b = ReadHoldingRegister(master, slot.Register + 1);
        return (short)(((a >> 8) & 0xFF) | ((b & 0xFF) << 8));
    }

    /// <summary>解析 MB 字节地址 → (协议寄存器, 目标字节在寄存器内的序号 0/1)。EVO521 实测规则：寄存器 = MB ÷ 2。</summary>
    private static (int Register, int ByteInWord) ParseMb(string mbAddress)
    {
        var body = mbAddress.Trim();
        if (!body.StartsWith("MB", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"非 MB 字节地址前缀（{body}）", nameof(mbAddress));
        }

        if (!int.TryParse(body[2..], out var mb) || mb < 0)
        {
            throw new ArgumentException($"MB 编号非法（{body}）", nameof(mbAddress));
        }

        return (mb / 2, mb % 2);
    }

    /// <summary>读单个保持寄存器（调用方须已持有 IO 锁）。</summary>
    private int ReadHoldingRegister(IModbusMaster master, int register)
    {
        var coils = master.ReadHoldingRegistersAsync(_options.UnitId, (ushort)register, 1).GetAwaiter().GetResult();
        return coils.Length > 0 ? coils[0] : 0;
    }

    /// <summary>释放连接（断线与停机统一走此清理，幂等）。</summary>
    private void DisposeConnection()
    {
        try
        {
            _master?.Dispose();
        }
        catch
        {
            // 主站释放失败不影响后续重连（底层 socket 由 TcpClient.Dispose 兜底）
        }
        _master = null;
        _tcpClient?.Dispose();
        _tcpClient = null;
    }

    /// <summary>停机：取消主循环并释放连接（置离线，保持状态与实际一致）。</summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        DisposeConnection();
        SetOnline(false, "上位机停机");
    }
}
