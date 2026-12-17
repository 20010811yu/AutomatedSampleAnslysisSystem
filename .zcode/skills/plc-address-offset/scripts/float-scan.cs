//:sdk Microsoft.NET.Sdk
// 读指定寄存器 + 全空间扫描 REAL(float, 32 位)值：定位浮点量实际占用的协议字地址。
// 兼容两种字序：ABCD（大端）与 CDAB（字交换，组态软件常见）。
// 用法：dotnet run --file float-scan.cs -- --target 123.45678 [--first 500] [--host ... --port 502 --unit 1]
using System;
using System.Collections.Generic;
using System.Net.Sockets;

var host = "192.168.1.11";
int port = 502, unit = 1, first = 500;
float target = 123.45678f;
for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--host") host = args[i + 1];
    if (args[i] == "--port") port = int.Parse(args[i + 1]);
    if (args[i] == "--unit") unit = int.Parse(args[i + 1]);
    if (args[i] == "--first") first = int.Parse(args[i + 1]);
    if (args[i] == "--target") target = float.Parse(args[i + 1]);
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
    if (rest[0] >= 0x80) throw new InvalidOperationException($"从站异常码 0x{rest[1]:X2}");
    return rest;
}

// 先直接读 MW500
try
{
    var resp = Transact(new byte[] { 0, 0, 0, 0, 0, 6, (byte)unit, 0x03, (byte)(first >> 8), (byte)(first & 0xFF), 0, 1 });
    var v = (resp[2] << 8) | resp[3];
    Console.WriteLine($"寄存器 {first} 原始字值 = {v} (0x{v:X4})；相邻 {first - 1}={ReadReg(first - 1)}，{first + 1}={ReadReg(first + 1)}");
}
catch (Exception ex)
{
    Console.WriteLine($"直接读寄存器 {first} 失败：{ex.Message}（进入全空间浮点扫描）");
}

int ReadReg(int addr)
{
    var resp = Transact(new byte[] { 0, 0, 0, 0, 0, 6, (byte)unit, 0x03, (byte)(addr >> 8), (byte)(addr & 0xFF), 0, 1 });
    return (resp[2] << 8) | resp[3];
}

// 全空间读字（FC03，100/块），组合相邻两字成 float 匹配目标值
var words = new Dictionary<int, int>();
for (var start = 0; start < 65536; start += 100)
{
    var count = Math.Min(100, 65536 - start);
    try
    {
        var resp = Transact(new byte[] { 0, 0, 0, 0, 0, 6, (byte)unit, 0x03, (byte)(start >> 8), (byte)(start & 0xFF), (byte)(count >> 8), (byte)(count & 0xFF) });
        if (resp.Length < 3) continue;
        var byteCount = resp[1];
        for (var i = 0; (i + 1) * 2 <= byteCount && i < count; i++)
        {
            words[start + i] = (resp[2 + i * 2] << 8) | resp[3 + i * 2];
        }
    }
    catch (Exception)
    {
        // 该块不支持 FC03（如落在位区映射外）：跳过
    }
}
Console.WriteLine($"全空间读取完成，共 {words.Count} 个字。");

float AsFloat(int hi, int lo, bool wordSwap)
{
    var b = new byte[4];
    if (!wordSwap)
    {
        b[0] = (byte)(hi >> 8); b[1] = (byte)(hi & 0xFF); b[2] = (byte)(lo >> 8); b[3] = (byte)(lo & 0xFF);
    }
    else
    {
        // CDAB：低字在前
        b[0] = (byte)(lo >> 8); b[1] = (byte)(lo & 0xFF); b[2] = (byte)(hi >> 8); b[3] = (byte)(hi & 0xFF);
    }
    return BitConverter.ToSingle(b, 0);
}

var hits = new List<(int Addr, string Mode, float F)>();
foreach (var addr in words.Keys)
{
    if (!words.TryGetValue(addr, out var hi) || !words.TryGetValue(addr + 1, out var lo)) continue;
    var fAbcd = AsFloat(hi, lo, wordSwap: false);
    if (Math.Abs(fAbcd - target) < Math.Max(0.001f, Math.Abs(target) * 1e-4f))
    {
        hits.Add((addr, "ABCD（大端，低字在后）", fAbcd));
        continue;
    }
    var fCdab = AsFloat(hi, lo, wordSwap: true);
    if (Math.Abs(fCdab - target) < Math.Max(0.001f, Math.Abs(target) * 1e-4f))
    {
        hits.Add((addr, "CDAB（字交换，低字在前）", fCdab));
    }
}

if (hits.Count == 0)
{
    Console.WriteLine($"未在任何相邻字对中找到 ≈{target} 的浮点值。");
}
else
{
    Console.WriteLine($"目标值 {target} 命中 {hits.Count} 处：");
    foreach (var (addr, mode, f) in hits)
    {
        Console.WriteLine($"  字地址 {addr}..{addr + 1}：{mode}，值 = {f}");
    }
}
