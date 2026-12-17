//:sdk Microsoft.NET.Sdk
// 字寄存器位写入测试（读-改-写）：向指定字地址的指定位写 1/0，保护同字其他位。
// 用法：dotnet run --file word-bit-write-verify.cs -- --reg 5000 --bit 0 --value 1
using System;
using System.Net.Sockets;

var host = "192.168.1.11";
int port = 502, unit = 1, reg = 5000, bit = 0, value = 1;
for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--host") host = args[i + 1];
    if (args[i] == "--port") port = int.Parse(args[i + 1]);
    if (args[i] == "--unit") unit = int.Parse(args[i + 1]);
    if (args[i] == "--reg") reg = int.Parse(args[i + 1]);
    if (args[i] == "--bit") bit = int.Parse(args[i + 1]);
    if (args[i] == "--value") value = value switch { _ => int.Parse(args[i + 1]) != 0 ? 1 : 0 };
}

if (reg is < 0 or > 65535 || bit is < 0 or > 15)
{
    Console.Error.WriteLine($"参数越界：reg={reg}（0..65535），bit={bit}（0..15），拒绝执行");
    return 1;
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

int ReadWord(int addr)
{
    var resp = Transact(new byte[] { 0, 0, 0, 0, 0, 6, (byte)unit, 0x03, (byte)(addr >> 8), (byte)(addr & 0xFF), 0, 1 });
    return (resp[2] << 8) | resp[3];
}

void WriteWord(int addr, int v)
{
    Transact(new byte[] { 0, 0, 0, 0, 0, 6, (byte)unit, 0x06, (byte)(addr >> 8), (byte)(addr & 0xFF), (byte)(v >> 8), (byte)(v & 0xFF) });
}

var before = ReadWord(reg);
var mask = 1 << bit;
var target = value != 0 ? (before | mask) : (before & ~mask);
Console.WriteLine($"写入前 字 {reg} = {before}（0x{before:X4}），位 {bit} = {((before >> bit) & 1)}");

WriteWord(reg, target);
var back = ReadWord(reg);
var actualBit = (back >> bit) & 1;
Console.WriteLine($"写位 {bit}={value} 后回读 字 {reg} = {back}（0x{back:X4}），位 {bit} = {actualBit} → {(actualBit == value ? "成功 ✓" : "未生效 ✗（可能被程序覆盖或地址不符）")}");
