//:sdk Microsoft.NET.Sdk
// 只读扫描：全空间保持寄存器（FC03）搜索等于指定值的协议地址。
// 用法：dotnet run --file register-sweep-value.cs -- --value 50 [--host ... --port 502 --unit 1]
using System;
using System.Collections.Generic;
using System.Net.Sockets;

var host = "192.168.1.11";
int port = 502, unit = 1, value = 50;
for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--host") host = args[i + 1];
    if (args[i] == "--port") port = int.Parse(args[i + 1]);
    if (args[i] == "--unit") unit = int.Parse(args[i + 1]);
    if (args[i] == "--value") value = int.Parse(args[i + 1]);
}

using var client = new TcpClient(host, port);
client.ReceiveTimeout = client.SendTimeout = 2000;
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

Console.WriteLine($"全空间扫描保持寄存器，查找值 = {value} …");
var matches = new List<(int Addr, int V)>();
for (var start = 0; start < 65536; start += 100)
{
    var count = Math.Min(100, 65536 - start);
    try
    {
        var resp = Transact(new byte[] { 0, 0, 0, 0, 0, 6, (byte)unit, 0x03, (byte)(start >> 8), (byte)(start & 0xFF), (byte)(count >> 8), (byte)(count & 0xFF) });
        if (resp.Length < 3) continue;
        var byteCount = resp[1];
        for (var i = 0; i < count && (i + 1) * 2 <= byteCount; i++)
        {
            var v = (resp[2 + i * 2] << 8) | resp[3 + i * 2];
            if (v == value) matches.Add((start + i, v));
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[skip] 区间 {start}..{start + count - 1}：{ex.Message}");
    }
}

if (matches.Count == 0)
{
    Console.WriteLine($"未找到值为 {value} 的寄存器。");
}
else
{
    Console.WriteLine($"值 {value} 出现在 {matches.Count} 个协议地址：");
    foreach (var (addr, v) in matches.GetRange(0, Math.Min(matches.Count, 40)))
    {
        Console.WriteLine($"  协议地址 {addr} = {v}  （相对 4000 偏移 {addr - 4000}）");
    }
    if (matches.Count > 40) Console.WriteLine($"  … 其余 {matches.Count - 40} 个省略");
}
