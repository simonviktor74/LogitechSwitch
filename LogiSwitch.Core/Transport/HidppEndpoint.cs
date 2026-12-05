using HidSharp;
using LogiSwitch.Core.Protocol;

namespace LogiSwitch.Core.Transport;

/// <summary>
/// One Logitech HID++ "pipe" on Windows: either a receiver (Unifying/Bolt, devices at index 1..6)
/// or a device connected directly over Bluetooth/USB (device index 0xFF).
///
/// Windows splits the vendor HID interface into separate top-level collections:
///   short reports (ID 0x10, 7 bytes)  -> usage FF00:0001
///   long reports  (ID 0x11, 20 bytes) -> usage FF00:0002 (or FF43:0202 on Bluetooth)
/// A report must be written to the collection that owns its report ID, and incoming
/// reports arrive on whichever collection owns their ID, so we read from both.
/// </summary>
public sealed class HidppEndpoint : IDisposable
{
    public const byte ShortId = 0x10, LongId = 0x11;
    public const int ShortLen = 7, LongLen = 20;

    // Known Logitech receiver product IDs (Unifying, Nano, Lightspeed, Bolt).
    static readonly HashSet<int> ReceiverPids = new()
    {
        0xC52B, 0xC532, 0xC517, 0xC52F, 0xC526, 0xC52E, 0xC531, 0xC534, 0xC539,
        0xC53A, 0xC53F, 0xC541, 0xC545, 0xC547, 0xC548,
    };

    public string Name { get; }
    public int ProductId { get; }
    public bool IsReceiver => ReceiverPids.Contains(ProductId);
    public bool HasShortCollection => _short != null;

    /// <summary>False once the device went away (e.g. a Bluetooth device switched to another host).</summary>
    public bool IsAlive { get; private set; } = true;

    /// <summary>Raised once when the endpoint stops working because the device went away.</summary>
    public event Action<HidppEndpoint>? Closed;

    readonly IHidReportStream? _short;
    readonly IHidReportStream _long;
    readonly List<Waiter> _waiters = new();
    int _softwareIdCounter;
    readonly CancellationTokenSource _cts = new();

    /// <summary>Raised for every incoming report that did not answer a pending request.</summary>
    public event Action<HidppEndpoint, byte[]>? Notification;
    /// <summary>Raised for every incoming report (for raw logging).</summary>
    public event Action<HidppEndpoint, byte[]>? Raw;

    sealed record Waiter(Func<byte[], bool> Match, TaskCompletionSource<byte[]> Tcs);

    /// <summary>Windows device path of the long-report collection; identifies this endpoint.</summary>
    public string DevicePath { get; }

    HidppEndpoint(string name, int pid, string path, IHidReportStream? shortStream, IHidReportStream longStream)
    {
        Name = name; ProductId = pid; DevicePath = path; _short = shortStream; _long = longStream;
        StartReader(_long);
        if (_short != null) StartReader(_short);
    }

    /// <summary>Device paths of all Logitech HID++ endpoints present right now (cheap; opens nothing).</summary>
    public static HashSet<string> PresentPaths() =>
        FindCollections().Select(c => c.Long.DevicePath).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The short and long HID++ collections of each Logitech interface.</summary>
    static IEnumerable<(HidDevice? Short, HidDevice Long)> FindCollections()
    {
        var all = DeviceList.Local.GetHidDevices(0x046D).ToList();

        // Group collections that belong to the same physical interface.
        // Windows device paths look like ...&mi_02&col01#... ; strip the &colNN part.
        foreach (var group in all.GroupBy(d => InterfaceKey(d.DevicePath)))
        {
            HidDevice? shortDev = null, longDev = null;
            foreach (var d in group)
            {
                var kind = Classify(d);
                if (kind == ShortLen) shortDev = d;
                else if (kind == LongLen) longDev = d;
            }
            if (longDev != null) yield return (shortDev, longDev);
        }
    }

    /// <summary>Find and open all Logitech HID++ endpoints on this machine.</summary>
    public static List<HidppEndpoint> OpenAll(TextWriter log)
    {
        var result = new List<HidppEndpoint>();
        foreach (var (shortDev, longDev) in FindCollections())
        {
            var ep = Open(shortDev, longDev, log);
            if (ep != null) result.Add(ep);
        }
        return result;
    }

