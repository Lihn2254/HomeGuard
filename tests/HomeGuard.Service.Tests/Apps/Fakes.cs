using HomeGuard.Core.Apps;
using HomeGuard.Service.Apps;

namespace HomeGuard.Service.Tests.Apps;

/// <summary>An in-memory process table. "Terminating" removes the entry; nothing real is touched.</summary>
internal sealed class FakeProcessSystem : IProcessSystem
{
    private static readonly DateTime s_baseTime = new(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);

    private readonly Dictionary<int, (InspectedProcess Process, int ParentId)> _processes = [];

    public List<int> Terminated { get; } = [];

    public int TerminateCalls { get; private set; }

    /// <summary>Changes the facts seen by the last-moment check, to simulate a process that changed.</summary>
    public Func<ProcessFacts, ProcessFacts>? FactsAtKill { get; set; }

    public int FailWithError { get; set; }

    public InspectedProcess Add(
        int processId,
        string imagePath,
        int parentId = 1,
        int sessionId = 1,
        bool elevated = false,
        bool admin = false,
        string? packageFamilyName = null,
        int startedSecondsAgo = 0)
    {
        var process = new InspectedProcess(
            new ProcessFacts
            {
                ProcessId = processId,
                ImagePath = imagePath,
                PackageFamilyName = packageFamilyName,
                SessionId = sessionId,
                IsElevated = elevated,
                IsAdminMember = admin,
            },
            s_baseTime.AddSeconds(processId - startedSecondsAgo),
            null);
        _processes[processId] = (process, parentId);
        return process;
    }

    public bool IsRunning(int processId) => _processes.ContainsKey(processId);

    public IReadOnlyList<ProcessEntry> Snapshot() =>
        [.. _processes.Select(p => new ProcessEntry(p.Key, p.Value.ParentId))];

    public InspectedProcess? Inspect(int processId) =>
        _processes.TryGetValue(processId, out var entry) ? entry.Process : null;

    public TerminateResult Terminate(int processId, DateTime startTimeUtc, Func<ProcessFacts, bool> confirm)
    {
        TerminateCalls++;
        if (!_processes.TryGetValue(processId, out var entry) || entry.Process.StartTimeUtc != startTimeUtc)
        {
            return new TerminateResult(TerminateOutcome.Exited);
        }

        var facts = FactsAtKill?.Invoke(entry.Process.Facts) ?? entry.Process.Facts;
        if (!confirm(facts))
        {
            return new TerminateResult(TerminateOutcome.Declined);
        }

        if (FailWithError != 0)
        {
            return new TerminateResult(TerminateOutcome.Failed, FailWithError);
        }

        _processes.Remove(processId);
        Terminated.Add(processId);
        return new TerminateResult(TerminateOutcome.Terminated);
    }
}

/// <summary>Original file names by path; no hashes or signatures.</summary>
internal sealed class FakeExecutableInspector : IExecutableInspector
{
    public Dictionary<string, string> OriginalFileNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? GetOriginalFileName(string imagePath) => OriginalFileNames.GetValueOrDefault(imagePath);

    public string? GetSha256(string imagePath) => null;

    public string? GetPublisher(string imagePath) => null;
}

/// <summary>Process starts pushed by the test.</summary>
internal sealed class FakeProcessStartSource : IProcessStartSource
{
    private Action<int>? _onStarted;
    private readonly TaskCompletionSource _running = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Running => _running.Task;

    public async Task RunAsync(Action<int> onStarted, Action onReconnected, CancellationToken stoppingToken)
    {
        _onStarted = onStarted;
        _running.TrySetResult();
        await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
    }

    public void Start(int processId) => _onStarted!(processId);
}
