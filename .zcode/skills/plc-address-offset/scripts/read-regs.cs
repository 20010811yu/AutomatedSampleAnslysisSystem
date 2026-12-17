//:sdk Microsoft.NET.Sdk
using System;
using System.Net.Sockets;
var host = "192.168.1.11"; int port = 502, unit = 1, start = 310, count = 12;
using var client = new TcpClient(host, port);
client.ReceiveTimeout = client.SendTimeout = 2000;
var stream = client.GetStream();
ushort tid = 0;
byte[] T(byte[] req){ tid++; req[0]=(byte)(tid>>8); req[1]=(byte)tid; stream.Write(req,0,req.Length);
 var h=new byte[7]; int r=0; while(r<7){var g=stream.Read(h,r,7-r); if(g<=0) throw new IOException("closed"); r+=g;}
 var len=(h[4]<<8)|h[5]; var rest=new byte[len-1]; r=0; while(r<rest.Length){var g=stream.Read(rest,r,rest.Length-r); if(g<=0) throw new IOException("closed"); r+=g;}
 if(rest[0]>=0x80) throw new InvalidOperationException($"ex 0x{rest[1]:X2}"); return rest; }
var resp = T(new byte[]{0,0,0,0,0,6,(byte)unit,0x03,(byte)(start>>8),(byte)(start&0xFF),(byte)(count>>8),(byte)(count&0xFF)});
for (var i = 0; i < count; i++)
{
    var v = (resp[2+i*2] << 8) | resp[3+i*2];
    Console.WriteLine($"协议地址 {start + i} = {v} (0x{v:X4})");
}
