using LogiSwitch.Cli.Common;
using LogiSwitch.Core.Devices;
using LogiSwitch.Core.Switching;

namespace LogiSwitch.Cli.Commands;

public sealed class FollowCommand : ICommand
{
    public string Name => "follow";
    public string Arguments => "[--dry-run]";
    public string Description => "Divert Easy-Switch keys; on press, move mouse then keyboard to that channel";

    public async Task<int> RunAsync(string[] args)
    {
        var dryRun = args.Contains("--dry-run");
        using var session = await DeviceSession.OpenAsync(Console.Out);
        var kb = session.Keyboard;
        if (kb == null) { Console.WriteLine("No online keyboard found."); return 1; }
        var mouse = session.Mouse;
        Console.WriteLine($"Keyboard: {kb}");
        Console.WriteLine($"Mouse:    {mouse?.ToString() ?? "(none online)"}");

        var follower = new EasySwitchFollower(kb, mouse, dryRun);
        follower.Log += ConsoleHelpers.Timestamped;
        await follower.StartAsync();

        // Give the keys back also when the console window is closed.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { follower.StopAsync().Wait(2000); } catch { } };

        Console.WriteLine($"Easy-Switch keys diverted. This PC is channel {follower.ThisChannel}.{(dryRun ? " DRY RUN: nothing will switch." : "")}");
        Console.WriteLine("Press Easy-Switch 1/2/3 on the keyboard. Ctrl+C to stop (restores the keys).\n");

        await ConsoleHelpers.WaitForCtrlCAsync();
        await follower.StopAsync();
        Console.WriteLine("Keys restored.");
        return 0;
    }
}
