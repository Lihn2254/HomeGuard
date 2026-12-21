using HomeGuard.Service.Web;
using Microsoft.Extensions.Logging;
using Shouldly;

namespace HomeGuard.Service.Tests.Web;

public sealed class HostsFileWriterTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly TestLogger<HostsFileWriter> _log = new();

    public void Dispose() => _dir.Dispose();

    private HostsFileWriter Create(params int[] delaysMs) => new(_log, [.. delaysMs.Select(ms => TimeSpan.FromMilliseconds(ms))]);

    [Fact]
    public void Reading_a_missing_file_gives_nothing() => HostsFileWriter.Read(_dir.File("hosts")).ShouldBeEmpty();

    [Fact]
    public async Task Replaces_the_content_and_leaves_no_temp_files()
    {
        var path = _dir.File("hosts");
        File.WriteAllText(path, "old");

        (await Create().WriteAsync(path, "new"u8.ToArray(), TestContext.Current.CancellationToken)).ShouldBeTrue();

        File.ReadAllText(path).ShouldBe("new");
        Directory.GetFiles(_dir.Path).ShouldBe([path]);
    }

    [Fact]
    public async Task A_read_only_file_is_written_and_stays_read_only()
    {
        var path = _dir.File("hosts");
        File.WriteAllText(path, "old");
        new FileInfo(path).IsReadOnly = true;
        try
        {
            (await Create().WriteAsync(path, "new"u8.ToArray(), TestContext.Current.CancellationToken)).ShouldBeTrue();

            File.ReadAllText(path).ShouldBe("new");
            new FileInfo(path).IsReadOnly.ShouldBeTrue();
        }
        finally
        {
            new FileInfo(path).IsReadOnly = false;
        }
    }

    [Fact]
    public async Task A_locked_file_is_retried_until_it_is_released()
    {
        var path = _dir.File("hosts");
        File.WriteAllText(path, "old");
        var locker = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var release = Task.Run(
            async () =>
            {
                await Task.Delay(300, TestContext.Current.CancellationToken);
                await locker.DisposeAsync();
            },
            TestContext.Current.CancellationToken);

        (await Create(200, 200, 200, 200, 200).WriteAsync(path, "new"u8.ToArray(), TestContext.Current.CancellationToken)).ShouldBeTrue();
        await release;

        File.ReadAllText(path).ShouldBe("new");
        _log.Messages(LogLevel.Warning).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Gives_up_after_the_last_retry()
    {
        var path = _dir.File("hosts");
        File.WriteAllText(path, "old");
        using var locker = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        (await Create(10, 10).WriteAsync(path, "new"u8.ToArray(), TestContext.Current.CancellationToken)).ShouldBeFalse();

        _log.Messages(LogLevel.Warning).Count().ShouldBe(2);
        _log.Messages(LogLevel.Error).ShouldHaveSingleItem();
    }
}
