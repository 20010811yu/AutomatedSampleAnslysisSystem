//:sdk Microsoft.NET.Sdk
// MB 单字节地址的 INT16 读写测试（奇地址跨字场景）：
// INT16 @ MB3001 = 字节 3001(低) + 字节 3002(高)；字节 3001 在协议字 1500 高字节，字节 3002 在协议字 1501 低字节。
// 读取 → 显示 → 写入 1（读-改-写，不破坏同字内相邻字节）→ 回读验证。
// 用法：dotnet run --file mb-byte-int.cs -- --mb 3001 --value 1 [--host ... --port 502 --unit 1]
using System;
using System.Net.Sockets;

var host = "192.168.1.11";
int port = 502, unit = 1, mb = 3001, value = 1;
for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--host") host = args[i + 1];
    if (args[i] == "--port") port = int.Parse(args[i + 1]);
    if (args[i] == "--unit") unit = int.Parse(args[i + 1]);
    if (args[i] == "--mb") mb = int.Parse(args[i + 1]);
    if (args[i] == "--value") value = short.Parse(args[i + 1]);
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

void WriteWord(int addr, int v)
{
    Transact(new byte[] { 0, 0, 0, 0, 0, 6, (byte)unit, 0x06, (byte)(addr >> 8), (byte)(addr & 0xFF), (byte)(v >> 8), (byte)(v & 0xFF) });
}

// 字节地址 mb（0 基）→ 协议字 = mb/2，字内字节序号 = mb%2（0=低字节，1=高字节）
var word = mb / 2;
var byteInWord = mb % 2;

var w0 = ReadWord(word);
var w1 = ReadWord(word + 1);
// INT16 小端字节序：低字节 = mb 处字节，高字节 = mb+1 处字节
var bLow = byteInWord == 0 ? (w0 & 0xFF) : (w0 >> 8);
var bHigh = byteInWord == 0 ? (w1 & 0xFF) : (w1 >> 8);
var current = (short)(bLow | (bHigh << 8));
Console.WriteLine($"读取 MB{mb}（INT16，字节 {mb}+{mb + 1}）：原始字节 {bLow}/{bHigh} → 值 = {current}");

// 写入 value：读-改-写两个协议字（保留相邻字节）
var newLow = (byte)(value & 0xFF);
var newHigh = (byte)((value >> 8) & 0xFF);

var nw0 = byteInWord == 0 ? (w0 & 0xFF00) | newLow : (w0 & 0xFF00) | newHigh;
WriteWord(word, nw0);
var nw1 = byteInWord == 0 ? (w1 & 0xFF00) | newHigh : (w1 & 0xFF00) | newLow;
WriteWord(word + 1, nw1);

// 回读验证
var r0 = ReadWord(word);
var r1 = ReadWord(word + 1);
var rbLow = byteInWord == 0 ? (r0 & 0xFF) : (r0 >> 8);
var rbHigh = byteInWord == 0 ? (r1 & 0xFF) : (r1 >> 8);
var readBack = (short)(rbLow | (rbHigh << 8));
Console.WriteLine($"写入 {value} 后回读 MB{mb} = {readBack} → {(readBack == value ? "一致 ✓" : "不一致 ✗")}");
Console.WriteLine($"注意：该操作改写了协议字 {word}/{word + 1}（MB{word * 2}..{word * 2 + 3} 区间内相邻字节同步保留）；若 MB{mb - 1}/MB{mb + 2} 有 LREAL 等多字节数据会受影响。");
