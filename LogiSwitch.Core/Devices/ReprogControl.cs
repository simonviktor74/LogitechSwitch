namespace LogiSwitch.Core.Devices;

/// <summary>One entry of a device's REPROG_CONTROLS_V4 (0x1B04) control table.</summary>
public sealed record ReprogControl(ushort Cid, ushort Tid, byte Flags, byte AddFlags)
{
    public bool Divertable => (Flags & 0x20) != 0;
    public bool PersistDivertable => (Flags & 0x40) != 0;

    public string FlagText =>
        string.Join(",", new[] { (0x01, "mse"), (0x02, "fn"), (0x04, "nonstd"), (0x08, "fntoggle"),
            (0x10, "reprog"), (0x20, "divertable"), (0x40, "persist"), (0x80, "virtual") }
            .Where(f => (Flags & f.Item1) != 0).Select(f => f.Item2));
}
