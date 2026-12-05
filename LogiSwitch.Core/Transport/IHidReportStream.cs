namespace LogiSwitch.Core.Transport;

/// <summary>
/// Reads and writes raw HID reports on one HID collection, without throwing when the device goes away.
///
/// A Bluetooth device that switches to another computer disappears in the middle of a read. HidSharp's
/// stream reports that with an <see cref="System.IO.IOException"/>, which shows up in the debugger on
/// every switch even though it is expected. Implementations report it as a <c>false</c> result instead.
/// </summary>
public interface IHidReportStream : IDisposable
{
    /// <summary>Length of the largest input report, including the report ID.</summary>
    int InputReportLength { get; }

    /// <summary>
    /// Wait for the next input report. Returns false once the device is gone or the stream was disposed;
    /// no more reports will arrive after that.
    /// </summary>
    bool TryRead(byte[] buffer, out int count);

    /// <summary>Send one output report. Returns false if the device is gone or did not take it in time.</summary>
    bool TryWrite(byte[] report);
}
