using HomeGuard.Core.Web;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.State;
using HomeGuard.Service.Web;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HomeGuard.Service.Hosting;

/// <summary>
/// <c>HomeGuard.Service.exe cleanup</c>: undoes HomeGuard's changes to the system: the hosts
/// section (M5) and the browser policies (M6, restored from the backups in state.json). Run by the
/// uninstall scripts after the service has stopped, otherwise the service would put everything back.
/// Returns 0 when both steps succeeded.
/// </summary>
internal static class CleanupCommand
{
    public const string Verb = "cleanup";

    public static async Task<int> RunAsync(HomeGuardOptions options, IDnsCache dns, IPolicyRegistry registry, TextWriter output)
    {
        var hostsOk = await RemoveHostsSectionAsync(options, dns, output).ConfigureAwait(false);

        bool browsersOk;
        try
        {
            browsersOk = BrowserPolicyEnforcer.Restore(registry, new ServiceStateStore(Options.Create(options)), output);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            await output.WriteLineAsync($"Could not restore the browser policies: {ex.Message}").ConfigureAwait(false);
            browsersOk = false;
        }

        return hostsOk && browsersOk ? 0 : 1;
    }

    private static async Task<bool> RemoveHostsSectionAsync(HomeGuardOptions options, IDnsCache dns, TextWriter output)
    {
        var path = options.HostsFilePath;
        byte[] current;
        try
        {
            current = HostsFileWriter.Read(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await output.WriteLineAsync($"Cannot read {path}: {ex.Message}").ConfigureAwait(false);
            return false;
        }

        var cleaned = HostsFileMerger.Merge(current, null);
        if (cleaned.AsSpan().SequenceEqual(current))
        {
            await output.WriteLineAsync($"{path} has no HomeGuard section.").ConfigureAwait(false);
            return true;
        }

        var writer = new HostsFileWriter(NullLogger<HostsFileWriter>.Instance);
        if (!await writer.WriteAsync(path, cleaned, CancellationToken.None).ConfigureAwait(false))
        {
            await output.WriteLineAsync($"Could not write {path}.").ConfigureAwait(false);
            return false;
        }

        dns.Flush();
        await output.WriteLineAsync($"Removed the HomeGuard section from {path} and flushed the DNS cache.").ConfigureAwait(false);
        return true;
    }
}
