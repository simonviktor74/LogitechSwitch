namespace LogiSwitch.Core.Protocol;

/// <summary>REPROG_CONTROLS_V4 control IDs (CIDs) used by this app.</summary>
public static class ControlId
{
    public const ushort HostSwitch1 = 0x00D1;
    public const ushort HostSwitch2 = 0x00D2;
    public const ushort HostSwitch3 = 0x00D3;

    /// <summary>The three Easy-Switch keys, in channel order.</summary>
    public static readonly ushort[] HostSwitchKeys = [HostSwitch1, HostSwitch2, HostSwitch3];

    /// <summary>Channel (1-3) for an Easy-Switch CID, or null for any other control.</summary>
    public static int? ChannelOf(ushort cid) => cid is >= HostSwitch1 and <= HostSwitch3 ? cid - 0xD0 : null;
}
