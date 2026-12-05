using LogiSwitch.Core.Protocol;
using LogiSwitch.Core.Transport;

namespace LogiSwitch.Core.Devices;

/// <summary>
/// The open Logitech HID++ endpoints and the online devices behind them.
///
/// A Bluetooth device that is paired but connected to another computer still shows up in Windows,
/// but nothing answers on it and reading from it fails. Such endpoints are closed again right away
/// and remembered in <see cref="EmptyPaths"/>, so they are not reopened over and over; they are only
/// probed again when a device is actually needed (see <see cref="RescanAsync"/>).
/// </summary>
public sealed class DeviceSession : IDisposable
{
    readonly List<HidppEndpoint> _endpoints;
    readonly List<HidppDevice> _devices;
    readonly HashSet<string> _emptyPaths;

    // What answered on each Bluetooth path the last time it was here (kept across sessions). Lets an away
    // mouse be probed less often than an away keyboard: the keyboard coming back must be noticed quickly,
    // the mouse is only needed when a key is pressed.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> MousePaths =
        new(StringComparer.OrdinalIgnoreCase);

    DeviceSession(List<HidppEndpoint> endpoints, List<HidppDevice> devices, HashSet<string> emptyPaths)
    {
        _endpoints = endpoints;
        _devices = devices;
        _emptyPaths = emptyPaths;
    }

    /// <summary>Endpoints that have at least one device (or are receivers, which can gain one).</summary>
    public IReadOnlyList<HidppEndpoint> Endpoints { get { lock (_endpoints) return _endpoints.ToList(); } }

    public IReadOnlyList<HidppDevice> Devices { get { lock (_devices) return _devices.ToList(); } }

    /// <summary>Device paths that were present but had no device answering (e.g. a Bluetooth device that is away).</summary>
    public IReadOnlyCollection<string> EmptyPaths { get { lock (_emptyPaths) return _emptyPaths.ToList(); } }

