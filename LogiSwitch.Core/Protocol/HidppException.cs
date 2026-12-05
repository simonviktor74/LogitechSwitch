namespace LogiSwitch.Core.Protocol;

/// <summary>A HID++ request failed. <see cref="Code"/> is the protocol error code, or -1 for a timeout.</summary>
public sealed class HidppException(string message, int code) : Exception(message)
{
    public int Code { get; } = code;
}
