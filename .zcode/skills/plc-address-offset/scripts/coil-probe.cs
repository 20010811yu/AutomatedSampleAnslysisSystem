//:sdk Microsoft.NET.Sdk
// Modbus TCP 线圈只读扫描探针：定位汇川 MX 区→Modbus 线圈区真实映射（地址偏移）。
// 用法：dotnet run --file coil-probe.cs -- --host 192.168.1.11 --port 502 --unit 1 --seconds 12
// 原理：宿主程序运行中心跳位每 1s 翻转一次，扫描候选地址窗口内所有线圈随时间的值变化；
//       周期性翻转且节奏≈心跳周期的线圈即心跳位(MX1000.0→理论地址 16000)真实落点，
//       其与 16000 的差即真实地址偏移。只读（功能码 0x01），不写任何 PLC 数据。
using System;
using System.Collections.Generic;
using System.Net.Sockets;

var host = "192.168.1.11";
int port = 502, unit = 1, seconds = 12;
for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--host") host = args[i + 1];
    if (args[i] == "--port") port = int.Parse(args[i + 1]);
    if (args[i] == "--unit") unit = int.Parse(args[i + 1]);
    if (args[i] == "--seconds") seconds = int.Parse(args[i + 1]);
}

// 候选窗口（0 基线圈协议地址，起+数量）：理论映射 16000±8、MX200 字附近、1:1 映射候选、M/MX 区起点候选
var windows = new (int Start, int Count)[]
{
    (15992, 17),  // MX1000.0 理论 16000 ±8（覆盖经验偏移 ±2）
    (3198, 17),   // MX200.6 理论 3206 ±8
    (195, 15),    // 1:1 映射候选（200.6 附近）
    (7998, 17),   // M 区尾/MX 区起点候选
};

using var client = new TcpClient(host, port);
client.ReceiveTimeout = client.SendTimeout = 2000;
var stream = client.GetStream();
ushort tid = 0;

bool[] ReadCoils(int start, int count)
{
    tid++;
    var req = new byte[]
    {
        (byte)(tid >> 8), (byte)tid, 0, 0, 0, 6, (byte)unit, 0x01,
        (byte)(start >> 8), (byte)start, (byte)(count >> 8), (byte)count,
    };
    stream.Write(req, 0, req.Length);

    var mbap = ReadExact(7); // tid(2)+pid(2)+len(2)+unit(1)+fc(1)+byteCount(1)？MBAP=6字节头+unit
    // MBAP: tid(2) pid(2) len(2) → len 从 unitId 起计数；已读 7 = 头 6 + unit 1
    if (mbap[0] != (byte)(tid >> 8) || mbap[1] != (byte)tid)
    {
        throw new InvalidOperationException("事务 ID 不匹配");
    }

    var len = (mbap[4] << 8) | mbap[5];
    var restLen = len - 1 - 7 + 7; // len 含 unit(1)+fc(1)+byteCount(1)+data(n)：unit 已读，剩 len-1
    var rest = ReadExact(len - 1); // fc + byteCount + data
    if (rest[0] == 0x01)
    {
        var byteCount = rest[1];
        var coils = new bool[count];
        for (var i = 0; i < count; i++)
        {
            coils[i] = (rest[2 + i / 8] & (1 << (i % 8))) != 0;
        }
        return coils;
    }
    if (rest[0] == 0x81)
    {
        throw new InvalidOperationException($"从站异常码 {rest[1]}（读线圈 {start}..{start + count - 1}）");
    }
    throw new InvalidOperationException($"意外功能码 0x{rest[0]:X2}");
}

byte[] ReadExact(int n)
{
    var buf = new byte[n];
    var read = 0;
    while (read < n)
    {
        var got = stream.Read(buf, read, n - read);
        if (got <= 0) throw new IOException("连接关闭");
        read += got;
    }
    return buf;
}

// 每个窗口：周期采样，记录每个线圈翻转次数与最后变化时间
var samples = new List<Dictionary<int, bool>>();
var deadline = DateTime.UtcNow.AddSeconds(seconds);
while (DateTime.UtcNow < deadline)
{
    var snap = new Dictionary<int, bool>();
    foreach (var (start, count) in windows)
    {
        try
        {
            var coils = ReadCoils(start, count);
            for (var i = 0; i < count; i++) snap[start + i] = coils[i];
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[warn] 窗口 {start}..{start + count - 1} 读取失败：{ex.Message}");
        }
    }
    samples.Add(snap);
    Thread.Sleep(250);
}

Console.WriteLine($"采样 {samples.Count} 次，逐窗口分析相邻采样间的翻转：");
foreach (var (start, count) in windows)
{
    Console.WriteLine($"-- 窗口 {start}..{start + count - 1} --");
    for (var addr = start; addr < start + count; addr++)
    {
        var changes = 0;
        bool? prev = null;
        foreach (var s in samples)
        {
            if (!s.TryGetValue(addr, out var v)) continue;
            if (prev is { } p && p != v) changes++;
            prev = v;
        }
        if (changes >= 2)
        {
            Console.WriteLine($"  线圈 {addr}：翻转 {changes} 次 → 候选心跳位；相对 16000 偏移 {addr - 16000}");
        }
    }
}
Console.WriteLine("完成。翻转节奏≈心跳周期(1s)的线圈即 MX1000.0 真实落点，其偏移即真实地址偏移。");
