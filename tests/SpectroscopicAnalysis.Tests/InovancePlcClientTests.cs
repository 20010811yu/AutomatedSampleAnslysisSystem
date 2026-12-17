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

    /// <summary>读线圈应答返回的数据字节（测试用例控制 MX1000.1 值）。</summary>
    private byte _readCoilData = 0x01;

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
                    byte[] response;
                if (funcCode == 0x05) // 写单线圈：应答 PDU=功能码+地址(2)+值(2)
                {
                    response = [0x05, buffer[8], buffer[9], buffer[10], buffer[11]];
                }
                else if (funcCode == 0x01) // 读线圈：应答 PDU=功能码+字节数+数据
                {
                    response = [0x01, 0x01, _readCoilData];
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

        cts.Cancel();
        await Task.WhenAny(runTask, Task.Delay(2000));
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
