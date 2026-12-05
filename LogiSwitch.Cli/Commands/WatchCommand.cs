using LogiSwitch.Cli.Common;
using LogiSwitch.Core.Devices;
using LogiSwitch.Core.Protocol;
using LogiSwitch.Core.Transport;

namespace LogiSwitch.Cli.Commands;

public sealed class WatchCommand : ICommand
{
    public string Name => "watch";
    public string Arguments => "";
    public string Description => "Log every HID++ message (press Easy-Switch to see what arrives)";

    public async Task<int> RunAsync(string[] args)
    {
        using var session = await DeviceSession.OpenAsync(Console.Out);
        var devices = session.Devices.ToDictionary(d => (d.Endpoint, d.Index));
        Console.WriteLine($"Watching {session.Endpoints.Count} endpoint(s): {string.Join(", ", session.Devices.Select(d => d.Name))}");
        Console.WriteLine("Press an Easy-Switch key on the keyboard. Ctrl+C to stop.\n");

        foreach (var ep in session.Endpoints)
            ep.Raw += (e, report) => ConsoleHelpers.Timestamped($"{Convert.ToHexString(report),-42} {Decode(devices, e, report)}");

        await ConsoleHelpers.WaitForCtrlCAsync();
        return 0;
    }

    static string Decode(Dictionary<(HidppEndpoint, byte), HidppDevice> devices, HidppEndpoint ep, byte[] report)
    {
        if (HidppNotification.TryParseConnection(report, out var idx, out var linkUp, out var wpid))
            return $"receiver: device {idx} {(linkUp ? "CONNECTED" : "DISCONNECTED")} (wpid {wpid:X4})";
        if (report[0] == HidppNotification.ShortReportId && report[2] == 0x8F)
            return "HID++ 1.0 error";
        if (!devices.TryGetValue((ep, report[1]), out var dev) || !dev.FeaturesByIndex.TryGetValue(report[2], out var fid))
            return "";

        var text = $"{dev.Name}: feature 0x{fid:X4} {Feature.Describe(fid)} event {report[3] >> 4}";
        if (fid == Feature.ReprogControlsV4
            && HidppNotification.TryParseDivertedButtons(report, dev.Index, report[2], out var pressed))
            text += pressed.Count == 0 ? " (all released)" : $" pressed: {string.Join(",", pressed.Select(c => $"0x{c:X4}"))}";
        return text;
    }
}
