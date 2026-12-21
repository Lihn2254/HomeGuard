using System.Text;
using HomeGuard.Core.Policies;
using HomeGuard.Core.State;
using HomeGuard.Core.Web;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.State;
using HomeGuard.Service.Web;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;

namespace HomeGuard.Service.Tests.Web;

internal sealed class FakeDnsCache : IDnsCache
{
    public int Flushes { get; private set; }

    public void Flush() => Flushes++;
}

/// <summary>Runs against a scratch hosts file in a temp folder; the real one is never touched.</summary>
public sealed class HostsGuardServiceTests : IAsyncDisposable
{
    private const string UserContent = "# my hosts\r\n127.0.0.1 dev.local\r\n";

    private readonly TempDirectory _dir = new();
    private readonly PolicyStore _store;
    private readonly HomeGuardOptions _options;
    private readonly FakeDnsCache _dns = new();
    private readonly TestLogger<HostsGuardService> _log = new();
    private HostsGuardService? _service;

    public HostsGuardServiceTests()
    {
        _store = new PolicyStore(_dir.Path);
        _options = new HomeGuardOptions
        {
            DataDirectory = _dir.Path,
            HostsFilePath = _dir.File("hosts"),
            HostsCheckIntervalSeconds = 3600,
        };
        File.WriteAllText(HostsPath, UserContent);
        SetDomains("example.com");
    }

    private string HostsPath => _options.HostsFilePath;

    private string HostsText => Encoding.ASCII.GetString(File.ReadAllBytes(HostsPath));

    /// <summary>For tests with the service running: it may be replacing the file at that very moment.</summary>
    private string LiveHostsText
    {
        get
        {
            try
            {
                using var stream = new FileStream(HostsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.ASCII);
                return reader.ReadToEnd();
            }
            catch (IOException)
            {
                return string.Empty;
            }
        }
    }

