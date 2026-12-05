using HidSharp;
using LogiSwitch.Core.Devices;

namespace LogiSwitch.Core.Switching;

/// <summary>
/// Keeps an <see cref="EasySwitchFollower"/> running while devices come and go.
///
/// With a USB receiver the receiver stays plugged in, and the follower itself notices the
/// keyboard reconnecting. Over Bluetooth the keyboard's HID device disappears from Windows when
/// it switches to another host, and a new one appears when it comes back. The supervisor watches
/// for that and opens the devices again, which diverts the Easy-Switch keys again.
/// </summary>
public sealed class FollowSupervisor : IAsyncDisposable
{
    readonly bool _dryRun;
    readonly SemaphoreSlim _gate = new(1, 1);
    DeviceSession? _session;
    EasySwitchFollower? _follower;
    CancellationTokenSource? _debounce;
    bool _stopped;

    /// <summary>Progress messages, for display or logging.</summary>
    public event Action<string>? Log;

    public FollowSupervisor(bool dryRun = false) => _dryRun = dryRun;

    /// <summary>True while a keyboard is connected to this computer and its keys are diverted.</summary>
    public bool IsActive => _follower != null;

    public async Task StartAsync()
    {
        DeviceList.Local.Changed += OnDevicesChanged;
        await RefreshAsync(force: true);
    }

    public async Task StopAsync()
    {
        _stopped = true;
        DeviceList.Local.Changed -= OnDevicesChanged;
        await _gate.WaitAsync();
        try { await CloseAsync(); }
        finally { _gate.Release(); }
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
        await _gate.WaitAsync();
        try
        {
            if (!force && IsHealthy()) return;
            await CloseAsync();

            var session = await DeviceSession.OpenAsync();
            var keyboard = session.Keyboard;
            if (keyboard == null)
            {
                session.Dispose();
                Log?.Invoke("keyboard is not connected to this computer; waiting for it");
                return;
            }

            var mouse = session.Mouse;
            var follower = new EasySwitchFollower(keyboard, mouse, _dryRun, session.FindMouseAgainAsync);
            follower.Log += m => Log?.Invoke(m);
            await follower.StartAsync();

            _session = session;
            _follower = follower;
            Log?.Invoke($"ready: {keyboard.Name} + {mouse?.Name ?? "(no mouse)"}, this computer is channel {follower.ThisChannel}");
        }
        catch (Exception ex)
        {
            Log?.Invoke($"could not open devices: {ex.Message}");
        }
        finally { _gate.Release(); }
    }

    /// <summary>Everything we hold is still open, and nothing new has shown up that we're missing.</summary>
    bool IsHealthy()
    {
        if (_session == null || _follower == null) return false;
        if (_session.Endpoints.Any(e => !e.IsAlive)) return false;
        // No mouse yet: a device change may be a Bluetooth mouse arriving, so open everything again.
        // (A mouse asleep behind a receiver is also looked up again on the next key press.)
        return _session.Mouse != null;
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
