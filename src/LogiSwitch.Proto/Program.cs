using LogiSwitch.Proto;

const ushort HostSwitch1 = 0x00D1, HostSwitch2 = 0x00D2, HostSwitch3 = 0x00D3;
ushort[] hostKeys = [HostSwitch1, HostSwitch2, HostSwitch3];

var cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "help";
switch (cmd)
{
    case "list": await ListAsync(); break;
    case "switch": await SwitchAsync(); break;
    case "watch": await WatchAsync(); break;
    case "divert-test": await DivertTestAsync(); break;
    case "follow": await FollowAsync(dryRun: args.Contains("--dry-run")); break;
    case "restore": await RestoreAsync(); break;
    default: Help(); break;
}
return;

void Help()
{
    Console.WriteLine("""
        LogiSwitch prototype - make the mouse follow the keyboard's Easy-Switch.

          list                     List Logitech HID++ devices, their features and host channels
          switch <mouse|keyboard|name> <1-3>
                                   Send CHANGE_HOST to a device (it leaves this PC!)
          watch                    Log every HID++ message (press Easy-Switch to see what arrives)
          divert-test              Check if the keyboard's Easy-Switch keys can be diverted (read + undo)
          follow [--dry-run]       Divert Easy-Switch keys; on press, move mouse then keyboard to that channel
          restore                  Give the Easy-Switch keys back to the keyboard (if the app was killed)
        """);
}

// ------------------------------------------------------------------------------------------

async Task<(List<HidppEndpoint> eps, List<HidppDevice> devs)> DiscoverAsync(bool load = true)
{
    var eps = HidppEndpoint.OpenAll(Console.Out);
    var devs = new List<HidppDevice>();
    foreach (var ep in eps)
    {
        var indices = ep.IsReceiver ? Enumerable.Range(1, 6).Select(i => (byte)i) : [(byte)0xFF];
        foreach (var idx in indices)
        {
            var d = new HidppDevice(ep, idx);
            if (!await d.PingAsync()) { if (Environment.GetEnvironmentVariable("LOGISWITCH_DEBUG") == "1") Console.WriteLine($"  (no answer at {ep.Name} idx {idx})"); continue; }
            if (load)
            {
                try { await d.LoadAsync(); }
                catch (HidppException ex) { Console.WriteLine($"  ! {ep.Name} idx {idx}: {ex.Message}"); }
            }
            devs.Add(d);
        }
    }
    return (eps, devs);
}

static void Close(List<HidppEndpoint> eps) { foreach (var e in eps) e.Dispose(); }

async Task ListAsync()
{
    var (eps, devs) = await DiscoverAsync();
    Console.WriteLine($"HID++ endpoints: {eps.Count}");
    foreach (var ep in eps) Console.WriteLine($"  {ep.Name}{(ep.IsReceiver ? "  (receiver)" : "  (direct/Bluetooth)")}{(ep.HasShortCollection ? "" : "  [no short-report collection]")}");
    Console.WriteLine();
    if (devs.Count == 0) Console.WriteLine("No online HID++ 2.0 devices found.");
    foreach (var d in devs)
    {
        Console.WriteLine($"{d.Name}  type={d.TypeName}  HID++ {d.Protocol:0.0}  via {d.Endpoint.Name} idx {d.Index:X2}");
        foreach (var (i, id) in d.FeaturesByIndex.OrderBy(k => k.Key))
            Console.WriteLine($"    [{i:X2}] 0x{id:X4} {Feature.Describe(id)}");
        try
        {
            var (n, cur) = await d.GetHostInfoAsync();
            Console.WriteLine($"    CHANGE_HOST: {n} channels, currently on channel {cur}");
        }
        catch (HidppException ex) { Console.WriteLine($"    CHANGE_HOST: {ex.Message}"); }

        if (d.Find(Feature.ReprogControlsV4) != null)
        {
            try
            {
                var ctrls = await d.GetControlsAsync();
                var hk = ctrls.Where(c => hostKeys.Contains(c.Cid)).ToList();
                Console.WriteLine($"    REPROG_CONTROLS_V4: {ctrls.Count} controls");
                foreach (var c in ctrls)
                    Console.WriteLine($"      cid 0x{c.Cid:X4} tid 0x{c.Tid:X4} [{c.FlagText}]{(hostKeys.Contains(c.Cid) ? "   <-- Easy-Switch key" : "")}");
                if (d.IsKeyboard)
                    Console.WriteLine(hk.Count == 0
                        ? "    Easy-Switch keys are NOT exposed as controls."
                        : $"    Easy-Switch keys divertable: {string.Join(", ", hk.Select(c => $"ch{c.Cid - 0xD0}={(c.Divertable ? "yes" : "no")}"))}");
            }
            catch (HidppException ex) { Console.WriteLine($"    REPROG_CONTROLS_V4: {ex.Message}"); }
        }
        Console.WriteLine();
    }
    Close(eps);
}

