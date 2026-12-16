using HidSharp;
using LogiSwitch.Core.Devices;
using LogiSwitch.Core.Transport;

namespace LogiSwitch.Core.Switching;

/// <summary>
/// Keeps an <see cref="EasySwitchFollower"/> running while devices come and go.
///
/// With a USB receiver the receiver stays plugged in, and the follower itself notices the keyboard
/// reconnecting. Over Bluetooth the keyboard drops off Windows when it switches to another host and
/// comes back later. The supervisor notices that (device change events, the keyboard's endpoint
/// closing, and a light check every few seconds) and opens the devices again, which diverts the
/// Easy-Switch keys again.
///
/// Only the keyboard matters for staying active. A Bluetooth mouse that is away (connected to another
/// computer) is not a reason to reopen anything: it is looked up again when a key is pressed.
/// </summary>
public sealed class FollowSupervisor : IAsyncDisposable
{
    // While waiting for a Bluetooth keyboard to come back, Windows often raises no device change event,
    // so this check is what notices it. Until the keys are diverted again a press switches only the
    // keyboard, so look often.
    static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(2);
    // Safety net: while waiting, start over from scratch this often, in case the kept state went stale.
    static readonly TimeSpan FullReopenWhileWaiting = TimeSpan.FromSeconds(20);

    readonly bool _dryRun;
    readonly SemaphoreSlim _gate = new(1, 1);
    DeviceSession? _session;
    EasySwitchFollower? _follower;
    HidppEndpoint? _keyboardEndpoint;
    CancellationTokenSource? _debounce;
    Timer? _timer;
    bool _stopped = true;
    string? _lastWaitMessage;
    DateTime _lastFullOpen = DateTime.MinValue;
    int _checks;
    const int ProbeAwayMouseEveryNthCheck = 5; // 10 s; the keyboard is probed on every check

    /// <summary>Progress messages, for display or logging.</summary>
    public event Action<string>? Log;

    /// <summary>Raised whenever <see cref="Status"/> may have changed.</summary>
    public event Action? StatusChanged;

    public FollowSupervisor(bool dryRun = false) => _dryRun = dryRun;

    /// <summary>True while the keyboard is connected to this computer and its keys are diverted.</summary>
    public bool IsActive => _follower != null && _keyboardEndpoint is { IsAlive: true };

    /// <summary>True between <see cref="StartAsync"/> and <see cref="StopAsync"/>.</summary>
    public bool IsRunning => !_stopped;

    /// <summary>A snapshot of what the supervisor is doing, for display.</summary>
    public FollowStatus Status => new(
        IsRunning,
        IsActive,
        _follower?.ThisChannel,
        IsActive ? _session?.Keyboard?.Name : null,
        _follower?.Mouse?.Name ?? _session?.Mouse?.Name);

    public async Task StartAsync()
    {
        _stopped = false;
        _lastWaitMessage = null;
        DeviceList.Local.Changed += OnDevicesChanged;
        await RefreshAsync(force: true, probeEmpty: true);
        _timer = new Timer(_ => OnTimer(), null, CheckInterval, CheckInterval);
    }

