using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LogiSwitch.Core.Transport;

/// <summary>
/// <see cref="IHidReportStream"/> on a Windows HID collection, using plain overlapped ReadFile/WriteFile.
///
/// HidSharp's stream throws an IOException when a Bluetooth device leaves in the middle of a read, which
/// happens on every switch. Here a failed read or write is just a <c>false</c> result, so nothing is
/// thrown at all. Buffers and OVERLAPPED structures live in unmanaged memory and the handle is only
/// closed after the last read or write on it has finished, so nothing can complete into freed memory.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsHidStream : IHidReportStream
{
    const int PollMs = 250;
    const int WriteTimeoutMs = 3000;

    readonly IntPtr _handle;
    readonly Operation _read, _write;
    readonly int _outputReportLength;
    readonly object _sync = new();
    int _refs = 1; // the owner's reference; each running read/write adds one
    bool _closed;

    WindowsHidStream(IntPtr handle, int inputReportLength, int outputReportLength)
    {
        _handle = handle;
        InputReportLength = inputReportLength;
        _outputReportLength = outputReportLength;
        _read = new Operation(inputReportLength);
        _write = new Operation(outputReportLength);
    }

    public int InputReportLength { get; }

    /// <summary>Open a HID collection by its device path. Returns null and the Win32 error code if it can't be opened.</summary>
    public static WindowsHidStream? TryOpen(string devicePath, int inputReportLength, int outputReportLength, out int error)
    {
        var h = CreateFileW(devicePath, GenericRead | GenericWrite, FileShareRead | FileShareWrite,
            IntPtr.Zero, OpenExisting, FileFlagOverlapped, IntPtr.Zero);
        if (h == InvalidHandle)
        {
            error = Marshal.GetLastPInvokeError();
            return null;
        }
        error = 0;
        return new WindowsHidStream(h, Math.Max(inputReportLength, 1), Math.Max(outputReportLength, 1));
    }

    public bool TryRead(byte[] buffer, out int count)
    {
        count = 0;
        if (!Run(_read, write: false, _read.Length, timeoutMs: 0, out var n)) return false;
        count = Math.Min(n, buffer.Length);
        Marshal.Copy(_read.Buffer, buffer, 0, count);
        return true;
    }

    public bool TryWrite(byte[] report)
    {
        if (report.Length > _outputReportLength) return false;
        lock (_write)
        {
            Marshal.Copy(report, 0, _write.Buffer, report.Length);
            return Run(_write, write: true, report.Length, WriteTimeoutMs, out _);
        }
    }

    /// <summary>
    /// Start one read or write and wait for it. timeoutMs 0 waits until it completes or the stream closes.
    /// </summary>
    bool Run(Operation op, bool write, int length, int timeoutMs, out int transferred)
    {
        transferred = 0;
        if (!TryAddRef()) return false;
        try
        {
            Marshal.StructureToPtr(new NativeOverlapped { EventHandle = op.Event }, op.Overlapped, false);
            var started = write
                ? WriteFile(_handle, op.Buffer, length, IntPtr.Zero, op.Overlapped)
                : ReadFile(_handle, op.Buffer, length, IntPtr.Zero, op.Overlapped);
            if (!started && Marshal.GetLastPInvokeError() != ErrorIoPending) return false; // device gone

            for (var waited = 0; ; waited += PollMs)
            {
                var r = WaitForSingleObject(op.Event, PollMs);
                if (r == WaitObject0) break;
                if (r != WaitTimeout || Volatile.Read(ref _closed) || (timeoutMs > 0 && waited >= timeoutMs))
                {
                    // Give up: cancel and wait until Windows is done with the buffer.
                    CancelIoEx(_handle, op.Overlapped);
                    GetOverlappedResult(_handle, op.Overlapped, out _, true);
                    return false;
                }
            }
            return GetOverlappedResult(_handle, op.Overlapped, out transferred, false);
        }
        finally { Release(); }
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
        _read.Free();
        _write.Free();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_closed) return;
            _closed = true;
        }
        CancelIoEx(_handle, IntPtr.Zero); // wakes a pending read right away
        Release();
    }

    /// <summary>An unmanaged buffer, OVERLAPPED structure and event for one kind of operation.</summary>
    sealed class Operation
    {
        public readonly int Length;
        public readonly IntPtr Buffer, Overlapped, Event;

        public Operation(int length)
        {
            Length = length;
            Buffer = Marshal.AllocHGlobal(length);
            Overlapped = Marshal.AllocHGlobal(Marshal.SizeOf<NativeOverlapped>());
            Event = CreateEventW(IntPtr.Zero, true, false, IntPtr.Zero);
        }

        public void Free()
        {
            if (Event != IntPtr.Zero) CloseHandle(Event);
            Marshal.FreeHGlobal(Overlapped);
            Marshal.FreeHGlobal(Buffer);
        }
    }

    const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
    const uint FileShareRead = 1, FileShareWrite = 2, OpenExisting = 3, FileFlagOverlapped = 0x40000000;
    const int ErrorIoPending = 997;
    const uint WaitObject0 = 0, WaitTimeout = 0x102;
    static readonly IntPtr InvalidHandle = new(-1);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateFileW(string fileName, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadFile(IntPtr file, IntPtr buffer, int toRead, IntPtr read, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool WriteFile(IntPtr file, IntPtr buffer, int toWrite, IntPtr written, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetOverlappedResult(IntPtr file, IntPtr overlapped, out int transferred, bool wait);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CancelIoEx(IntPtr file, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr CreateEventW(IntPtr security, bool manualReset, bool initialState, IntPtr name);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);
}
