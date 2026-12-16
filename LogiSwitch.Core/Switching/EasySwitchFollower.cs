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
        // Right after a Bluetooth keyboard comes back it often rejects the first writes for a moment.
        // Giving up here would leave the keys undiverted until the next check, seconds later, and a press
        // in that gap switches only the keyboard. So keep trying for a couple of seconds.
        //
        // Listen before diverting: once a key is diverted, a press only reaches this app. If the
        // listener were attached after the retries, a press in between would be swallowed and nothing
        // would switch at all. (If starting fails, the caller's StopAsync detaches it and gives the keys back.)
        _keyboard.Endpoint.Notification += OnNotification;
        await EnsureConnectionNotificationsAsync();
        const int attempts = 6;
        for (int attempt = 1; ; attempt++)
        {
            var last = attempt == attempts;
            try
            {
                if (!await DivertAsync(true, logErrors: last))
                    throw new HidppException($"{_keyboard.Name}: could not divert the Easy-Switch keys", -2);
                (_, var current) = await _keyboard.GetHostInfoAsync();
                ThisChannel = current;
                break;
            }
            catch (HidppException ex) when (!last && _keyboard.Endpoint.IsAlive)
            {
                if (attempt == 1) Log?.Invoke($"keyboard not ready yet ({ex.Message}), retrying");
                await Task.Delay(400);
            }
        }
    }

    /// <summary>
    /// With a receiver, the keyboard coming back is only noticed through the receiver's connection
    /// notification, so make sure the receiver sends it. Cheap (no radio traffic); safe to call often.
    /// </summary>
    /// <param name="divertIfTurnedOn">If the reports were off, a keyboard that came back meanwhile went
    /// unnoticed and its keys are not diverted: divert them now (fails quietly if it is away).</param>
    public async Task EnsureConnectionNotificationsAsync(bool divertIfTurnedOn = false)
    {
        var (turnedOn, error) = await _keyboard.Endpoint.EnsureConnectionNotificationsAsync();
        if (turnedOn)
        {
            Log?.Invoke("receiver was not reporting reconnects; turned that on");
            if (divertIfTurnedOn) await DivertAsync(true, logErrors: false);
        }
        else if (error != null && _keyboard.Endpoint.IsAlive) Log?.Invoke($"could not turn on reconnect reports: {error.Message}");
    }

    /// <summary>Stop listening and give the Easy-Switch keys back to the keyboard.</summary>
    public async Task StopAsync()
    {
        _keyboard.Endpoint.Notification -= OnNotification;
        await DivertAsync(false);
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    /// <summary>Divert or restore all three Easy-Switch keys, in parallel (one round trip instead of three).</summary>
    /// <summary>Returns true if the keyboard took all three.</summary>
    async Task<bool> DivertAsync(bool on, bool logErrors = true)
    {
        if (!_keyboard.Endpoint.IsAlive) return false; // keyboard gone: nothing to tell it
        var results = await Task.WhenAll(ControlId.HostSwitchKeys.Select(async cid =>
        {
            var error = await _keyboard.TrySetDivertAsync(cid, on);
            if (error != null && logErrors && _keyboard.Endpoint.IsAlive)
                Log?.Invoke($"divert 0x{cid:X4} {(on ? "on" : "off")}: {error.Message}");
            return error == null;
        }));
        return results.All(ok => ok);
    }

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
            // 1. Give the keys back, so they work normally on the other computer even without this app.
            //    If the mouse has to be looked for first, do that meanwhile.
            var findMouse = GetMouseAsync();
            var unconfirmed = await KeyRestorer.RestoreAsync(ControlId.HostSwitchKeys, _keyboard.TryRestoreOnceAsync);
            var keysMs = clock.ElapsedMilliseconds;
            foreach (var (cid, error) in unconfirmed)
                Log?.Invoke($"divert 0x{cid:X4} off: {error.Message}");
            var mouse = await findMouse;
            var readyMs = clock.ElapsedMilliseconds;

            // 2. Send both devices off at the same time, each write on its own thread. Once one device
            //    starts leaving, the Bluetooth radio is busy and later writes can stall for seconds, so
            //    neither may wait for the other. Nothing waits for the mouse to answer either.
            var mouseSent = mouse == null
                ? Task.FromResult<(HidppException? Error, long Ms)>((null, 0))
                : Task.Run(() => SendTimedAsync(mouse, ch));
            var keyboardSent = Task.Run(() => SendTimedAsync(_keyboard, ch));
            var (keyboardError, keyboardMs) = await keyboardSent;
            var (mouseError, mouseMs) = await mouseSent;
            var totalMs = clock.ElapsedMilliseconds;

            if (keyboardError != null) await Task.Delay(500); // a keyboard that is leaving may take a moment to drop
            if (mouseError != null && mouse!.Endpoint.IsAlive) Log?.Invoke($"mouse switch failed: {mouseError.Message}");
            if (keyboardError != null && _keyboard.Endpoint.IsAlive)
            {
                // The keyboard is still here, so it really did not get the command.
                Log?.Invoke($"keyboard switch failed: {keyboardError.Message}");
                await DivertAsync(true);
                return;
            }
            // A keyboard that is already gone (write failed because it disconnected) has switched: that's success.

            Log?.Invoke($"{(mouse != null ? "mouse and keyboard" : "keyboard")} -> channel {ch} ({totalMs} ms on this side: "
                + $"keys back {keysMs}, ready to send {readyMs}, "
                + $"keyboard write {Describe(keyboardError, keyboardMs)}, mouse write {(mouse == null ? "none" : Describe(mouseError, mouseMs))})");
            ChannelSwitched?.Invoke(ch);
            if (mouse != null) _ = MakeSureMouseLeftAsync(mouse, ch);
        }
        catch (Exception ex) { Log?.Invoke($"switch failed: {ex.Message}"); }
        finally { _busy.Release(); }
    }

    /// <summary>Send a device to a channel, and measure how long Windows took to finish the write.</summary>
    static async Task<(HidppException? Error, long Ms)> SendTimedAsync(HidppDevice device, int ch)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var error = await device.TrySetHostAsync(ch);
        return (error, clock.ElapsedMilliseconds);
    }

    /// <summary>"12", or "2010 (left without confirming)" when the device was gone before Windows saw the write finish.</summary>
    static string Describe(HidppException? error, long ms) => error == null ? $"{ms}" : $"{ms} (left without confirming)";

    /// <summary>The known mouse, or one found by a quick search (capped, so the switch is not delayed).</summary>
    async Task<HidppDevice?> GetMouseAsync()
    {
        if (_mouse != null && !_mouse.Endpoint.IsAlive) _mouse = null; // Bluetooth mouse went away
        if (_mouse != null || _findMouse == null) return _mouse;
        var search = _findMouse();
        if (await Task.WhenAny(search, Task.Delay(1500)) == search) _mouse = await search;
        if (_mouse == null)
            Log?.Invoke("mouse not found on this computer (asleep or not connected); only the keyboard switches");
        return _mouse;
    }

    /// <summary>
    /// The switch command gets no answer. If the mouse still answers here shortly after, it missed the
    /// command (e.g. it was asleep and the ping woke it), so send it again.
    /// </summary>
    async Task MakeSureMouseLeftAsync(HidppDevice mouse, int ch)
    {
        try
        {
            if (mouse.Endpoint.IsReceiver)
            {
                await Task.Delay(400);
                if (!await mouse.PingAsync(attempts: 1, timeoutMs: 300)) return; // gone: it switched
            }
            else
            {
                // Bluetooth: a mouse that left closes its connection here. Don't ping it: a write into a
                // link that is going away stalls for 3 s and makes HidSharp throw.
                for (var waited = 0; waited < 1500; waited += 100)
                {
                    await Task.Delay(100);
                    if (!mouse.Endpoint.IsAlive) return; // gone: it switched
                }
            }
            Log?.Invoke($"{mouse.Name} is still here, sending it to channel {ch} again");
            await mouse.SetHostAsync(ch);
        }
        catch (Exception ex) { Log?.Invoke($"mouse re-send failed: {ex.Message}"); }
    }
}
