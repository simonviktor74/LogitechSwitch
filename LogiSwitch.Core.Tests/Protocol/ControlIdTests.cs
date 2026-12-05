using LogiSwitch.Core.Protocol;

namespace LogiSwitch.Core.Tests.Protocol;

public class ControlIdTests
{
    [Theory]
    [InlineData(0x00D1, 1)]
    [InlineData(0x00D2, 2)]
    [InlineData(0x00D3, 3)]
    public void ChannelOf_maps_easy_switch_keys(ushort cid, int channel) =>
        Assert.Equal(channel, ControlId.ChannelOf(cid));

    [Theory]
    [InlineData(0x0000)]
    [InlineData(0x00D0)]
    [InlineData(0x00D4)]
    [InlineData(0x0052)]
    public void ChannelOf_ignores_other_controls(ushort cid) =>
        Assert.Null(ControlId.ChannelOf(cid));
}
