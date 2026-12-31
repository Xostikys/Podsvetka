using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Podsvetka;

// One session per discovery. Device indices are valid only until the next list change.
// OpenRGB SDK v3: https://openrgb.org/sdk.html
internal sealed class OpenRgb(int port = 6742) : IDisposable
{
    internal record Zone(string name, int count);
    internal record Mode(int Index, string Name, bool SingleColor, byte[] Data, int ColorCount);
    internal record Device(int kind, string name, string location, Zone[] zones, int count, Mode? Mode)
    {
        internal bool Animated => Mode is { Name: "Direct", SingleColor: false };
    }
    private record Description(Device Device, byte[] Colors, int ActiveMode);
    private readonly TcpClient client = new() { NoDelay = true };
    private NetworkStream stream = null!;
    private Device[] devices = [];
    private readonly Dictionary<int, int[]> applied = [];
    private readonly HashSet<int> waving = [];
    private const int Version = 3, Count = 0, Describe = 1, Protocol = 40, Name = 50,
        ListChanged = 100, Update = 1050, UpdateMode = 1101;

    public async Task<Device[]> Discover(CancellationToken token)
    {
        await client.ConnectAsync(IPAddress.Loopback, port, token);
        stream = client.GetStream();
        var version = await Query(0, Protocol, BitConverter.GetBytes(Version), token);
        if (version.Length != 4 || BitConverter.ToInt32(version) < Version)
            throw new InvalidDataException("Требуется OpenRGB SDK версии 3 или новее.");
        await Write(0, Name, "Podsvetka\0"u8.ToArray(), token);
        int n = await DeviceCount(token);
        devices = new Device[n];
        for (int i = 0; i < n; i++)
            devices[i] = (await ReadDevice(i, token)).Device;
        return devices;
    }

    private async Task<int> DeviceCount(CancellationToken token)
    {
        var data = await Query(0, Count, [], token);
        if (data.Length != 4 || BitConverter.ToInt32(data) is < 0 or > 128)
            throw new InvalidDataException("Некорректный список устройств OpenRGB.");
        return BitConverter.ToInt32(data);
    }

