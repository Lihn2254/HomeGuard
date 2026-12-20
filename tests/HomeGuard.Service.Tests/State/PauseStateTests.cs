using HomeGuard.Core.State;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.State;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shouldly;

namespace HomeGuard.Service.Tests.State;

public sealed class PauseStateTests : IDisposable
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _dir = new();
    private readonly TestLogger<PauseState> _log = new();
    private readonly PauseState _pause;

    public PauseStateTests()
    {
        _pause = new PauseState(Options.Create(new HomeGuardOptions { DataDirectory = _dir.Path }), new FixedTime(), _log);
    }

    public void Dispose() => _dir.Dispose();

    private string StatePath => _dir.File(ServiceStateFile.FileName);

    [Fact]
    public void No_state_file_means_not_paused() => _pause.PausedUntil().ShouldBeNull();

    [Fact]
    public void A_future_pause_is_reported_and_a_past_one_is_not()
    {
        ServiceStateFile.Write(StatePath, new ServiceState { PausedUntilUtc = s_now.AddMinutes(10) });
        _pause.PausedUntil().ShouldBe(s_now.AddMinutes(10));

        ServiceStateFile.Write(StatePath, new ServiceState { PausedUntilUtc = s_now.AddMinutes(-10), });
        File.SetLastWriteTimeUtc(StatePath, DateTime.UtcNow.AddMinutes(1));
        _pause.PausedUntil().ShouldBeNull();
    }

    [Fact]
    public void A_broken_state_file_never_pauses_enforcement()
    {
        File.WriteAllText(StatePath, "{ \"pausedUntilUtc\": \"tomorrow\" }");

        _pause.PausedUntil().ShouldBeNull();
        _pause.PausedUntil().ShouldBeNull();

        _log.Messages(LogLevel.Warning).ShouldHaveSingleItem();
    }

    [Fact]
    public void Deleting_the_file_ends_the_pause()
    {
        ServiceStateFile.Write(StatePath, new ServiceState { PausedUntilUtc = s_now.AddMinutes(10) });
        _pause.PausedUntil().ShouldNotBeNull();

        File.Delete(StatePath);

        _pause.PausedUntil().ShouldBeNull();
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => s_now;
    }
}
