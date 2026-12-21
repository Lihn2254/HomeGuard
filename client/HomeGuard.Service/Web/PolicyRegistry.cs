using Microsoft.Win32;

namespace HomeGuard.Service.Web;

/// <summary>A registry value: its kind and data (string, int, long, string[] or byte[]).</summary>
internal sealed record RegistryData(RegistryValueKind Kind, object Value)
{
    public bool SameAs(RegistryData? other) =>
        other is not null && other.Kind == Kind && other.Value switch
        {
            string[] a when Value is string[] b => a.SequenceEqual(b, StringComparer.Ordinal),
            byte[] a when Value is byte[] b => a.AsSpan().SequenceEqual(b),
            _ => Equals(other.Value, Value),
        };
}

/// <summary>Registry access for the browser policies. Keys are paths below the hive's root.</summary>
internal interface IPolicyRegistry
{
    RegistryData? Get(string key, string name);

    void Set(string key, string name, RegistryData data);

    void Delete(string key, string name);

    /// <summary>Deletes the key if it has no values and no subkeys. Returns true if it is gone.</summary>
    bool DeleteKeyIfEmpty(string key);
}

/// <summary>
/// The real registry, 64-bit view. Production uses HKLM with no prefix; tests use a scratch
/// subtree of HKCU through <paramref name="prefix"/>.
/// </summary>
internal sealed class WindowsPolicyRegistry(RegistryHive hive = RegistryHive.LocalMachine, string? prefix = null) : IPolicyRegistry
{
    public RegistryData? Get(string key, string name)
    {
        using var root = OpenRoot();
        using var subKey = root.OpenSubKey(Full(key));
        if (subKey?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not { } value)
        {
            return null;
        }

        return new RegistryData(subKey.GetValueKind(name), value);
    }

    public void Set(string key, string name, RegistryData data)
    {
        using var root = OpenRoot();
        using var subKey = root.CreateSubKey(Full(key), writable: true);
        subKey.SetValue(name, data.Value, data.Kind);
    }

    public void Delete(string key, string name)
    {
        using var root = OpenRoot();
        using var subKey = root.OpenSubKey(Full(key), writable: true);
        subKey?.DeleteValue(name, throwOnMissingValue: false);
    }

    public bool DeleteKeyIfEmpty(string key)
    {
        using var root = OpenRoot();
        var full = Full(key);
        using (var subKey = root.OpenSubKey(full))
        {
            if (subKey is null)
            {
                return true;
            }

            if (subKey.ValueCount > 0 || subKey.SubKeyCount > 0)
            {
                return false;
            }
        }

        root.DeleteSubKey(full, throwOnMissingSubKey: false);
        return true;
    }

    private RegistryKey OpenRoot() => RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);

    private string Full(string key) => prefix is null ? key : prefix + "\\" + key;
}
