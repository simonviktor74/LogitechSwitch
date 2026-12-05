using LogiSwitch.Core.Devices;

namespace LogiSwitch.Core.Tests.Devices;

public class ReprogControlTests
{
    [Fact]
    public void Flags_of_mx_keys_easy_switch_key()
    {
        // Flags as read from a first-generation MX Keys: nonstd, divertable, persist.
        var c = new ReprogControl(0x00D1, 0x00AE, 0x64, 0);
        Assert.True(c.Divertable);
        Assert.True(c.PersistDivertable);
        Assert.Equal("nonstd,divertable,persist", c.FlagText);
    }

    [Fact]
    public void Non_divertable_control()
    {
        var c = new ReprogControl(0x0050, 0x0038, 0x01, 0); // left mouse button: mse
        Assert.False(c.Divertable);
        Assert.Equal("mse", c.FlagText);
    }
}
