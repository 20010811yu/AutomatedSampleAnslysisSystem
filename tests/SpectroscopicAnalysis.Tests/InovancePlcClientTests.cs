using SpectroscopicAnalysis.Host.Compatibility;
using System.IO;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using SpectroscopicAnalysis.Host.DeviceInterface;
using SpectroscopicAnalysis.Host.DeviceInterface.Plc;
using SpectroscopicAnalysis.Host.LoggingAlarm;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 汇川 PLC Modbus TCP 客户端用例：内存 TcpListener 模拟 Modbus 从站（手工组 MBAP+PDU 应答帧）——
/// 心跳写单线圈帧（功能码 05：UnitId/线圈地址/值）、系统状态读线圈帧（功能码 01：值映射）、
/// 重试耗尽错误码 4006、MX 地址偏移叠加。
/// </summary>
public class InovancePlcClientTests
{
    /// <summary>记录最近一次收到的原始请求帧（断言 UnitId/功能码/地址/值）。</summary>
    private byte[]? _lastRequest;

    /// <summary>最近一次写单线圈（功能码 05）请求帧——心跳与状态读交替到达，单独留存防覆盖。</summary>
    private byte[]? _lastWriteRequest;

    /// <summary>最近一次读保持寄存器（功能码 03）请求帧——进料有料标志轮询用，单独留存供帧字段断言。</summary>
    private byte[]? _lastReadRequest;

    /// <summary>置真后功能码 03 一律回异常应答（模拟进料有料标志读取失败；心跳写线圈不受影响）。</summary>
    private volatile bool _failReadHolding;

    /// <summary>读线圈应答返回的数据字节（测试用例控制 MX1000.1 值）。</summary>
    private byte _readCoilData = 0x01;

    /// <summary>模拟从站的保持寄存器表（功能码 03 读 / 06 写），INT16 读写用例用。</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, ushort> _registers = new();

    /// <summary>收到的写单寄存器（功能码 06）请求帧，按到达顺序。</summary>
    private readonly System.Collections.Concurrent.ConcurrentQueue<byte[]> _registerWrites = new();

    private System.Collections.Concurrent.ConcurrentDictionary<int, ushort> Registers => _registers;

    private System.Collections.Concurrent.ConcurrentQueue<byte[]> RegisterWrites => _registerWrites;

    /// <summary>被“PLC 程序驱动”的寄存器：从站忽略上位机写入，用于模拟回读不一致。</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, byte> _forcedRegisters = new();

    /// <summary>从站静默开关（在线状态用例）：置真后收帧不回（TCP 保持），模拟 PLC 无响应 → 上位机写超时。</summary>
    private volatile bool _slaveSilent;

    private System.Collections.Concurrent.ConcurrentDictionary<int, byte> ForcedRegisters => _forcedRegisters;

    /// <summary>启动模拟从站并等待客户端建连，返回可直接调用的客户端（调用方负责 Stop/Cancel）。</summary>
    private async Task<(InovancePlcClient Client, TcpListener Listener, CancellationTokenSource Cts, Task RunTask)> StartConnectedClientAsync()
    {
        var (listener, port) = StartSlave();
        var client = CreateClient(CreateOptions(port), new FakeErrorCollector());
        var cts = new CancellationTokenSource();
        var runTask = client.StartAsync(cts.Token);
        var waitErrors = new FakeErrorCollector();
        await WaitForAsync(waitErrors, () => Volatile.Read(ref _lastWriteRequest) is not null);
        return (client, listener, cts, runTask);
    }

    private static async Task StopClientAsync(TcpListener listener, CancellationTokenSource cts, Task runTask)
    {
        cts.Cancel();
        await Task.WhenAny(runTask, Task.Delay(2000));
        listener.Stop();
    }

