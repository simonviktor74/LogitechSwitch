using LogiSwitch.Core.Devices;
using LogiSwitch.Core.Protocol;

namespace LogiSwitch.Cli.Commands;

public sealed class ListCommand : ICommand
{
    public string Name => "list";
    public string Arguments => "";
    public string Description => "List Logitech HID++ devices, their features and host channels";

    public async Task<int> RunAsync(string[] args)
    {
        using var session = await DeviceSession.OpenAsync(Console.Out);
        Console.WriteLine($"HID++ endpoints: {session.Endpoints.Count}");
        foreach (var ep in session.Endpoints)
            Console.WriteLine($"  {ep.Name}{(ep.IsReceiver ? "  (receiver)" : "  (direct/Bluetooth)")}{(ep.HasShortCollection ? "" : "  [no short-report collection]")}");
        Console.WriteLine();
        if (session.Devices.Count == 0) Console.WriteLine("No online HID++ 2.0 devices found.");

        foreach (var d in session.Devices)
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

            if (d.Find(Feature.ReprogControlsV4) != null) await PrintControlsAsync(d);
            Console.WriteLine();
        }
        return 0;
    }

    static async Task PrintControlsAsync(HidppDevice d)
    {
        try
        {
            var controls = await d.GetControlsAsync();
            Console.WriteLine($"    REPROG_CONTROLS_V4: {controls.Count} controls");
            foreach (var c in controls)
            {
                var mark = ControlId.ChannelOf(c.Cid) is not null ? "   <-- Easy-Switch key" : "";
                Console.WriteLine($"      cid 0x{c.Cid:X4} tid 0x{c.Tid:X4} [{c.FlagText}]{mark}");
            }
            if (!d.IsKeyboard) return;

            var hostKeys = controls.Where(c => ControlId.ChannelOf(c.Cid) is not null).ToList();
            Console.WriteLine(hostKeys.Count == 0
                ? "    Easy-Switch keys are NOT exposed as controls."
                : $"    Easy-Switch keys divertable: {string.Join(", ", hostKeys.Select(c => $"ch{ControlId.ChannelOf(c.Cid)}={(c.Divertable ? "yes" : "no")}"))}");
        }
        catch (HidppException ex) { Console.WriteLine($"    REPROG_CONTROLS_V4: {ex.Message}"); }
    }
}
