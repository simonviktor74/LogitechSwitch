namespace LogiSwitch.Tray.Startup;

/// <summary>Turns "start with Windows" on and off for the current user.</summary>
public interface IAutostartService
{
    bool IsEnabled { get; }

    void SetEnabled(bool enabled);
}