    public async Task StopAsync()
    {
        _stopped = true;
        DeviceList.Local.Changed -= OnDevicesChanged;
        _timer?.Dispose();
        _timer = null;
        await _gate.WaitAsync();
        try { await CloseAsync(); }
        finally { _gate.Release(); }
        StatusChanged?.Invoke();
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    void OnTimer() => _ = RefreshAsync(
        force: !IsActive && DateTime.UtcNow - _lastFullOpen > FullReopenWhileWaiting,
        probeEmpty: true,
        probeAwayMice: ++_checks % ProbeAwayMouseEveryNthCheck == 0);

    void OnDevicesChanged(object? sender, DeviceListChangedEventArgs e) => ScheduleRefresh(1000);

    void OnEndpointClosed(HidppEndpoint endpoint)
    {
        // Only the keyboard going away matters: its keys may still be diverted, so presses would go
        // unheard until we reopen. A mouse going away is handled on the next key press.
        if (endpoint != _keyboardEndpoint) return;
        Log?.Invoke($"keyboard connection closed ({endpoint.CloseReason})");
        ScheduleRefresh(300);
    }

    void ScheduleRefresh(int delayMs)
    {
        // Windows raises several change events per (dis)connect; react once things settle.
        _debounce?.Cancel();
        var cts = _debounce = new CancellationTokenSource();
        _ = Task.Delay(delayMs, cts.Token).ContinueWith(async t =>
        {
            if (!t.IsCanceled) await RefreshAsync(force: false, probeEmpty: true);
        }, TaskScheduler.Default);
    }

    async Task RefreshAsync(bool force, bool probeEmpty, bool probeAwayMice = true)
    {
        if (_stopped) return;
        if (!await _gate.WaitAsync(0)) return; // a refresh is already running
        DeviceSession? session = null;
        EasySwitchFollower? follower = null;
        var changed = false;
        try
        {
            if (_stopped) return;
            // The keyboard's own dead endpoint is still in use by the follower; it is replaced below.
            if (_session != null && (_follower == null || IsActive)) _session.DropDeadEndpoints();
            var newPaths = _session == null ? [] : NewPaths(_session);

            if (!force && IsActive)
            {
                // All good. New devices (e.g. a Bluetooth mouse arriving) are added without touching the keyboard.
                if (newPaths.Count > 0) { await _session!.AddPathsAsync(newPaths); changed = true; }
                // A receiver can lose its settings (e.g. after sleep) without Windows reopening anything;
                // then the keyboard coming back would go unnoticed. Checking asks the receiver only.
                if (probeAwayMice && _keyboardEndpoint!.IsReceiver) await _follower!.EnsureConnectionNotificationsAsync(divertIfTurnedOn: true);
                return;
            }

            changed = true;
            if (!force && _session != null && _follower == null)
            {
                // Waiting for the keyboard: look again without reopening what is already open.
                if (newPaths.Count > 0) await _session.AddPathsAsync(newPaths);
                await _session.RescanAsync(includeEmptyPaths: probeEmpty, includeAwayMice: probeAwayMice);
                session = _session;
                _session = null;
            }
            else
            {
                await CloseAsync();
                _lastFullOpen = DateTime.UtcNow;
                var log = new StringWriter();
                session = await DeviceSession.OpenAsync(log);
                foreach (var line in log.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries))
                    Log?.Invoke(line.Trim());
            }

            var keyboard = session.Keyboard;
            if (keyboard != null && _lastWaitMessage != null)
                Log?.Invoke($"keyboard is here again ({(keyboard.Endpoint.IsReceiver ? "receiver" : "Bluetooth")}), taking over the Easy-Switch keys");
            if (keyboard == null)
            {
                // Keep the session open while waiting, so the next check is a cheap rescan.
                _session = session;
                session = null;
                Wait("keyboard is not on this computer; waiting for it");
                LogPresentIfChanged();
                return;
            }

            var mouse = session.Mouse;
            follower = new EasySwitchFollower(keyboard, mouse, _dryRun, session.FindMouseAgainAsync);
            follower.Log += m => Log?.Invoke(m);
            follower.ChannelSwitched += _ => StatusChanged?.Invoke();
            await follower.StartAsync();

            _session = session;
            _follower = follower;
            _keyboardEndpoint = keyboard.Endpoint;
            _keyboardEndpoint.Closed += OnEndpointClosed;
            session = null;
            follower = null;
            _lastWaitMessage = null;

            var via = keyboard.Endpoint.IsReceiver ? "receiver" : "Bluetooth";
            Log?.Invoke($"ready: {keyboard.Name} ({via}) + {mouse?.Name ?? "mouse not here yet"}, this computer is channel {_follower.ThisChannel}");
        }
        catch (Exception ex)
        {
            // Typically a device that is still connecting. The next check tries again.
            Wait($"devices not ready yet ({ex.Message}); trying again in a few seconds");
        }
        finally
        {
            // Anything opened but not handed over (a failure) is closed again, keys given back.
            if (follower != null) { try { await follower.StopAsync(); } catch { /* best effort */ } }
            session?.Dispose();
            _gate.Release();
        }
        if (changed) StatusChanged?.Invoke();
    }

    string? _lastPresent;

    /// <summary>
    /// While waiting, log which Logitech HID++ interfaces Windows shows (by product id) whenever that
    /// changes. Tells from a log whether a keyboard that is back was not visible, or was missed by us.
    /// </summary>
    void LogPresentIfChanged()
    {
        var pids = HidppEndpoint.PresentPaths()
            .Select(p => System.Text.RegularExpressions.Regex.Match(p, "pid[&_]([0-9a-f]{4})",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .Select(m => m.Success ? m.Groups[1].Value.ToUpperInvariant() : "?")
            .Order().ToList();
        var present = pids.Count == 0 ? "none" : string.Join(", ", pids);
        if (present == _lastPresent) return;
        _lastPresent = present;
        Log?.Invoke($"Logitech interfaces visible: {present}");
    }

    /// <summary>Log a waiting message once, not on every periodic check.</summary>
    void Wait(string message)
    {
        if (message == _lastWaitMessage) return;
        _lastWaitMessage = message;
        Log?.Invoke(message);
    }

    /// <summary>Logitech HID++ endpoints present now that the session has never looked at.</summary>
    static List<string> NewPaths(DeviceSession session)
    {
        var known = session.KnownPaths();
        return HidppEndpoint.PresentPaths().Where(p => !known.Contains(p)).ToList();
    }

    async Task CloseAsync()
    {
        if (_keyboardEndpoint != null)
        {
            _keyboardEndpoint.Closed -= OnEndpointClosed;
            _keyboardEndpoint = null;
        }
        if (_follower != null)
        {
            try { await _follower.StopAsync(); } catch { /* device may already be gone */ }
            _follower = null;
        }
        _session?.Dispose();
        _session = null;
    }
}