    /// <summary>Every device path this session has looked at.</summary>
    public HashSet<string> KnownPaths()
    {
        var known = Endpoints.Select(e => e.DevicePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        known.UnionWith(EmptyPaths);
        return known;
    }

    /// <summary>
    /// Close endpoints that stopped working and forget their devices, so their paths count as new and are
    /// opened again when they show up. Otherwise a keyboard whose connection broke while it stayed (or
    /// came back) would never be looked at again. Returns how many were dropped.
    /// </summary>
    public int DropDeadEndpoints()
    {
        List<HidppEndpoint> dead;
        lock (_endpoints)
        {
            dead = _endpoints.Where(e => !e.IsAlive).ToList();
            _endpoints.RemoveAll(e => !e.IsAlive);
        }
        lock (_devices) _devices.RemoveAll(d => dead.Contains(d.Endpoint));
        foreach (var e in dead) e.Dispose();
        return dead.Count;
    }

    public HidppDevice? Keyboard => Devices.FirstOrDefault(d => d.IsKeyboard && d.Endpoint.IsAlive);

    public HidppDevice? Mouse => Devices.FirstOrDefault(d => d.IsMouse && d.Endpoint.IsAlive && d.Find(Feature.ChangeHost) != null);

    /// <summary>Find a device by "mouse", "keyboard" or part of its name.</summary>
    public HidppDevice? Pick(string what) => what.ToLowerInvariant() switch
    {
        "mouse" => Mouse,
        "keyboard" => Keyboard,
        _ => Devices.FirstOrDefault(d => d.Name.Contains(what, StringComparison.OrdinalIgnoreCase)),
    };

    /// <summary>
    /// Look again for a mouse that did not answer before (asleep, or a Bluetooth mouse that came back).
    /// </summary>
    public async Task<HidppDevice?> FindMouseAgainAsync()
    {
        if (Mouse == null) await RescanAsync(includeEmptyPaths: true);
        return Mouse;
    }

    /// <summary>
    /// Ping receiver slots that had no device, and add any that answer now (a device that woke up, or a
    /// keyboard that came back to this computer's receiver). With <paramref name="includeEmptyPaths"/>,
    /// also reopen the Bluetooth endpoints that were empty before.
    /// </summary>
    public async Task RescanAsync(bool includeEmptyPaths = false, bool includeAwayMice = true)
    {
        foreach (var ep in Endpoints.Where(e => e.IsAlive))
        {
            foreach (var idx in SlotsOf(ep))
            {
                if (Devices.Any(d => d.Endpoint == ep && d.Index == idx && ep.IsAlive)) continue;
                var d = new HidppDevice(ep, idx);
                if (!await d.PingAsync(attempts: 1, timeoutMs: 800)) continue;
                if (await TryLoadAsync(d, TextWriter.Null)) lock (_devices) _devices.Add(d);
            }
        }

        if (!includeEmptyPaths) return;
        foreach (var path in EmptyPaths)
        {
            if (!includeAwayMice && MousePaths.ContainsKey(path)) continue;
            var ep = HidppEndpoint.TryOpen(path);
            if (ep == null) continue;
            var found = await ProbeAsync(ep, TextWriter.Null, attempts: 1);
            if (found.Count == 0) { ep.Dispose(); continue; }
            lock (_emptyPaths) _emptyPaths.Remove(path);
            lock (_endpoints) _endpoints.Add(ep);
            lock (_devices) _devices.AddRange(found);
        }
    }

    /// <summary>Open and probe endpoints that appeared after the session was opened.</summary>
    public async Task AddPathsAsync(IEnumerable<string> paths, TextWriter? log = null)
    {
        foreach (var path in paths)
        {
            var ep = HidppEndpoint.TryOpen(path);
            if (ep == null) continue;
            var found = await ProbeAsync(ep, log ?? TextWriter.Null, attempts: ep.IsReceiver ? 3 : 1);
            if (found.Count == 0 && !ep.IsReceiver)
            {
                ep.Dispose();
                lock (_emptyPaths) _emptyPaths.Add(path);
                continue;
            }
            lock (_endpoints) _endpoints.Add(ep);
            lock (_devices) _devices.AddRange(found);
        }
    }

    static IEnumerable<byte> SlotsOf(HidppEndpoint ep) =>
        ep.IsReceiver ? Enumerable.Range(1, 6).Select(i => (byte)i) : [(byte)0xFF];

    /// <summary>Ping each device slot of an endpoint and load the devices that answer.</summary>
    static async Task<List<HidppDevice>> ProbeAsync(HidppEndpoint ep, TextWriter log, int attempts = 3)
    {
        var found = new List<HidppDevice>();
        foreach (var idx in SlotsOf(ep))
        {
            var d = new HidppDevice(ep, idx);
            if (!await d.PingAsync(attempts)) continue;
            if (await TryLoadAsync(d, log)) found.Add(d);
        }
        if (!ep.IsReceiver && found.Count > 0)
        {
            if (found.Any(d => d.IsMouse)) MousePaths[ep.DevicePath] = true;
            else MousePaths.TryRemove(ep.DevicePath, out _);
        }
        return found;
    }

    /// <summary>Open every HID++ endpoint, ping each device slot and load the devices that answer.</summary>
    public static async Task<DeviceSession> OpenAsync(TextWriter? log = null)
    {
        log ??= TextWriter.Null;
        var endpoints = new List<HidppEndpoint>();
        var devices = new List<HidppDevice>();
        var empty = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var ep in HidppEndpoint.OpenAll(log))
        {
            // A direct (Bluetooth) device that is away answers nothing: one quick try is enough.
            var found = await ProbeAsync(ep, log, attempts: ep.IsReceiver ? 3 : 1);
            if (found.Count > 0 || ep.IsReceiver)
            {
                endpoints.Add(ep);
                devices.AddRange(found);
            }
            else
            {
                empty.Add(ep.DevicePath);
                ep.Dispose();
            }
        }
        return new DeviceSession(endpoints, devices, empty);
    }

    /// <summary>
    /// Read the device's name, type and features. A device that is still connecting (typical right after a
    /// Bluetooth reconnect) can reject requests for a moment, so retry a few times.
    /// </summary>
    static async Task<bool> TryLoadAsync(HidppDevice d, TextWriter log)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await d.LoadAsync();
                return true;
            }
            catch (HidppException ex) when (attempt < 3 && d.Endpoint.IsAlive)
            {
                log.WriteLine($"  {d.Endpoint.Name} idx {d.Index:X2}: {ex.Message}, retrying");
                await Task.Delay(500 * attempt);
            }
            catch (HidppException ex)
            {
                log.WriteLine($"  ! {d.Endpoint.Name} idx {d.Index:X2}: {ex.Message}, skipped");
                return false;
            }
        }
    }

    public void Dispose()
    {
        foreach (var e in Endpoints) e.Dispose();
    }
}
