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

    /// <summary>Why reading stopped, once <see cref="IsAlive"/> is false (e.g. "Windows error 1167").</summary>
    public string? CloseReason { get; private set; }

    readonly HidStream? _short;
    readonly HidStream _long;
    readonly List<IDisposable> _readers = new();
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

    HidppEndpoint(string name, int pid, string path, HidStream? shortStream, HidStream longStream)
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
        try
        {
            var ls = longDev.Open();
            HidStream? ss = null;
            if (shortDev != null) { try { ss = shortDev.Open(); } catch { /* optional */ } }
            return new HidppEndpoint($"{name} [{longDev.ProductID:X4}]".Trim(), longDev.ProductID, longDev.DevicePath, ss, ls);
        }
        catch (Exception ex)
        {
            log.WriteLine($"  ! could not open {name} ({longDev.ProductID:X4}): {ex.Message}");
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

    // Device path -> ShortLen or LongLen for collections known to be HID++, so they are looked at once.
    // Only a positive answer is remembered: while a Bluetooth keyboard reconnects, its collections can
    // fail or report nonsense for a moment, and remembering "not HID++" hid the keyboard for good.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Classified =
        new(StringComparer.OrdinalIgnoreCase);

    static int Classify(HidDevice d)
    {
        if (Classified.TryGetValue(d.DevicePath, out var known)) return known;
        int outLen;
        try { outLen = d.GetMaxOutputReportLength(); } catch { return 0; }
        var kind = (outLen == ShortLen || outLen == LongLen) && IsVendorHidpp(d) ? outLen : 0;
        if (kind != 0) Classified[d.DevicePath] = kind;
        return kind;
    }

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

    void StartReader(HidStream s)
    {
        // On Windows, read through a Win32 handle of our own: HidSharp's Read throws an IOException when a
        // Bluetooth device leaves in the middle of a read, i.e. on every switch away from a Bluetooth
        // computer. Writes keep going through HidSharp's stream.
        if (OperatingSystem.IsWindows() && TryStartWin32Reader(s.Device)) return;

        // Elsewhere (or if the extra handle can't be opened): HidSharp's stream, which throws when the device goes away.
        s.ReadTimeout = Timeout.Infinite;
        Exception? failure = null;
        StartReaderThread(s.Device.GetMaxInputReportLength(), (byte[] buf, out int n) =>
        {
            while (true)
            {
                try { n = s.Read(buf, 0, buf.Length); return true; }
                catch (TimeoutException) { }
                catch (Exception ex) { failure = ex; n = 0; return false; }
            }
        }, () => failure == null ? "closed" : $"{failure.GetType().Name}: {failure.Message} (0x{failure.HResult:X8})");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    bool TryStartWin32Reader(HidDevice device)
    {
        var reader = WindowsHidReader.TryOpen(device.DevicePath, device.GetMaxInputReportLength(), out _);
        if (reader == null) return false;
        lock (_readers) _readers.Add(reader);
        StartReaderThread(reader.InputReportLength, (byte[] buf, out int n) => reader.TryRead(buf, out n),
            () => reader.LastError == 0 ? "closed" : $"Windows error {reader.LastError}");
        return true;
    }

    delegate bool ReadReport(byte[] buffer, out int count);

    void StartReaderThread(int inputLength, ReadReport read, Func<string> reason)
    {
        var t = new Thread(() =>
        {
            var buf = new byte[inputLength];
            while (!_cts.IsCancellationRequested)
            {
                if (!read(buf, out var n))
                {
                    // The device went away (or we closed the endpoint ourselves).
                    if (!_cts.IsCancellationRequested) MarkClosed(reason());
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

    public void Write(byte[] report)
    {
        var s = report[0] == ShortId ? _short : _long;
        if (s == null) throw new InvalidOperationException("This endpoint has no short-report collection.");
        if (Debug) Console.WriteLine($"    -> {Name} {Convert.ToHexString(report)}");
        lock (s) s.Write(report);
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
            try { Write(r); } catch (Exception ex) when (ex is IOException or ObjectDisposedException) { return (null, new HidppException($"{Name}: write failed: {ex.Message}", -2)); }
            return (Array.Empty<byte>(), null);
        }

        var w = new Waiter(d =>
            d[1] == devIndex && (
                (d[2] == featIndex && d[3] == fnSw) ||                                   // normal reply
                (d[0] == LongId && d[2] == 0xFF && d[3] == featIndex && d[4] == fnSw) ||  // HID++ 2.0 error
                (d[0] == ShortId && d[2] == 0x8F && d[3] == featIndex && d[4] == fnSw)),  // HID++ 1.0 error (e.g. device offline)
            new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (_waiters) _waiters.Add(w);
        try { Write(r); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            lock (_waiters) _waiters.Remove(w);
            return (null, new HidppException($"{Name}: write failed: {ex.Message}", -2));
        }

        var where = $"dev {devIndex:X2} feat {featIndex:X2} fn {function}";
        var done = await Task.WhenAny(w.Tcs.Task, Task.Delay(timeoutMs));
        if (done != w.Tcs.Task)
        {
            lock (_waiters) _waiters.Remove(w);
            return (null, new HidppException($"timeout ({where})", -1));
        }
        if (w.Tcs.Task.IsCanceled) return (null, new HidppException($"{Name} is gone", -2));
        var d = w.Tcs.Task.Result;
        if (d[2] == 0xFF && d[0] == LongId) return (null, new HidppException($"HID++ 2.0 error 0x{d[5]:X2} ({where})", d[5]));
        if (d[2] == 0x8F) return (null, new HidppException($"HID++ 1.0 error 0x{d[5]:X2} ({where}, device offline?)", d[5]));
        return (d.Skip(4).ToArray(), null);
    }

    /// <summary>
    /// Read (sub-id 0x81) or write (0x80) a HID++ 1.0 short register of the receiver itself (device 0xFF).
    /// Returns the register's three bytes (for a write: whatever the receiver echoes), or the failure.
    /// </summary>
    async Task<(byte[]? Value, HidppException? Error)> TryReceiverRegisterAsync(byte subId, byte register,
        byte[]? value = null, int timeoutMs = 1000)
    {
        const byte receiver = 0xFF;
        if (!IsAlive) return (null, new HidppException($"{Name} is gone", -2));
        if (_short == null) return (null, new HidppException($"{Name} has no short-report collection", -2));
        var r = new byte[ShortLen];
        r[0] = ShortId; r[1] = receiver; r[2] = subId; r[3] = register;
        value?.CopyTo(r, 4);

        var w = new Waiter(d =>
            d[0] == ShortId && d[1] == receiver && (
                (d[2] == subId && d[3] == register) ||                    // answer
                (d[2] == 0x8F && d[3] == subId && d[4] == register)),     // HID++ 1.0 error
            new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (_waiters) _waiters.Add(w);
        try { Write(r); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            lock (_waiters) _waiters.Remove(w);
            return (null, new HidppException($"{Name}: write failed: {ex.Message}", -2));
        }

        var where = $"receiver register {register:X2}";
        if (await Task.WhenAny(w.Tcs.Task, Task.Delay(timeoutMs)) != w.Tcs.Task)
        {
            lock (_waiters) _waiters.Remove(w);
            return (null, new HidppException($"timeout ({where})", -1));
        }
        if (w.Tcs.Task.IsCanceled) return (null, new HidppException($"{Name} is gone", -2));
        var d = w.Tcs.Task.Result;
        if (d[2] == 0x8F) return (null, new HidppException($"HID++ 1.0 error 0x{d[5]:X2} ({where})", d[5]));
        return (d.Skip(4).Take(3).ToArray(), null);
    }

    /// <summary>
    /// Make sure a receiver reports devices connecting and disconnecting (HID++ 1.0 register 0x00, the
    /// "wireless notifications" flag). Without it a keyboard coming back to this computer sends no 0x41
    /// notification, so its Easy-Switch keys are never diverted again and the mouse stops following.
    ///
    /// The flag is not on by default: after the receiver is plugged in or the computer starts, it stays
    /// off until some software turns it on (Logitech's own software does; nothing does on a clean install).
    /// Returns true if the flag was off and is now on; false if it was already on or this is no receiver.
    /// Only talks to the receiver, never over the air, so it is cheap to call often.
    /// </summary>
    public async Task<(bool TurnedOn, HidppException? Error)> EnsureConnectionNotificationsAsync()
    {
        if (!IsReceiver) return (false, null);
        const byte notifications = 0x00;
        const byte wirelessFlag = 0x01; // in the middle byte: 0x000100
        var (value, error) = await TryReceiverRegisterAsync(0x81, notifications);
        if (error != null) return (false, error);
        if ((value![1] & wirelessFlag) != 0) return (false, null);
        var (_, writeError) = await TryReceiverRegisterAsync(0x80, notifications,
            [value[0], (byte)(value[1] | wirelessFlag), value[2]]);
        return writeError != null ? (false, writeError) : (true, null);
    }

    void MarkClosed(string reason)
    {
        if (!IsAlive) return;
        CloseReason = reason;
        IsAlive = false;
        if (Debug) Console.WriteLine($"    xx {Name} closed: {reason}");
        // Nothing will answer any more: let pending requests fail now instead of timing out.
        List<Waiter> pending;
        lock (_waiters) { pending = _waiters.ToList(); _waiters.Clear(); }
        foreach (var w in pending) w.Tcs.TrySetCanceled();
        Closed?.Invoke(this);
    }

    public void Dispose()
    {
        _cts.Cancel();
        lock (_readers) { foreach (var r in _readers) r.Dispose(); _readers.Clear(); }
        try { _short?.Dispose(); } catch { }
        try { _long.Dispose(); } catch { }
    }
}
