//:sdk Microsoft.NET.Sdk
// 全线圈空间只读扫描 + 差分：定位目标软元件的真实 Modbus 协议地址。
// 用法：dotnet run --file evo-mapping-scan.cs -- --seconds 120 [--host ... --port 502 --unit 1]
// 操作：程序运行期间，在 AutoShop 监视表中手动改变目标软元件（如 MX200.6 置 1 再置 0），
//       扫描结束时输出所有发生变化的协议地址（时间 + 旧值→新值）。只读（功能码 0x01），不写任何数据。
using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Text;

var host = "192.168.1.11";
int port = 502, unit = 1, seconds = 120;
for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--host") host = args[i + 1];
    if (args[i] == "--port") port = int.Parse(args[i + 1]);
    if (args[i] == "--unit") unit = int.Parse(args[i + 1]);
    if (args[i] == "--seconds") seconds = int.Parse(args[i + 1]);
}

const int Chunk = 100; // FC03 单次上限 125，取 100 稳妥
using var client = new TcpClient(host, port);
client.ReceiveTimeout = client.SendTimeout = 1000;
var stream = client.GetStream();
ushort tid = 0;

byte[] Transact(byte[] req)
{
    tid++;
    req[0] = (byte)(tid >> 8);
    req[1] = (byte)tid;
    stream.Write(req, 0, req.Length);
    var head = new byte[7];
    var read = 0;
    while (read < 7)
    {
        var g = stream.Read(head, read, 7 - read);
        if (g <= 0) throw new IOException("连接关闭");
        read += g;
    }
    var len = (head[4] << 8) | head[5];
    var rest = new byte[len - 1];
    read = 0;
    while (read < rest.Length)
    {
        var g = stream.Read(rest, read, rest.Length - read);
        if (g <= 0) throw new IOException("连接关闭");
        read += g;
    }
    if (rest[0] >= 0x80) return Array.Empty<byte>(); // 该块非法（如超出从站地址范围）：跳过
    return rest;
}

// 全空间一轮扫描：返回 addr→value（失败的块跳过）
Dictionary<int, bool> Sweep()
{
    var snap = new Dictionary<int, bool>();
    for (var start = 0; start < 65536; start += Chunk)
    {
        var count = Math.Min(Chunk, 65536 - start);
        var resp = Transact(new byte[] { 0, 0, 0, 0, 0, 6, (byte)unit, 0x01, (byte)(start >> 8), (byte)(start & 0xFF), (byte)(count >> 8), (byte)(count & 0xFF) });
        if (resp.Length < 2) continue;
        var byteCount = resp[1];
        for (var i = 0; i < count && i / 8 < byteCount; i++)
        {
            snap[start + i] = (resp[2 + i / 8] & (1 << (i % 8))) != 0;
        }
    }
    return snap;
}

Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 开始全空间线圈扫描（每轮数秒），共 {seconds} 秒。");
Console.WriteLine(">>> 请现在在 AutoShop 监视表中把 MX200.6 手动置 1，等待约 10 秒，再置回 0。<<<");

var baseline = Sweep();
Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 基线扫描完成（{baseline.Count} 点）。开始差分监测…");

var reported = new HashSet<int>();
var deadline = DateTime.UtcNow.AddSeconds(seconds);
while (DateTime.UtcNow < deadline)
{
    var current = Sweep();
    foreach (var (addr, value) in current)
    {
        if (baseline.TryGetValue(addr, out var old) && old != value && reported.Add(addr))
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 变化：线圈 {addr}  {(old ? 1 : 0)} → {(value ? 1 : 0)}   (相对 3206 偏移 {addr - 3206}；相对 11206 偏移 {addr - 11206})");
        }
        baseline[addr] = value;
    }
}

Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 扫描结束。共 {reported.Count} 个地址发生变化。");
Console.WriteLine("若上面列出的变化地址就是你操作 MX200.6 的时刻，该地址即 MX200.6 的真实协议地址。");
