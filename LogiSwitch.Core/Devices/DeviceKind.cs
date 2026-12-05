namespace LogiSwitch.Core.Devices;

/// <summary>Device type as reported by DEVICE_NAME (0x0005) getDeviceType.</summary>
public enum DeviceKind
{
    Unknown = -1,
    Keyboard = 0,
    Remote = 1,
    Numpad = 2,
    Mouse = 3,
    Trackpad = 4,
    Trackball = 5,
    Presenter = 6,
    Receiver = 7,
}
