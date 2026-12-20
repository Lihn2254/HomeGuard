using System.Diagnostics;
using System.Management;
using HomeGuard.Service.Apps;
using Shouldly;

namespace HomeGuard.Service.Tests.Apps;

/// <summary>
/// Real WMI subscription. Without admin rights Windows refuses it with "access denied", which still
/// proves the query is well formed; with admin rights (the VM, the service) a started process is seen.
/// </summary>
public sealed class WmiProcessStartSourceTests
{
    [Fact]
    public async Task Subscribes_and_reports_starts_or_is_denied_without_admin_rights()
    {
        var log = new TestLogger<WmiProcessStartSource>();
        var source = new WmiProcessStartSource(log);
        var seen = new System.Collections.Concurrent.ConcurrentBag<int>();
        using var cts = new CancellationTokenSource();
        var run = source.RunAsync(seen.Add, () => { }, cts.Token);

        int? pingId = null;
        try
        {
            await Task.Delay(1500, TestContext.Current.CancellationToken);
            if (Environment.IsPrivilegedProcess)
            {
                using var ping = Process.Start(new ProcessStartInfo("ping.exe", "-n 2 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
                pingId = ping.Id;
                await ping.WaitForExitAsync(TestContext.Current.CancellationToken);
                await Task.Delay(1000, TestContext.Current.CancellationToken);
            }
        }
        finally
        {
            await cts.CancelAsync();
            await run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }

        if (pingId is { } id)
        {
            seen.ShouldContain(id);
        }
        else
        {
            log.Exceptions.ShouldNotBeEmpty();
            var error = log.Exceptions[0].ShouldBeOfType<ManagementException>();
            error.ErrorCode.ShouldBe(ManagementStatus.AccessDenied);
        }
    }
}
