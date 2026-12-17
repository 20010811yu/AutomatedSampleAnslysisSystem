//:sdk Microsoft.NET.Sdk
// MB 奇地址 INT16 读写测试：INT @ MB3001 = LE 字节序跨字（字节3001=LSB，字节3002=MSB）。
// 读取：word1500 高字节 + word1501 低字节拼 INT；写 0：两字节清零（保留相邻字节，读-改-写）。
// 用法：dotnet run --file byte-int-rw.cs -- [--mb 3001]
using System;
using System.Net.Sockets;

var host = "192.168.1.11";
int port = 502, unit = 1, mb = 3001;
for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--host") host = args[i + 1];
    if (args[i] == "--port") port = int.Parse(args[i + 1]);
    if (args[i] == "--unit") unit = int.Parse(args[i + 1]);
    if (args[i] == "--mb") mb = int.Parse(args[i + 1]);
}

var wordLow = mb / 2;                 // 含 LSB 字节的字
var wordHigh = wordLow + 1;           // 含 MSB 字节的字
var lsbShift = (mb % 2) * 8;          // 奇地址：LSB 在字的高字节（移位 8）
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

void WriteWord(int addr, int value)
{
    Transact(new byte[] { 0, 0, 0, 0, 0, 6, (byte)unit, 0x06, (byte)(addr >> 8), (byte)(addr & 0xFF), (byte)(value >> 8), (byte)(value & 0xFF) });
}

// 读取 INT：LSB 来自 wordLow 的目标字节，MSB 来自 wordHigh 的同位字节
var wLow = ReadWord(wordLow);
var wHigh = ReadWord(wordHigh);
var lsb = (wLow >> lsbShift) & 0xFF;
var msb = (wHigh >> lsbShift) & 0xFF;
var int16 = lsb | (msb << 8);
Console.WriteLine($"读取 MB{mb}（INT16，LE 跨字：字节{mb}=LSB@字{wordLow}，字节{mb + 1}=MSB@字{wordHigh}）= {int16}");
Console.WriteLine($"  原始字：word{wordLow}={wLow} (0x{wLow:X4})，word{wordHigh}={wHigh} (0x{wHigh:X4})");

// 写 0：读-改-写，只清目标字节，保留相邻字节
Console.WriteLine("写入 0…");
var newLow = wLow & ~(0xFF << lsbShift);
WriteWord(wordLow, newLow & 0xFFFF);
var newHigh = wHigh & ~(0xFF << lsbShift);
WriteWord(wordHigh, newHigh & 0xFFFF);

wLow = ReadWord(wordLow);
wHigh = ReadWord(wordHigh);
lsb = (wLow >> lsbShift) & 0xFF;
msb = (wHigh >> lsbShift) & 0xFF;
int16 = lsb | (msb << 8);
Console.WriteLine($"写 0 后回读 MB{mb} = {int16} → {(int16 == 0 ? "已清零 ✓" : "非 0 ✗")}");
