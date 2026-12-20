using System.Security.Principal;
using HomeGuard.Core.Apps;

namespace HomeGuard.Service.Apps;

/// <summary>A process as the app blocker sees it.</summary>
/// <param name="Facts">What rules and safety checks are evaluated against.</param>
/// <param name="StartTimeUtc">Creation time; together with the PID it identifies the process even if the PID is reused.</param>
/// <param name="User">Owner of the process token, if it could be read.</param>
internal sealed record InspectedProcess(ProcessFacts Facts, DateTime StartTimeUtc, SecurityIdentifier? User)
{
    public int ProcessId => Facts.ProcessId;
}

/// <summary>An entry of a process list snapshot.</summary>
internal readonly record struct ProcessEntry(int ProcessId, int ParentProcessId);

internal enum TerminateOutcome
{
    Terminated,

    /// <summary>The process had already exited, or its PID now belongs to another process.</summary>
    Exited,

    /// <summary>The last-moment safety check refused it.</summary>
    Declined,

    /// <summary>Windows refused (see the error code).</summary>
    Failed,
}

internal readonly record struct TerminateResult(TerminateOutcome Outcome, int Win32Error = 0);

/// <summary>The operating system's processes. Abstracted so the enforcement logic can be tested without killing anything.</summary>
internal interface IProcessSystem
{
    /// <summary>All processes right now, with their parents.</summary>
    IReadOnlyList<ProcessEntry> Snapshot();

    /// <summary>Reads the facts of a process, or null if it has exited or cannot be opened.</summary>
    InspectedProcess? Inspect(int processId);

    /// <summary>
    /// Terminates the process if it is still the one that started at <paramref name="startTimeUtc"/>
    /// and <paramref name="confirm"/>, called with facts read just before the kill, returns true.
    /// </summary>
    TerminateResult Terminate(int processId, DateTime startTimeUtc, Func<ProcessFacts, bool> confirm);
}
