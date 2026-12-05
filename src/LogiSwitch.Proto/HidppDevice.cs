using System.Text;

namespace LogiSwitch.Proto;

/// <summary>HID++ 2.0 feature IDs used by this prototype.</summary>
public static class Feature
{
    public const ushort Root = 0x0000;
    public const ushort FeatureSet = 0x0001;
    public const ushort DeviceName = 0x0005;
    public const ushort ChangeHost = 0x1814;
    public const ushort HostsInfo = 0x1815;
    public const ushort ReprogControlsV4 = 0x1B04;

    public static string Describe(ushort id) => id switch
    {
        0x0000 => "ROOT", 0x0001 => "FEATURE_SET", 0x0003 => "DEVICE_FW_VERSION",
        0x0005 => "DEVICE_NAME", 0x0007 => "DEVICE_FRIENDLY_NAME", 0x0020 => "CONFIG_CHANGE",
        0x1000 => "BATTERY_STATUS", 0x1004 => "UNIFIED_BATTERY", 0x1814 => "CHANGE_HOST",
        0x1815 => "HOSTS_INFO", 0x1B00 => "REPROG_CONTROLS", 0x1B04 => "REPROG_CONTROLS_V4",
        0x1D4B => "WIRELESS_DEVICE_STATUS", 0x1981 => "BACKLIGHT", 0x1982 => "BACKLIGHT2",
        0x2110 => "SMART_SHIFT", 0x2121 => "HIRES_WHEEL", 0x2150 => "THUMB_WHEEL",
        0x2201 => "ADJUSTABLE_DPI", 0x40A3 => "FN_INVERSION", 0x4100 => "ENCRYPTION",
        0x4220 => "LOCK_KEY_STATE", 0x4521 => "DISABLE_KEYS", 0x4531 => "MULTIPLATFORM",
        0x00C2 => "DFUCONTROL", 0x00D0 => "DFU", 0x1802 => "DEVICE_RESET", 0x1803 => "GPIO_ACCESS",
        0x1805 => "OOB_STATE", 0x1830 => "POWER_MODES", 0x1890 => "RF_REPORT",
        0x18A1 => "LED_SW_CONTROL", 0x1DF3 => "EQUAD_DJ_DEBUG",
        _ => "",
    };
}

/// <summary>A device reachable through an endpoint at a given device index.</summary>
public sealed class HidppDevice
{
    public HidppEndpoint Endpoint { get; }
    public byte Index { get; }
    public string Name { get; private set; } = "?";
    public int DeviceType { get; private set; } = -1; // 0 keyboard, 3 mouse, ...
    public double Protocol { get; private set; }
    public Dictionary<byte, ushort> FeaturesByIndex { get; } = new();

    public HidppDevice(HidppEndpoint ep, byte index) { Endpoint = ep; Index = index; }

    public bool IsKeyboard => DeviceType == 0;
    public bool IsMouse => DeviceType is 3 or 4 or 5;
    public string TypeName => DeviceType switch
    {
        0 => "keyboard", 1 => "remote", 2 => "numpad", 3 => "mouse", 4 => "trackpad",
        5 => "trackball", 6 => "presenter", 7 => "receiver", _ => "unknown",
    };

