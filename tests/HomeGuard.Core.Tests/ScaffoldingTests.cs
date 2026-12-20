using HomeGuard.Core;
using Shouldly;

namespace HomeGuard.Core.Tests;

public class ScaffoldingTests
{
    [Fact]
    public void Core_library_is_referenced()
    {
        CoreInfo.ProductName.ShouldBe("HomeGuard");
    }

    [Fact]
    public void Shared_fixture_folders_are_copied_to_test_output()
    {
        Directory.Exists(Path.Combine(AppContext.BaseDirectory, "schema")).ShouldBeTrue();
        Directory.Exists(Path.Combine(AppContext.BaseDirectory, "testdata")).ShouldBeTrue();
    }
}
