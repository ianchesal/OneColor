using System.Net.Sockets;
using System.Text;

namespace OneColor;

// Minimal client for the OpenRGB SDK network protocol (no dependencies).
// Spec: https://gitlab.com/CalcProgrammer1/OpenRGB/-/wikis/OpenRGB-SDK-Documentation

sealed class RgbMode
{
    public const uint FlagHasSpeed = 1 << 0;
    public const uint FlagHasBrightness = 1 << 4;
    public const uint FlagHasPerLedColor = 1 << 5;
    public const uint FlagHasModeSpecificColor = 1 << 6;

    public const uint ColorModePerLed = 1;
    public const uint ColorModeModeSpecific = 2;

    public string Name = "";
    public int Value;
    public uint Flags, SpeedMin, SpeedMax, BrightnessMin, BrightnessMax;
    public uint ColorsMin, ColorsMax, Speed, Brightness, Direction, ColorMode;
    public uint[] Colors = [];

    public bool PerLed => (Flags & FlagHasPerLedColor) != 0;
    public bool ModeSpecific => (Flags & FlagHasModeSpecificColor) != 0;
    public bool Animated => (Flags & FlagHasSpeed) != 0;

    public RgbMode Clone()
    {
        var m = (RgbMode)MemberwiseClone();
        m.Colors = (uint[])Colors.Clone();
        return m;
    }
}

sealed class RgbController
{
    public int Index;
    public string Name = "";
    public string Vendor = "";
    public List<RgbMode> Modes = [];
    public int ActiveMode;
    public List<(string Name, uint Leds)> Zones = [];
    public int LedCount;
    public uint[] Colors = [];
}

sealed class OpenRgbClient : IDisposable
{
    const uint MaxProtocol = 3; // we parse the v3 layout; the server downgrades to what we ask for

    const uint PktRequestControllerCount = 0;
    const uint PktRequestControllerData = 1;
    const uint PktRequestProtocolVersion = 40;
    const uint PktSetClientName = 50;
    const uint PktDeviceListUpdated = 100;
    const uint PktResizeZone = 1000;
    const uint PktUpdateLeds = 1050;
    const uint PktUpdateMode = 1101;

    readonly TcpClient tcp = new() { NoDelay = true };
    NetworkStream? stream;
    uint protocol;

    /// <summary>Set when the server announces its device list changed (hotplug, rescan, restart of detection).</summary>
    public bool DeviceListChanged { get; set; }

    public void Connect(string host, int port)
    {
        if (!tcp.ConnectAsync(host, port).Wait(TimeSpan.FromSeconds(2)))
            throw new TimeoutException("Timed out connecting to OpenRGB");
        stream = tcp.GetStream();
        stream.ReadTimeout = 5000;
        stream.WriteTimeout = 5000;

        Send(0, PktSetClientName, Encoding.ASCII.GetBytes("OneColor\0"));
        Send(0, PktRequestProtocolVersion, BitConverter.GetBytes(MaxProtocol));
        var reply = ReadUntil(PktRequestProtocolVersion);
        protocol = Math.Min(BitConverter.ToUInt32(reply, 0), MaxProtocol);
    }

    public int GetControllerCount()
    {
        Send(0, PktRequestControllerCount, []);
        return (int)BitConverter.ToUInt32(ReadUntil(PktRequestControllerCount), 0);
    }

    public RgbController GetController(int index)
    {
        Send((uint)index, PktRequestControllerData, protocol > 0 ? BitConverter.GetBytes(protocol) : []);
        var c = ParseController(ReadUntil(PktRequestControllerData));
        c.Index = index;
        return c;
    }

