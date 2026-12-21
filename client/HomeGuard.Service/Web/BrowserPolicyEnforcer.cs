using System.Globalization;
using HomeGuard.Core.State;
using HomeGuard.Core.Web;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.State;
using Microsoft.Extensions.Options;
using Microsoft.Win32;

namespace HomeGuard.Service.Web;

/// <summary>
/// Sets the browser DoH policies (<see cref="BrowserPolicies.All"/>) and puts them back if they are
/// changed. Before a value is changed for the first time, its previous state is saved in state.json
/// so <see cref="Restore"/> (the uninstall cleanup) can return the machine to how it was.
/// The policies stay in force while enforcement is paused: they block nothing by themselves.
/// </summary>
internal sealed partial class BrowserPolicyEnforcer
{
    private readonly IPolicyRegistry _registry;
    private readonly ServiceStateStore _state;
    private readonly HomeGuardOptions _options;
    private readonly ILogger<BrowserPolicyEnforcer> _logger;

    // Values confirmed in place since start-up: a later difference means someone changed them.
    private readonly HashSet<(string Key, string Name)> _inPlace = [];
    private readonly HashSet<(string Key, string Name)> _dryRunReported = [];

    public BrowserPolicyEnforcer(
        IPolicyRegistry registry,
        ServiceStateStore state,
        IOptions<HomeGuardOptions> options,
        ILogger<BrowserPolicyEnforcer> logger)
    {
        _registry = registry;
        _state = state;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>Makes every policy value match. Returns the number of values written.</summary>
    public int Apply()
    {
        var pending = new List<(BrowserPolicyValue Policy, RegistryData Desired, RegistryData? Current)>();
        foreach (var policy in BrowserPolicies.All)
        {
            var desired = ToRegistryData(policy);
            var current = _registry.Get(policy.Key, policy.Name);
            if (desired.SameAs(current))
            {
                _inPlace.Add((policy.Key, policy.Name));
            }
            else
            {
                pending.Add((policy, desired, current));
            }
        }

        if (pending.Count == 0)
        {
            return 0;
        }

        if (_options.DryRun)
        {
            foreach (var (policy, desired, _) in pending)
            {
                if (_dryRunReported.Add((policy.Key, policy.Name)))
                {
                    var wouldSet = Describe(desired);
                    LogWouldSet(_logger, policy.Browser, policy.Key, policy.Name, wouldSet);
                }
            }

            return 0;
        }

        RecordBackups(pending);

        foreach (var (policy, desired, _) in pending)
        {
            _registry.Set(policy.Key, policy.Name, desired);
            if (_inPlace.Contains((policy.Key, policy.Name)))
            {
                LogRestored(_logger, policy.Browser, policy.Key, policy.Name);
            }
            else
            {
                var value = Describe(desired);
                LogSet(_logger, policy.Browser, policy.Key, policy.Name, value);
                _inPlace.Add((policy.Key, policy.Name));
            }
        }

        return pending.Count;
    }

    /// <summary>
    /// Undoes <see cref="Apply"/>: restores each value from its backup (or deletes it if it did not
    /// exist), removes HomeGuard-set values that have no backup, deletes policy keys left empty and
    /// clears the backups from state.json. Returns false if state.json could not be read or written.
    /// </summary>
    public static bool Restore(IPolicyRegistry registry, ServiceStateStore state, TextWriter output)
    {
        var readable = state.TryRead(out var current, out var error);
        if (!readable)
        {
            output.WriteLine($"Cannot read {state.FilePath} ({error}); removing HomeGuard's browser policy values instead of restoring them.");
        }

        var backups = current.RegistryBackups ?? [];
        foreach (var policy in BrowserPolicies.All)
        {
            var backup = backups.FirstOrDefault(b => Matches(b, policy.Key, policy.Name));
            if (backup is not null)
            {
                if (backup.Existed && FromBackup(backup) is { } original)
                {
                    registry.Set(policy.Key, policy.Name, original);
                    output.WriteLine($"Restored {policy.Key}\\{policy.Name}.");
                }
                else
                {
                    registry.Delete(policy.Key, policy.Name);
                    output.WriteLine($"Removed {policy.Key}\\{policy.Name}.");
                }
            }
            else if (ToRegistryData(policy).SameAs(registry.Get(policy.Key, policy.Name)))
            {
                // No record of the previous state; the value is HomeGuard's, so remove it.
                registry.Delete(policy.Key, policy.Name);
                output.WriteLine($"Removed {policy.Key}\\{policy.Name}.");
            }
        }

        DeleteEmptyKeys(registry);

        if (readable && backups.Count > 0)
        {
            if (!state.TryUpdate(s => s with { RegistryBackups = null }, out error))
            {
                output.WriteLine($"Could not update {state.FilePath}: {error}");
                return false;
            }
        }

        return readable;
    }

    private void RecordBackups(List<(BrowserPolicyValue Policy, RegistryData Desired, RegistryData? Current)> pending)
    {
        var ok = _state.TryUpdate(
            state =>
            {
                var backups = (state.RegistryBackups ?? []).ToList();
                foreach (var (policy, _, current) in pending)
                {
                    // Only the state before HomeGuard's first change counts.
                    if (!backups.Any(b => Matches(b, policy.Key, policy.Name)))
                    {
                        backups.Add(ToBackup(policy.Key, policy.Name, current));
                    }
                }

                return state with { RegistryBackups = backups };
            },
            out var error);

        if (!ok)
        {
            LogBackupFailed(_logger, _state.FilePath, error);
        }
    }

    private static void DeleteEmptyKeys(IPolicyRegistry registry)
    {
        foreach (var key in BrowserPolicies.All.Select(p => p.Key).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // Walk up to, but never including, SOFTWARE\Policies.
            for (var current = key;
                 current.Length > BrowserPolicies.PoliciesRoot.Length
                 && current.StartsWith(BrowserPolicies.PoliciesRoot + "\\", StringComparison.OrdinalIgnoreCase);
                 current = current[..current.LastIndexOf('\\')])
            {
                if (!registry.DeleteKeyIfEmpty(current))
                {
                    break;
                }
            }
        }
    }

    private static bool Matches(RegistryValueBackup backup, string key, string name) =>
        string.Equals(backup.Key, key, StringComparison.OrdinalIgnoreCase)
        && string.Equals(backup.Name, name, StringComparison.OrdinalIgnoreCase);

    internal static RegistryData ToRegistryData(BrowserPolicyValue policy) => policy.Kind switch
    {
        PolicyValueKind.Text => new RegistryData(RegistryValueKind.String, (string)policy.Value),
        PolicyValueKind.DWord => new RegistryData(RegistryValueKind.DWord, (int)policy.Value),
        _ => throw new ArgumentOutOfRangeException(nameof(policy)),
    };

    internal static RegistryValueBackup ToBackup(string key, string name, RegistryData? current)
    {
        if (current is null)
        {
            return new RegistryValueBackup(key, name, Existed: false);
        }

        var data = current.Value switch
        {
            string s => s,
            int i => i.ToString(CultureInfo.InvariantCulture),
            long l => l.ToString(CultureInfo.InvariantCulture),
            string[] parts => string.Join('\0', parts),
            byte[] bytes => Convert.ToBase64String(bytes),
            _ => null,
        };

        return data is null
            ? new RegistryValueBackup(key, name, Existed: false)
            : new RegistryValueBackup(key, name, Existed: true, current.Kind.ToString(), data);
    }

    internal static RegistryData? FromBackup(RegistryValueBackup backup)
    {
        if (!backup.Existed || backup.Data is null || !Enum.TryParse<RegistryValueKind>(backup.Kind, out var kind))
        {
            return null;
        }

        try
        {
            return kind switch
            {
                RegistryValueKind.String or RegistryValueKind.ExpandString => new RegistryData(kind, backup.Data),
                RegistryValueKind.DWord => new RegistryData(kind, int.Parse(backup.Data, CultureInfo.InvariantCulture)),
                RegistryValueKind.QWord => new RegistryData(kind, long.Parse(backup.Data, CultureInfo.InvariantCulture)),
                RegistryValueKind.MultiString => new RegistryData(kind, backup.Data.Split('\0')),
                RegistryValueKind.Binary => new RegistryData(kind, Convert.FromBase64String(backup.Data)),
                _ => null,
            };
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string Describe(RegistryData data) =>
        data.Kind == RegistryValueKind.String ? $"\"{data.Value}\"" : Convert.ToString(data.Value, CultureInfo.InvariantCulture) ?? string.Empty;

    [LoggerMessage(Level = LogLevel.Information, Message = "{Browser}: set {Name} = {Value} (HKLM key {Key})")]
    private static partial void LogSet(ILogger logger, string browser, string key, string name, string value);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Browser}: policy value {Name} (HKLM key {Key}) was changed or removed; restored it")]
    private static partial void LogRestored(ILogger logger, string browser, string key, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "Dry run: {Browser}: would set {Name} = {Value} (HKLM key {Key})")]
    private static partial void LogWouldSet(ILogger logger, string browser, string key, string name, string value);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not record previous browser policy values in {Path} ({Error}); uninstalling will remove HomeGuard's values instead of restoring the old ones")]
    private static partial void LogBackupFailed(ILogger logger, string path, string? error);
}
