using HomeGuard.Service.Web;
using Microsoft.Win32;
using Shouldly;

namespace HomeGuard.Service.Tests.Web;

/// <summary>The real registry, in a scratch subtree of HKCU that is deleted afterwards. HKLM is never touched.</summary>
public sealed class WindowsPolicyRegistryTests : IDisposable
{
    private readonly string _prefix = $@"Software\HomeGuard-tests\{Guid.NewGuid():N}";
    private readonly WindowsPolicyRegistry _registry;

    public WindowsPolicyRegistryTests()
    {
        _registry = new WindowsPolicyRegistry(RegistryHive.CurrentUser, _prefix);
    }

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_prefix, throwOnMissingSubKey: false);
        using var parent = Registry.CurrentUser.OpenSubKey(@"Software\HomeGuard-tests", writable: true);
        if (parent is { SubKeyCount: 0, ValueCount: 0 })
        {
            Registry.CurrentUser.DeleteSubKey(@"Software\HomeGuard-tests", throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void Sets_reads_and_deletes_values_and_empty_keys()
    {
        const string Key = @"SOFTWARE\Policies\Example\Browser";

        _registry.Get(Key, "DnsOverHttpsMode").ShouldBeNull();

        _registry.Set(Key, "DnsOverHttpsMode", new RegistryData(RegistryValueKind.String, "off"));
        _registry.Set(Key, "Locked", new RegistryData(RegistryValueKind.DWord, 1));

        _registry.Get(Key, "DnsOverHttpsMode").ShouldBe(new RegistryData(RegistryValueKind.String, "off"));
        _registry.Get(Key, "Locked").ShouldBe(new RegistryData(RegistryValueKind.DWord, 1));
        _registry.DeleteKeyIfEmpty(Key).ShouldBeFalse();

        _registry.Delete(Key, "DnsOverHttpsMode");
        _registry.Delete(Key, "Locked");
        _registry.Delete(Key, "Missing");

        _registry.DeleteKeyIfEmpty(Key).ShouldBeTrue();
        _registry.DeleteKeyIfEmpty(@"SOFTWARE\Policies\Example").ShouldBeTrue();
        using var gone = Registry.CurrentUser.OpenSubKey($@"{_prefix}\SOFTWARE\Policies\Example");
        gone.ShouldBeNull();
    }

    [Fact]
    public void Expand_strings_are_read_without_expansion()
    {
        _registry.Set("K", "Path", new RegistryData(RegistryValueKind.ExpandString, "%SystemRoot%\\x"));

        _registry.Get("K", "Path").ShouldBe(new RegistryData(RegistryValueKind.ExpandString, "%SystemRoot%\\x"));
    }
}
