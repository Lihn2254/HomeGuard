using HomeGuard.Core.Web;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.Web;
using Microsoft.Extensions.Logging.Abstractions;

namespace HomeGuard.Service.Hosting;

/// <summary>
/// <c>HomeGuard.Service.exe cleanup</c>: undoes HomeGuard's changes to the system (today the hosts
/// section; browser policies from M6). Run by the uninstall scripts after the service has stopped,
/// otherwise the service would put everything back.
/// </summary>
internal static class CleanupCommand
{
    public const string Verb = "cleanup";

    public static async Task<int> RunAsync(HomeGuardOptions options, IDnsCache dns, TextWriter output)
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
            return 1;
        }

        var cleaned = HostsFileMerger.Merge(current, null);
        if (cleaned.AsSpan().SequenceEqual(current))
        {
            await output.WriteLineAsync($"{path} has no HomeGuard section.").ConfigureAwait(false);
            return 0;
        }

        var writer = new HostsFileWriter(NullLogger<HostsFileWriter>.Instance);
        if (!await writer.WriteAsync(path, cleaned, CancellationToken.None).ConfigureAwait(false))
        {
            await output.WriteLineAsync($"Could not write {path}.").ConfigureAwait(false);
            return 1;
        }

        dns.Flush();
        await output.WriteLineAsync($"Removed the HomeGuard section from {path} and flushed the DNS cache.").ConfigureAwait(false);
        return 0;
    }
}
