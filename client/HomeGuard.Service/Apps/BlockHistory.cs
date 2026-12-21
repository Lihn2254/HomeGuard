using HomeGuard.Core.Control;

namespace HomeGuard.Service.Apps;

/// <summary>
/// The last few app blocks, kept in memory for <c>homeguard status</c>. Lost on restart; the log
/// file is the permanent record. Thread-safe.
/// </summary>
internal sealed class BlockHistory
{
    private readonly Lock _lock = new();
    private readonly Queue<BlockRecord> _records = new();
    private readonly int _capacity;

    public BlockHistory()
        : this(ControlChannel.RecentBlockCount)
    {
    }

    public BlockHistory(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _capacity = capacity;
    }

    public void Add(BlockRecord record)
    {
        lock (_lock)
        {
            _records.Enqueue(record);
            while (_records.Count > _capacity)
            {
                _records.Dequeue();
            }
        }
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<BlockRecord> Recent()
    {
        lock (_lock)
        {
            return [.. _records.Reverse()];
        }
    }
}
