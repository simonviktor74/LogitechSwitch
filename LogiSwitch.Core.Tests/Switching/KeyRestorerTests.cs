using LogiSwitch.Core.Protocol;
using LogiSwitch.Core.Switching;

namespace LogiSwitch.Core.Tests.Switching;

public class KeyRestorerTests
{
    static readonly HidppException Timeout = new("timeout", -1);
    static readonly HidppException Gone = new("gone", -2);

    [Fact]
    public async Task All_answered_sends_each_key_once()
    {
        var sent = new List<ushort>();
        var failed = await KeyRestorer.RestoreAsync(ControlId.HostSwitchKeys, (cid, _) =>
        {
            sent.Add(cid);
            return Task.FromResult<HidppException?>(null);
        });

        Assert.Empty(failed);
        Assert.Equal(ControlId.HostSwitchKeys, sent);
    }

    [Fact]
    public async Task Lost_answer_repeats_only_that_key_and_does_not_hold_up_the_switch()
    {
        var sent = new List<ushort>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var failed = await KeyRestorer.RestoreAsync(ControlId.HostSwitchKeys, async (cid, timeoutMs) =>
        {
            sent.Add(cid);
            if (cid != ControlId.HostSwitch2 || sent.Count(c => c == cid) > 1) return null;
            await Task.Delay(timeoutMs);
            return Timeout;
        });

        Assert.Empty(failed);
        Assert.Equal([.. ControlId.HostSwitchKeys, ControlId.HostSwitch2], sent);
        Assert.True(clock.ElapsedMilliseconds < 1000, $"took {clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Key_that_never_answers_is_reported_after_one_repeat()
    {
        var sent = new List<ushort>();
        var failed = await KeyRestorer.RestoreAsync(ControlId.HostSwitchKeys, (cid, _) =>
        {
            sent.Add(cid);
            return Task.FromResult(cid == ControlId.HostSwitch3 ? Timeout : null);
        });

        Assert.Equal([ControlId.HostSwitch3], failed.Keys);
        Assert.Equal(4, sent.Count);
    }

    [Fact]
    public async Task Keyboard_that_is_gone_is_not_asked_again()
    {
        var calls = 0;
        var failed = await KeyRestorer.RestoreAsync(ControlId.HostSwitchKeys, (_, _) =>
        {
            calls++;
            return Task.FromResult<HidppException?>(Gone);
        });

        Assert.Equal(3, failed.Count);
        Assert.Equal(3, calls);
    }
}
