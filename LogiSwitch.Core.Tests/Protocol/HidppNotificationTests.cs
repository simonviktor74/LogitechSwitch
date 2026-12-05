using LogiSwitch.Core.Protocol;

namespace LogiSwitch.Core.Tests.Protocol;

public class HidppNotificationTests
{
    static byte[] Hex(string s) => Convert.FromHexString(s);

    [Fact]
    public void Connection_link_up()
    {
        // Captured from a Unifying receiver when the MX Keys woke up.
        Assert.True(HidppNotification.TryParseConnection(Hex("10014104B18A40"), out var idx, out var up, out var wpid));
        Assert.Equal(1, idx);
        Assert.True(up);
        Assert.Equal(0x408A, wpid);
    }

    [Fact]
    public void Connection_link_down()
    {
        Assert.True(HidppNotification.TryParseConnection(Hex("10014104F18A40"), out _, out var up, out _));
        Assert.False(up);
    }

    [Fact]
    public void Connection_ignores_other_reports() =>
        Assert.False(HidppNotification.TryParseConnection(Hex("10028F001E0900"), out _, out _, out _));

    [Fact]
    public void Diverted_easy_switch_press()
    {
        // Keyboard idx 1, REPROG_CONTROLS_V4 at feature index 0x08, event 0, CID 0x00D2 held.
        var report = Hex("1101080000D2000000000000000000000000000000");
        Assert.True(HidppNotification.TryParseDivertedButtons(report[..20], 1, 0x08, out var pressed));
        Assert.Equal([(ushort)0x00D2], pressed);
    }

    [Fact]
    public void Diverted_release_is_empty()
    {
        var report = Hex("1101080000000000000000000000000000000000");
        Assert.True(HidppNotification.TryParseDivertedButtons(report, 1, 0x08, out var pressed));
        Assert.Empty(pressed);
    }

    [Fact]
    public void Diverted_ignores_replies_with_software_id()
    {
        // A reply to our own request (function 0, software id 0xE) must not count as a key event.
        var report = Hex("1101080E18000000000000000000000000000000");
        Assert.False(HidppNotification.TryParseDivertedButtons(report, 1, 0x08, out _));
    }
}
