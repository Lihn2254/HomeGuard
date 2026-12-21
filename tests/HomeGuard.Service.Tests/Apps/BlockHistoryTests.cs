using HomeGuard.Core.Control;
using HomeGuard.Service.Apps;
using Shouldly;

namespace HomeGuard.Service.Tests.Apps;

public sealed class BlockHistoryTests
{
    private static BlockRecord Record(int i) =>
        new(DateTimeOffset.UnixEpoch.AddMinutes(i), $"rule {i}", $@"C:\app{i}.exe", "kid", DryRun: false);

    [Fact]
    public void Keeps_the_newest_records_newest_first()
    {
        var history = new BlockHistory(3);

        for (var i = 1; i <= 5; i++)
        {
            history.Add(Record(i));
        }

        history.Recent().Select(r => r.Rule).ShouldBe(["rule 5", "rule 4", "rule 3"]);
    }

    [Fact]
    public void Starts_empty_and_defaults_to_the_status_size()
    {
        var history = new BlockHistory();
        history.Recent().ShouldBeEmpty();

        for (var i = 0; i < ControlChannel.RecentBlockCount + 5; i++)
        {
            history.Add(Record(i));
        }

        history.Recent().Count.ShouldBe(ControlChannel.RecentBlockCount);
    }
}
