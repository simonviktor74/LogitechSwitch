using LogiSwitch.Core.Devices;
using LogiSwitch.Core.Protocol;
using LogiSwitch.Core.Transport;

namespace LogiSwitch.Core.Switching;

/// <summary>
/// Makes the mouse follow the keyboard's Easy-Switch keys.
///
/// The keyboard's three Easy-Switch keys are diverted, so a press arrives here as a HID++
/// event instead of switching the keyboard. On a press of channel N the follower gives the
/// keys back (so they work normally on the other computer), sends the mouse to N, then the
/// keyboard. When the keyboard reconnects to this PC, the keys are diverted again.
/// </summary>
public sealed class EasySwitchFollower : IAsyncDisposable
{
    readonly HidppDevice _keyboard;
    HidppDevice? _mouse;
    readonly Func<Task<HidppDevice?>>? _findMouse;
    readonly bool _dryRun;
    readonly SemaphoreSlim _busy = new(1, 1);

    /// <summary>Progress messages, for display or logging.</summary>
    public event Action<string>? Log;

    /// <summary>Raised after the mouse and keyboard were sent to another channel.</summary>
    public event Action<int>? ChannelSwitched;

    /// <summary>The mouse being switched along, if one was found.</summary>
    public HidppDevice? Mouse => _mouse;

    /// <summary>The channel (1-3) of this PC, known after <see cref="StartAsync"/>.</summary>
    public int ThisChannel { get; private set; }

    /// <param name="findMouse">Called on a key press when no mouse is known yet (e.g. it was asleep at start).</param>
    public EasySwitchFollower(HidppDevice keyboard, HidppDevice? mouse, bool dryRun = false,
        Func<Task<HidppDevice?>>? findMouse = null)
    {
        _keyboard = keyboard;
        _mouse = mouse;
        _dryRun = dryRun;
        _findMouse = findMouse;
    }

    public async Task StartAsync()
    {
        await DivertAsync(true);
        (_, var current) = await _keyboard.GetHostInfoAsync();
        ThisChannel = current;
        _keyboard.Endpoint.Notification += OnNotification;
    }

    /// <summary>Stop listening and give the Easy-Switch keys back to the keyboard.</summary>
    public async Task StopAsync()
    {
        _keyboard.Endpoint.Notification -= OnNotification;
        await DivertAsync(false);
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    /// <summary>Divert or restore all three Easy-Switch keys, in parallel (one round trip instead of three).</summary>
    Task DivertAsync(bool on) =>
        Task.WhenAll(ControlId.HostSwitchKeys.Select(async cid =>
        {
            try { await _keyboard.SetDivertAsync(cid, on); }
            catch (HidppException ex) { Log?.Invoke($"divert 0x{cid:X4} {(on ? "on" : "off")}: {ex.Message}"); }
        }));

    async void OnNotification(HidppEndpoint endpoint, byte[] report)
    {
        try { await HandleAsync(report); }
        catch (Exception ex) { Log?.Invoke($"error: {ex.Message}"); }
    }

    async Task HandleAsync(byte[] report)
    {
        // Keyboard came back to this PC: divert the keys again.
        if (HidppNotification.TryParseConnection(report, out var idx, out var linkUp, out _)
            && idx == _keyboard.Index && linkUp)
        {
            Log?.Invoke("keyboard reconnected, diverting Easy-Switch keys again");
            await Task.Delay(300);
            await DivertAsync(true);
            return;
        }

        var reprog = _keyboard.Find(Feature.ReprogControlsV4);
        if (reprog is null
            || !HidppNotification.TryParseDivertedButtons(report, _keyboard.Index, reprog.Value, out var pressed))
            return;

        var channel = pressed.Select(ControlId.ChannelOf).FirstOrDefault(c => c is not null);
        if (channel is not int ch) return;

        Log?.Invoke($"Easy-Switch {ch} pressed");
        if (ch == ThisChannel || _dryRun || !await _busy.WaitAsync(0)) return;
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            // Send the mouse off and give the keys back (so they work normally on the other computer,
            // even without this app) at the same time; the keyboard leaves last.
            await Task.WhenAll(SwitchMouseAsync(ch), DivertAsync(false));
            await _keyboard.SetHostAsync(ch);
            Log?.Invoke($"keyboard -> channel {ch} ({clock.ElapsedMilliseconds} ms on this side)");
            ChannelSwitched?.Invoke(ch);
        }
        catch (Exception ex) { Log?.Invoke($"switch failed: {ex.Message}"); }
        finally { _busy.Release(); }
    }

    async Task SwitchMouseAsync(int ch)
    {
        if (_mouse == null && _findMouse != null)
        {
            Log?.Invoke("no mouse known yet, looking for it");
            _mouse = await _findMouse();
        }
        if (_mouse == null)
        {
            Log?.Invoke("mouse not found on this computer (asleep or not connected); only the keyboard switches");
            return;
        }

        // The switch command gets no answer, so ping first: it wakes the mouse and tells us it is reachable.
        if (!await _mouse.PingAsync())
            Log?.Invoke($"{_mouse.Name} did not answer (asleep?); sending the switch anyway");
        await _mouse.SetHostAsync(ch);
        Log?.Invoke($"mouse -> channel {ch}");
    }
}
