using LogiSwitch.Core.Devices;
using LogiSwitch.Core.Protocol;

namespace LogiSwitch.Cli.Commands;

public sealed class RestoreCommand : ICommand
{
    public string Name => "restore";
    public string Arguments => "";
    public string Description => "Give the Easy-Switch keys back to the keyboard (if the app was killed)";

    public async Task<int> RunAsync(string[] args)
    {
        using var session = await DeviceSession.OpenAsync(Console.Out);
        foreach (var kb in session.Devices.Where(d => d.IsKeyboard && d.Find(Feature.ReprogControlsV4) != null))
        {
            foreach (var cid in ControlId.HostSwitchKeys)
            {
                try
                {
                    await kb.SetDivertAsync(cid, false);
                    Console.WriteLine($"{kb.Name}: Easy-Switch {ControlId.ChannelOf(cid)} restored");
                }
                catch (HidppException ex) { Console.WriteLine($"{kb.Name}: Easy-Switch {ControlId.ChannelOf(cid)}: {ex.Message}"); }
            }
        }
        return 0;
    }
}
