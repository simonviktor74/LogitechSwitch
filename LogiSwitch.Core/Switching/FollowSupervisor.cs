using HidSharp;
using LogiSwitch.Core.Devices;
using LogiSwitch.Core.Transport;

namespace LogiSwitch.Core.Switching;

/// <summary>
/// Keeps an <see cref="EasySwitchFollower"/> running while devices come and go.
///
/// With a USB receiver the receiver stays plugged in, and the follower itself notices the
/// keyboard reconnecting. Over Bluetooth the keyboard's HID device disappears from Windows when
/// it switches to another host, and a new one appears when it comes back. The supervisor watches
/// for that (device change events, plus a check every few seconds) and opens the devices again,
/// which diverts the Easy-Switch keys again.
/// </summary>
public sealed class FollowSupervisor : IAsyncDisposable
{
    static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(5);

    readonly bool _dryRun;
    readonly SemaphoreSlim _gate = new(1, 1);
    DeviceSession? _session;
    EasySwitchFollower? _follower;
    CancellationTokenSource? _debounce;
    Timer? _timer;
    bool _stopped = true;
    string? _lastWaitMessage;

    /// <summary>Progress messages, for display or logging.</summary>
    public event Action<string>? Log;

    /// <summary>Raised whenever <see cref="Status"/> may have changed.</summary>
    public event Action? StatusChanged;

    public FollowSupervisor(bool dryRun = false) => _dryRun = dryRun;

    /// <summary>True while a keyboard is connected to this computer and its keys are diverted.</summary>
    public bool IsActive => _follower != null;

    /// <summary>True between <see cref="StartAsync"/> and <see cref="StopAsync"/>.</summary>
    public bool IsRunning => !_stopped;

    /// <summary>A snapshot of what the supervisor is doing, for display.</summary>
    public FollowStatus Status => new(
        IsRunning,
        IsActive,
        _follower?.ThisChannel,
        _session?.Keyboard?.Name,
        _follower?.Mouse?.Name ?? _session?.Mouse?.Name);

    public async Task StartAsync()
    {
        _stopped = false;
        _lastWaitMessage = null;
        DeviceList.Local.Changed += OnDevicesChanged;
        await RefreshAsync(force: true);
        _timer = new Timer(_ => _ = RefreshAsync(force: false), null, CheckInterval, CheckInterval);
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

    void OnDevicesChanged(object? sender, DeviceListChangedEventArgs e)
    {
        // Windows raises several change events per (dis)connect; react once things settle.
        _debounce?.Cancel();
        var cts = _debounce = new CancellationTokenSource();
        _ = Task.Delay(1500, cts.Token).ContinueWith(async t =>
        {
            if (!t.IsCanceled) await RefreshAsync(force: false);
        }, TaskScheduler.Default);
    }

    async Task RefreshAsync(bool force)
    {
        if (_stopped) return;
        if (!await _gate.WaitAsync(0)) return; // a refresh is already running
        DeviceSession? session = null;
        EasySwitchFollower? follower = null;
        try
        {
            if (_stopped || (!force && IsHealthy())) return;

            if (!force && _session != null && _follower == null && NothingChanged(_session))
            {
                // Waiting for the keyboard behind a receiver: no need to reopen, just ping the empty slots.
                await _session.RescanAsync();
                session = _session;
                _session = null;
            }
            else
            {
                await CloseAsync();
                var log = new StringWriter();
                session = await DeviceSession.OpenAsync(log);
                foreach (var line in log.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries))
                    Log?.Invoke(line.Trim());
            }

            var keyboard = session.Keyboard;
            if (keyboard == null)
            {
                // Keep the session open while waiting, so the next check is a cheap rescan.
                _session = session;
                session = null;
                Wait("keyboard is not on this computer; waiting for it");
                return;
            }

            var mouse = session.Mouse;
            follower = new EasySwitchFollower(keyboard, mouse, _dryRun, session.FindMouseAgainAsync);
            follower.Log += m => Log?.Invoke(m);
            follower.ChannelSwitched += _ => StatusChanged?.Invoke();
            await follower.StartAsync();

            _session = session;
            _follower = follower;
            session = null;
            follower = null;
            _lastWaitMessage = null;

            var via = _session.Keyboard!.Endpoint.IsReceiver ? "receiver" : "Bluetooth";
            Log?.Invoke($"ready: {keyboard.Name} ({via}) + {mouse?.Name ?? "no mouse yet"}, this computer is channel {_follower.ThisChannel}");
        }
        catch (Exception ex)
        {
            // Typically a device that is still connecting. The next check tries again.
            Wait($"devices not ready yet ({ex.Message}); trying again in a few seconds");
        }
        finally
        {
            // Anything opened but not handed over (keyboard missing, or a failure) is closed again.
            if (follower != null) { try { await follower.StopAsync(); } catch { /* best effort */ } }
            session?.Dispose();
            _gate.Release();
        }
        StatusChanged?.Invoke();
    }

    /// <summary>Log a waiting message once, not on every periodic check.</summary>
    void Wait(string message)
    {
        if (message == _lastWaitMessage) return;
        _lastWaitMessage = message;
        Log?.Invoke(message);
    }

    /// <summary>Everything we hold is still open, and no new Logitech device has appeared.</summary>
    bool IsHealthy()
    {
        if (_session == null || _follower == null) return false;
        if (_session.Endpoints.Any(e => !e.IsAlive)) return false;

        // No mouse yet: if a new HID++ device showed up (e.g. a Bluetooth mouse connecting), open again.
        return _session.Mouse != null || NothingChanged(_session);
    }

    /// <summary>All endpoints of the session still work, and no new Logitech HID++ device has appeared.</summary>
    static bool NothingChanged(DeviceSession session)
    {
        if (session.Endpoints.Any(e => !e.IsAlive)) return false;
        var known = session.Endpoints.Select(e => e.DevicePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return HidppEndpoint.PresentPaths().IsSubsetOf(known);
    }

    async Task CloseAsync()
    {
        if (_follower != null)
        {
            try { await _follower.StopAsync(); } catch { /* device may already be gone */ }
            _follower = null;
        }
        _session?.Dispose();
        _session = null;
    }
}
