using HomeGuard.Core.Web;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.Hosting;
using HomeGuard.Service.State;
using HomeGuard.Service.Web;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Win32;
using Shouldly;

namespace HomeGuard.Service.Tests.Web;

public sealed class CleanupCommandTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly FakePolicyRegistry _registry = new();
    private readonly FakeDnsCache _dns = new();
    private readonly HomeGuardOptions _options;

    public CleanupCommandTests()
    {
        _options = new HomeGuardOptions { DataDirectory = _dir.Path, HostsFilePath = _dir.File("hosts") };
    }

    public void Dispose() => _dir.Dispose();

    private async Task<(int ExitCode, string Output)> RunAsync()
    {
        using var output = new StringWriter();
        var exitCode = await CleanupCommand.RunAsync(_options, _dns, _registry, output);
        return (exitCode, output.ToString());
    }

    [Fact]
    public async Task Removes_the_hosts_section_and_keeps_everything_else()
    {
        var original = "# my hosts\r\n127.0.0.1 dev.local\r\n"u8.ToArray();
        File.WriteAllBytes(_options.HostsFilePath, HostsFileMerger.Merge(original, ["0.0.0.0 example.com", ":: example.com"]));

        (await RunAsync()).ExitCode.ShouldBe(0);

        File.ReadAllBytes(_options.HostsFilePath).ShouldBe(original);
        _dns.Flushes.ShouldBe(1);
    }

    [Fact]
    public async Task A_hosts_file_without_a_section_is_left_alone()
    {
        File.WriteAllText(_options.HostsFilePath, "# nothing here\r\n");

        var (exitCode, output) = await RunAsync();

        exitCode.ShouldBe(0);
        output.ShouldContain("no HomeGuard section");
        _dns.Flushes.ShouldBe(0);
    }

    [Fact]
    public async Task Restores_the_browser_policies_from_the_backups()
    {
        const string Chrome = @"SOFTWARE\Policies\Google\Chrome";
        _registry.Set(Chrome, "DnsOverHttpsMode", new RegistryData(RegistryValueKind.String, "secure"));
        var options = Options.Create(_options);
        new BrowserPolicyEnforcer(_registry, new ServiceStateStore(options), options, NullLogger<BrowserPolicyEnforcer>.Instance).Apply();

        (await RunAsync()).ExitCode.ShouldBe(0);

        _registry.Get(Chrome, "DnsOverHttpsMode").ShouldBe(new RegistryData(RegistryValueKind.String, "secure"));
        _registry.Get(@"SOFTWARE\Policies\Mozilla\Firefox\DNSOverHTTPS", "Enabled").ShouldBeNull();
    }

    [Fact]
    public async Task An_unreadable_state_file_fails_the_cleanup_but_still_removes_homeguards_values()
    {
        var options = Options.Create(_options);
        new BrowserPolicyEnforcer(_registry, new ServiceStateStore(options), options, NullLogger<BrowserPolicyEnforcer>.Instance).Apply();
        File.WriteAllText(Path.Combine(_dir.Path, "state.json"), "{ broken");

        var (exitCode, output) = await RunAsync();

        exitCode.ShouldBe(1);
        output.ShouldContain("Cannot read");
        _registry.Get(@"SOFTWARE\Policies\Google\Chrome", "DnsOverHttpsMode").ShouldBeNull();
    }
}
