namespace HomeGuard.Core.Apps;

/// <summary>
/// Caches executable facts by file identity, so launching the same app again does not hash or
/// re-read its signature. A file is identified by its full path, size and last write time;
/// updating the app changes the stamp and the facts are read again.
/// </summary>
/// <remarks>Thread-safe. Facts are computed outside the lock; two racing callers may both compute.</remarks>
public sealed class CachingExecutableInspector : IExecutableInspector
{
    public const int DefaultCapacity = 512;

    private readonly IExecutableInspector _inner;
    private readonly Func<string, FileStamp?> _readStamp;
    private readonly int _capacity;
    private readonly Lock _lock = new();
    private readonly Dictionary<FileStamp, Entry> _entries = [];

    public CachingExecutableInspector(IExecutableInspector inner, int capacity = DefaultCapacity)
        : this(inner, FileStamp.TryRead, capacity)
    {
    }

    internal CachingExecutableInspector(IExecutableInspector inner, Func<string, FileStamp?> readStamp, int capacity)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _inner = inner;
        _readStamp = readStamp;
        _capacity = capacity;
    }

    internal int Count
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    public string? GetOriginalFileName(string imagePath) =>
        Get(imagePath, static e => e.OriginalFileName, _inner.GetOriginalFileName);

    public string? GetSha256(string imagePath) =>
        Get(imagePath, static e => e.Sha256, _inner.GetSha256);

    public string? GetPublisher(string imagePath) =>
        Get(imagePath, static e => e.Publisher, _inner.GetPublisher);

    private string? Get(string imagePath, Func<Entry, Slot> slotOf, Func<string, string?> compute)
    {
        if (_readStamp(imagePath) is not { } stamp)
        {
            // The file cannot be identified (gone, no access): nothing safe to cache.
            return compute(imagePath);
        }

        Slot slot;
        lock (_lock)
        {
            if (!_entries.TryGetValue(stamp, out var entry))
            {
                if (_entries.Count >= _capacity)
                {
                    // Simple and bounded: a full cache starts over. Launch patterns are small.
                    _entries.Clear();
                }

                entry = new Entry();
                _entries.Add(stamp, entry);
            }

            slot = slotOf(entry);
            if (slot.HasValue)
            {
                return slot.Value;
            }
        }

        var value = compute(imagePath);
        lock (_lock)
        {
            slot.Value = value;
            slot.HasValue = true;
        }

        return value;
    }

    private sealed class Entry
    {
        public Slot OriginalFileName { get; } = new();

        public Slot Sha256 { get; } = new();

        public Slot Publisher { get; } = new();
    }

    private sealed class Slot
    {
        public bool HasValue { get; set; }

        public string? Value { get; set; }
    }
}

/// <summary>Identifies a version of a file on disk.</summary>
public readonly record struct FileStamp(string NormalizedPath, long Length, DateTime LastWriteTimeUtc)
{
    public static FileStamp? TryRead(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return null;
            }

            return new FileStamp(info.FullName.ToUpperInvariant(), info.Length, info.LastWriteTimeUtc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
