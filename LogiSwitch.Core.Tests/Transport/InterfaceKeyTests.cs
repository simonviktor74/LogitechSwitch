using LogiSwitch.Core.Transport;

namespace LogiSwitch.Core.Tests.Transport;

public class InterfaceKeyTests
{
    const string Guid = "{4d1e55b2-f16f-11cf-88cb-001111000030}";

    [Fact]
    public void Collections_of_one_interface_share_a_key()
    {
        // Real paths from a Unifying receiver: short (col01) and long (col02) HID++ collections.
        var shortPath = $@"\?\hid#vid_046d&pid_c52b&mi_02&col01#8&2aefa426&0&0000#{Guid}";
        var longPath = $@"\?\hid#vid_046d&pid_c52b&mi_02&col02#8&2aefa426&0&0001#{Guid}";
        Assert.Equal(HidppEndpoint.InterfaceKey(shortPath), HidppEndpoint.InterfaceKey(longPath));
    }

    [Fact]
    public void Two_receivers_get_different_keys()
    {
        var a = $@"\?\hid#vid_046d&pid_c52b&mi_02&col02#8&2aefa426&0&0001#{Guid}";
        var b = $@"\?\hid#vid_046d&pid_c52b&mi_02&col02#8&420d9b7&0&0001#{Guid}";
        Assert.NotEqual(HidppEndpoint.InterfaceKey(a), HidppEndpoint.InterfaceKey(b));
    }
}
