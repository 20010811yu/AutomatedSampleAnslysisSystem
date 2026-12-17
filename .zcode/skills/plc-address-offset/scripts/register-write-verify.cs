//:sdk Microsoft.NET.Sdk
// 保持寄存器写入测试（功能码 06 写单字 + 03 回读）：向指定寄存器写入 INT 值并回读验证，
// 随后全空间扫描保持寄存器，找出值实际出现在哪些协议地址（定位字区映射/半字错位）。
// 用法：dotnet run --file register-write-verify.cs -- [--reg 4000] [--value 100]
using System;
using System.Collections.Generic;
using System.Net.Sockets;

var host = "192.168.1.11";
int port = 502, unit = 1, reg = 4000, value = 100;
for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--host") host = args[i + 1];
    if (args[i] == "--port") port = int.Parse(args[i + 1]);
    if (args[i] == "--unit") unit = int.Parse(args[i + 1]);
    if (args[i] == "--reg") reg = int.Parse(args[i + 1]);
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
    if (rest[0] >= 0x80) throw new InvalidOperationException($"从站异常码 0x{rest[1]:X2}");
    return rest;
}

int ReadRegister(int addr)
{
    var resp = Transact(new byte[] { 0, 0, 0, 0, 0, 6, (byte)unit, 0x03, (byte)(addr >> 8), (byte)(addr & 0xFF), 0, 1 });
    return (resp[2] << 8) | resp[3];
}

void WriteRegister(int addr, int v)
{
    Transact(new byte[] { 0, 0, 0, 0, 0, 6, (byte)unit, 0x06, (byte)(addr >> 8), (byte)(addr & 0xFF), (byte)(v >> 8), (byte)(v & 0xFF) });
}

Console.WriteLine($"写入前 寄存器 {reg} = {ReadRegister(reg)}（相邻：{reg - 1}={ReadRegister(reg - 1)}, {reg + 1}={ReadRegister(reg + 1)}）");

WriteRegister(reg, value);
var back = ReadRegister(reg);
Console.WriteLine($"写 {value} 后回读 {reg} = {back} → {(back == value ? "一致 ✓" : "不一致 ✗")}");

// 全空间扫描：找出值等于写入值的所有寄存器（含回读地址），观察是否落在别的区/错位
Console.WriteLine("全空间扫描保持寄存器（找值出现位置）…");
var matches = new List<int>();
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
            if (v == value) matches.Add(start + i);
        }
    }
    catch (Exception ex)
    {
        // 单块失败（如该区间不支持 0x03）：跳过该块继续
        Console.WriteLine($"[skip] 区间 {start}..{start + count - 1} 读取失败：{ex.Message}");
    }
}

Console.WriteLine($"值 {value} 出现在 {matches.Count} 个协议地址：{string.Join(", ", matches.GetRange(0, Math.Min(matches.Count, 30)))}{(matches.Count > 30 ? " …" : string.Empty)}");
Console.WriteLine($"目标寄存器 {reg} 的字区偏移推定：{reg} 实际落在 {reg}（若 AutoShop 监视的 MB4000 处也显示 100，则映射为 1:1）");
