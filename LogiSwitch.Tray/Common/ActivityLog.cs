namespace LogiSwitch.Tray.Common;

/// <summary>
/// The most recent activity messages, newest first, also appended to
/// %LOCALAPPDATA%\LogiSwitch\logiswitch.log (useful for bug reports).
/// </summary>
public sealed class ActivityLog
{
    const long MaxFileBytes = 1_000_000;

    readonly int _capacity;
    readonly LinkedList<string> _lines = new();

    public ActivityLog(int capacity = 10)
    {
        _capacity = capacity;
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogiSwitch");
        Directory.CreateDirectory(dir);
        FilePath = Path.Combine(dir, "logiswitch.log");
    }

    public string FilePath { get; }

    public IReadOnlyCollection<string> Lines
    {
        get { lock (_lines) return _lines.ToList(); }
    }

    public void Add(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss}  {message}";
        lock (_lines)
        {
            _lines.AddFirst(line);
            while (_lines.Count > _capacity) _lines.RemoveLast();
            try
            {
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > MaxFileBytes)
                    File.Delete(FilePath);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd} {line}{Environment.NewLine}");
            }
            catch (IOException) { /* logging must never break switching */ }
        }
    }
}
