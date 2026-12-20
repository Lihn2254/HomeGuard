using HomeGuard.Service.Configuration;
using Microsoft.Extensions.Configuration;
using Shouldly;

namespace HomeGuard.Service.Tests.Configuration;

public class HomeGuardOptionsTests
{
    [Fact]
    public void Defaults_point_at_program_data_and_the_system_hosts_file()
    {
        var options = new HomeGuardOptions().Normalize();

        options.DataDirectory.ShouldBe(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "HomeGuard"));
        options.HostsFilePath.ShouldBe(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts"), StringCompareShould.IgnoreCase);
        options.LogDirectory.ShouldBe(Path.Combine(options.DataDirectory, "logs"));
        options.DryRun.ShouldBeFalse();
        options.Validate().ShouldBeEmpty();
    }

    [Fact]
    public void Out_of_range_values_are_reported()
    {
        var options = new HomeGuardOptions { PolicyRecheckIntervalSeconds = 1, LogRetentionDays = 0 }.Normalize();

        options.Validate().Count.ShouldBe(2);
    }

    [Theory]
    [InlineData(true, false, false, false, false)]   // real service: untouched
    [InlineData(false, false, false, true, true)]    // console, no opt-in: forced on
    [InlineData(false, true, false, true, false)]    // console, already dry run
    [InlineData(false, false, true, false, false)]   // console with explicit opt-in (test VM)
    public void Console_runs_are_forced_into_dry_run_unless_explicitly_allowed(
        bool isService, bool dryRun, bool allow, bool expectedDryRun, bool expectedChanged)
    {
        var options = new HomeGuardOptions { DryRun = dryRun, AllowConsoleEnforcement = allow };

        options.ApplyConsoleSafety(isService).ShouldBe(expectedChanged);
        options.DryRun.ShouldBe(expectedDryRun);
    }

    [Fact]
    public void Shipped_appsettings_are_valid_and_enforcing()
    {
        // The appsettings.json copied to the test output is the one the service ships with.
        var config = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false)
            .Build();

        var options = config.GetSection(HomeGuardOptions.SectionName).Get<HomeGuardOptions>().ShouldNotBeNull().Normalize();

        options.Validate().ShouldBeEmpty();
        options.DryRun.ShouldBeFalse();
        options.AllowConsoleEnforcement.ShouldBeFalse();
        options.DataDirectory.ShouldBe(new HomeGuardOptions().Normalize().DataDirectory);
    }
}
