//:sdk Microsoft.NET.Sdk
// MX200.6 写入保持性验证探针：写 1 → 回读 → 2 秒后再回读（检查是否被 PLC 程序扫描覆盖）→ 写 0 恢复。
// 仅操作相机灯控制位 MX200.6（协议地址 3206），不碰其他任何地址。
// 用法：dotnet run --file coil-write-verify.cs -- [--host 192.168.1.11] [--off-only]
using System;
using System.Net.Sockets;

var host = "192.168.1.11";
int port = 502, unit = 1;
int coil = 3206; // 默认 MX200.6（偏移0 时的协议地址）；可用 --coil 覆盖
if (coil is < 0 or > 65535)
{
    // 16 位协议地址越界保护：超限地址会被 (byte) 截断写到错误位（危险），直接拒绝
    Console.Error.WriteLine($"协议地址 {coil} 超出 0..65535（Modbus FC01/05 地址字段 16 位），拒绝执行");
    Environment.Exit(1);
}
var offOnly = Array.IndexOf(args, "--off-only") >= 0;
var noRestore = Array.IndexOf(args, "--no-restore") >= 0;
for (var j = 0; j < args.Length - 1; j++) { if (args[j] == "--coil") coil = int.Parse(args[j + 1]); }
for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--host") host = args[i + 1];
    if (args[i] == "--port") port = int.Parse(args[i + 1]);
    if (args[i] == "--unit") unit = int.Parse(args[i + 1]);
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

bool ReadCoil()
{
    var resp = Transact(new byte[] { 0, 0, 0, 0, 0, 6, (byte)unit, 0x01, (byte)(coil >> 8), (byte)(coil & 0xFF), 0, 1 });
    return (resp[2] & 1) != 0;
}

void WriteCoil(bool v)
{
    Transact(new byte[] { 0, 0, 0, 0, 0, 6, (byte)unit, 0x05, (byte)(coil >> 8), (byte)(coil & 0xFF), 0, (byte)(v ? 0xFF : 0x00) });
}

var before = ReadCoil();
Console.WriteLine($"写入前 MX200.6 = {(before ? 1 : 0)}");

if (!offOnly)
{
    WriteCoil(true);
    Console.WriteLine($"写 1 后立即回读：{(ReadCoil() ? 1 : 0)}");
    Thread.Sleep(2000);
    Console.WriteLine($"2 秒后回读（检查是否被程序覆盖）：{(ReadCoil() ? 1 : 0)}");
    Console.WriteLine("灯亮了吗？（若回读=1 但灯不亮，问题在接线/PLC 程序对该位的处理）");
    if (!noRestore) WriteCoil(false); // --no-restore：保持写入值不回零
}

Console.WriteLine($"写 0 恢复后回读：{(ReadCoil() ? 1 : 0)}");
