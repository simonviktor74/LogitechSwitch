using LogiSwitch.Core.Protocol;

namespace LogiSwitch.Core.Switching;

/// <summary>
/// Gives the Easy-Switch keys back to the keyboard just before it switches away, without holding up the switch.
///
/// Over Bluetooth the keyboard sometimes does not answer one of the requests. With the normal 1.5 s request
/// timeout the switch then visibly hangs, so here an answer is only awaited briefly and the request repeated.
/// Repeating is harmless: restoring a key that is already restored changes nothing.
/// </summary>
public static class KeyRestorer
{
    /// <summary>How long to wait for each answer. Normally all three arrive well within 100 ms.</summary>
    public const int AnswerTimeoutMs = 250;

    /// <param name="restore">Restores one key (control ID, timeout in ms); returns the failure, or null on success.</param>
    /// <returns>The keys that could not be confirmed as restored, with the last error. Empty when all went well.</returns>
    public static async Task<IReadOnlyDictionary<ushort, HidppException>> RestoreAsync(
        IReadOnlyCollection<ushort> keys, Func<ushort, int, Task<HidppException?>> restore)
    {
        var failed = new Dictionary<ushort, HidppException>();

        // All at once first: one round trip when everything is answered.
        var results = await Task.WhenAll(keys.Select(async cid => (cid, error: await restore(cid, AnswerTimeoutMs))));
        foreach (var (cid, error) in results)
            if (error != null) failed[cid] = error;

        // Then only the unanswered ones, one by one, in case the keyboard dropped overlapping requests.
        foreach (var cid in failed.Keys.ToList())
        {
            if (failed[cid].Code == -2) break; // the keyboard is gone, asking again is pointless
            var error = await restore(cid, AnswerTimeoutMs);
            if (error == null) failed.Remove(cid);
            else failed[cid] = error;
        }
        return failed;
    }
}
