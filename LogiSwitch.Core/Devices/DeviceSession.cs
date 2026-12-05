using LogiSwitch.Core.Protocol;
using LogiSwitch.Core.Transport;

namespace LogiSwitch.Core.Devices;

/// <summary>All open Logitech HID++ endpoints and the online devices behind them.</summary>
public sealed class DeviceSession : IDisposable
{
    public IReadOnlyList<HidppEndpoint> Endpoints { get; }
    public IReadOnlyList<HidppDevice> Devices => _devices;

    readonly List<HidppDevice> _devices;

    DeviceSession(List<HidppEndpoint> endpoints, List<HidppDevice> devices)
    {
        Endpoints = endpoints;
        _devices = devices;
    }

    public HidppDevice? Keyboard => Devices.FirstOrDefault(d => d.IsKeyboard);

    public HidppDevice? Mouse => Devices.FirstOrDefault(d => d.IsMouse && d.Find(Feature.ChangeHost) != null);

    /// <summary>Find a device by "mouse", "keyboard" or part of its name.</summary>
    public HidppDevice? Pick(string what) => what.ToLowerInvariant() switch
    {
        "mouse" => Mouse,
        "keyboard" => Keyboard,
        _ => Devices.FirstOrDefault(d => d.Name.Contains(what, StringComparison.OrdinalIgnoreCase)),
    };

    /// <summary>
    /// Look again for devices that did not answer when the session was opened, e.g. a mouse that was
    /// asleep. Returns the mouse if one is found.
    /// </summary>
    public async Task<HidppDevice?> FindMouseAgainAsync()
    {
        if (Mouse == null) await RescanAsync();
        return Mouse;
    }

    /// <summary>
    /// Ping the receiver slots and Bluetooth endpoints that had no device, and add any that answer now
    /// (a device that woke up, or a keyboard that came back to this computer's receiver).
    /// </summary>
    public async Task RescanAsync()
    {
        foreach (var ep in Endpoints.Where(e => e.IsAlive))
        {
            foreach (var idx in SlotsOf(ep))
            {
                if (_devices.Any(d => d.Endpoint == ep && d.Index == idx)) continue;
                var d = new HidppDevice(ep, idx);
                if (!await d.PingAsync()) continue;
                if (await TryLoadAsync(d, TextWriter.Null)) _devices.Add(d);
            }
        }
    }

    static IEnumerable<byte> SlotsOf(HidppEndpoint ep) =>
        ep.IsReceiver ? Enumerable.Range(1, 6).Select(i => (byte)i) : [(byte)0xFF];

    /// <summary>Open every HID++ endpoint, ping each device slot and load the devices that answer.</summary>
    public static async Task<DeviceSession> OpenAsync(TextWriter? log = null)
    {
        log ??= TextWriter.Null;
        var endpoints = HidppEndpoint.OpenAll(log);
        var devices = new List<HidppDevice>();
        foreach (var ep in endpoints)
        {
            foreach (var idx in SlotsOf(ep))
            {
                var d = new HidppDevice(ep, idx);
                if (!await d.PingAsync()) continue;
                if (await TryLoadAsync(d, log)) devices.Add(d);
            }
        }
        return new DeviceSession(endpoints, devices);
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
            catch (HidppException ex) when (attempt < 3)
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
