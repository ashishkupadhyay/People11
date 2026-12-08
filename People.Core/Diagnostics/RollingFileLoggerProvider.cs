using System.Globalization;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace People.Core.Diagnostics;

/// <summary>
/// The app's one file log (plan-01 §4; SEC-LOG-02, SEC-LOG-06). Writes redacted lines to
/// <c>people-YYYYMMDD.log</c> in the given folder, starts a new file each day or when a file
/// reaches <see cref="MaxFileBytes"/>, and keeps the newest <see cref="MaxFiles"/> files.
/// </summary>
/// <remarks>
/// Logging only enqueues: a single background writer owns the file, so callers on native bridge
/// threads never wait for disk (ARCH-FFI-09). <see cref="Flush"/> drains the queue synchronously
/// for the crash handlers.
/// </remarks>
public sealed class RollingFileLoggerProvider : ILoggerProvider
{
    public const string FilePrefix = "people-";
    public const string FileExtension = ".log";

    private readonly LogRedactor _redactor;
    private readonly TimeProvider _time;
    private readonly Channel<string> _queue;
    private readonly Lock _fileLock = new();
    private readonly Task _writerTask;
    private StreamWriter? _writer;
    private string? _currentPath;
    private long _currentBytes;
    private DateOnly _currentDay;
    private long _dropped;
    private bool _disposed;

    public RollingFileLoggerProvider(
        string directory,
        LogRedactor redactor,
        LogLevel minimumLevel = LogLevel.Information,
        long maxFileBytes = 5 * 1024 * 1024,
        int maxFiles = 5,
        TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        LogDirectory = directory;
        _redactor = redactor ?? throw new ArgumentNullException(nameof(redactor));
        MinimumLevel = minimumLevel;
        MaxFileBytes = Math.Max(1024, maxFileBytes);
        MaxFiles = Math.Max(1, maxFiles);
        _time = timeProvider ?? TimeProvider.System;

        _queue = Channel.CreateBounded<string>(new BoundedChannelOptions(10_000)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropWrite,
        }, _ => Interlocked.Increment(ref _dropped));