    public void UpdateMode(int controller, int modeIndex, RgbMode mode)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(0u); // data_size placeholder
        w.Write(modeIndex);
        WriteMode(w, mode);
        w.Flush();
        var data = ms.ToArray();
        BitConverter.TryWriteBytes(data.AsSpan(0, 4), (uint)data.Length);
        Send((uint)controller, PktUpdateMode, data);
    }

    public void UpdateLeds(int controller, int ledCount, uint color) =>
        UpdateLeds(controller, Enumerable.Repeat(color, ledCount).ToArray());

    public void UpdateLeds(int controller, uint[] colors)
    {
        var data = new byte[4 + 2 + 4 * colors.Length];
        BitConverter.TryWriteBytes(data.AsSpan(0, 4), (uint)data.Length);
        BitConverter.TryWriteBytes(data.AsSpan(4, 2), (ushort)colors.Length);
        for (int i = 0; i < colors.Length; i++)
            BitConverter.TryWriteBytes(data.AsSpan(6 + 4 * i, 4), colors[i]);
        Send((uint)controller, PktUpdateLeds, data);
    }

    public void ResizeZone(int controller, int zone, int size)
    {
        var data = new byte[8];
        BitConverter.TryWriteBytes(data.AsSpan(0, 4), zone);
        BitConverter.TryWriteBytes(data.AsSpan(4, 4), size);
        Send((uint)controller, PktResizeZone, data);
    }

    void WriteMode(BinaryWriter w, RgbMode m)
    {
        var name = Encoding.UTF8.GetBytes(m.Name + "\0");
        w.Write((ushort)name.Length);
        w.Write(name);
        w.Write(m.Value);
        w.Write(m.Flags);
        w.Write(m.SpeedMin);
        w.Write(m.SpeedMax);
        if (protocol >= 3) { w.Write(m.BrightnessMin); w.Write(m.BrightnessMax); }
        w.Write(m.ColorsMin);
        w.Write(m.ColorsMax);
        w.Write(m.Speed);
        if (protocol >= 3) w.Write(m.Brightness);
        w.Write(m.Direction);
        w.Write(m.ColorMode);
        w.Write((ushort)m.Colors.Length);
        foreach (var c in m.Colors) w.Write(c);
    }

    RgbController ParseController(byte[] buf)
    {
        var r = new Reader(buf);
        var c = new RgbController();
        r.U32();            // data_size
        r.I32();            // device type
        c.Name = r.Str();
        if (protocol >= 1) c.Vendor = r.Str();
        r.Str();            // description
        r.Str();            // version
        r.Str();            // serial
        r.Str();            // location

        int numModes = r.U16();
        c.ActiveMode = r.I32();
        for (int i = 0; i < numModes; i++)
        {
            var m = new RgbMode
            {
                Name = r.Str(),
                Value = r.I32(),
                Flags = r.U32(),
                SpeedMin = r.U32(),
                SpeedMax = r.U32(),
            };
            if (protocol >= 3) { m.BrightnessMin = r.U32(); m.BrightnessMax = r.U32(); }
            m.ColorsMin = r.U32();
            m.ColorsMax = r.U32();
            m.Speed = r.U32();
            if (protocol >= 3) m.Brightness = r.U32();
            m.Direction = r.U32();
            m.ColorMode = r.U32();
            m.Colors = new uint[r.U16()];
            for (int k = 0; k < m.Colors.Length; k++) m.Colors[k] = r.U32();
            c.Modes.Add(m);
        }

        int numZones = r.U16();
        for (int i = 0; i < numZones; i++)
        {
            string name = r.Str();
            r.I32();        // zone type
            r.U32();        // leds_min
            r.U32();        // leds_max
            uint count = r.U32();
            int matrixLen = r.U16();
            r.Skip(matrixLen);
            c.Zones.Add((name, count));
        }

        c.LedCount = r.U16();
        for (int i = 0; i < c.LedCount; i++) { r.Str(); r.U32(); } // led name, value
        c.Colors = new uint[r.U16()];
        for (int i = 0; i < c.Colors.Length; i++) c.Colors[i] = r.U32();
        return c;
    }

    void Send(uint device, uint id, byte[] data)
    {
        var header = new byte[16];
        "ORGB"u8.CopyTo(header);
        BitConverter.TryWriteBytes(header.AsSpan(4), device);
        BitConverter.TryWriteBytes(header.AsSpan(8), id);
        BitConverter.TryWriteBytes(header.AsSpan(12), (uint)data.Length);
        stream!.Write(header);
        if (data.Length > 0) stream.Write(data);
    }

    byte[] ReadUntil(uint id)
    {
        while (true)
        {
            var header = ReadExact(16);
            if (header[0] != 'O' || header[1] != 'R' || header[2] != 'G' || header[3] != 'B')
                throw new IOException("Bad packet from OpenRGB");
            uint pktId = BitConverter.ToUInt32(header, 8);
            uint size = BitConverter.ToUInt32(header, 12);
            var data = ReadExact((int)size);
            if (pktId == id) return data;
            if (pktId == PktDeviceListUpdated) DeviceListChanged = true;
        }
    }

    byte[] ReadExact(int n)
    {
        var buf = new byte[n];
        stream!.ReadExactly(buf);
        return buf;
    }

    public void Dispose() => tcp.Dispose();

    sealed class Reader(byte[] b)
    {
        int p;
        public uint U32() { var v = BitConverter.ToUInt32(b, p); p += 4; return v; }
        public int I32() { var v = BitConverter.ToInt32(b, p); p += 4; return v; }
        public ushort U16() { var v = BitConverter.ToUInt16(b, p); p += 2; return v; }
        public void Skip(int n) => p += n;
        public string Str()
        {
            int n = U16();
            var s = n > 0 ? Encoding.UTF8.GetString(b, p, n).TrimEnd('\0') : "";
            p += n;
            return s;
        }
    }
}
