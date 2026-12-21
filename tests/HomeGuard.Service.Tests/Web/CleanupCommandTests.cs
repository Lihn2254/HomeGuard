using HomeGuard.Core.Web;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.Hosting;
using Shouldly;

namespace HomeGuard.Service.Tests.Web;

public sealed class CleanupCommandTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Removes_the_section_and_keeps_everything_else()
    {
        var path = _dir.File("hosts");
        var original = "# my hosts\r\n127.0.0.1 dev.local\r\n"u8.ToArray();
        File.WriteAllBytes(path, HostsFileMerger.Merge(original, ["0.0.0.0 example.com", ":: example.com"]));
        var dns = new FakeDnsCache();
        using var output = new StringWriter();

        var exitCode = await CleanupCommand.RunAsync(new HomeGuardOptions { HostsFilePath = path }, dns, output);

        exitCode.ShouldBe(0);
        File.ReadAllBytes(path).ShouldBe(original);
        dns.Flushes.ShouldBe(1);
    }

    [Fact]
    public async Task A_file_without_a_section_is_left_alone()
    {
        var path = _dir.File("hosts");
        File.WriteAllText(path, "# nothing here\r\n");
        var dns = new FakeDnsCache();
        using var output = new StringWriter();

        (await CleanupCommand.RunAsync(new HomeGuardOptions { HostsFilePath = path }, dns, output)).ShouldBe(0);

        output.ToString().ShouldContain("no HomeGuard section");
        dns.Flushes.ShouldBe(0);
    }
}
