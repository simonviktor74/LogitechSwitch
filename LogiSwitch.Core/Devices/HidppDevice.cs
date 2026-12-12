using System.Text;
using LogiSwitch.Core.Protocol;
using LogiSwitch.Core.Transport;

namespace LogiSwitch.Core.Devices;

/// <summary>A device reachable through an endpoint at a given device index.</summary>
public sealed class HidppDevice
{
    public HidppEndpoint Endpoint { get; }
    public byte Index { get; }
    public string Name { get; private set; } = "?";
    public DeviceKind Kind { get; private set; } = DeviceKind.Unknown;
    public double Protocol { get; private set; }
    public Dictionary<byte, ushort> FeaturesByIndex { get; } = new();

    public HidppDevice(HidppEndpoint ep, byte index) { Endpoint = ep; Index = index; }

    public bool IsKeyboard => Kind == DeviceKind.Keyboard;
    public bool IsMouse => Kind is DeviceKind.Mouse or DeviceKind.Trackpad or DeviceKind.Trackball;
    public string TypeName => Kind.ToString().ToLowerInvariant();

    /// <summary>HID++ 2.0 call with a couple of retries on timeout (a sleeping device can drop one).</summary>
    public async Task<byte[]> Call(byte feat, byte fn, params byte[] args)
    {
        var (payload, error) = await TryCall(feat, fn, args);
        return error == null ? payload! : throw error;
    }

    /// <summary>Like <see cref="Call"/>, but returns the failure instead of throwing it.</summary>
    public async Task<(byte[]? Payload, HidppException? Error)> TryCall(byte feat, byte fn, params byte[] args)
    {
        for (int attempt = 0; ; attempt++)
        {
            var result = await Endpoint.TryRequestAsync(Index, feat, fn, args);
            if (result.Error is not { Code: -1 } || attempt >= 2) return result;
        }
    }

    /// <summary>Ping with root.getProtocolVersion. Returns false if nothing answers at this index.</summary>
    public async Task<bool> PingAsync(int attempts = 3, int timeoutMs = 1500)
    {
        // A sleeping device may need a moment to wake; retry timeouts, but give up on an explicit error.
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            var (r, error) = await Endpoint.TryRequestAsync(Index, 0x00, 1, [0, 0, 0x5A], timeoutMs: timeoutMs);
            if (error == null)
            {
                Protocol = r![0] + r[1] / 10.0;
                return r[0] >= 2; // HID++ 2.0 or later
            }
            if (error.Code != -1) return false;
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
        FeaturesByIndex.Clear();
        Kind = DeviceKind.Unknown;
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
            try { Kind = (DeviceKind)(await Call(dn, 2))[0]; } catch (HidppException) { }
        }
        if (Kind == DeviceKind.Unknown) Kind = GuessKind(FeaturesByIndex.Values);
    }

    /// <summary>Device type from its features, for devices that don't report one.</summary>
    public static DeviceKind GuessKind(IEnumerable<ushort> features)
    {
        var set = features.ToHashSet();
        if (set.Overlaps([Feature.AdjustableDpi, Feature.HiresWheel, Feature.SmartShift, Feature.ThumbWheel]))
            return DeviceKind.Mouse;
        if (set.Overlaps([Feature.DisableKeys, Feature.FnInversion, Feature.Backlight2, Feature.LockKeyState]))
            return DeviceKind.Keyboard;
        return DeviceKind.Unknown;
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
        int count = r[0], current = r[1] + 1;
        if (count is < 1 or > 6 || current > count)
            throw new HidppException($"implausible host info ({count} channels, current {current})", -3);
        return (count, current);
    }

    /// <summary>Switch to channel (1-based). The device leaves immediately and usually never replies.</summary>
    public async Task SetHostAsync(int channel)
    {
        var error = await TrySetHostAsync(channel);
        if (error != null) throw error;
    }

    /// <summary>Like <see cref="SetHostAsync"/>, but returns the failure (null when the command was sent).</summary>
    public async Task<HidppException?> TrySetHostAsync(int channel)
    {
        var f = Find(Feature.ChangeHost);
        if (f == null) return new HidppException("device has no CHANGE_HOST", 0);
        var (_, error) = await Endpoint.TryRequestAsync(Index, f.Value, 1, [(byte)(channel - 1)], expectReply: false);
        return error;
    }

    // ---- REPROG_CONTROLS_V4 (0x1B04) ----

    public async Task<List<ReprogControl>> GetControlsAsync()
    {
        var f = Find(Feature.ReprogControlsV4) ?? throw new HidppException("device has no REPROG_CONTROLS_V4", 0);
        int count = (await Call(f, 0))[0];
        var list = new List<ReprogControl>();
        for (byte i = 0; i < count; i++)
        {
            var r = await Call(f, 1, i);
            list.Add(new ReprogControl((ushort)(r[0] << 8 | r[1]), (ushort)(r[2] << 8 | r[3]), r[4], r[8]));
        }
        return list;
    }

    /// <summary>Divert (true) or restore (false) a control. Non-persistent: a power cycle restores it too.</summary>
    public async Task SetDivertAsync(ushort cid, bool divert)
    {
        var error = await TrySetDivertAsync(cid, divert);
        if (error != null) throw error;
    }

    /// <summary>Like <see cref="SetDivertAsync"/>, but returns the failure (null on success).</summary>
    public async Task<HidppException?> TrySetDivertAsync(ushort cid, bool divert)
    {
        var f = Find(Feature.ReprogControlsV4);
        if (f == null) return new HidppException("device has no REPROG_CONTROLS_V4", 0);
        // flags: bit0 divert, bit1 divert-valid
        var (_, error) = await TryCall(f.Value, 3, (byte)(cid >> 8), (byte)cid, (byte)(divert ? 0x03 : 0x02), 0, 0);
        return error;
    }

    /// <summary>Restore a control with a single request and a short wait, for when the caller is in a hurry.</summary>
    public async Task<HidppException?> TryRestoreOnceAsync(ushort cid, int timeoutMs)
    {
        var f = Find(Feature.ReprogControlsV4);
        if (f == null) return new HidppException("device has no REPROG_CONTROLS_V4", 0);
        var (_, error) = await Endpoint.TryRequestAsync(Index, f.Value, 3,
            [(byte)(cid >> 8), (byte)cid, 0x02, 0, 0], timeoutMs: timeoutMs);
        return error;
    }

    public async Task<bool> IsDivertedAsync(ushort cid)
    {
        var f = Find(Feature.ReprogControlsV4) ?? throw new HidppException("device has no REPROG_CONTROLS_V4", 0);
        var r = await Call(f, 2, (byte)(cid >> 8), (byte)cid);
        return (r[2] & 0x01) != 0;
    }

    public override string ToString() => $"{Name} ({TypeName}) @ {Endpoint.Name} idx {Index:X2}";
}