HidppDevice? Pick(List<HidppDevice> devs, string what) => what.ToLowerInvariant() switch
{
    "mouse" => devs.FirstOrDefault(d => d.IsMouse),
    "keyboard" => devs.FirstOrDefault(d => d.IsKeyboard),
    _ => devs.FirstOrDefault(d => d.Name.Contains(what, StringComparison.OrdinalIgnoreCase)),
};

async Task SwitchAsync()
{
    if (args.Length < 3 || !int.TryParse(args[2], out var ch) || ch is < 1 or > 3) { Help(); return; }
    var (eps, devs) = await DiscoverAsync();
    var d = Pick(devs, args[1]);
    if (d == null) { Console.WriteLine($"No online device matching '{args[1]}'."); Close(eps); return; }
    var (n, cur) = await d.GetHostInfoAsync();
    Console.WriteLine($"{d.Name}: {n} channels, on channel {cur}. Switching to channel {ch}...");
    if (ch == cur) { Console.WriteLine("Already on that channel."); Close(eps); return; }
    await d.SetHostAsync(ch);
    await Task.Delay(300);
    Console.WriteLine("Sent.");
    Close(eps);
}

string Decode(Dictionary<(HidppEndpoint, byte), HidppDevice> map, HidppEndpoint ep, byte[] d)
{
    if (d[0] == HidppEndpoint.ShortId && d[2] == 0x41)
    {
        bool linkUp = (d[4] & 0x40) == 0;
        return $"receiver: device {d[1]} {(linkUp ? "CONNECTED" : "DISCONNECTED")} (wpid {d[6]:X2}{d[5]:X2})";
    }
    if (d[0] == HidppEndpoint.ShortId && d[2] == 0x8F) return "HID++ 1.0 error";
    if (map.TryGetValue((ep, d[1]), out var dev) && dev.FeaturesByIndex.TryGetValue(d[2], out var fid))
    {
        var s = $"{dev.Name}: feature 0x{fid:X4} {Feature.Describe(fid)} event {d[3] >> 4}";
        if (fid == Feature.ReprogControlsV4 && d[3] >> 4 == 0)
        {
            var cids = Enumerable.Range(0, 4).Select(i => (ushort)(d[4 + 2 * i] << 8 | d[5 + 2 * i])).Where(c => c != 0).ToList();
            s += cids.Count == 0 ? " (all released)" : $" pressed: {string.Join(",", cids.Select(c => $"0x{c:X4}"))}";
        }
        return s;
    }
    return "";
}

async Task WatchAsync()
{
    var (eps, devs) = await DiscoverAsync();
    var map = devs.ToDictionary(d => (d.Endpoint, d.Index));
    Console.WriteLine($"Watching {eps.Count} endpoint(s): {string.Join(", ", devs.Select(d => d.Name))}");
    Console.WriteLine("Press an Easy-Switch key on the keyboard. Ctrl+C to stop.\n");
    foreach (var ep in eps)
        ep.Raw += (e, d) => Console.WriteLine(
            $"{DateTime.Now:HH:mm:ss.fff}  {Convert.ToHexString(d),-42} {Decode(map, e, d)}");
    var stop = new TaskCompletionSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.TrySetResult(); };
    await stop.Task;
    Close(eps);
}

