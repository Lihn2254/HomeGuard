using HomeGuard.Core.Apps;
using Shouldly;

namespace HomeGuard.Core.Tests.Apps;

public class CachingExecutableInspectorTests
{
    private const string Game = @"C:\Games\game.exe";

    private readonly FakeExecutableInspector _inner = new FakeExecutableInspector()
        .Add(Game, originalFileName: "game.exe", sha256: new string('a', 64), publisher: "Example Games Ltd");

    private readonly Dictionary<string, FileStamp?> _stamps = new(StringComparer.OrdinalIgnoreCase)
    {
        [Game] = new FileStamp(Game.ToUpperInvariant(), 1000, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)),
    };

    private CachingExecutableInspector Create(int capacity = 16) =>
        new(_inner, path => _stamps.GetValueOrDefault(path), capacity);

    [Fact]
    public void Repeated_lookups_of_an_unchanged_file_hit_the_cache()
    {
        var cache = Create();

        for (var i = 0; i < 3; i++)
        {
            cache.GetSha256(Game).ShouldBe(new string('a', 64));
            cache.GetPublisher(Game).ShouldBe("Example Games Ltd");
            cache.GetOriginalFileName(Game).ShouldBe("game.exe");
        }

        _inner.Sha256Calls.ShouldBe(1);
        _inner.PublisherCalls.ShouldBe(1);
        _inner.OriginalFileNameCalls.ShouldBe(1);
    }

    [Fact]
    public void Facts_are_read_only_when_asked_for()
    {
        Create().GetOriginalFileName(Game);

        _inner.Sha256Calls.ShouldBe(0);
        _inner.PublisherCalls.ShouldBe(0);
    }

    [Fact]
    public void Absent_facts_are_cached_too()
    {
        _inner.Add(Game, originalFileName: "game.exe", publisher: null);
        var cache = Create();

        cache.GetPublisher(Game).ShouldBeNull();
        cache.GetPublisher(Game).ShouldBeNull();

        _inner.PublisherCalls.ShouldBe(1);
    }

    [Theory]
    [InlineData(2000, 0)]
    [InlineData(1000, 1)]
    public void A_changed_file_is_read_again(long newLength, int addedHours)
    {
        var cache = Create();
        cache.GetSha256(Game);

        var old = _stamps[Game]!.Value;
        _stamps[Game] = old with { Length = newLength, LastWriteTimeUtc = old.LastWriteTimeUtc.AddHours(addedHours) };
        cache.GetSha256(Game);

        _inner.Sha256Calls.ShouldBe(2);
    }

    [Fact]
    public void A_file_without_a_stamp_is_never_cached()
    {
        const string Gone = @"C:\Games\gone.exe";
        var cache = Create();

        cache.GetSha256(Gone);
        cache.GetSha256(Gone);

        _inner.Sha256Calls.ShouldBe(2);
        cache.Count.ShouldBe(0);
    }

    [Fact]
    public void The_cache_stays_within_its_capacity()
    {
        var cache = Create(capacity: 3);
        for (var i = 0; i < 10; i++)
        {
            var path = $@"C:\Games\game{i}.exe";
            _stamps[path] = new FileStamp(path.ToUpperInvariant(), i, DateTime.UnixEpoch);
            cache.GetSha256(path);
            cache.Count.ShouldBeLessThanOrEqualTo(3);
        }
    }

    [Fact]
    public void Concurrent_lookups_return_consistent_results()
    {
        var cache = new CachingExecutableInspector(new ThreadSafeInner(), path => _stamps.GetValueOrDefault(path), 16);

        var results = new string?[200];
        Parallel.For(0, results.Length, i => results[i] = cache.GetSha256(Game));

        results.ShouldAllBe(r => r == "hash-of-" + Game);
    }

    private sealed class ThreadSafeInner : IExecutableInspector
    {
        public string? GetOriginalFileName(string imagePath) => null;

        public string? GetSha256(string imagePath) => "hash-of-" + imagePath;

        public string? GetPublisher(string imagePath) => null;
    }
}
