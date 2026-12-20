using Shouldly;

namespace HomeGuard.Service.Tests;

public class ScaffoldingTests
{
    [Fact]
    public void Service_assembly_is_referenced()
    {
        typeof(Worker).Assembly.GetName().Name.ShouldBe("HomeGuard.Service");
    }
}
