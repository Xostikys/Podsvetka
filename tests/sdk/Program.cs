using System.Net;
using System.Net.Sockets;
using System.Text;
using Podsvetka;

// A loopback SDK server on an ephemeral port. Does not access a running OpenRGB.
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
var ct = timeout.Token;
using var listener = new TcpListener(IPAddress.Loopback, 0);
listener.Start();
using var client = new OpenRgb(((IPEndPoint)listener.LocalEndpoint).Port);
int updates = 0;
bool changed = false;
var server = Serve();
var devices = await client.Discover(ct);
Check(devices.Length == 2 && devices[0].Animated && !devices[1].Animated);
Check(devices[0].zones.Length == 2 && devices[1].zones.Length == 1);
Check(updates == 0);
await client.Apply([[0x123456, 0xabcdef], [0xfe0102]], true, ct);
Check(updates == 3);
await client.Apply([[0, 0], []], true, ct);
Check(updates == 4);
await client.Apply([[0xff0000,0],[]],false,ct,100,0);
await client.Apply([[0xff0000,0],[]],false,ct,100,0.5);
await client.Apply([[0xff0000,0],[]],false,ct);
changed = true;
try
{
    await client.Apply([[0, 0], []], true, ct);
    throw new Exception("Stale device list accepted");
}
catch (InvalidDataException) { }
await server;
Check(updates == 7);
Console.WriteLine("Passed SDK discovery, two zones, static mode, readback, off, exclusion and hotplug.");

void Check(bool ok)
{
    if (!ok) throw new Exception("Unexpected SDK data");
}

async Task Serve()
{
    using var peer = await listener.AcceptTcpClientAsync(ct);
    var stream = peer.GetStream();
    byte[] direct = new byte[12], single = new byte[4];
    while (true)
    {
        byte[] header = new byte[16];
        await stream.ReadExactlyAsync(header, ct);
        Check(header.AsSpan(0,4).SequenceEqual("ORGB"u8));
        int index = BitConverter.ToInt32(header, 4), id = BitConverter.ToInt32(header, 8);
        var data = new byte[BitConverter.ToInt32(header, 12)];
        await stream.ReadExactlyAsync(data, ct);
        byte[] reply;
        switch (id)
        {
            case 40:
                Check(BitConverter.ToInt32(data) == 3);
                reply = BitConverter.GetBytes(5);
                break;
            case 50:
                Check(Encoding.UTF8.GetString(data) == "Podsvetka\0");
                continue;
            case 0:
                reply = BitConverter.GetBytes(changed ? 1 : 2);
                break;
            case 1:
                Check(BitConverter.ToInt32(data) == 3);
                reply = Description(index, direct, single);
                break;
            case 1101:
                Check(data.Length == BitConverter.ToInt32(data) && BitConverter.ToInt32(data,4)==0);
                if (index == 1)
                {
                    single = data[^4..];
                    Check(single.SequenceEqual(new byte[]{254,1,2,0}));
                }
                updates++;
                continue;
            case 1050:
                Check(index == 0 && data.Length == 18 && BitConverter.ToInt32(data)==18 &&
                      BitConverter.ToUInt16(data,4)==3);
                direct = data[6..];
                byte[] expected = updates switch
                {
                    1 => [18,52,86,0,18,52,86,0,171,205,239,0],
                    4 => [255,0,0,0,51,0,0,0,0,0,0,0],
                    5 => [51,0,0,0,255,0,0,0,0,0,0,0],
                    6 => [255,0,0,0,255,0,0,0,0,0,0,0],
                    _ => new byte[12]
                };
                Check(direct.SequenceEqual(expected));
                updates++;
                continue;
            default: throw new Exception("Unexpected operation " + id);
        }
        BitConverter.GetBytes(reply.Length).CopyTo(header, 12);
        await stream.WriteAsync(header, ct);
        await stream.WriteAsync(reply, ct);
        if (changed) return;
    }
}

byte[] Description(int i, byte[] direct, byte[] single)
{
    using var buf = new MemoryStream();
    using var w = new BinaryWriter(buf);
    void Text(string s)
    {
        var b = Encoding.UTF8.GetBytes(s + "\0");
        w.Write((ushort)b.Length);
        w.Write(b);
    }
    w.Write(0); w.Write(i==0?0:2);
    foreach(var s in new[]{"Тест", "Vendor","Description","Firmware","Serial","Location"})Text(s);
    w.Write((ushort)1); w.Write(0);
    Text(i==0?"Direct":"Static");
    w.Write(new byte[44]); w.Write(i==0?1:2);
    w.Write((ushort)i);
    if(i==1)w.Write(single);
    w.Write((ushort)2);
    foreach (var size in new[]{2,1})
    {
        Text("Zone"); w.Write(1); w.Write(size); w.Write(size); w.Write(size); w.Write((ushort)0);
    }
    w.Write((ushort)3);
    for(int n=0;n<3;n++){ Text("LED"); w.Write(n); }
    w.Write((ushort)3); w.Write(direct);
    buf.Position = 0;
    w.Write((int)buf.Length);
    return buf.ToArray();
}
