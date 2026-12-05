using LogiSwitch.Core.Devices;

namespace LogiSwitch.Cli.Commands;

public sealed class SwitchCommand : ICommand
{
    public string Name => "switch";
    public string Arguments => "<mouse|keyboard|name> <1-3>";
    public string Description => "Send CHANGE_HOST to a device (it leaves this PC!)";

    public async Task<int> RunAsync(string[] args)
    {
        if (args.Length < 2 || !int.TryParse(args[1], out var ch) || ch is < 1 or > 3)
        {
            Console.WriteLine($"Usage: {Name} {Arguments}");
            return 2;
        }

        using var session = await DeviceSession.OpenAsync(Console.Out);
        var device = session.Pick(args[0]);
        if (device == null) { Console.WriteLine($"No online device matching '{args[0]}'."); return 1; }

        var (n, cur) = await device.GetHostInfoAsync();
        Console.WriteLine($"{device.Name}: {n} channels, on channel {cur}. Switching to channel {ch}...");
        if (ch == cur) { Console.WriteLine("Already on that channel."); return 0; }

        await device.SetHostAsync(ch);
        await Task.Delay(300);
        Console.WriteLine("Sent.");
        return 0;
    }
}
