using HomeGuard.Core.Apps;
using Shouldly;

namespace HomeGuard.Core.Tests.Apps;

public class EnforcementScopeTests
{
    [Theory]
    [InlineData(1, false, false, AppExemption.None)]
    [InlineData(2, false, false, AppExemption.None)]
    [InlineData(0, false, false, AppExemption.SystemSession)]
    [InlineData(0, true, true, AppExemption.SystemSession)]
    [InlineData(1, true, false, AppExemption.Elevated)]
    [InlineData(1, true, true, AppExemption.Elevated)]
    [InlineData(1, false, true, AppExemption.Administrator)]
    public void Only_standard_users_in_interactive_sessions_are_in_scope(int sessionId, bool elevated, bool admin, AppExemption expected)
    {
        var process = TestProcesses.Child(@"C:\Games\game.exe") with
        {
            SessionId = sessionId,
            IsElevated = elevated,
            IsAdminMember = admin,
        };

        EnforcementScope.Check(process).ShouldBe(expected);
    }
}
