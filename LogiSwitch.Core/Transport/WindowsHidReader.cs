using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LogiSwitch.Core.Transport;

/// <summary>
/// Reads input reports from one Windows HID collection with plain overlapped ReadFile, on a handle of
/// its own. Writing stays with HidSharp, which switches devices reliably.
///
/// Why: a Bluetooth device that switches to another computer disappears while a read is pending.
/// HidSharp's stream reports that by throwing an IOException inside HidSharp.dll on every switch (one per
/// collection). Here the same event is just a <c>false</c> result with the Win32 error code
/// (typically 1167, ERROR_DEVICE_NOT_CONNECTED), so nothing is thrown at all.
///
/// The buffer and OVERLAPPED live in unmanaged memory, and the handle is closed only after the last read
/// on it has finished, so Windows never completes a read into freed memory.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsHidReader : IDisposable
{
    readonly IntPtr _handle;
    readonly IntPtr _buffer, _overlapped, _event;
    readonly object _sync = new();
    int _refs = 1; // the owner's reference; a running read adds one
    bool _closed;

    public int InputReportLength { get; }

    /// <summary>The Win32 error that ended reading (0 while reading, or when closed by <see cref="Dispose"/>).</summary>
    public int LastError { get; private set; }

    WindowsHidReader(IntPtr handle, int inputReportLength)
    {
        _handle = handle;
        InputReportLength = inputReportLength;
        _buffer = Marshal.AllocHGlobal(inputReportLength);
        _overlapped = Marshal.AllocHGlobal(Marshal.SizeOf<NativeOverlapped>());
        _event = CreateEventW(IntPtr.Zero, true, false, IntPtr.Zero);
    }

    /// <summary>Open a HID collection for reading. Returns null and the Win32 error code if it can't be opened.</summary>
    public static WindowsHidReader? TryOpen(string devicePath, int inputReportLength, out int error)
    {
        // Read access is enough; share both ways so HidSharp's write handle (and other apps) keep working.
        var h = CreateFileW(devicePath, GenericRead, FileShareRead | FileShareWrite,
            IntPtr.Zero, OpenExisting, FileFlagOverlapped, IntPtr.Zero);
        if (h == InvalidHandle)
        {
            error = Marshal.GetLastPInvokeError();
            return null;
        }
        error = 0;
        return new WindowsHidReader(h, Math.Max(inputReportLength, 1));
    }

    /// <summary>
    /// Wait for the next input report. Returns false once the device is gone or the reader was disposed;
    /// see <see cref="LastError"/> for why.
    /// </summary>
    public bool TryRead(byte[] buffer, out int count)
    {
        count = 0;
        if (!TryAddRef()) return false;
        try
        {
            Marshal.StructureToPtr(new NativeOverlapped { EventHandle = _event }, _overlapped, false);
            if (!ReadFile(_handle, _buffer, InputReportLength, IntPtr.Zero, _overlapped))
            {
                var e = Marshal.GetLastPInvokeError();
                if (e != ErrorIoPending) { Fail(e); return false; }
            }
            // Waits until a report arrives, the device goes away, or Dispose cancels the read.
            if (!GetOverlappedResult(_handle, _overlapped, out var n, true))
            {
                Fail(Marshal.GetLastPInvokeError());
                return false;
            }
            count = Math.Min(n, buffer.Length);
            Marshal.Copy(_buffer, buffer, 0, count);
            return true;
        }
        finally { Release(); }
    }

    void Fail(int error)
    {
        lock (_sync) if (!_closed) LastError = error;
    }

    bool TryAddRef()
    {
        lock (_sync)
        {
            if (_closed) return false;
            _refs++;
            return true;
        }
    }

    void Release()
    {
        lock (_sync)
        {
            if (--_refs > 0) return;
        }
        CloseHandle(_handle);
        if (_event != IntPtr.Zero) CloseHandle(_event);
        Marshal.FreeHGlobal(_overlapped);
        Marshal.FreeHGlobal(_buffer);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_closed) return;
            _closed = true;
        }
        CancelIoEx(_handle, IntPtr.Zero); // ends a pending read right away
        Release();
    }

    const uint GenericRead = 0x80000000;
    const uint FileShareRead = 1, FileShareWrite = 2, OpenExisting = 3, FileFlagOverlapped = 0x40000000;
    const int ErrorIoPending = 997;
    static readonly IntPtr InvalidHandle = new(-1);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateFileW(string fileName, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadFile(IntPtr file, IntPtr buffer, int toRead, IntPtr read, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetOverlappedResult(IntPtr file, IntPtr overlapped, out int transferred, bool wait);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CancelIoEx(IntPtr file, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr CreateEventW(IntPtr security, bool manualReset, bool initialState, IntPtr name);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);
}