async Task DivertTestAsync()
{
    var (eps, devs) = await DiscoverAsync();
    var kb = devs.FirstOrDefault(d => d.IsKeyboard);
    if (kb == null) { Console.WriteLine("No online keyboard found."); Close(eps); return; }
    Console.WriteLine($"Keyboard: {kb}");
    foreach (var cid in hostKeys)
    {
        try
        {
            await kb.SetDivertAsync(cid, true);
            var on = await kb.IsDivertedAsync(cid);
            await kb.SetDivertAsync(cid, false);
            var off = await kb.IsDivertedAsync(cid);
            Console.WriteLine($"  Easy-Switch {cid - 0xD0}: divert -> {(on ? "OK" : "ignored")}, restore -> {(off ? "STILL DIVERTED" : "OK")}");
        }
        catch (HidppException ex) { Console.WriteLine($"  Easy-Switch {cid - 0xD0}: {ex.Message}"); }
    }
    Close(eps);
}

async Task FollowAsync(bool dryRun)
{
    var (eps, devs) = await DiscoverAsync();
    var kb = devs.FirstOrDefault(d => d.IsKeyboard);
    if (kb == null) { Console.WriteLine("No online keyboard found."); Close(eps); return; }
    var mouse = devs.FirstOrDefault(d => d.IsMouse && d.Find(Feature.ChangeHost) != null);
    Console.WriteLine($"Keyboard: {kb}");
    Console.WriteLine($"Mouse:    {(mouse?.ToString() ?? "(none online)")}");

    var busy = new SemaphoreSlim(1, 1);
    async Task Divert(bool on)
    {
        foreach (var cid in hostKeys)
            try { await kb.SetDivertAsync(cid, on); }
            catch (HidppException ex) { Console.WriteLine($"  divert {cid:X4} {(on ? "on" : "off")}: {ex.Message}"); }
    }

    await Divert(true);
    var (_, here) = await kb.GetHostInfoAsync();
    Console.WriteLine($"Easy-Switch keys diverted. This PC is channel {here}. {(dryRun ? "DRY RUN: nothing will switch." : "")}");
    Console.WriteLine("Press Easy-Switch 1/2/3 on the keyboard. Ctrl+C to stop (restores the keys).\n");

    kb.Endpoint.Notification += async (ep, d) =>
    {
        // Keyboard came back to this PC (Unifying/Bolt): divert the keys again.
        if (d[0] == HidppEndpoint.ShortId && d[2] == 0x41 && d[1] == kb.Index && (d[4] & 0x40) == 0)
        {
            Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} keyboard reconnected, re-diverting keys");
            await Task.Delay(300);
            await Divert(true);
            return;
        }

        var f = kb.Find(Feature.ReprogControlsV4);
        if (d[0] != HidppEndpoint.LongId || d[1] != kb.Index || d[2] != f || (d[3] >> 4) != 0) return;
        var pressed = Enumerable.Range(0, 4).Select(i => (ushort)(d[4 + 2 * i] << 8 | d[5 + 2 * i]))
            .FirstOrDefault(c => hostKeys.Contains(c));
        if (pressed == 0) return;
        int ch = pressed - 0xD0;
        Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} Easy-Switch {ch} pressed");
        if (ch == here || dryRun || !await busy.WaitAsync(0)) return;
        try
        {
            await Divert(false); // so the keys work normally on the other host, even without this app
            if (mouse != null) { await mouse.SetHostAsync(ch); Console.WriteLine($"  mouse -> channel {ch}"); }
            await Task.Delay(50);
            await kb.SetHostAsync(ch);
            Console.WriteLine($"  keyboard -> channel {ch}");
        }
        catch (Exception ex) { Console.WriteLine($"  switch failed: {ex.Message}"); }
        finally { busy.Release(); }
    };

    // Restore the keys also when the window is closed.
    AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Divert(false).Wait(2000); } catch { } };

    var stop = new TaskCompletionSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.TrySetResult(); };
    await stop.Task;
    try { await Divert(false); Console.WriteLine("Keys restored."); } catch { }
    Close(eps);
}

async Task RestoreAsync()
{
    var (eps, devs) = await DiscoverAsync();
    foreach (var kb in devs.Where(d => d.IsKeyboard && d.Find(Feature.ReprogControlsV4) != null))
        foreach (var cid in hostKeys)
        {
            try { await kb.SetDivertAsync(cid, false); Console.WriteLine($"{kb.Name}: Easy-Switch {cid - 0xD0} restored"); }
            catch (HidppException ex) { Console.WriteLine($"{kb.Name}: Easy-Switch {cid - 0xD0}: {ex.Message}"); }
        }
    Close(eps);
}