    private async Task Write(int index, int op, byte[] body, CancellationToken token)
    {
        var frame = new byte[16 + body.Length];
        "ORGB"u8.CopyTo(frame);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), index);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(8), op);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(12), body.Length);
        body.CopyTo(frame, 16);
        await stream.WriteAsync(frame, token);
    }

    private async Task<byte[]> Query(int index, int op, byte[] body, CancellationToken token)
    {
        await Write(index, op, body, token);
        byte[] header = new byte[16];
        await stream.ReadExactlyAsync(header, token);
        int size = BitConverter.ToInt32(header, 12);
        if (BitConverter.ToInt32(header, 8) == ListChanged)
            throw new InvalidDataException("Состав устройств изменился. Повторите поиск.");
        if (!header.AsSpan(0, 4).SequenceEqual("ORGB"u8) || size is < 0 or > 4194304 ||
            BitConverter.ToInt32(header, 4) != index || BitConverter.ToInt32(header, 8) != op)
            throw new InvalidDataException("Неожиданный ответ OpenRGB SDK.");
        var payload = new byte[size];
        await stream.ReadExactlyAsync(payload, token);
        return payload;
    }

    private async Task<Description> ReadDevice(int index, CancellationToken token)
    {
        var bytes = await Query(index, Describe, BitConverter.GetBytes(Version), token);
        using var r = new BinaryReader(new MemoryStream(bytes));
        string Text()
        {
            var data = r.ReadBytes(r.ReadUInt16());
            return Encoding.UTF8.GetString(data).TrimEnd('\0');
        }
        void Skip(int n) => r.BaseStream.Seek(n, SeekOrigin.Current);
        if (r.ReadInt32() != bytes.Length) throw new InvalidDataException("Размер пакета OpenRGB не совпадает.");
        int kind = r.ReadInt32();
        string name = Text();
        Text(); Text(); Text(); // vendor, description, firmware
        string location = Text() + "|" + Text(); // serial and location never leave this process
        int modes = r.ReadUInt16();
        int activeMode = r.ReadInt32();
        // Keep the controller's own mode parameters, including brightness and limits.
        string[] supported = ["Direct", "Custom", "Static"];
        Mode? mode = null;
        for (int i = 0; i < modes; i++)
        {
            int start = (int)r.BaseStream.Position;
            string label = Text();
            Skip(11 * 4);
            int colorMode = r.ReadInt32();
            int size = r.ReadUInt16();
            Skip(size * 4);
            int end = (int)r.BaseStream.Position;
            if (end > bytes.Length) throw new InvalidDataException("Обрыв описания режима.");
            int rank = Array.IndexOf(supported, label);
            if (rank < 0 || !(colorMode == 1 || (colorMode == 2 && size > 0))) continue;
            if (mode == null || rank < Array.IndexOf(supported, mode.Name))
                mode = new(i, label, colorMode == 2, bytes[start..end], size);
        }
        int n = r.ReadUInt16();
        var zones = new List<Zone>();
        for (int i = 0; i < n; i++)
        {
            var label = Text();
            Skip(12);
            uint count = r.ReadUInt32();
            Skip(r.ReadUInt16()); // matrix map, including width and height
            if (count is > 0 and <= 65535) zones.Add(new(label, (int)count));
        }
        int leds = r.ReadUInt16();
        for (int i = 0; i < leds; i++) { Text(); Skip(4); }
        int colors = r.ReadUInt16();
        if (r.BaseStream.Position + colors * 4 != bytes.Length)
            throw new InvalidDataException("Формат данных OpenRGB не поддерживается.");
        if (leds != colors) leds = 0;
        if (zones.Sum(z => (long)z.count) != leds)
            zones = leds > 0 ? [new("Все светодиоды", leds)] : [];
        byte[] current = r.ReadBytes(colors * 4);
        if (mode == null) zones.Clear();
        if (mode is { SingleColor: true })
        {
            leds = mode.ColorCount;
            zones = [new("Общий цвет", leds)];
            current = mode.Data[^(4 * leds)..];
        }
        return new(new Device(kind, name, location, zones.ToArray(), leds, mode), current, activeMode);
    }

    // One colour per reported zone. An empty array opts the entire controller out.
    public async Task Apply(int[][] colors, bool verify, CancellationToken token,
        int waveDepth = 0, double wavePhase = 0)
    {
        if (waveDepth is < 0 or > 100 || !double.IsFinite(wavePhase) || wavePhase is < 0 or > 1)
            throw new InvalidDataException("Проверьте параметры волны.");
        if (colors.Length != devices.Length || await DeviceCount(token) != devices.Length)
            throw new InvalidDataException("Изменился список устройств. Повторите поиск.");
        for (int i = 0; i < devices.Length; i++)
        {
            var device = devices[i];
            if (colors[i].Length == 0) { applied.Remove(i); continue; }
            var mode = device.Mode ?? throw new InvalidDataException("Неподдерживаемый режим.");
            bool wave = device.Animated && waveDepth > 0;
            if (!verify && !wave && !waving.Contains(i) && applied.TryGetValue(i, out var previous) && previous.SequenceEqual(colors[i])) continue;
            if (colors[i].Length != device.zones.Length) throw new InvalidDataException("Проверьте зоны.");
            if (!applied.ContainsKey(i) || verify)
            {
                var current = (await ReadDevice(i, token)).Device;
                if (current.name != device.name || current.location != device.location ||
                    current.Mode?.Index != mode.Index || current.Mode.Name != mode.Name || current.Mode.SingleColor != mode.SingleColor ||
                    !current.zones.SequenceEqual(device.zones))
                    throw new InvalidDataException("Устройство изменилось. Повторите поиск.");
            }
            byte[] data = new byte[6 + 4 * device.count];
            BinaryPrimitives.WriteInt32LittleEndian(data, data.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), (ushort)device.count);
            int pos = 6;
            for (int j = 0; j < device.zones.Length; j++)
            {
                int rgb = colors[i][j];
                for (int k = 0; k < device.zones[j].count; k++)
                {
                    double scale = 1;
                    if (wave)
                    {
                        double phase = (double)k / device.zones[j].count - wavePhase;
                        scale -= waveDepth * 0.004 * (1 - Math.Cos(Math.Tau * phase));
                    }
                    data[pos++] = (byte)Math.Round(((rgb >> 16) & 255) * scale);
                    data[pos++] = (byte)Math.Round(((rgb >> 8) & 255) * scale);
                    data[pos++] = (byte)Math.Round((rgb & 255) * scale);
                    pos++;
                }
            }
            if (mode.SingleColor || !applied.ContainsKey(i))
            {
                // UpdateMode is volatile. Never issue the SDK's SaveMode command.
                byte[] packet = new byte[8 + mode.Data.Length];
                BinaryPrimitives.WriteInt32LittleEndian(packet, packet.Length);
                BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(4), mode.Index);
                mode.Data.CopyTo(packet, 8);
                if (mode.SingleColor)
                    data.AsSpan(6).CopyTo(packet.AsSpan(packet.Length - 4 * device.count));
                await Write(i, UpdateMode, packet, token);
            }
            if (!mode.SingleColor) await Write(i, Update, data, token);
            if (wave) waving.Add(i); else waving.Remove(i);
            applied[i] = colors[i];
            if (verify)
            {
                var actual = await ReadDevice(i, token);
                if (actual.ActiveMode != mode.Index || !actual.Colors.AsSpan().SequenceEqual(data.AsSpan(6)))
                    throw new InvalidDataException($"OpenRGB не подтвердил цвет для {device.name}. Проверьте режим Direct.");
            }
        }
    }

    public async Task Check(CancellationToken token)
    {
        if (await DeviceCount(token) != devices.Length)
            throw new InvalidDataException("Список устройств изменился. Повторите поиск.");
    }
    public void Dispose() => client.Dispose();
}
