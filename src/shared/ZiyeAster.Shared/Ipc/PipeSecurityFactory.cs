using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ZiyeAster.Shared.Ipc;

public static class PipeSecurityFactory
{
    public static PipeSecurity CreateAllowAuthenticatedUsers()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite,
            AccessControlType.Allow));
        return security;
    }

    public static NamedPipeServerStream CreateServer(
        string pipeName,
        PipeDirection direction,
        int maxNumberOfServerInstances,
        PipeTransmissionMode transmissionMode,
        PipeOptions options)
    {
        return NamedPipeServerStreamAcl.Create(
            pipeName,
            direction,
            maxNumberOfServerInstances,
            transmissionMode,
            options,
            inBufferSize: 0,
            outBufferSize: 0,
            CreateAllowAuthenticatedUsers());
    }
}
