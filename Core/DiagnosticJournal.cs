using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal sealed class DiagnosticJournal : IDisposable
{
    private const int StartupLines = 100, RecentLines = 1400, FileLimit = 1024 * 1024, RetainedSessions = 5;
    private readonly object _gate = new();
    private readonly List<string> _startup = new();
    private readonly Queue<string> _recent = new();
    private readonly Channel<string> _pending = Channel.CreateBounded<string>(new BoundedChannelOptions(4096)
    {
        FullMode = BoundedChannelFullMode.Wait, SingleReader = true, SingleWriter = false
    });
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Task _writer;
    private long _sequence, _dropped;
    private bool _disposed;
    private string _storage = "Starting local journal.", _previous = "No previous session loaded.";
    internal string RootPath { get; }
    internal string SessionPath { get; }

    internal DiagnosticJournal(string? root = null)
    {
        RootPath = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FlowLauncher", "LiquidGlassPro", "Diagnostics");
        SessionPath = Path.Combine(RootPath, $"session-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{Environment.ProcessId}-{Guid.NewGuid():N}");
        _writer = Task.Run(WriteLoopAsync);
    }

    internal void Write(string category, string message)
    {
        // Only technical events: no captured images, search queries or window titles.
        message = message.Replace('\r', ' ').Replace('\n', ' ');
        if (message.Length > 1200) message = message[..1200] + " [truncated]";
        lock (_gate)
        {
            if (_disposed) return;
            string line = $"{++_sequence:D6} {DateTimeOffset.UtcNow:O} +{_clock.Elapsed.TotalMilliseconds:F1}ms t{Environment.CurrentManagedThreadId} [{category}] {message}";
            if (_startup.Count < StartupLines) _startup.Add(line);
            else
            {
                if (_recent.Count == RecentLines) _recent.Dequeue();
                _recent.Enqueue(line);
            }
            if (!_pending.Writer.TryWrite(line)) _dropped++;
        }
    }

    internal string Snapshot()
    {
        lock (_gate)
        {
            var result = new StringBuilder();
            result.AppendLine("=== Extended startup / rendering journal ===");
            result.AppendLine("Local logs: %LOCALAPPDATA%\\FlowLauncher\\LiquidGlassPro\\Diagnostics");
            result.AppendLine("Session: " + Path.GetFileName(SessionPath));
            result.AppendLine($"Disk status: {Volatile.Read(ref _storage)}; queued log drops: {_dropped}");
            result.AppendLine("Current session (startup + recent events, UTC):");
            foreach (string line in _startup) result.AppendLine(line);
            long omitted = _sequence - _startup.Count - _recent.Count;
            if (omitted > 0) result.AppendLine($"... {omitted} older middle events omitted; see local journal files ...");
            foreach (string line in _recent) result.AppendLine(line);
            result.AppendLine("=== Previous session (recent events) ===");
            result.AppendLine(Volatile.Read(ref _previous));
            return result.ToString();
        }
    }

    private async Task WriteLoopAsync()
    {
        StreamWriter? sink = null;
        try
        {
            Directory.CreateDirectory(RootPath);
            var prior = Directory.GetDirectories(RootPath, "session-*")
                .Where(x => !string.Equals(x, SessionPath, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x, StringComparer.Ordinal).ToArray();
            if (prior.Length > 0)
            {
                try
                {
                    var lines = new List<string>();
                    foreach (var name in new[] { "startup.log", "recent.previous.log", "recent.log" })
                    {
                        string path = Path.Combine(prior[0], name);
                        if (File.Exists(path)) lines.AddRange(File.ReadLines(path));
                    }
                    var previousLines = lines.Count <= 230 ? lines :
                        lines.Take(50).Concat(new[] { "... previous session middle events omitted ..." }).Concat(lines.TakeLast(180));
                    Volatile.Write(ref _previous, Path.GetFileName(prior[0]) + Environment.NewLine +
                        string.Join(Environment.NewLine, previousLines));
                }
                catch (Exception ex) { Volatile.Write(ref _previous, "Previous session read failed: " + ex.GetType().Name); }
            }
            Directory.CreateDirectory(SessionPath);
            foreach (string old in prior.Skip(RetainedSessions - 1))
            {
                try { Directory.Delete(old, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            sink = Open("startup.log");
            bool startup = true;
            int bytes = 0;
            Volatile.Write(ref _storage, "Recording to disk.");
            while (await _pending.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                int batch = 0;
                while (batch++ < 128 && _pending.Reader.TryRead(out string? line))
                {
                    int size = Encoding.UTF8.GetByteCount(line) + 2;
                    if (bytes + size > FileLimit)
                    {
                        await sink.FlushAsync().ConfigureAwait(false);
                        sink.Dispose(); sink = null;
                        if (!startup)
                            File.Move(Path.Combine(SessionPath, "recent.log"), Path.Combine(SessionPath, "recent.previous.log"), true);
                        startup = false;
                        sink = Open("recent.log");
                        bytes = 0;
                    }
                    await sink.WriteLineAsync(line).ConfigureAwait(false);
                    bytes += size;
                }
                await sink.FlushAsync().ConfigureAwait(false);
            }
            Volatile.Write(ref _storage, "Journal closed.");
        }
        catch (Exception ex)
        {
            // Diagnostics must not prevent rendering if storage is unavailable.
            Volatile.Write(ref _storage, $"Disk journal unavailable ({ex.GetType().Name}, 0x{ex.HResult:X8}); memory journal remains active.");
            _pending.Writer.TryComplete();
        }
        finally
        {
            try { sink?.Dispose(); }
            catch (IOException ex) { Volatile.Write(ref _storage, $"Disk journal close failed (0x{ex.HResult:X8})."); }
        }
    }

    private StreamWriter Open(string name) => new(Path.Combine(SessionPath, name), false, new UTF8Encoding(false));

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _pending.Writer.TryComplete();
        }
        // Only during plugin shutdown, never on a render/capture path.
        try { _writer.Wait(TimeSpan.FromMilliseconds(500)); }
        catch (AggregateException) { }
    }
}
