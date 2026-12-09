using System.Diagnostics;
using System.Globalization;

namespace OptimusMini.Device;

public sealed record TraceEntry(TimeSpan Elapsed, string Kind, string Text)
{
    public override string ToString() => $"{Elapsed.TotalMilliseconds.ToString("F3", CultureInfo.InvariantCulture),12}ms {Kind,-6} {Text}";
}

/// <summary>Bounded-size per-run trace. Caller owns lifetime and detaches before disposal.</summary>
public sealed class TraceLog : IDisposable
{
    private readonly StreamWriter _writer;
    private readonly object _sync = new();
    private long _characters;
    private bool _full;
    private bool _disposed;
    public string FilePath { get; }

    public TraceLog(string directory)
    {
        Directory.CreateDirectory(directory);
        FilePath = Path.Combine(directory, $"session-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.log");
        _writer = new StreamWriter(FilePath) { AutoFlush = true };
        _writer.WriteLine($"UTC={DateTime.UtcNow:O} OS={Environment.OSVersion} Runtime={Environment.Version} " +
                          $"App={typeof(TraceLog).Assembly.GetName().Version} StopwatchFrequency={Stopwatch.Frequency}");
    }

    public void Write(TraceEntry entry)
    {
        lock (_sync)
        {
            if (_disposed || _full) return;
            try
            {
                var line = entry.ToString();
                _writer.WriteLine(line);
                _characters += line.Length;
                if (_characters > 16 * 1024 * 1024)
                {
                    _writer.WriteLine("TRACE LIMIT REACHED (16 MiB characters). Start another session for a new trace.");
                    _full = true;
                }
            }
            catch (IOException) { _full = true; } // A full disk must not stall protocol processing.
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _writer.Dispose();
        }
    }
}