    /// <summary>Open the endpoint whose long-report collection has this device path, if it is present.</summary>
    public static HidppEndpoint? TryOpen(string devicePath)
    {
        foreach (var (shortDev, longDev) in FindCollections())
            if (string.Equals(longDev.DevicePath, devicePath, StringComparison.OrdinalIgnoreCase))
                return Open(shortDev, longDev, TextWriter.Null);
        return null;
    }

    static HidppEndpoint? Open(HidDevice? shortDev, HidDevice longDev, TextWriter log)
    {
        string name;
        try { name = longDev.GetProductName(); } catch { name = ""; }
        if (string.IsNullOrWhiteSpace(name)) name = "Logitech device";
        var ls = OpenStream(longDev, out var error);
        if (ls == null)
        {
            log.WriteLine($"  ! could not open {name} ({longDev.ProductID:X4}): {error}");
            return null;
        }
        var ss = shortDev == null ? null : OpenStream(shortDev, out _); // optional
        return new HidppEndpoint($"{name} [{longDev.ProductID:X4}]".Trim(), longDev.ProductID, longDev.DevicePath, ss, ls);
    }

    /// <summary>
    /// Open one collection. On Windows with plain Win32 calls, so a device that goes away doesn't throw
    /// (see <see cref="WindowsHidStream"/>); elsewhere through HidSharp.
    /// </summary>
    static IHidReportStream? OpenStream(HidDevice d, out string error)
    {
        error = "";
        try
        {
            if (!OperatingSystem.IsWindows()) return new HidSharpReportStream(d.Open());
            var s = WindowsHidStream.TryOpen(d.DevicePath, d.GetMaxInputReportLength(), d.GetMaxOutputReportLength(), out var code);
            if (s == null) error = $"Windows error {code}";
            return s;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    /// <summary>Key that is equal for all HID collections of one physical interface.</summary>
    public static string InterfaceKey(string path)
    {
        // e.g. hid#vid_046d&pid_c52b&mi_02&col01#8&2aefa426&0&0000#{guid}
        // Collections of one interface differ only in "&colNN" and the last "&NNNN" of the instance id.
        var p = path.ToLowerInvariant();
        p = System.Text.RegularExpressions.Regex.Replace(p, "&col[0-9a-f]+", "");
        p = System.Text.RegularExpressions.Regex.Replace(p, "&[0-9a-f]{4}#", "#");
        return p;
    }

    // Device path -> ShortLen, LongLen, or 0 for "not HID++". Probing a collection that Windows owns
    // (keyboard, mouse) can throw, so each path is probed once, not on every periodic check.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Classified =
        new(StringComparer.OrdinalIgnoreCase);

    static int Classify(HidDevice d) => Classified.GetOrAdd(d.DevicePath, _ =>
    {
        int outLen;
        try { outLen = d.GetMaxOutputReportLength(); } catch { return 0; }
        return (outLen == ShortLen || outLen == LongLen) && IsVendorHidpp(d) ? outLen : 0;
    });

    static bool IsVendorHidpp(HidDevice d)
    {
        try
        {
            var desc = d.GetReportDescriptor();
            foreach (var item in desc.DeviceItems)
                foreach (var usage in item.Usages.GetAllValues())
                {
                    uint page = usage >> 16;
                    if (page == 0xFF00 || page == 0xFF43) return true;
                }
            return false;
        }
        catch { return true; } // if we can't parse, trust the report length
    }

    void StartReader(IHidReportStream s)
    {
        var t = new Thread(() =>
        {
            var buf = new byte[s.InputReportLength];
            while (!_cts.IsCancellationRequested)
            {
                if (!s.TryRead(buf, out var n))
                {
                    // The device went away (or we closed the stream ourselves).
                    if (!_cts.IsCancellationRequested) MarkClosed();
                    break;
                }
                if (n <= 0) continue;
                var data = buf.Take(n).ToArray();
                if (data[0] != ShortId && data[0] != LongId) continue;
                Dispatch(data);
            }
        }) { IsBackground = true, Name = "hidpp-reader " + Name };
        t.Start();
    }

    static readonly bool Debug = Environment.GetEnvironmentVariable("LOGISWITCH_DEBUG") == "1";

    void Dispatch(byte[] data)
    {
        if (Debug) Console.WriteLine($"    <- {Name} {Convert.ToHexString(data)}");
        Raw?.Invoke(this, data);
        Waiter? hit = null;
        lock (_waiters)
        {
            hit = _waiters.FirstOrDefault(w => w.Match(data));
            if (hit != null) _waiters.Remove(hit);
        }
        if (hit != null) hit.Tcs.TrySetResult(data);
        else Notification?.Invoke(this, data);
    }

    /// <summary>Send a raw report. Returns false if the device is gone or did not take it.</summary>
    public bool TryWrite(byte[] report)
    {
        var s = report[0] == ShortId ? _short : _long;
        if (s == null) throw new InvalidOperationException("This endpoint has no short-report collection.");
        if (Debug) Console.WriteLine($"    -> {Name} {Convert.ToHexString(report)}");
        return s.TryWrite(report);
    }

    /// <summary>
    /// Send a HID++ 2.0 request (long report) and wait for the matching reply.
    /// Returns the reply payload (bytes after the 4-byte header), or throws HidppException.
    /// </summary>
    public async Task<byte[]> RequestAsync(byte devIndex, byte featIndex, byte function, byte[]? args = null,
        int timeoutMs = 1500, bool expectReply = true)
    {
        var (payload, error) = await TryRequestAsync(devIndex, featIndex, function, args, timeoutMs, expectReply);
        return error == null ? payload! : throw error;
    }

    /// <summary>
    /// Like <see cref="RequestAsync"/>, but returns the failure instead of throwing it. Used where failure
    /// is normal (pinging empty receiver slots), so debuggers don't fill up with first-chance exceptions.
    /// </summary>
    public async Task<(byte[]? Payload, HidppException? Error)> TryRequestAsync(byte devIndex, byte featIndex,
        byte function, byte[]? args = null, int timeoutMs = 1500, bool expectReply = true)
    {
        // Each request gets its own software id (1-15; 0 is for device notifications). A late reply to an
        // earlier, timed-out request then can't be taken for the answer to this one, which used to give
        // wrong channel numbers and garbled names right after a Bluetooth reconnect.
        var swId = (byte)(Interlocked.Increment(ref _softwareIdCounter) % 15 + 1);
        byte fnSw = (byte)((function << 4) | swId);
        var r = new byte[LongLen];
        r[0] = LongId; r[1] = devIndex; r[2] = featIndex; r[3] = fnSw;
        args?.CopyTo(r, 4);

        if (!IsAlive) return (null, new HidppException($"{Name} is gone", -2));
        if (!expectReply)
        {
            return TryWrite(r) ? (Array.Empty<byte>(), null) : (null, new HidppException($"{Name}: write failed", -2));
        }

        var w = new Waiter(d =>
            d[1] == devIndex && (
                (d[2] == featIndex && d[3] == fnSw) ||                                   // normal reply
                (d[0] == LongId && d[2] == 0xFF && d[3] == featIndex && d[4] == fnSw) ||  // HID++ 2.0 error
                (d[0] == ShortId && d[2] == 0x8F && d[3] == featIndex && d[4] == fnSw)),  // HID++ 1.0 error (e.g. device offline)
            new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (_waiters) _waiters.Add(w);
        if (!TryWrite(r))
        {
            lock (_waiters) _waiters.Remove(w);
            return (null, new HidppException($"{Name}: write failed", -2));
        }

        var where = $"dev {devIndex:X2} feat {featIndex:X2} fn {function}";
        var done = await Task.WhenAny(w.Tcs.Task, Task.Delay(timeoutMs));
        if (done != w.Tcs.Task)
        {
            lock (_waiters) _waiters.Remove(w);
            return (null, new HidppException($"timeout ({where})", -1));
        }
        var d = w.Tcs.Task.Result;
        if (d[2] == 0xFF && d[0] == LongId) return (null, new HidppException($"HID++ 2.0 error 0x{d[5]:X2} ({where})", d[5]));
        if (d[2] == 0x8F) return (null, new HidppException($"HID++ 1.0 error 0x{d[5]:X2} ({where}, device offline?)", d[5]));
        return (d.Skip(4).ToArray(), null);
    }

    void MarkClosed()
    {
        if (!IsAlive) return;
        IsAlive = false;
        Closed?.Invoke(this);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _short?.Dispose();
        _long.Dispose();
    }
}