    /// <summary>HID++ 2.0 call with a couple of retries on timeout (Options+ or a sleeping device can drop one).</summary>
    public async Task<byte[]> Call(byte feat, byte fn, params byte[] args)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return await Endpoint.RequestAsync(Index, feat, fn, args); }
            catch (HidppException ex) when (ex.Code == -1 && attempt < 2) { }
        }
    }

    /// <summary>Ping with root.getProtocolVersion. Returns false if nothing answers at this index.</summary>
    public async Task<bool> PingAsync()
    {
        // A sleeping device may need a moment to wake; retry timeouts, but give up on an explicit error.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var r = await Endpoint.RequestAsync(Index, 0x00, 1, [0, 0, 0x5A], timeoutMs: 1500);
                Protocol = r[0] + r[1] / 10.0;
                return r[0] >= 2; // HID++ 2.0 or later
            }
            catch (HidppException ex) when (ex.Code == -1) { }
            catch (HidppException) { return false; }
        }
        return false;
    }

    public async Task<byte> GetFeatureIndexAsync(ushort featureId)
    {
        var r = await Call(0x00, 0, (byte)(featureId >> 8), (byte)featureId);
        return r[0];
    }

    /// <summary>Read the device name, type and full feature table.</summary>
    public async Task LoadAsync()
    {
        var fs = await GetFeatureIndexAsync(Feature.FeatureSet);
        if (fs != 0)
        {
            var count = (await Call(fs, 0))[0];
            FeaturesByIndex[0] = Feature.Root;
            for (byte i = 1; i <= count; i++)
            {
                var r = await Call(fs, 1, i);
                FeaturesByIndex[i] = (ushort)(r[0] << 8 | r[1]);
            }
        }

        var dn = Find(Feature.DeviceName) ?? await GetFeatureIndexAsync(Feature.DeviceName);
        if (dn != 0)
        {
            int len = (await Call(dn, 0))[0];
            var sb = new StringBuilder();
            while (sb.Length < len)
            {
                var r = await Call(dn, 1, (byte)sb.Length);
                foreach (var b in r) { if (b == 0 || sb.Length >= len) break; sb.Append((char)b); }
                if (r[0] == 0) break;
            }
            Name = sb.ToString();
            try { DeviceType = (await Call(dn, 2))[0]; } catch (HidppException) { }
        }
    }

    public byte? Find(ushort featureId)
    {
        foreach (var kv in FeaturesByIndex) if (kv.Value == featureId && (kv.Key != 0 || featureId == 0)) return kv.Key;
        return null;
    }

    // ---- CHANGE_HOST (0x1814) ----

    /// <summary>Returns (number of hosts, current host 1-based).</summary>
    public async Task<(int count, int current)> GetHostInfoAsync()
    {
        var f = Find(Feature.ChangeHost) ?? throw new HidppException("device has no CHANGE_HOST", 0);
        var r = await Call(f, 0);
        return (r[0], r[1] + 1);
    }

    /// <summary>Switch to channel (1-based). The device leaves immediately and usually never replies.</summary>
    public async Task SetHostAsync(int channel)
    {
        var f = Find(Feature.ChangeHost) ?? throw new HidppException("device has no CHANGE_HOST", 0);
        await Endpoint.RequestAsync(Index, f, 1, [(byte)(channel - 1)], expectReply: false);
    }

    // ---- REPROG_CONTROLS_V4 (0x1B04) ----

    public sealed record Control(ushort Cid, ushort Tid, byte Flags, byte AddFlags)
    {
        public bool Divertable => (Flags & 0x20) != 0;
        public bool PersistDivertable => (Flags & 0x40) != 0;
        public string FlagText =>
            string.Join(",", new[] { (0x01, "mse"), (0x02, "fn"), (0x04, "nonstd"), (0x08, "fntoggle"),
                (0x10, "reprog"), (0x20, "divertable"), (0x40, "persist"), (0x80, "virtual") }
                .Where(f => (Flags & f.Item1) != 0).Select(f => f.Item2));
    }

    public async Task<List<Control>> GetControlsAsync()
    {
        var f = Find(Feature.ReprogControlsV4) ?? throw new HidppException("device has no REPROG_CONTROLS_V4", 0);
        int count = (await Call(f, 0))[0];
        var list = new List<Control>();
        for (byte i = 0; i < count; i++)
        {
            var r = await Call(f, 1, i);
            list.Add(new Control((ushort)(r[0] << 8 | r[1]), (ushort)(r[2] << 8 | r[3]), r[4], r[8]));
        }
        return list;
    }

    /// <summary>Divert (true) or restore (false) a control. Non-persistent: a power cycle restores it too.</summary>
    public async Task SetDivertAsync(ushort cid, bool divert)
    {
        var f = Find(Feature.ReprogControlsV4) ?? throw new HidppException("device has no REPROG_CONTROLS_V4", 0);
        // flags: bit0 divert, bit1 divert-valid
        await Call(f, 3, (byte)(cid >> 8), (byte)cid, (byte)(divert ? 0x03 : 0x02), 0, 0);
    }

    public async Task<bool> IsDivertedAsync(ushort cid)
    {
        var f = Find(Feature.ReprogControlsV4) ?? throw new HidppException("device has no REPROG_CONTROLS_V4", 0);
        var r = await Call(f, 2, (byte)(cid >> 8), (byte)cid);
        return (r[2] & 0x01) != 0;
    }

    public override string ToString() => $"{Name} ({TypeName}) @ {Endpoint.Name} idx {Index:X2}";
}
