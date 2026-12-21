using HomeGuard.Service.Web;

namespace HomeGuard.Service.Tests.Web;

/// <summary>An in-memory registry hive. Creating a key creates its parents, as the real one does.</summary>
internal sealed class FakePolicyRegistry : IPolicyRegistry
{
    private readonly Dictionary<string, Dictionary<string, RegistryData>> _keys = new(StringComparer.OrdinalIgnoreCase);

    public int Writes { get; private set; }

    public bool KeyExists(string key) => _keys.ContainsKey(key);

    public void CreateKey(string key)
    {
        for (var current = key; current.Length > 0; current = current.Contains('\\', StringComparison.Ordinal) ? current[..current.LastIndexOf('\\')] : string.Empty)
        {
            _keys.TryAdd(current, new Dictionary<string, RegistryData>(StringComparer.OrdinalIgnoreCase));
        }
    }

    public RegistryData? Get(string key, string name) =>
        _keys.TryGetValue(key, out var values) && values.TryGetValue(name, out var data) ? data : null;

    public void Set(string key, string name, RegistryData data)
    {
        CreateKey(key);
        _keys[key][name] = data;
        Writes++;
    }

    public void Delete(string key, string name)
    {
        if (_keys.TryGetValue(key, out var values))
        {
            values.Remove(name);
        }
    }

    public bool DeleteKeyIfEmpty(string key)
    {
        if (!_keys.TryGetValue(key, out var values))
        {
            return true;
        }

        if (values.Count > 0 || _keys.Keys.Any(k => k.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        _keys.Remove(key);
        return true;
    }
}
