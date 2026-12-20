using System.Security.AccessControl;
using System.Security.Principal;
using HomeGuard.Service.Security;
using Shouldly;

namespace HomeGuard.Service.Tests.Security;

public class DataDirectorySecurityTests
{
    [Fact]
    public void Only_system_and_administrators_get_access_and_nothing_is_inherited()
    {
        var security = DataDirectorySecurity.CreateProtectedSecurity();

        security.AreAccessRulesProtected.ShouldBeTrue();
        security.GetOwner(typeof(SecurityIdentifier)).ShouldBe(DataDirectorySecurity.Administrators);

        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .ToList();
        rules.Select(r => r.IdentityReference).ShouldBe(
            [DataDirectorySecurity.LocalSystem, DataDirectorySecurity.Administrators], ignoreOrder: true);
        rules.ShouldAllBe(r =>
            r.AccessControlType == AccessControlType.Allow
            && r.FileSystemRights == FileSystemRights.FullControl
            && r.InheritanceFlags == (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit));
    }
}
