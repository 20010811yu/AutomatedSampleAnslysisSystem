//:sdk Microsoft.NET.Sdk
using System;
using System.Net.Sockets;
var host = "192.168.1.11"; int port = 502, unit = 1, start = 1498, count = 8;
using var client = new TcpClient(host, port);
client.ReceiveTimeout = client.SendTimeout = 2000;
var stream = client.GetStream();
ushort tid = 0;
byte[] T(byte[] req){ tid++; req[0]=(byte)(tid>>8); req[1]=(byte)tid; stream.Write(req,0,req.Length);
 var h=new byte[7]; int r=0; while(r<7){var g=stream.Read(h,r,7-r); if(g<=0) throw new IOException("closed"); r+=g;}
 var len=(h[4]<<8)|h[5]; var rest=new byte[len-1]; r=0; while(r<rest.Length){var g=stream.Read(rest,r,rest.Length-r); if(g<=0) throw new IOException("closed"); r+=g;}
 if(rest[0]>=0x80) throw new InvalidOperationException($"ex 0x{rest[1]:X2}"); return rest; }
var resp = T(new byte[]{0,0,0,0,0,6,(byte)unit,0x03,(byte)(start>>8),(byte)(start&0xFF),(byte)(count>>8),(byte)(count&0xFF)});
var words = new int[count];
for (var i = 0; i < count; i++) words[i] = (resp[2+i*2] << 8) | resp[3+i*2];
for (var i = 0; i < count; i++) Console.WriteLine($"协议地址 {start+i} = {words[i]} (0x{words[i]:X4})");
// 尝试 4 字拼 double（多种字节序）与 2 字拼 float（全部 4 种字节序）
float[] F4(int a, int b)
{
    var w1 = new[]{(byte)(a>>8),(byte)(a&0xFF)}; var w2 = new[]{(byte)(b>>8),(byte)(b&0xFF)};
    var cands = new[]
    {
        new[]{w1[0],w1[1],w2[0],w2[1]}, new[]{w2[0],w2[1],w1[0],w1[1]},
        new[]{w1[1],w1[0],w2[1],w2[0]}, new[]{w2[1],w2[0],w1[1],w1[0]},
    };
    var r = new float[4];
    for (var k = 0; k < 4; k++) r[k] = BitConverter.ToSingle(cands[k], 0);
    return r;
}
for (var i = start; i < start + count - 1; i++)
{
    var fs = F4(words[i-start], words[i-start+1]);
    for (var k = 0; k < 4; k++)
        if (Math.Abs(fs[k] - 123.45678f) < 0.01f) Console.WriteLine($"!!! 命中 float：地址 {i}（模式{k}）= {fs[k]}");
    Console.WriteLine($"字对 {i},{i+1} 的 4 种 float 解释：{fs[0]:G6} / {fs[1]:G6} / {fs[2]:G6} / {fs[3]:G6}");
}
