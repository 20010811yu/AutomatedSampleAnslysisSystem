//:sdk Microsoft.NET.Sdk
// 验证：MB3000 的 LREAL 存储规则 = 协议字 1500..1503（MB 地址÷2 起 4 个字），低字在前（MSW 在最后）。
using System;
using System.Net.Sockets;

var host = "192.168.1.11";
int port = 502, unit = 1;
using var client = new TcpClient(host, port);
client.ReceiveTimeout = client.SendTimeout = 2000;
var stream = client.GetStream();
ushort tid = 0;

byte[] T(byte[] req)
{
    tid++;
    req[0] = (byte)(tid >> 8);
    req[1] = (byte)tid;
    stream.Write(req, 0, req.Length);
    var h = new byte[7];
    int r = 0;
    while (r < 7) { var g = stream.Read(h, r, 7 - r); if (g <= 0) throw new IOException("closed"); r += g; }
    var len = (h[4] << 8) | h[5];
    var rest = new byte[len - 1];
    r = 0;
    while (r < rest.Length) { var g = stream.Read(rest, r, rest.Length - r); if (g <= 0) throw new IOException("closed"); r += g; }
    if (rest[0] >= 0x80) throw new InvalidOperationException($"ex 0x{rest[1]:X2}");
    return rest;
}

// 读协议字 1500..1503
var resp = T(new byte[] { 0, 0, 0, 0, 0, 6, (byte)unit, 0x03, 0x05, 0xDC, 0, 4 });
var w = new int[4];
for (var i = 0; i < 4; i++) w[i] = (resp[2 + i * 2] << 8) | resp[3 + i * 2];

// 低字在前 → 大端字节序 = 字序反转后逐字拼
var be = new byte[8];
for (var i = 0; i < 4; i++)
{
    be[i * 2] = (byte)(w[3 - i] >> 8);
    be[i * 2 + 1] = (byte)(w[3 - i] & 0xFF);
}
// BitConverter 小端机器：把大端字节序反转成小端再转 double
Array.Reverse(be);
var value = BitConverter.ToDouble(be, 0);
Console.WriteLine($"MB3000..3007（协议字 1500..1503，低字在前）按 LREAL 解释 = {value:R}");
Console.WriteLine(value is > 123.45677 and < 123.45679 ? "→ 与 123.45678 一致 ✓ 映射规则确认" : "→ 不一致 ✗");
