using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace OneColor.Tests;

/// <summary>A fake mode as the server describes it.</summary>
sealed record FakeMode(string Name, uint Flags, uint ColorMode = 0, uint[]? Colors = null,
    uint ColorsMin = 0, uint ColorsMax = 0, uint BrightnessMin = 0, uint BrightnessMax = 0);

/// <summary>A fake device as the server describes it.</summary>
sealed record FakeDevice(string Name, FakeMode[] Modes, (string Name, uint Leds)[] Zones, int ActiveMode = 0);

/// <summary>A packet the client sent, as received.</summary>
sealed record Packet(uint Device, uint Id, byte[] Data);

/// <summary>
/// A minimal OpenRGB SDK server (protocol v3) for tests. It's written from the protocol spec
/// independently of the app's client, so each one checks the other. It records every packet
/// the client sends.
/// </summary>
sealed class FakeOpenRgbServer : IDisposable
{
    public const uint ProtocolVersion = 3;

    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource cts = new();
    readonly FakeDevice[] devices;

    public BlockingCollection<Packet> Received { get; } = new();
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    public FakeOpenRgbServer(params FakeDevice[] devices)
    {
        this.devices = devices;
        listener.Start();
        _ = Task.Run(AcceptLoop);
    }

    async Task AcceptLoop()
    {
        try
        {
            while (!cts.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(cts.Token);
                _ = Task.Run(() => Serve(client));
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    void Serve(TcpClient client)
    {
        using var _ = client;
        var s = client.GetStream();
        try
        {
            while (!cts.IsCancellationRequested)
            {
                var header = new byte[16];
                s.ReadExactly(header);
                Assert.Equal("ORGB", Encoding.ASCII.GetString(header, 0, 4));
                uint dev = BitConverter.ToUInt32(header, 4);
                uint id = BitConverter.ToUInt32(header, 8);
                var data = new byte[BitConverter.ToUInt32(header, 12)];
                s.ReadExactly(data);
                Received.Add(new Packet(dev, id, data));

                switch (id)
                {
                    case 40: Reply(s, 0, 40, BitConverter.GetBytes(ProtocolVersion)); break;
                    case 0: Reply(s, 0, 0, BitConverter.GetBytes((uint)devices.Length)); break;
                    case 1: Reply(s, dev, 1, Describe(devices[dev])); break;
                }
            }
        }
        catch (Exception) when (cts.IsCancellationRequested || !client.Connected) { }
        catch (EndOfStreamException) { }
        catch (IOException) { }
    }

    static void Reply(NetworkStream s, uint dev, uint id, byte[] data)
    {
        var header = new byte[16];
        Encoding.ASCII.GetBytes("ORGB").CopyTo(header, 0);
        BitConverter.GetBytes(dev).CopyTo(header, 4);
        BitConverter.GetBytes(id).CopyTo(header, 8);
        BitConverter.GetBytes((uint)data.Length).CopyTo(header, 12);
        s.Write(header);
        s.Write(data);
    }

    /// <summary>Serialize a device the way OpenRGB does for protocol v3.</summary>
    public static byte[] Describe(FakeDevice d)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        void Str(string v) { var b = Encoding.UTF8.GetBytes(v + "\0"); w.Write((ushort)b.Length); w.Write(b); }

        w.Write(0u);                 // data_size, patched below
        w.Write(0);                  // device type
        Str(d.Name);
        Str("FakeVendor");
        Str("description");
        Str("1.0");
        Str("serial");
        Str("location");

        w.Write((ushort)d.Modes.Length);
        w.Write(d.ActiveMode);
        foreach (var m in d.Modes)
        {
            Str(m.Name);
            w.Write(0);              // value
            w.Write(m.Flags);
            w.Write(0u); w.Write(0u);                       // speed min/max
            w.Write(m.BrightnessMin); w.Write(m.BrightnessMax);
            w.Write(m.ColorsMin); w.Write(m.ColorsMax);
            w.Write(0u);                                     // speed
            w.Write(m.BrightnessMin);                        // brightness
            w.Write(0u);                                     // direction
            w.Write(m.ColorMode);
            var colors = m.Colors ?? [];
            w.Write((ushort)colors.Length);
            foreach (var c in colors) w.Write(c);
        }

        w.Write((ushort)d.Zones.Length);
        foreach (var (name, leds) in d.Zones)
        {
            Str(name);
            w.Write(1);              // zone type: linear
            w.Write(0u); w.Write(leds); w.Write(leds);
            // A 1x(leds) matrix map, to exercise the parser's matrix skipping.
            w.Write((ushort)(4 * (2 + leds)));
            w.Write(1u); w.Write(leds);
            for (uint i = 0; i < leds; i++) w.Write(i);
        }

        int ledCount = d.Zones.Sum(z => (int)z.Leds);
        w.Write((ushort)ledCount);
        for (int i = 0; i < ledCount; i++) { Str($"LED {i}"); w.Write((uint)i); }
        w.Write((ushort)ledCount);
        for (int i = 0; i < ledCount; i++) w.Write(0x00102030u);

        w.Flush();
        var bytes = ms.ToArray();
        BitConverter.GetBytes((uint)bytes.Length).CopyTo(bytes, 0);
        return bytes;
    }

    /// <summary>Wait for the next packet matching a predicate, skipping others.</summary>
    public Packet WaitFor(Func<Packet, bool> match, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (true)
        {
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero || !Received.TryTake(out var p, left))
                throw new TimeoutException("Expected packet never arrived");
            if (match(p)) return p;
        }
    }

    public void Dispose()
    {
        cts.Cancel();
        listener.Stop();
    }
}

/// <summary>Decoders for the packets the client sends.</summary>
static class PacketReader
{
    /// <summary>UPDATELEDS (1050): data_size, u16 count, colors.</summary>
    public static uint[] Leds(Packet p)
    {
        Assert.Equal(1050u, p.Id);
        Assert.Equal((uint)p.Data.Length, BitConverter.ToUInt32(p.Data, 0));
        int n = BitConverter.ToUInt16(p.Data, 4);
        return Enumerable.Range(0, n).Select(i => BitConverter.ToUInt32(p.Data, 6 + 4 * i)).ToArray();
    }

    /// <summary>UPDATEMODE (1101): returns the mode index, name, color mode and mode colors (v3 layout).</summary>
    public static (int Index, string Name, uint ColorMode, uint Brightness, uint[] Colors) Mode(Packet p)
    {
        Assert.Equal(1101u, p.Id);
        var b = p.Data;
        Assert.Equal((uint)b.Length, BitConverter.ToUInt32(b, 0));
        int idx = BitConverter.ToInt32(b, 4);
        int pos = 8;
        int nameLen = BitConverter.ToUInt16(b, pos); pos += 2;
        string name = Encoding.UTF8.GetString(b, pos, nameLen).TrimEnd('\0'); pos += nameLen;
        pos += 4 + 4 + 4 + 4;        // value, flags, speed min, speed max
        pos += 4 + 4;                // brightness min, max
        pos += 4 + 4 + 4;            // colors min, max, speed
        uint brightness = BitConverter.ToUInt32(b, pos); pos += 4;
        pos += 4;                    // direction
        uint colorMode = BitConverter.ToUInt32(b, pos); pos += 4;
        int n = BitConverter.ToUInt16(b, pos); pos += 2;
        var colors = Enumerable.Range(0, n).Select(i => BitConverter.ToUInt32(b, pos + 4 * i)).ToArray();
        Assert.Equal(b.Length, pos + 4 * n);
        return (idx, name, colorMode, brightness, colors);
    }
}
