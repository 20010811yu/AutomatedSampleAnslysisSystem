//:sdk Microsoft.NET.Sdk
// 只读翻转检查：监测指定线圈在采样期内是否按节拍翻转（验证宿主心跳是否落在 MX1000.0=24000）。
// 用法：dotnet run --file coil-flip-check.cs -- --coil 24000 --seconds 8
using System;
using System.Net.Sockets;

var host = "192.168.1.11";
int port = 502, unit = 1, coil = 24000, seconds = 8;
for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--host") host = args[i + 1];
    if (args[i] == "--port") port = int.Parse(args[i + 1]);
    if (args[i] == "--unit") unit = int.Parse(args[i + 1]);
    if (args[i] == "--coil") coil = int.Parse(args[i + 1]);
    if (args[i] == "--seconds") seconds = int.Parse(args[i + 1]);
}

using var client = new TcpClient(host, port);
client.ReceiveTimeout = client.SendTimeout = 2000;
var stream = client.GetStream();
ushort tid = 0;

bool ReadCoil()
{
    tid++;
    var req = new byte[] { (byte)(tid >> 8), (byte)tid, 0, 0, 0, 6, (byte)unit, 0x01, (byte)(coil >> 8), (byte)(coil & 0xFF), 0, 1 };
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
    return (rest[2] & 1) != 0;
}

var changes = 0;
bool? prev = null;
var deadline = DateTime.UtcNow.AddSeconds(seconds);
var values = new List<string>();
while (DateTime.UtcNow < deadline)
{
    var v = ReadCoil();
    if (prev is { } p && p != v) changes++;
    prev = v;
    values.Add(v ? "1" : "0");
    Thread.Sleep(300);
}
Console.WriteLine($"线圈 {coil} 采样序列：{string.Join(string.Empty, values)}");
Console.WriteLine($"翻转 {changes} 次 → {(changes >= 2 ? "有心跳节拍翻转，偏移生效" : "无翻转（心跳未落到该地址）")}");
