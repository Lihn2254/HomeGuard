using HomeGuard.Core.State;
using Shouldly;

namespace HomeGuard.Core.Tests.State;

public class ServiceStateFileTests
{
    [Fact]
    public void Round_trips_with_a_utc_timestamp()
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, ServiceStateFile.FileName);
        var until = new DateTimeOffset(2026, 12, 20, 18, 30, 0, TimeSpan.Zero);

        ServiceStateFile.Write(path, new ServiceState { PausedUntilUtc = until });

        File.ReadAllText(path).ShouldContain("\"pausedUntilUtc\": \"2026-12-20T18:30:00Z\"");
        ServiceStateFile.TryRead(path, out var state, out var error).ShouldBeTrue();
        error.ShouldBeNull();
        state.PausedUntilUtc.ShouldBe(until);
    }

    [Fact]
    public void A_missing_file_is_the_default_state()
    {
        ServiceStateFile.TryRead(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.json"), out var state, out var error)
            .ShouldBeTrue();
        state.ShouldBe(ServiceState.Default);
        error.ShouldBeNull();
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{ \"pausedUntilUtc\": \"2026-12-20T18:30:00+01:00\" }")]
    public void A_broken_file_is_reported_and_read_as_the_default(string content)
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, ServiceStateFile.FileName);
        File.WriteAllText(path, content);

        ServiceStateFile.TryRead(path, out var state, out var error).ShouldBeFalse();
        state.ShouldBe(ServiceState.Default);
        error.ShouldNotBeNullOrEmpty();
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(-1, false)]
    [InlineData(1, true)]
    public void Is_paused_only_before_the_end_time(int? minutesFromNow, bool expected)
    {
        var now = DateTimeOffset.UtcNow;
        new ServiceState { PausedUntilUtc = minutesFromNow is { } m ? now.AddMinutes(m) : null }
            .IsPausedAt(now).ShouldBe(expected);
    }
}
