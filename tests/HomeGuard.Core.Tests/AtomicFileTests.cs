using Shouldly;

namespace HomeGuard.Core.Tests;

public sealed class AtomicFileTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Creates_a_new_file()
    {
        var path = _dir.File("new.json");

        AtomicFile.WriteAllBytes(path, "hello"u8);

        File.ReadAllText(path).ShouldBe("hello");
    }

    [Fact]
    public void Replaces_an_existing_file_and_leaves_no_temp_files()
    {
        var path = _dir.File("existing.json");
        File.WriteAllText(path, "old content that is longer");

        AtomicFile.WriteAllBytes(path, "new"u8);

        File.ReadAllText(path).ShouldBe("new");
        Directory.GetFiles(_dir.Path).ShouldHaveSingleItem();
    }
}
