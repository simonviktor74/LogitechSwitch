using LogiSwitch.Cli.Common;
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
        var supervisor = new FollowSupervisor(dryRun);
        supervisor.Log += ConsoleHelpers.Timestamped;

        if (dryRun) Console.WriteLine("DRY RUN: Easy-Switch presses are shown, nothing switches.");
        Console.WriteLine("Press Easy-Switch 1/2/3 on the keyboard. Ctrl+C to stop (restores the keys).\n");
        await supervisor.StartAsync();

        // Give the keys back also when the console window is closed.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { supervisor.StopAsync().Wait(2000); } catch { } };

        await ConsoleHelpers.WaitForCtrlCAsync();
        await supervisor.StopAsync();
        Console.WriteLine("Keys restored.");
        return 0;
    }
}
