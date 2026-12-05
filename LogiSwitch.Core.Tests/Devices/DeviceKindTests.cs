using LogiSwitch.Core.Devices;
using LogiSwitch.Core.Protocol;

namespace LogiSwitch.Core.Tests.Devices;

public class DeviceKindTests
{
    [Fact]
    public void Mx_master_2s_features_mean_mouse()
    {
        // Subset of the feature table read from an MX Master 2S.
        ushort[] features = [Feature.Root, Feature.FeatureSet, Feature.DeviceName, Feature.ChangeHost,
            Feature.ReprogControlsV4, Feature.AdjustableDpi, Feature.SmartShift, Feature.HiresWheel];
        Assert.Equal(DeviceKind.Mouse, HidppDevice.GuessKind(features));
    }

    [Fact]
    public void Mx_keys_features_mean_keyboard()
    {
        ushort[] features = [Feature.Root, Feature.FeatureSet, Feature.DeviceName, Feature.ReprogControlsV4,
            Feature.ChangeHost, Feature.Backlight2, Feature.FnInversion, Feature.LockKeyState, Feature.DisableKeys];
        Assert.Equal(DeviceKind.Keyboard, HidppDevice.GuessKind(features));
    }

    [Fact]
    public void Unknown_when_nothing_tells()
    {
        ushort[] features = [Feature.Root, Feature.FeatureSet, Feature.ChangeHost];
        Assert.Equal(DeviceKind.Unknown, HidppDevice.GuessKind(features));
    }
}
