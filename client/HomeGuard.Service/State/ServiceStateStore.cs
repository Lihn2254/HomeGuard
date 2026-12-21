using HomeGuard.Core.State;
using HomeGuard.Service.Configuration;
using Microsoft.Extensions.Options;

namespace HomeGuard.Service.State;

/// <summary>
/// Serialized read-modify-write access to state.json. The service is its only writer (M7's CLI
/// goes through the service), so a process-wide lock is enough.
/// </summary>
internal sealed class ServiceStateStore
{
    private readonly Lock _lock = new();

    public ServiceStateStore(IOptions<HomeGuardOptions> options)
    {
        FilePath = Path.Combine(options.Value.DataDirectory, ServiceStateFile.FileName);
    }

    public string FilePath { get; }

    public bool TryRead(out ServiceState state, out string? error)
    {
        lock (_lock)
        {
            return ServiceStateFile.TryRead(FilePath, out state, out error);
        }
    }

    /// <summary>
    /// Applies <paramref name="update"/> and saves. Refuses (returns false) when the file exists but
    /// cannot be read: overwriting it would lose whatever it holds.
    /// </summary>
    public bool TryUpdate(Func<ServiceState, ServiceState> update, out string? error)
    {
        lock (_lock)
        {
            if (!ServiceStateFile.TryRead(FilePath, out var state, out error))
            {
                return false;
            }

            try
            {
                ServiceStateFile.Write(FilePath, update(state));
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = ex.Message;
                return false;
            }
        }
    }
}
