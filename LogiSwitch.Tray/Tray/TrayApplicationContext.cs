using LogiSwitch.Core.Switching;
using LogiSwitch.Tray.Common;
using LogiSwitch.Tray.Startup;
using Microsoft.Win32;

namespace LogiSwitch.Tray.Tray;

/// <summary>
/// The whole app: a tray icon with a menu, running a <see cref="FollowSupervisor"/> in the background.
/// </summary>
public sealed class TrayApplicationContext : ApplicationContext
{
    readonly FollowSupervisor _supervisor = new();
    readonly IAutostartService _autostart = new RegistryAutostartService();
    readonly ActivityLog _activity = new();
    readonly NotifyIcon _icon;
    readonly ContextMenuStrip _menu;
    readonly SynchronizationContext _ui;

    readonly ToolStripMenuItem _statusItem = new() { Enabled = false };
    readonly ToolStripMenuItem _keyboardItem = new() { Enabled = false };
    readonly ToolStripMenuItem _mouseItem = new() { Enabled = false };
    readonly ToolStripMenuItem _pauseItem = new("Pause");
    readonly ToolStripMenuItem _activityItem = new("Recent activity");
    readonly ToolStripMenuItem _logItem = new("Open log file");
    readonly ToolStripMenuItem _autostartItem = new("Start with Windows") { CheckOnClick = true };
    readonly ToolStripMenuItem _exitItem = new("Exit");
    Icon? _currentIcon;
    bool _exiting;

    [ThreadStatic] static bool _inFirstChance;

    /// <summary>
    /// Log every exception thrown inside HidSharp, even ones that are caught, with the calls of ours that
    /// led to it: these show up as "Exception thrown ... in HidSharp.dll" in the debugger, and the log
    /// tells which of our calls caused each one.
    /// </summary>
    void LogHidSharpException(Exception ex)
    {
        if (_inFirstChance || ex.Source != "HidSharp") return;
        _inFirstChance = true;
        try
        {
            var ours = new System.Diagnostics.StackTrace(1, false).GetFrames()
                .Select(f => f.GetMethod())
                .Where(m => m?.DeclaringType?.FullName?.StartsWith("LogiSwitch.") == true)
                .Select(m => $"{m!.DeclaringType!.Name.Split('+')[0]}.{m.Name}")
                .Where(n => !n.Contains("LogHidSharpException"))
                .Distinct().Take(5);
            _activity.Add($"[debug] {ex.GetType().Name} in HidSharp: {ex.Message} (0x{ex.HResult:X8}) <- {string.Join(" <- ", ours)}");
        }
        catch { /* diagnostics must never break anything */ }
        finally { _inFirstChance = false; }
    }

    public TrayApplicationContext()
    {
        _menu = new ContextMenuStrip();
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        AppDomain.CurrentDomain.FirstChanceException += (_, e) => LogHidSharpException(e.Exception);

        _menu.Items.AddRange(
        [
            _statusItem, _keyboardItem, _mouseItem,
            new ToolStripSeparator(),
            _pauseItem, _activityItem, _logItem, _autostartItem,
            new ToolStripSeparator(),
            _exitItem,
        ]);
        _activityItem.DropDownItems.Add(new ToolStripMenuItem("(nothing yet)") { Enabled = false });
        _menu.Opening += (_, _) => RefreshActivity();

        _pauseItem.Click += async (_, _) => await TogglePauseAsync();
        _autostartItem.Checked = _autostart.IsEnabled;
        _autostartItem.CheckedChanged += (_, _) => _autostart.SetEnabled(_autostartItem.Checked);
        _exitItem.Click += async (_, _) => await ExitAsync();
        _logItem.Click += (_, _) =>
        {
            if (File.Exists(_activity.FilePath))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_activity.FilePath) { UseShellExecute = true });
        };

        _icon = new NotifyIcon { ContextMenuStrip = _menu, Visible = true };
        _icon.MouseClick += (_, e) =>
        {
            // Left click opens the same menu as right click.
            if (e.Button == MouseButtons.Left)
                typeof(NotifyIcon).GetMethod("ShowContextMenu",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.Invoke(_icon, null);
        };

        _supervisor.Log += message => _activity.Add(message);
        _supervisor.StatusChanged += () => _ui.Post(_ => UpdateStatus(), null);

        // Windows is shutting down or the user signs out: give the keys back first.
        SystemEvents.SessionEnding += OnSessionEnding;
        // After sleep the devices may have reconnected without a change event: start over.
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        // The version includes the git commit (e.g. 0.1.0+93956ff...), so a log shows which build ran.
        var version = typeof(FollowSupervisor).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "?";
        var plus = version.IndexOf('+');
        if (plus >= 0 && version.Length > plus + 8) version = version[..(plus + 8)];
        _activity.Add($"LogiSwitch {version} started");
        UpdateStatus();
        _ = _supervisor.StartAsync();
    }

    void UpdateStatus()
    {
        var s = _supervisor.Status;
        string headline =
            !s.Running ? "Paused" :
            s.Active ? $"Following on channel {s.Channel}" :
            "Waiting for the keyboard";

        _statusItem.Text = headline;
        _keyboardItem.Text = $"Keyboard: {s.Keyboard ?? "not here"}";
        _mouseItem.Text = $"Mouse: {s.Mouse ?? "not here"}";
        _pauseItem.Text = s.Running ? "Pause" : "Resume";

        var tooltip = $"LogiSwitch: {headline}";
        _icon.Text = tooltip.Length > 127 ? tooltip[..127] : tooltip;

        var old = _currentIcon;
        _currentIcon = TrayIconRenderer.Render(s.Channel, s.Running && s.Active);
        _icon.Icon = _currentIcon;
        old?.Dispose();
    }

    void RefreshActivity()
    {
        var lines = _activity.Lines;
        _activityItem.DropDownItems.Clear();
        if (lines.Count == 0)
            _activityItem.DropDownItems.Add(new ToolStripMenuItem("(nothing yet)") { Enabled = false });
        foreach (var line in lines)
            _activityItem.DropDownItems.Add(new ToolStripMenuItem(line) { Enabled = false });
    }

    async Task TogglePauseAsync()
    {
        _pauseItem.Enabled = false;
        try
        {
            if (_supervisor.IsRunning)
            {
                await _supervisor.StopAsync();
                _activity.Add("paused, Easy-Switch keys given back to the keyboard");
            }
            else
            {
                await _supervisor.StartAsync();
                _activity.Add("resumed");
            }
        }
        finally
        {
            _pauseItem.Enabled = true;
            UpdateStatus();
        }
    }

    async void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume || !_supervisor.IsRunning) return;
        await Task.Delay(3000); // let the receivers and Bluetooth come back
        await _supervisor.StopAsync();
        await _supervisor.StartAsync();
    }

    void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        try { _supervisor.StopAsync().Wait(2000); } catch { /* best effort */ }
    }

    async Task ExitAsync()
    {
        if (_exiting) return;
        _exiting = true;
        try { await _supervisor.StopAsync(); } catch { /* best effort */ }
        _activity.Add("exit, Easy-Switch keys given back to the keyboard");
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.SessionEnding -= OnSessionEnding;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _icon.Visible = false;
            _icon.Dispose();
            _menu.Dispose();
            _currentIcon?.Dispose();
        }
        base.Dispose(disposing);
    }
}
