namespace LogiSwitch.Cli.Common;

public static class ConsoleHelpers
{
    /// <summary>Completes when the user presses Ctrl+C (the process keeps running).</summary>
    public static Task WaitForCtrlCAsync()
    {
        var stop = new TaskCompletionSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.TrySetResult(); };
        return stop.Task;
    }

    public static void Timestamped(string message) =>
        Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff}  {message}");
}
