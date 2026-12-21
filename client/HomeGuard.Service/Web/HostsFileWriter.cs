using HomeGuard.Core;

namespace HomeGuard.Service.Web;

/// <summary>
/// Reads and atomically replaces the hosts file. Antivirus tools sometimes hold it open or mark it
/// read-only; writes are retried with backoff and a read-only attribute is lifted for the write and
/// put back afterwards.
/// </summary>
internal sealed partial class HostsFileWriter
{
    /// <summary>Hosts files beyond this size are not touched: something else is very wrong.</summary>
    public const int MaxHostsBytes = 16 * 1024 * 1024;

    private static readonly TimeSpan[] s_defaultRetryDelays = [TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];

    private readonly ILogger<HostsFileWriter> _logger;
    private readonly TimeSpan[] _retryDelays;

    public HostsFileWriter(ILogger<HostsFileWriter> logger)
        : this(logger, s_defaultRetryDelays)
    {
    }

    internal HostsFileWriter(ILogger<HostsFileWriter> logger, TimeSpan[] retryDelays)
    {
        _logger = logger;
        _retryDelays = retryDelays;
    }

    /// <summary>The file's bytes; empty if it does not exist.</summary>
    /// <exception cref="IOException">The file cannot be read or is too large.</exception>
    public static byte[] Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxHostsBytes)
            {
                throw new IOException($"{path} is larger than {MaxHostsBytes / (1024 * 1024)} MB; not touching it.");
            }

            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
    }

    /// <summary>Writes <paramref name="content"/>, retrying while the file is locked. Returns false if every attempt failed.</summary>
    public async Task<bool> WriteAsync(string path, byte[] content, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                WriteOnce(path, content);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= _retryDelays.Length)
                {
                    LogGaveUp(_logger, ex, path, attempt + 1);
                    return false;
                }

                LogRetrying(_logger, path, ex.Message, _retryDelays[attempt].TotalMilliseconds);
                await Task.Delay(_retryDelays[attempt], cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static void WriteOnce(string path, byte[] content)
    {
        var info = new FileInfo(path);
        var wasReadOnly = info.Exists && info.IsReadOnly;
        if (wasReadOnly)
        {
            info.IsReadOnly = false;
        }

        try
        {
            AtomicFile.WriteAllBytes(path, content);
        }
        finally
        {
            if (wasReadOnly && File.Exists(path))
            {
                new FileInfo(path).IsReadOnly = true;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not write {Path} ({Reason}); retrying in {DelayMs} ms")]
    private static partial void LogRetrying(ILogger logger, string path, string reason, double delayMs);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not write {Path} after {Attempts} attempts; will try again at the next check")]
    private static partial void LogGaveUp(ILogger logger, Exception exception, string path, int attempts);
}
