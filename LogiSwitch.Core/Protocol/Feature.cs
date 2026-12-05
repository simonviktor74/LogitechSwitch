namespace LogiSwitch.Core.Protocol;

/// <summary>HID++ 2.0 feature IDs used by LogiSwitch.</summary>
public static class Feature
{
    public const ushort Root = 0x0000;
    public const ushort FeatureSet = 0x0001;
    public const ushort DeviceName = 0x0005;
    public const ushort ChangeHost = 0x1814;
    public const ushort HostsInfo = 0x1815;
    public const ushort ReprogControlsV4 = 0x1B04;
    public const ushort Backlight2 = 0x1982;
    public const ushort SmartShift = 0x2110;
    public const ushort HiresWheel = 0x2121;
    public const ushort ThumbWheel = 0x2150;
    public const ushort AdjustableDpi = 0x2201;
    public const ushort FnInversion = 0x40A3;
    public const ushort LockKeyState = 0x4220;
    public const ushort DisableKeys = 0x4521;

    public static string Describe(ushort id) => id switch
    {
        0x0000 => "ROOT", 0x0001 => "FEATURE_SET", 0x0003 => "DEVICE_FW_VERSION",
        0x0005 => "DEVICE_NAME", 0x0007 => "DEVICE_FRIENDLY_NAME", 0x0020 => "CONFIG_CHANGE",
        0x1000 => "BATTERY_STATUS", 0x1004 => "UNIFIED_BATTERY", 0x1814 => "CHANGE_HOST",
        0x1815 => "HOSTS_INFO", 0x1B00 => "REPROG_CONTROLS", 0x1B04 => "REPROG_CONTROLS_V4",
        0x1D4B => "WIRELESS_DEVICE_STATUS", 0x1981 => "BACKLIGHT", 0x1982 => "BACKLIGHT2",
        0x2110 => "SMART_SHIFT", 0x2121 => "HIRES_WHEEL", 0x2150 => "THUMB_WHEEL",
        0x2201 => "ADJUSTABLE_DPI", 0x40A3 => "FN_INVERSION", 0x4100 => "ENCRYPTION",
        0x4220 => "LOCK_KEY_STATE", 0x4521 => "DISABLE_KEYS", 0x4531 => "MULTIPLATFORM",
        0x00C2 => "DFUCONTROL", 0x00D0 => "DFU", 0x1802 => "DEVICE_RESET", 0x1803 => "GPIO_ACCESS",
        0x1805 => "OOB_STATE", 0x1830 => "POWER_MODES", 0x1890 => "RF_REPORT",
        0x18A1 => "LED_SW_CONTROL", 0x1DF3 => "EQUAD_DJ_DEBUG",
        _ => "",
    };
}