    private async Task WriteLiveAsync(string text)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await File.WriteAllTextAsync(HostsPath, text, TestContext.Current.CancellationToken);
                return;
            }
            catch (IOException) when (attempt < 50)
            {
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_service is not null)
        {
            await _service.StopAsync(CancellationToken.None);
            _service.Dispose();
        }

        _dir.Dispose();
    }

    private void SetDomains(params string[] domains)
    {
        var policy = Policy.Empty with
        {
            PolicyVersion = _store.Current.PolicyVersion + 1,
            Web = new WebSection { BlockedDomains = [.. domains.Select(d => new DomainRule(d))] },
        };
        File.WriteAllText(_store.PolicyFilePath, PolicyLoader.Serialize(policy));
        if (_store.CurrentSource == PolicySource.None)
        {
            _store.Initialize().Errors.ShouldBeEmpty();
        }
        else
        {
            _store.Reload().Errors.ShouldBeEmpty();
        }
    }

    private HostsGuardService Create()
    {
        var options = Options.Create(_options);
        _service = new HostsGuardService(
            _store,
            new PauseState(options, TimeProvider.System, NullLogger<PauseState>.Instance),
            new HostsFileWriter(NullLogger<HostsFileWriter>.Instance, [TimeSpan.FromMilliseconds(10)]),
            _dns,
            options,
            TimeProvider.System,
            _log);
        return _service;
    }

    private static Task CheckAsync(HostsGuardService service) => service.CheckAsync("test", TestContext.Current.CancellationToken);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            DateTime.UtcNow.ShouldBeLessThan(deadline, "Condition not met in time.");
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Writes_the_section_after_the_users_content_and_flushes_dns()
    {
        await CheckAsync(Create());

        HostsText.ShouldStartWith(UserContent);
        HostsText.ShouldContain("0.0.0.0 example.com\r\n:: example.com\r\n0.0.0.0 www.example.com\r\n:: www.example.com\r\n");
        _dns.Flushes.ShouldBe(1);
        _log.Messages(LogLevel.Information).ShouldHaveSingleItem().ShouldContain("2 name(s) blocked");
    }

    [Fact]
    public async Task Does_not_rewrite_an_up_to_date_file()
    {
        var service = Create();
        await CheckAsync(service);
        var writeTime = File.GetLastWriteTimeUtc(HostsPath);

        await CheckAsync(service);

        File.GetLastWriteTimeUtc(HostsPath).ShouldBe(writeTime);
        _dns.Flushes.ShouldBe(1);
    }

    [Fact]
    public async Task Follows_policy_changes_and_empties_the_section_without_rules()
    {
        var service = Create();
        await CheckAsync(service);

        SetDomains("other.example");
        await CheckAsync(service);
        HostsText.ShouldNotContain("example.com");
        HostsText.ShouldContain("0.0.0.0 other.example");

        SetDomains();
        await CheckAsync(service);
        HostsText.ShouldBe($"{UserContent}{HostsFileMerger.BeginMarker}\r\n{HostsFileMerger.EndMarker}\r\n");
    }

    [Fact]
    public async Task An_altered_section_is_restored_and_reported()
    {
        var service = Create();
        await CheckAsync(service);
        var good = File.ReadAllBytes(HostsPath);

        File.WriteAllText(HostsPath, HostsText.Replace("0.0.0.0 www.example.com\r\n", string.Empty, StringComparison.Ordinal));
        await CheckAsync(service);

        File.ReadAllBytes(HostsPath).ShouldBe(good);
        _log.Messages(LogLevel.Warning).ShouldHaveSingleItem().ShouldContain("was altered");
    }

    [Fact]
    public async Task User_edits_outside_the_section_are_kept_without_a_rewrite()
    {
        var service = Create();
        await CheckAsync(service);
        File.AppendAllText(HostsPath, "10.0.0.5 nas.local\r\n");
        var edited = File.ReadAllBytes(HostsPath);

        await CheckAsync(service);

        File.ReadAllBytes(HostsPath).ShouldBe(edited);
        _log.Messages(LogLevel.Warning).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_missing_hosts_file_is_created()
    {
        File.Delete(HostsPath);

        await CheckAsync(Create());

        HostsText.ShouldStartWith(HostsFileMerger.BeginMarker);
    }

    [Fact]
    public async Task Pausing_empties_the_section_and_resuming_restores_it()
    {
        var service = Create();
        await CheckAsync(service);
        var statePath = _dir.File(ServiceStateFile.FileName);

        ServiceStateFile.Write(statePath, new ServiceState { PausedUntilUtc = DateTimeOffset.UtcNow.AddMinutes(10) });
        await CheckAsync(service);
        HostsText.ShouldBe($"{UserContent}{HostsFileMerger.BeginMarker}\r\n{HostsFileMerger.EndMarker}\r\n");

        File.Delete(statePath);
        await CheckAsync(service);
        HostsText.ShouldContain("0.0.0.0 example.com");
    }

    [Fact]
    public async Task Dry_run_never_writes_and_logs_once()
    {
        _options.DryRun = true;
        var service = Create();

        await CheckAsync(service);
        await CheckAsync(service);

        HostsText.ShouldBe(UserContent);
        _dns.Flushes.ShouldBe(0);
        _log.Messages(LogLevel.Information).ShouldHaveSingleItem().ShouldContain("Dry run: would update");
    }

    [Fact]
    public async Task The_running_service_restores_a_tampered_section_through_the_file_watcher()
    {
        var service = Create();
        await service.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => LiveHostsText.Contains("0.0.0.0 example.com", StringComparison.Ordinal));

        await WriteLiveAsync(UserContent);

        await WaitUntilAsync(() => LiveHostsText.Contains("0.0.0.0 example.com", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_running_service_applies_a_policy_change()
    {
        var service = Create();
        await service.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => LiveHostsText.Contains("0.0.0.0 example.com", StringComparison.Ordinal));

        SetDomains("example.com", "games.example");

        await WaitUntilAsync(() => LiveHostsText.Contains("0.0.0.0 www.games.example", StringComparison.Ordinal));
    }
}
