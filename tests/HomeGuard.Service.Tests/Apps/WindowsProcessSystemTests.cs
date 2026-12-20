using System.Diagnostics;
using System.Security.Principal;
using HomeGuard.Service.Apps;
using Shouldly;

namespace HomeGuard.Service.Tests.Apps;

/// <summary>
/// Real Win32 calls against this test process and child processes it starts itself.
/// Nothing else on the machine is touched.
/// </summary>
public sealed class WindowsProcessSystemTests
{
    private readonly WindowsProcessSystem _system = new();

    private static Process StartPing()
    {
        var process = Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
        })!;
        return process;
    }

    private static void Cleanup(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
        }

        process.Dispose();
    }

    [Fact]
    public void Inspects_the_current_process()
    {
        using var self = Process.GetCurrentProcess();

        var inspected = _system.Inspect(Environment.ProcessId).ShouldNotBeNull();

        inspected.Facts.ImagePath.ShouldBe(Environment.ProcessPath, StringCompareShould.IgnoreCase);
        inspected.Facts.SessionId.ShouldBe(self.SessionId);
        inspected.Facts.PackageFamilyName.ShouldBeNull();
        inspected.StartTimeUtc.ShouldBe(self.StartTime.ToUniversalTime(), TimeSpan.FromMilliseconds(1));
        if (self.SessionId != 0)
        {
            inspected.Facts.IsElevated.ShouldBe(Environment.IsPrivilegedProcess);
            inspected.User.ShouldBe(WindowsIdentity.GetCurrent().User);
            if (Environment.IsPrivilegedProcess)
            {
                inspected.Facts.IsAdminMember.ShouldBeTrue();
            }
        }
    }

    [Fact]
    public void A_process_that_does_not_exist_cannot_be_inspected()
    {
        using var ping = StartPing();
        var pid = ping.Id;
        ping.Kill();
        ping.WaitForExit();
        ping.Dispose();

        // The PID may be reused at any time, so only check that a dead handle yields no facts
        // or facts of a different (newer) process.
        var inspected = _system.Inspect(pid);
        if (inspected is not null)
        {
            inspected.Facts.ImagePath.ShouldNotEndWith("ping.exe", Case.Insensitive);
        }
    }

    [Fact]
    public void Snapshot_lists_this_process_and_its_children_with_parents()
    {
        var ping = StartPing();
        try
        {
            var snapshot = _system.Snapshot();

            snapshot.ShouldContain(e => e.ProcessId == Environment.ProcessId);
            snapshot.ShouldContain(e => e.ProcessId == ping.Id && e.ParentProcessId == Environment.ProcessId);
        }
        finally
        {
            Cleanup(ping);
        }
    }

    [Fact]
    public void Terminates_a_process_when_confirmed()
    {
        var ping = StartPing();
        try
        {
            var inspected = _system.Inspect(ping.Id).ShouldNotBeNull();
            inspected.Facts.ImagePath.ShouldEndWith(@"\ping.exe", Case.Insensitive);

            _system.Terminate(ping.Id, inspected.StartTimeUtc, _ => true).Outcome.ShouldBe(TerminateOutcome.Terminated);

            ping.WaitForExit(5000).ShouldBeTrue();
        }
        finally
        {
            Cleanup(ping);
        }
    }

    [Fact]
    public void Does_not_terminate_when_the_last_check_declines()
    {
        var ping = StartPing();
        try
        {
            var inspected = _system.Inspect(ping.Id).ShouldNotBeNull();

            _system.Terminate(ping.Id, inspected.StartTimeUtc, _ => false).Outcome.ShouldBe(TerminateOutcome.Declined);

            ping.HasExited.ShouldBeFalse();
        }
        finally
        {
            Cleanup(ping);
        }
    }

    [Fact]
    public void Does_not_terminate_a_different_process_with_the_same_pid()
    {
        var ping = StartPing();
        try
        {
            var inspected = _system.Inspect(ping.Id).ShouldNotBeNull();

            _system.Terminate(ping.Id, inspected.StartTimeUtc.AddSeconds(-1), _ => true).Outcome.ShouldBe(TerminateOutcome.Exited);

            ping.HasExited.ShouldBeFalse();
        }
        finally
        {
            Cleanup(ping);
        }
    }

    [Fact]
    public void An_exited_process_is_reported_as_exited()
    {
        var ping = StartPing();
        var inspected = _system.Inspect(ping.Id).ShouldNotBeNull();
        ping.Kill();
        ping.WaitForExit();

        try
        {
            // While our Process object holds a handle the PID cannot be reused.
            _system.Terminate(ping.Id, inspected.StartTimeUtc, _ => true).Outcome.ShouldBe(TerminateOutcome.Exited);
        }
        finally
        {
            Cleanup(ping);
        }
    }
}
