using System.Diagnostics;
using System.Runtime.InteropServices;

namespace HomeGuard.Service.Web;

/// <summary>Clears cached DNS answers so hosts-file changes apply immediately.</summary>
internal interface IDnsCache
{
    void Flush();
}

/// <summary>
/// Calls DnsFlushResolverCache (dnsapi.dll, what <c>ipconfig /flushdns</c> uses) and falls back to
/// running ipconfig if the function is missing or fails.
/// </summary>
internal sealed partial class WindowsDnsCache(ILogger<WindowsDnsCache> logger) : IDnsCache
{
    public void Flush()
    {
        try
        {
            if (DnsFlushResolverCache())
            {
                return;
            }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            // Fall through to ipconfig.
        }

        try
        {
            var ipconfig = Path.Combine(Environment.SystemDirectory, "ipconfig.exe");
            using var process = Process.Start(new ProcessStartInfo(ipconfig, "/flushdns")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
            });
            if (process is null || !process.WaitForExit(10_000) || process.ExitCode != 0)
            {
                LogFlushFailed(logger, null);
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            LogFlushFailed(logger, ex);
        }
    }

    [LibraryImport("dnsapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DnsFlushResolverCache();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not flush the DNS cache; changes apply when cached answers expire")]
    private static partial void LogFlushFailed(ILogger logger, Exception? exception);
}
