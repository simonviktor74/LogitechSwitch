using HidSharp;

namespace LogiSwitch.Core.Transport;

/// <summary>
/// <see cref="IHidReportStream"/> on top of HidSharp's stream, for systems other than Windows.
/// HidSharp throws when the device goes away; that is caught here and reported as <c>false</c>.
/// </summary>
public sealed class HidSharpReportStream : IHidReportStream
{
    readonly HidStream _stream;
    readonly object _writeLock = new();

    public HidSharpReportStream(HidStream stream)
    {
        _stream = stream;
        _stream.ReadTimeout = Timeout.Infinite;
        InputReportLength = stream.Device.GetMaxInputReportLength();
    }

    public int InputReportLength { get; }

    public bool TryRead(byte[] buffer, out int count)
    {
        while (true)
        {
            try
            {
                count = _stream.Read(buffer, 0, buffer.Length);
                return true;
            }
            catch (TimeoutException) { /* no report yet */ }
            catch
            {
                count = 0;
                return false;
            }
        }
    }

    public bool TryWrite(byte[] report)
    {
        try
        {
            lock (_writeLock) _stream.Write(report);
            return true;
        }
        catch { return false; }
    }

    public void Dispose()
    {
        try { _stream.Dispose(); } catch { /* already gone */ }
    }
}
