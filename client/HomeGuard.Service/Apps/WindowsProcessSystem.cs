using System.Security.Principal;
using HomeGuard.Core.Apps;
using HomeGuard.Service.Native;
using Microsoft.Win32.SafeHandles;
using static HomeGuard.Service.Native.NativeMethods;

namespace HomeGuard.Service.Apps;

/// <summary>
/// Reads and terminates processes through Win32. Running as SYSTEM, it can open every process
/// except protected (PPL) ones, which are never candidates anyway.
/// </summary>
internal sealed unsafe class WindowsProcessSystem : IProcessSystem
{
    private const uint TerminatedExitCode = 1;

    public IReadOnlyList<ProcessEntry> Snapshot()
    {
        using var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot.IsInvalid)
        {
            throw new System.ComponentModel.Win32Exception();
        }

        var entries = new List<ProcessEntry>(256);
        var entry = new PROCESSENTRY32W { dwSize = sizeof(PROCESSENTRY32W) };
        if (Process32First(snapshot, ref entry))
        {
            do
            {
                entries.Add(new ProcessEntry(entry.th32ProcessID, entry.th32ParentProcessID));
            }
            while (Process32Next(snapshot, ref entry));
        }

        return entries;
    }

    public InspectedProcess? Inspect(int processId)
    {
        using var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        return handle.IsInvalid ? null : Inspect(handle, processId);
    }

    public TerminateResult Terminate(int processId, DateTime startTimeUtc, Func<ProcessFacts, bool> confirm)
    {
        using var handle = OpenProcess(PROCESS_TERMINATE | PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (handle.IsInvalid)
        {
            var error = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
            return error == ERROR_INVALID_PARAMETER
                ? new TerminateResult(TerminateOutcome.Exited)
                : new TerminateResult(TerminateOutcome.Failed, error);
        }

        // Re-read through the handle we will kill with: no PID reuse can slip in between.
        var current = Inspect(handle, processId);
        if (current is null || current.StartTimeUtc != startTimeUtc || HasExited(handle))
        {
            return new TerminateResult(TerminateOutcome.Exited);
        }

        if (!confirm(current.Facts))
        {
            return new TerminateResult(TerminateOutcome.Declined);
        }

        if (!TerminateProcess(handle, TerminatedExitCode))
        {
            var error = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
            return HasExited(handle)
                ? new TerminateResult(TerminateOutcome.Exited)
                : new TerminateResult(TerminateOutcome.Failed, error);
        }

        return new TerminateResult(TerminateOutcome.Terminated);
    }

    private static InspectedProcess? Inspect(SafeProcessHandle handle, int processId)
    {
        var imagePath = GetImagePath(handle);
        if (imagePath is null
            || !GetProcessTimes(handle, out var creation, out _, out _, out _)
            || !ProcessIdToSessionId(processId, out var sessionId))
        {
            return null;
        }

        var startTimeUtc = DateTime.FromFileTimeUtc(creation);
        var packageFamilyName = GetPackageFamilyName(handle);

        if (sessionId == 0)
        {
            // Never enforced (D2); skip the token queries.
            return new InspectedProcess(
                new ProcessFacts
                {
                    ProcessId = processId,
                    ImagePath = imagePath,
                    PackageFamilyName = packageFamilyName,
                    SessionId = 0,
                    IsElevated = false,
                    IsAdminMember = false,
                },
                startTimeUtc,
                null);
        }

        if (!OpenProcessToken(handle, TOKEN_QUERY, out var token))
        {
            // Without the token we cannot tell who owns it: never treat it as the child's.
            return null;
        }

        using (token)
        {
            if (GetElevated(token) is not { } elevated || GetGroupsAndUser(token) is not { } identity)
            {
                return null;
            }

            return new InspectedProcess(
                new ProcessFacts
                {
                    ProcessId = processId,
                    ImagePath = imagePath,
                    PackageFamilyName = packageFamilyName,
                    SessionId = sessionId,
                    IsElevated = elevated,
                    IsAdminMember = identity.IsAdminMember,
                },
                startTimeUtc,
                identity.User);
        }
    }

    private static bool HasExited(SafeProcessHandle handle) =>
        GetProcessTimes(handle, out _, out var exit, out _, out _) && exit != 0;

    private static string? GetImagePath(SafeProcessHandle handle)
    {
        foreach (var capacity in (ReadOnlySpan<int>)[1024, 32768])
        {
            var buffer = new char[capacity];
            var size = capacity;
            fixed (char* p = buffer)
            {
                if (QueryFullProcessImageName(handle, 0, p, ref size))
                {
                    return new string(buffer, 0, size);
                }
            }

            if (System.Runtime.InteropServices.Marshal.GetLastPInvokeError() != ERROR_INSUFFICIENT_BUFFER)
            {
                return null;
            }
        }

        return null;
    }

    private static string? GetPackageFamilyName(SafeProcessHandle handle)
    {
        const int Capacity = 256;
        var buffer = stackalloc char[Capacity];
        var length = Capacity;
        var result = NativeMethods.GetPackageFamilyName(handle, ref length, buffer);
        return result == ERROR_SUCCESS && length > 1 ? new string(buffer, 0, length - 1) : null;
    }

    private static bool? GetElevated(SafeAccessTokenHandle token)
    {
        int elevation;
        return GetTokenInformation(token, TokenElevation, &elevation, sizeof(int), out _) ? elevation != 0 : null;
    }

    private static (SecurityIdentifier? User, bool IsAdminMember)? GetGroupsAndUser(SafeAccessTokenHandle token)
    {
        var groups = ReadTokenInformation(token, TokenGroups);
        if (groups is null)
        {
            return null;
        }

        var isAdmin = false;
        fixed (byte* p = groups)
        {
            // TOKEN_GROUPS: DWORD GroupCount, then SID_AND_ATTRIBUTES[] aligned to a pointer.
            var count = *(uint*)p;
            var array = p + IntPtr.Size;
            var entrySize = IntPtr.Size * 2;
            for (var i = 0; i < count; i++)
            {
                var sid = new SecurityIdentifier(*(IntPtr*)(array + (i * entrySize)));

                // Any attributes count, including deny-only: that is how an administrator's
                // UAC-filtered (non-elevated) token carries the group.
                if (sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid))
                {
                    isAdmin = true;
                    break;
                }
            }
        }

        SecurityIdentifier? user = null;
        var userInfo = ReadTokenInformation(token, TokenUser);
        if (userInfo is not null)
        {
            fixed (byte* p = userInfo)
            {
                user = new SecurityIdentifier(*(IntPtr*)p);
            }
        }

        return (user, isAdmin);
    }

    private static byte[]? ReadTokenInformation(SafeAccessTokenHandle token, int informationClass)
    {
        GetTokenInformation(token, informationClass, null, 0, out var needed);
        if (needed <= 0)
        {
            return null;
        }

        var buffer = new byte[needed];
        fixed (byte* p = buffer)
        {
            return GetTokenInformation(token, informationClass, p, buffer.Length, out _) ? buffer : null;
        }
    }
}
