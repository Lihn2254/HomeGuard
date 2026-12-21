using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace HomeGuard.Service.Control;

/// <summary>Access control for <c>\\.\pipe\HomeGuard.Control</c>.</summary>
internal static class ControlPipeSecurity
{
    /// <summary>
    /// SYSTEM (the service) and Administrators only; network logons are denied outright. UAC filters
    /// the Administrators group out of a non-elevated token, so even an admin needs an elevated prompt,
    /// and a standard user cannot connect at all.
    /// </summary>
    /// <param name="includeCurrentUser">Also admit the user running this process. Console (development) runs only.</param>
    public static PipeSecurity Create(bool includeCurrentUser = false)
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize,
            AccessControlType.Allow));

        if (includeCurrentUser)
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.User is { } user)
            {
                // CreateNewInstance: in a console run this user is also the server.
                security.AddAccessRule(new PipeAccessRule(
                    user,
                    PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize | PipeAccessRights.CreateNewInstance,
                    AccessControlType.Allow));
            }
        }

        return security;
    }
}
