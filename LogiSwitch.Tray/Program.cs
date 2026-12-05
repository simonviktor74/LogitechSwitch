using LogiSwitch.Tray.Tray;

namespace LogiSwitch.Tray;

static class Program
{
    [STAThread]
    static void Main()
    {
        // One instance per user: two copies would fight over the Easy-Switch keys.
        using var mutex = new Mutex(true, @"Local\LogiSwitch.Tray", out var first);
        if (!first) return;

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApplicationContext());
    }
}