    /// <summary>建立模拟 Modbus 从站：后台接受一个客户端连接并按请求应答（0x05 回显 / 0x01 返回预设值）。</summary>
    private (TcpListener Listener, int Port) StartSlave()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync();
                    var stream = client.GetStream();
                var buffer = new byte[256];
                while (true)
                {
                    int len;
                    try
                    {
                        // MBAP 6 字节头 → 依长度字段读齐 PDU
                        await stream.ReadExactlyNet48Async(buffer, 0, 6);
                        int pduLength = (buffer[4] << 8) | buffer[5];
                        await stream.ReadExactlyNet48Async(buffer, 6, pduLength);
                        len = 6 + pduLength;
                    }
                    catch (EndOfStreamException)
                    {
                        return; // 客户端断开
                    }
                    _lastRequest = buffer.Take(len).ToArray();
                    var funcCode = buffer[7];
                    var unitId = buffer[6]; // MBAP UnitId
                    if (funcCode == 0x05)
                    {
                        _lastWriteRequest = buffer.Take(len).ToArray();
                    }
                    if (_slaveSilent)
                    {
                        continue; // 静默：记录请求但不回帧
                    }
                    byte[] response;
                if (funcCode == 0x05) // 写单线圈：应答 PDU=功能码+地址(2)+值(2)
                {
                    response = [0x05, buffer[8], buffer[9], buffer[10], buffer[11]];
                }
                else if (funcCode == 0x01) // 读线圈：应答 PDU=功能码+字节数+数据
                {
                    response = [0x01, 0x01, _readCoilData];
                }
                else if (funcCode == 0x03) // 读保持寄存器：按请求个数返回从站寄存器表（缺省 0）
                {
                    _lastReadRequest = buffer.Take(len).ToArray();
                    if (_failReadHolding)
                    {
                        response = [(byte)(funcCode | 0x80), 0x02]; // 异常应答（非法数据地址）：模拟读取失败
                    }
                    else
                    {
                        var start = (buffer[8] << 8) | buffer[9];
                        var count = (buffer[10] << 8) | buffer[11];
                        var data = new byte[count * 2];
                        for (var i = 0; i < count; i++)
                        {
                            var v = Registers.TryGetValue(start + i, out var r) ? r : (ushort)0;
                            data[i * 2] = (byte)(v >> 8);
                            data[i * 2 + 1] = (byte)(v & 0xFF);
                        }

                        response = new byte[] { 0x03, (byte)data.Length }.Concat(data).ToArray();
                    }
                }
                else if (funcCode == 0x06) // 写单寄存器：记录请求帧并更新从站寄存器表，应答回显 PDU
                {
                    RegisterWrites.Enqueue(buffer.Take(len).ToArray());
                    var regAddress = (buffer[8] << 8) | buffer[9];
                    if (!ForcedRegisters.ContainsKey(regAddress))
                    {
                        Registers[regAddress] = (ushort)((buffer[10] << 8) | buffer[11]);
                    }

                    response = [0x06, buffer[8], buffer[9], buffer[10], buffer[11]];
                }
                else
                {
                    response = [(byte)(funcCode | 0x80), 0x01]; // 非法功能异常应答
                }

                // 组 MBAP 应答：TxId/ProtoId 回抄，长度=UnitId(1)+PDU 长度
                var mbap = new byte[6];
                buffer.AsSpan(0, 6).CopyTo(mbap);
                var total = 1 + response.Length;
                mbap[4] = (byte)(total >> 8);
                mbap[5] = (byte)(total & 0xFF);
                var pdu = new byte[] { (byte)unitId }.Concat(response).ToArray();
                var frame = mbap.Concat(pdu).ToArray();
                await stream.WriteAsync(frame, 0, frame.Length);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[slave] ended: {ex.Message}");
            }
        });
        return (listener, port);
    }

    /// <summary>以模拟从站端口构造 Options（AddressOffset 走偏移用例自行设置）。</summary>
    private PlcConnectionOptions CreateOptions(int port, int offset = 0, int threshold = 3) => new()
    {
        Host = "127.0.0.1",
        Port = port,
        ConnectTimeoutMs = 2000,
        ReadWriteTimeoutMs = 2000,
        RetryCount = 2,
        ReconnectIntervalMs = 200,
        UnitId = 1,
        AddressOffset = offset,
        HeartbeatIntervalMs = 60,      // 测试快速节拍
        StatusPollIntervalMs = 60,
        FeedMaterialPollIntervalMs = 60, // 进料有料标志轮询测试同样快速节拍
        HeartbeatLostThreshold = threshold,
    };

    private static InovancePlcClient CreateClient(PlcConnectionOptions options, FakeErrorCollector errors) =>
        new(options, new PlcCommLogger(), errors, new SystemLogCollector(), NullLogger<InovancePlcClient>.Instance);

    private async Task WaitForAsync(FakeErrorCollector errors, Func<bool> condition, int timeoutMs = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
        {
            await Task.Delay(20);
        }
        Assert.True(condition(),
            $"等待条件超时（{timeoutMs}ms） lastReq={(_lastRequest == null ? "null" : BitConverter.ToString(_lastRequest!).Replace("-", string.Empty))} " +
            $"errors={string.Join(" | ", errors.Collected.Select(c => $"{c.Code}:{c.Message}"))}");
    }

    [Fact]
    public async Task 心跳与系统状态_帧字段断言_状态值映射()
    {
        var (listener, port) = StartSlave();
        try
        {
            var options = CreateOptions(port, offset: 0);
            var errors = new FakeErrorCollector();
            var client = CreateClient(options, errors);
            using var cts = new CancellationTokenSource();
            var runTask = client.StartAsync(cts.Token);

            // 心跳写：功能码 05，线圈地址 1000（MX1000.0），值在 0xFF00/0x0000 间翻转
            // 请求帧布局：[0..1]TxId [2..3]ProtoId [4..5]Len [6]UnitId [7]功能码 [8..9]地址 [10..11]值
            await WaitForAsync(errors, () => _lastWriteRequest is not null);
            Assert.Equal(1, _lastWriteRequest![6]);                  // UnitId
            Assert.Equal(0x05, _lastWriteRequest[7]);                // 写单线圈功能码
            Assert.Equal((ushort)16000, (ushort)((_lastWriteRequest[8] << 8) | _lastWriteRequest[9]));
            var value = (_lastWriteRequest[10] << 8) | _lastWriteRequest[11];
            Assert.True(value is 0xFF00 or 0x0000, $"心跳写值非法：0x{value:X4}");

            // 系统状态读：功能码 01，线圈地址 16001（MX1000.1），应答 0x01 → true
            await WaitForAsync(errors, () => _lastRequest is not null && _lastRequest[7] == 0x01);
            Assert.Equal((ushort)16001, (ushort)((_lastRequest![8] << 8) | _lastRequest[9]));
            Assert.True(await client.ReadSystemStatusAsync(CancellationToken.None));

            // 从站改为 0（异常）→ 读回 false
            _readCoilData = 0x00;
            Assert.False(await client.ReadSystemStatusAsync(CancellationToken.None));

            cts.Cancel();
            await Task.WhenAny(runTask, Task.Delay(2000));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task 地址偏移_由通信层统一叠加()
    {
        var (listener, port) = StartSlave();
        try
        {
            var errors = new FakeErrorCollector();
            var client = CreateClient(CreateOptions(port, offset: 2), errors);
            using var cts = new CancellationTokenSource();
            var runTask = client.StartAsync(cts.Token);

            // MX1000.0 + 偏移 2 → 协议地址 16002（16000+2）
            await WaitForAsync(errors, () => _lastWriteRequest is not null);
            Assert.Equal((ushort)16002, (ushort)((_lastWriteRequest![8] << 8) | _lastWriteRequest[9]));

            cts.Cancel();
            await Task.WhenAny(runTask, Task.Delay(2000));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task 读线圈_按MX地址读BOOL并叠加偏移()
    {
        var (listener, port) = StartSlave();
        try
        {
            var errors = new FakeErrorCollector();
            var client = CreateClient(CreateOptions(port, offset: 2), errors);
            using var cts = new CancellationTokenSource();
            var runTask = client.StartAsync(cts.Token);
            await WaitForAsync(errors, () => _lastWriteRequest is not null);

            // MX200.6 + 偏移 2 → 功能码 01，线圈协议地址 3208（字.位语义：200×16+6+2）；从站数据字节 bit0=1 → true
            _readCoilData = 0x01;
            Assert.True(await client.ReadBoolAsync("MX200.6", CancellationToken.None));
            Assert.Equal(0x01, _lastRequest![7]);
            Assert.Equal((ushort)3208, (ushort)((_lastRequest[8] << 8) | _lastRequest[9]));

            // 从站改为 0 → 读回 false
            _readCoilData = 0x00;
            Assert.False(await client.ReadBoolAsync("MX200.6", CancellationToken.None));

            cts.Cancel();
            await Task.WhenAny(runTask, Task.Delay(2000));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task 建连重试耗尽_报4006并按重连间隔持续尝试()
    {
        // 无监听端口：建连必失败
        var options = CreateOptions(59998, threshold: 2);
        var errors = new FakeErrorCollector();
        var client = CreateClient(options, errors);
        using var cts = new CancellationTokenSource();
        var runTask = client.StartAsync(cts.Token);

        // 主循环不崩溃：重连持续进行，错误链收到 4006（建连耗尽）
        await WaitForAsync(errors, () => errors.Collected.Any(c => c.Code == ErrorCodes.PlcConnectFailed), timeoutMs: 10000);

        Assert.False(client.IsOnline);   // 建连未成功，保持离线

        cts.Cancel();
        await Task.WhenAny(runTask, Task.Delay(2000));
    }

    [Fact]
    public async Task 在线状态_连接成功转在线_心跳失联转离线()
    {
        var (listener, port) = StartSlave();
        try
        {
            var errors = new FakeErrorCollector();
            // 短读写超时 + 低丢失阈值：从站静默后快速判定心跳丢失
            var options = CreateOptions(port, threshold: 2);
            options.ReadWriteTimeoutMs = 150;
            var client = CreateClient(options, errors);
            var flips = new List<bool>();
            client.ConnectionStateChanged += (_, e) => flips.Add(e.IsOnline);
            // 进料有料标志随连接轮询：先等到首个已知状态，再验证离线转未知
            var feedStates = new System.Collections.Concurrent.ConcurrentQueue<PlcFeedMaterialState?>();
            client.FeedMaterialChanged += (_, e) => feedStates.Enqueue(e.State);
            using var cts = new CancellationTokenSource();
            var runTask = client.StartAsync(cts.Token);

            Assert.False(client.IsOnline);   // 启动初始离线
            await WaitForAsync(errors, () => _lastWriteRequest is not null);
            Assert.True(client.IsOnline);    // Modbus TCP 连接成功 → 在线
            Assert.Equal(new[] { true }, flips);
            await WaitForAsync(errors, () => !feedStates.IsEmpty, timeoutMs: 10000);
            Assert.NotNull(client.Last);

            // 从站静默（不回帧，TCP 保持）：心跳连续写失败达阈值 → 判离线
            // （客户端先 Collect 报警后触发 ConnectionStateChanged：以离线翻转为等待条件，避免两步之间的竞态）
            _slaveSilent = true;
            await WaitForAsync(errors, () => flips.Count >= 2, timeoutMs: 10000);
            Assert.False(client.IsOnline);
            Assert.Equal(new[] { true, false }, flips);
            // 离线：进料有料状态置未知（事件携带 null，三维监控按无料隐藏三处样品）
            await WaitForAsync(errors, () => feedStates.Any(s => s is null), timeoutMs: 10000);
            Assert.Null(client.Last);

            cts.Cancel();
            await Task.WhenAny(runTask, Task.Delay(2000));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void 进料有料标志批量读规划_相邻偶地址合为一帧_其余逐地址()
    {
        // 默认现场地址 MB3016/3018/3020 → 协议寄存器 1508/1509/1510：连续偶地址合为一帧
        var plan = InovancePlcClient.TryPlanContiguousBatch((1508, 0), (1509, 0), (1510, 0));
        Assert.Equal(1508, plan?.StartRegister);
        Assert.Equal(3, plan?.Count);
        // 不相邻 / 含奇地址 / 空槽位：逐地址读
        Assert.Null(InovancePlcClient.TryPlanContiguousBatch((1508, 0), (1509, 0), (1560, 0)));
        Assert.Null(InovancePlcClient.TryPlanContiguousBatch((1507, 1), (1508, 0), (1509, 0)));
        Assert.Null(InovancePlcClient.TryPlanContiguousBatch());
    }

    [Fact]
    public async Task 进料有料标志_相邻偶地址一帧批量读_值映射与变化触发()
    {
        var (listener, port) = StartSlave();
        try
        {
            // MB3016→寄存器1508（手动进料位）/ MB3018→1509（进料带B）/ MB3020→1510（进料带A）
            Registers[1508] = 1;
            Registers[1509] = 0;
            Registers[1510] = 1;
            var errors = new FakeErrorCollector();
            var client = CreateClient(CreateOptions(port), errors);
            var states = new System.Collections.Concurrent.ConcurrentQueue<PlcFeedMaterialState?>();
            client.FeedMaterialChanged += (_, e) => states.Enqueue(e.State);
            using var cts = new CancellationTokenSource();
            var runTask = client.StartAsync(cts.Token);

            // 首读：三个相邻偶地址合并为一帧功能码 03（起始 1508、个数 3）；读到的值按「有料值 1」映射
            await WaitForAsync(errors, () => states.Count > 0, timeoutMs: 10000);
            Assert.NotNull(_lastReadRequest);
            Assert.Equal(0x03, _lastReadRequest![7]);
            Assert.Equal((ushort)1508, (ushort)((_lastReadRequest[8] << 8) | _lastReadRequest[9]));
            Assert.Equal((ushort)3, (ushort)((_lastReadRequest[10] << 8) | _lastReadRequest[11]));
            _ = Assert.Single(states);
            Assert.Equal(new PlcFeedMaterialState(ManualFeed: true, FeedBeltA: true, FeedBeltB: false), states.First());
            Assert.Equal(new PlcFeedMaterialState(true, true, false), client.Last);

            // 变化：进料带B（MB3018）无料→有料 → 新事件；数值不变期间不触发
            Registers[1509] = 1;
            await WaitForAsync(errors, () => states.Count == 2, timeoutMs: 10000);
            Assert.Equal(new PlcFeedMaterialState(true, true, true), states.Last());
            await Task.Delay(200);
            Assert.Equal(2, states.Count);
            Assert.DoesNotContain(errors.Collected, c => c.Code == ErrorCodes.PlcConnectFailed);

            cts.Cancel();
            await Task.WhenAny(runTask, Task.Delay(2000));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task 进料有料标志_读失败置未知_同一故障期只报一次4006_恢复后重新触发()
    {
        var (listener, port) = StartSlave();
        try
        {
            _failReadHolding = true; // 功能码 03 一律异常应答：进料标志持续读失败（心跳写线圈/状态读线圈不受影响）
            var errors = new FakeErrorCollector();
            var client = CreateClient(CreateOptions(port), errors);
            var states = new System.Collections.Concurrent.ConcurrentQueue<PlcFeedMaterialState?>();
            client.FeedMaterialChanged += (_, e) => states.Enqueue(e.State);
            using var cts = new CancellationTokenSource();
            var runTask = client.StartAsync(cts.Token);

            // 故障期：从未读到过（未知）→ 不触发事件；同一故障期只报一次 4006
            await WaitForAsync(errors, () => errors.Collected.Any(c => c.Code == ErrorCodes.PlcConnectFailed), timeoutMs: 10000);
            await Task.Delay(300); // 再经历多个失败周期
            Assert.Empty(states);
            Assert.Null(client.Last);
            Assert.Equal(1, errors.Collected.Count(c => c.Code == ErrorCodes.PlcConnectFailed));

            // 恢复：读到全 0 → 首个已知状态事件
            _failReadHolding = false;
            await WaitForAsync(errors, () => states.Count == 1, timeoutMs: 10000);
            Assert.Equal(new PlcFeedMaterialState(false, false, false), states.First());
            Assert.NotNull(client.Last);

            // 再次故障：已知 → 未知，触发 null 事件，新故障期再报一次 4006
            _failReadHolding = true;
            await WaitForAsync(errors, () => states.Count == 2, timeoutMs: 10000);
            Assert.Null(states.Last());
            Assert.Null(client.Last);
            await Task.Delay(300);
            Assert.Equal(2, errors.Collected.Count(c => c.Code == ErrorCodes.PlcConnectFailed));

            cts.Cancel();
            await Task.WhenAny(runTask, Task.Delay(2000));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task 连接成功_触发地址数据表CSV生成()
    {
        var (listener, port) = StartSlave();
        try
        {
            var errors = new FakeErrorCollector();
            var client = CreateClient(CreateOptions(port), errors);
            using var cts = new CancellationTokenSource();
            var runTask = client.StartAsync(cts.Token);

            // 连接成功后应在 logs/plc 下生成地址数据表（PlcAddressTable 设计约定；重连循环会重写，读取加 IO 重试）
            var csvPath = Path.Combine(AppContext.BaseDirectory, "logs", "plc", "地址数据表.csv");
            await WaitForAsync(errors, () => TryReadContaining(csvPath, "MX1000.0"));

            cts.Cancel();
            await Task.WhenAny(runTask, Task.Delay(2000));
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>取一帧功能码 06 请求的（寄存器地址, 值）。</summary>
    private static (int Address, ushort Value) ParseRegisterWrite(byte[] frame)
        => ((frame[8] << 8) | frame[9], (ushort)((frame[10] << 8) | frame[11]));

    [Fact]
    public async Task INT16写_偶数地址_整字写入单个寄存器且不触碰相邻寄存器()
    {
        // 现场 bug 回归：MB3002 写 0 旧实现把高字节写到下一寄存器，回读时取到相邻 MB3004 的值 2 → 512 ≠ 0 误报失败，
        // 且每轮把相邻寄存器清零。相邻寄存器 1502 预置 2，写 MB3002 后必须保持不变。
        var (client, listener, cts, runTask) = await StartConnectedClientAsync();
        try
        {
            Registers[1501] = 0x1234;
            Registers[1502] = 0x0002;

            await client.WriteInt16Async("MB3002", 0);

            var write = Assert.Single(RegisterWrites);
            Assert.Equal((1501, (ushort)0), ParseRegisterWrite(write));
            Assert.Equal((ushort)0, Registers[1501]);
            Assert.Equal((ushort)0x0002, Registers[1502]);
            Assert.Equal((short)0, await client.ReadInt16Async("MB3002"));

            // 高字节非零的值整字写入
            await client.WriteInt16Async("MB4000", unchecked((short)0xABCD));
            Assert.Equal((2000, (ushort)0xABCD), ParseRegisterWrite(RegisterWrites.Last()));
            Assert.Equal(unchecked((short)0xABCD), await client.ReadInt16Async("MB4000"));
        }
        finally
        {
            await StopClientAsync(listener, cts, runTask);
        }
    }

    [Fact]
    public async Task INT16写_奇数地址_跨寄存器读改写保留相邻字节()
    {
        var (client, listener, cts, runTask) = await StartConnectedClientAsync();
        try
        {
            // MB3001 = 寄存器 1500 的高字节；MB3002 = 寄存器 1501 的低字节
            Registers[1500] = 0x00AA;
            Registers[1501] = 0xBB00;

            await client.WriteInt16Async("MB3001", 5);

            Assert.Equal(2, RegisterWrites.Count);
            Assert.Equal((1500, (ushort)0x05AA), ParseRegisterWrite(RegisterWrites.ElementAt(0)));
            Assert.Equal((1501, (ushort)0xBB00), ParseRegisterWrite(RegisterWrites.ElementAt(1)));
            Assert.Equal((short)5, await client.ReadInt16Async("MB3001"));

            // 高字节非零：MB3001 低字节 0x34、MB3002 高字节 0x12，寄存器内相邻字节保留
            await client.WriteInt16Async("MB3001", 0x1234);
            Assert.Equal((1500, (ushort)0x34AA), ParseRegisterWrite(RegisterWrites.ElementAt(2)));
            Assert.Equal((1501, (ushort)0xBB12), ParseRegisterWrite(RegisterWrites.ElementAt(3)));
            Assert.Equal((short)0x1234, await client.ReadInt16Async("MB3001"));
        }
        finally
        {
            await StopClientAsync(listener, cts, runTask);
        }
    }

    [Fact]
    public async Task INT16写_回读不一致_抛异常且消息含回读值()
    {
        var (client, listener, cts, runTask) = await StartConnectedClientAsync();
        try
        {
            // 寄存器 1501（MB3002）被“PLC 程序”驱动为 2：上位机写入被忽略，回读 2 ≠ 7
            Registers[1501] = 2;
            ForcedRegisters[1501] = 1;

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.WriteInt16Async("MB3002", 7));

            Assert.Contains("MB3002", ex.Message);
            Assert.Contains("回读为 2", ex.Message);
            Assert.Single(RegisterWrites);
        }
        finally
        {
            await StopClientAsync(listener, cts, runTask);
        }
    }

    /// <summary>安全读取文件内容并判断包含目标文本（读期间可能被重连循环重写，IO 冲突按未命中重试）。</summary>
    private static bool TryReadContaining(string path, string expected)
    {
        try
        {
            return File.Exists(path) && File.ReadAllText(path).Contains(expected);
        }
        catch (IOException)
        {
            return false;
        }
    }
}
