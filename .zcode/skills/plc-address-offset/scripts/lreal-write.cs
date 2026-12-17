//:sdk Microsoft.NET.Sdk
// 向 MB 地址写 LREAL（64 位，8 字节 = 4 个协议字，低字在前）：FC10 写 + FC03 回读验证。
// 用法：dotnet run --file lreal-write.cs -- --mb 3000 --value 987.654321 [--host ... --port 502 --unit 1]
using System;
using System.Net.Sockets;

var host = "192.168.1.11";
int port = 502, unit = 1, mb = 3000;
double value = 987.654321;
for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--host") host = args[i + 1];
    if (args[i] == "--port") port = int.Parse(args[i + 1]);
    if (args[i] == "--unit") unit = int.Parse(args[i + 1]);
    if (args[i] == "--mb") mb = int.Parse(args[i + 1]);
    if (args[i] == "--value") value = double.Parse(args[i + 1]);
}

var baseReg = mb / 2; // MB 字节地址 ÷2 → 协议字地址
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
    var h = new byte[7];
    int r = 0;
    while (r < 7) { var g = stream.Read(h, r, 7 - r); if (g <= 0) throw new IOException("closed"); r += g; }
    var len = (h[4] << 8) | h[5];
    var rest = new byte[len - 1];
    r = 0;
    while (r < rest.Length) { var g = stream.Read(rest, r, rest.Length - r); if (g <= 0) throw new IOException("closed"); r += g; }
    if (rest[0] >= 0x80) throw new InvalidOperationException($"从站异常码 0x{rest[1]:X2}");
    return rest;
}

int ReadWord(int addr)
{
    var resp = Transact(new byte[] { 0, 0, 0, 0, 0, 6, (byte)unit, 0x03, (byte)(addr >> 8), (byte)(addr & 0xFF), 0, 1 });
    return (resp[2] << 8) | resp[3];
}

// LREAL 的 8 字节（BitConverter 小端序 = 低字节在前）→ 每字 = 低字节|高字节<<8，低字在前
var le = BitConverter.GetBytes(value);
var words = new int[4];
for (var i = 0; i < 4; i++)
{
    words[i] = le[i * 2] | (le[i * 2 + 1] << 8);
}

// 写入前当前值
var oldLe = new byte[8];
for (var i = 0; i < 4; i++)
{
    var cur = ReadWord(baseReg + i);
    oldLe[i * 2] = (byte)(cur & 0xFF);
    oldLe[i * 2 + 1] = (byte)(cur >> 8);
}
Console.WriteLine($"写入前 MB{mb} = {BitConverter.ToDouble(oldLe, 0):R}");

// FC10 写 4 个寄存器（请求总长：unit+fc+起始2+数量2+字节数1+数据8 = 15）
var req = new byte[21];
req[7] = 0x10;
req[8] = (byte)(baseReg >> 8); req[9] = (byte)(baseReg & 0xFF);
req[10] = 0; req[11] = 4;
req[12] = 8;
for (var i = 0; i < 4; i++)
{
    req[13 + i * 2] = (byte)(words[i] >> 8);
    req[14 + i * 2] = (byte)(words[i] & 0xFF);
}
req[5] = 15;
Transact(req);

// 回读验证
var readLe = new byte[8];
for (var i = 0; i < 4; i++)
{
    var cur = ReadWord(baseReg + i);
    readLe[i * 2] = (byte)(cur & 0xFF);
    readLe[i * 2 + 1] = (byte)(cur >> 8);
}
var readBack = BitConverter.ToDouble(readLe, 0);
Console.WriteLine($"写 {value:R} 后回读 MB{mb} = {readBack:R} → {(Math.Abs(readBack - value) < 1e-9 ? "一致 ✓" : "不一致 ✗")}");