        _writerTask = Task.Run(WriteLoopAsync);
    }

    public string LogDirectory { get; }
    public LogLevel MinimumLevel { get; }
    public long MaxFileBytes { get; }
    public int MaxFiles { get; }
    public LogRedactor Redactor => _redactor;

    public ILogger CreateLogger(string categoryName) => new RollingFileLogger(this, categoryName);

    /// <summary>Writes everything queued so far to disk before returning. Safe to call from crash handlers.</summary>
    public void Flush()
    {
        lock (_fileLock)
        {
            if (_disposed) return;
            DrainQueueLocked();
            try { _writer?.Flush(); } catch (IOException) { }
        }
    }

    /// <summary>Log files, newest first.</summary>
    public IReadOnlyList<FileInfo> GetLogFiles()
    {
        try
        {
            var dir = new DirectoryInfo(LogDirectory);
            if (!dir.Exists) return [];
            return dir.GetFiles(FilePrefix + "*" + FileExtension)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ThenByDescending(f => f.Name, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Returns up to <paramref name="maxLines"/> of the most recent log lines (already redacted).</summary>
    public IReadOnlyList<string> ReadRecentLines(int maxLines)
    {
        Flush();
        var result = new List<string>();
        foreach (var file in GetLogFiles())
        {
            try
            {
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var lines = new List<string>();
                while (reader.ReadLine() is { } line) lines.Add(line);
                result.InsertRange(0, lines.Count > maxLines - result.Count ? lines.Skip(lines.Count - (maxLines - result.Count)) : lines);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
            if (result.Count >= maxLines) break;
        }
        return result;
    }

    internal void Enqueue(string line)
    {
        if (!_queue.Writer.TryWrite(line))
        {
            Interlocked.Increment(ref _dropped);
        }
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            while (await _queue.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                lock (_fileLock)
                {
                    if (_disposed) return;
                    DrainQueueLocked();
                    try { _writer?.Flush(); } catch (IOException) { }
                }
            }
        }
        catch (Exception)
        {
            // The log must never take the app down. Lines written after this point are lost.
        }
    }

    private void DrainQueueLocked()
    {
        var dropped = Interlocked.Exchange(ref _dropped, 0);
        if (dropped > 0)
        {
            WriteLineLocked(FormatLine(_time.GetUtcNow(), LogLevel.Warning, "Logging",
                $"{dropped} log lines were dropped because the queue was full."));
        }

        while (_queue.Reader.TryRead(out var line))
        {
            WriteLineLocked(line);
        }
    }

    private void WriteLineLocked(string line)
    {
        try
        {
            var bytes = Encoding.UTF8.GetByteCount(line) + Environment.NewLine.Length;
            EnsureWriterLocked(bytes);
            _writer?.WriteLine(line);
            _currentBytes += bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CloseWriterLocked();
        }
    }

    private void EnsureWriterLocked(int nextLineBytes)
    {
        var today = DateOnly.FromDateTime(_time.GetLocalNow().DateTime);
        if (_writer is not null && today == _currentDay &&
            _currentBytes + nextLineBytes <= MaxFileBytes)
        {
            return;
        }

        CloseWriterLocked();
        Directory.CreateDirectory(LogDirectory);

        var stem = FilePrefix + today.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        string path;
        var index = 0;
        while (true)
        {
            path = Path.Combine(LogDirectory, stem + (index == 0 ? string.Empty : "-" + index.ToString(CultureInfo.InvariantCulture)) + FileExtension);
            var info = new FileInfo(path);
            if (!info.Exists || info.Length + nextLineBytes <= MaxFileBytes) break;
            index++;
        }

        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = false };
        _currentPath = path;
        _currentBytes = stream.Length;
        _currentDay = today;
        DeleteOldFilesLocked();
    }

    private void DeleteOldFilesLocked()
    {
        var files = GetLogFiles();
        foreach (var old in files.Skip(MaxFiles))
        {
            if (string.Equals(old.FullName, _currentPath, StringComparison.OrdinalIgnoreCase)) continue;
            try { old.Delete(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private void CloseWriterLocked()
    {
        try { _writer?.Flush(); } catch (IOException) { }
        try { _writer?.Dispose(); } catch (IOException) { }
        _writer = null;
        _currentPath = null;
    }

    internal static string FormatLine(DateTimeOffset timestamp, LogLevel level, string category, string message) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{timestamp.UtcDateTime:yyyy-MM-ddTHH:mm:ss.fff}Z {LevelCode(level)} {category}: {message}");

    private static string LevelCode(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Information => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        LogLevel.Critical => "CRT",
        _ => "---",
    };

    internal TimeProvider Time => _time;

    public void Dispose()
    {
        _queue.Writer.TryComplete();
        try { _writerTask.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        lock (_fileLock)
        {
            if (_disposed) return;
            DrainQueueLocked();
            CloseWriterLocked();
            _disposed = true;
        }
    }

    private sealed class RollingFileLogger(RollingFileLoggerProvider owner, string category) : ILogger
    {
        private readonly string _shortCategory = category.Contains('.') ? category[(category.LastIndexOf('.') + 1)..] : category;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && logLevel >= owner.MinimumLevel;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            try
            {
                var message = RenderRedacted(state, exception, formatter);
                if (exception is not null)
                {
                    message += Environment.NewLine + "    " + owner.Redactor.FormatException(exception)
                        .Replace("\n", "\n    ", StringComparison.Ordinal);
                }
                owner.Enqueue(FormatLine(owner.Time.GetUtcNow(), logLevel, _shortCategory, message));
            }
            catch (Exception)
            {
                // A broken log call must not break the caller.
            }
        }

        private string RenderRedacted<TState>(TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (state is IReadOnlyList<KeyValuePair<string, object?>> values)
            {
                string? template = null;
                foreach (var kv in values)
                {
                    if (kv.Key == "{OriginalFormat}") { template = kv.Value as string; break; }
                }
                if (template is not null)
                {
                    return LogTemplate.Render(template, values, owner.Redactor);
                }
            }
            return owner.Redactor.ScrubText(formatter(state, exception));
        }
    }
}

/// <summary>Renders a message template, redacting each hole by its parameter name.</summary>
public static class LogTemplate
{
    public static string Render(string template, IReadOnlyList<KeyValuePair<string, object?>> values, LogRedactor redactor)
    {
        var sb = new StringBuilder(template.Length + 32);
        var holeIndex = 0;
        for (var i = 0; i < template.Length; i++)
        {
            var c = template[i];
            if (c == '{')
            {
                if (i + 1 < template.Length && template[i + 1] == '{') { sb.Append('{'); i++; continue; }
                var end = template.IndexOf('}', i + 1);
                if (end < 0) { sb.Append(redactor.ScrubText(template[i..])); break; }
                var hole = template.Substring(i + 1, end - i - 1);
                var nameEnd = hole.IndexOfAny([',', ':']);
                var name = nameEnd >= 0 ? hole[..nameEnd] : hole;
                sb.Append(redactor.RedactParameter(name, FindValue(values, name, holeIndex)));
                holeIndex++;
                i = end;
            }
            else if (c == '}' && i + 1 < template.Length && template[i + 1] == '}')
            {
                sb.Append('}');
                i++;
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    private static object? FindValue(IReadOnlyList<KeyValuePair<string, object?>> values, string name, int index)
    {
        foreach (var kv in values)
        {
            if (string.Equals(kv.Key, name, StringComparison.Ordinal)) return kv.Value;
        }
        return index < values.Count && values[index].Key != "{OriginalFormat}" ? values[index].Value : null;
    }
}
