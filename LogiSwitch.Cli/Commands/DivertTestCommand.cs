using LogiSwitch.Core.Devices;
using LogiSwitch.Core.Protocol;

namespace LogiSwitch.Cli.Commands;

public sealed class DivertTestCommand : ICommand
{
    public string Name => "divert-test";
    public string Arguments => "";
    public string Description => "Check if the keyboard's Easy-Switch keys can be diverted (divert, then restore)";

    public async Task<int> RunAsync(string[] args)
    {
        using var session = await DeviceSession.OpenAsync(Console.Out);
        var kb = session.Keyboard;
        if (kb == null) { Console.WriteLine("No online keyboard found."); return 1; }

        Console.WriteLine($"Keyboard: {kb}");
        foreach (var cid in ControlId.HostSwitchKeys)
        {
            try
            {
                await kb.SetDivertAsync(cid, true);
                var on = await kb.IsDivertedAsync(cid);
                await kb.SetDivertAsync(cid, false);
                var off = await kb.IsDivertedAsync(cid);
                Console.WriteLine($"  Easy-Switch {ControlId.ChannelOf(cid)}: divert -> {(on ? "OK" : "ignored")}, restore -> {(off ? "STILL DIVERTED" : "OK")}");
            }
            catch (HidppException ex) { Console.WriteLine($"  Easy-Switch {ControlId.ChannelOf(cid)}: {ex.Message}"); }
        }
        return 0;
    }
}
