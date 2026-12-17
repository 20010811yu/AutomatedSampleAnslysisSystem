//:sdk Microsoft.NET.Sdk
// 全字空间只读扫描 + 差分：定位目标字软元件的真实保持寄存器地址。
// 用法：dotnet run --file word-diff-scan.cs -- --seconds 100 [--host ... --port 502 --unit 1]
// 操作：程序运行期间在 AutoShop 改变目标字/位软元件（如 MX5000.0 置 1 再置 0），
//       输出所有值发生变化的协议字地址（旧值→新值）。只读（功能码 0x03），不写任何数据。
using System;
using System.Collections.Generic;
using System.Net.Sockets;

var host = "192.168.1.11";
int port = 502, unit = 1, seconds = 100;
for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--host") host = args[i + 1];
    if (args[i] == "--port") port = int.Parse(args[i + 1]);
    if (args[i] == "--unit") unit = int.Parse(args[i + 1]);
    if (args[i] == "--seconds") seconds = int.Parse(args[i + 1]);
}

const int Chunk = 100; // FC03 单次上限 125，取 100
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
    if (rest[0] >= 0x80) return Array.Empty<byte>();
    return rest;
}

Dictionary<int, int> Sweep()
{
    var snap = new Dictionary<int, int>();
    for (var start = 0; start < 65536; start += Chunk)
    {
        var count = Math.Min(Chunk, 65536 - start);
        var resp = Transact(new byte[] { 0, 0, 0, 0, 0, 6, (byte)unit, 0x03, (byte)(start >> 8), (byte)(start & 0xFF), (byte)(count >> 8), (byte)(count & 0xFF) });
        if (resp.Length < 3) continue;
        var byteCount = resp[1];
        for (var i = 0; (i + 1) * 2 <= byteCount && i < count; i++)
        {
            snap[start + i] = (resp[2 + i * 2] << 8) | resp[3 + i * 2];
        }
    }
    return snap;
}

Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 开始全字空间扫描（每轮数秒），共 {seconds} 秒。");
Console.WriteLine(">>> 请现在在 AutoShop 改变目标软元件值（置 1→等几秒→置 0）。<<<");

var baseline = Sweep();
Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 基线完成（{baseline.Count} 字）。开始差分监测…");

var reported = new HashSet<int>();
var deadline = DateTime.UtcNow.AddSeconds(seconds);
while (DateTime.UtcNow < deadline)
{
    var current = Sweep();
    foreach (var (addr, value) in current)
    {
        if (baseline.TryGetValue(addr, out var old) && old != value && reported.Add(addr))
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 变化：字 {addr}  {old} → {value}（0x{old:X4}→0x{value:X4}）");
        }
        baseline[addr] = value;
    }
}

Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 扫描结束，共 {reported.Count} 个字发生变化。");
