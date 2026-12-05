namespace LogiSwitch.Core.Protocol;

/// <summary>Parsers for the unsolicited HID++ reports this app cares about.</summary>
public static class HidppNotification
{
    public const byte ShortReportId = 0x10;
    public const byte LongReportId = 0x11;

    /// <summary>
    /// Receiver "device connection" notification (HID++ 1.0, sub-ID 0x41):
    /// <c>10 idx 41 protocol flags wpidLo wpidHi</c>. Bit 0x40 of flags means the link is down.
    /// </summary>
    public static bool TryParseConnection(byte[] report, out byte deviceIndex, out bool linkUp, out ushort wirelessPid)
    {
        deviceIndex = 0; linkUp = false; wirelessPid = 0;
        if (report.Length < 7 || report[0] != ShortReportId || report[2] != 0x41) return false;
        deviceIndex = report[1];
        linkUp = (report[4] & 0x40) == 0;
        wirelessPid = (ushort)(report[6] << 8 | report[5]);
        return true;
    }

    /// <summary>
    /// REPROG_CONTROLS_V4 "diverted buttons" event (function 0): up to four CIDs that are
    /// currently held down. An empty list means all diverted buttons were released.
    /// </summary>
    public static bool TryParseDivertedButtons(byte[] report, byte deviceIndex, byte reprogFeatureIndex, out List<ushort> pressed)
    {
        pressed = new List<ushort>();
        if (report.Length < 12 || report[0] != LongReportId || report[1] != deviceIndex
            || report[2] != reprogFeatureIndex || report[3] != 0) // event 0 with software id 0 = unsolicited
            return false;
        for (int i = 0; i < 4; i++)
        {
            var cid = (ushort)(report[4 + 2 * i] << 8 | report[5 + 2 * i]);
            if (cid != 0) pressed.Add(cid);
        }
        return true;
    }
}
