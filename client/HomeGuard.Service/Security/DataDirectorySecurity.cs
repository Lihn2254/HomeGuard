using System.Security.AccessControl;
using System.Security.Principal;

namespace HomeGuard.Service.Security;

/// <summary>
/// Locks the data folder down to SYSTEM and Administrators (decision D5). The installer does this
/// too; the service repeats it at every start because %ProgramData% lets standard users create
/// files, so a folder created any other way would be readable and writable by the child.
/// </summary>
internal static class DataDirectorySecurity
{
    public static SecurityIdentifier LocalSystem { get; } = new(WellKnownSidType.LocalSystemSid, null);

    public static SecurityIdentifier Administrators { get; } = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    /// <summary>The access control the data folder must have: no inheritance, full control for SYSTEM and Administrators only.</summary>
    public static DirectorySecurity CreateProtectedSecurity()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[] { LocalSystem, Administrators })
        {
            security.AddAccessRule(new FileSystemAccessRule(
                sid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
        }

        security.SetOwner(Administrators);
        return security;
    }

    /// <summary>
    /// Applies <see cref="CreateProtectedSecurity"/> to <paramref name="path"/>. Windows propagates the
    /// inheritable entries to existing children. Needs SYSTEM or an elevated administrator.
    /// </summary>
    public static void EnsureProtected(string path) =>
        new DirectoryInfo(path).SetAccessControl(CreateProtectedSecurity());
}
