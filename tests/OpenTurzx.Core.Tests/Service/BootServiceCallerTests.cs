// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.Service;
using Xunit;

namespace OpenTurzx.Core.Tests.Service;

// Pure decision tests for BootServiceProtocol.AuthorizeRequest (R1-A20): no pipe, no service, no machine.
public sealed class BootServiceCallerTests
{
    private const int PidA = 1001;
    private const int PidB = 2002;
    private const string SidA = "S-1-5-21-USER-A";
    private const string SidB = "S-1-5-21-USER-B";
    private const string AppPath = @"D:\Apps\OpenTURZX\OpenTURZX.exe";

    private static IReadOnlyList<BootRegisteredApp> OneRegistered() =>
        new[] { new BootRegisteredApp(SidA, AppPath) };

    private static void AssertDenied(BootServiceResponse resp)
    {
        Assert.False(resp.Ok);
        Assert.Equal("denied", resp.Error);
        Assert.False(resp.ShouldUninstall);
    }

    // EDGE 6: unknown caller (no sid, pid 0) may only ask for status.
    [Fact]
    public void UnknownCaller_OnlyStatusAllowed_EverythingElseDenied()
    {
        var caller = new BootServiceCaller(null, 0);

        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("status"), caller, 0, null, null).Ok);

        AssertDenied(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("claim", Pid: PidA, UserSid: SidA, AppPath: AppPath), caller, 0, null, null));
        AssertDenied(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("release", Pid: PidA, Mode: "standby"), caller, 0, null, null));
        AssertDenied(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("update", Pid: PidA, RotationDegrees: 90), caller, 0, null, null));
    }

    // EDGE 2: claim needs a real pid equal to the caller pid; sid mismatch denied; no sid allowed.
    [Fact]
    public void Claim_ZeroOrWrongPidDenied_SidMismatchDenied_NullSidAllowed()
    {
        var caller = new BootServiceCaller(SidA, PidA);

        AssertDenied(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("claim", Pid: 0, UserSid: SidA), caller, 0, null, null));
        AssertDenied(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("claim", Pid: PidB, UserSid: SidA), caller, 0, null, null));
        AssertDenied(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("claim", Pid: PidA, UserSid: SidB), caller, 0, null, null));

        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("claim", Pid: PidA, UserSid: SidA, AppPath: AppPath), caller, 0, null, null).Ok);
        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("claim", Pid: PidA), caller, 0, null, null).Ok);
    }

    // EDGE 3: release needs the caller's own pid and owner/registered status.
    [Fact]
    public void Release_ForeignPidOrForeignUserDenied_OwnerOrRegisteredAllowed()
    {
        var caller = new BootServiceCaller(SidA, PidA);

        AssertDenied(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("release", Pid: 0, Mode: "standby"), caller, 0, null, null));
        AssertDenied(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("release", Pid: PidB, Mode: "standby"), caller, 0, null, null));
        AssertDenied(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("release", Pid: PidB, UserSid: SidB, Mode: "standby"),
            caller, 0, null, OneRegistered()));

        // Another user's sid must not release, even when that user is registered.
        AssertDenied(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("release", Pid: PidA, UserSid: SidA, Mode: "standby"),
            new BootServiceCaller(SidB, PidA), 0, null, OneRegistered()));

        // Owner by pid match (client sends no sid on release).
        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("release", Pid: PidA, Mode: "standby"), caller, PidA, null, null).Ok);
        // Registered user by sid.
        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("release", Pid: PidA, Mode: "standby"), caller, 0, null, OneRegistered()).Ok);
        // Owner by stored sid.
        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("release", Pid: PidA, UserSid: SidA, Mode: "standby"),
            caller, 0, SidA, null).Ok);
    }

    // EDGE 1: display-only sync (no sid, no autostart) passes when the sender proves its own pid.
    [Fact]
    public void Update_DisplayOnlySync_SenderPidMatchAllowed()
    {
        var caller = new BootServiceCaller(SidA, PidA);

        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("update", Pid: PidA, RotationDegrees: 90), caller, 0, null, null).Ok);
        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("update", Pid: PidA, RotationDegrees: 90, Brightness: 80, Language: "cs", Use12Hour: false),
            caller, 0, null, null).Ok);
        // Display sync with a foreign pid is denied (sender cannot prove itself).
        AssertDenied(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("update", Pid: PidB, RotationDegrees: 90), caller, 0, null, null));
    }

    // EDGE 4: unregistering a foreign sid is denied; unregistering own sid while registered is allowed.
    [Fact]
    public void Update_Unregister_ForeignSidDenied_OwnSidAllowed()
    {
        var caller = new BootServiceCaller(SidA, PidA);

        AssertDenied(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("update", Pid: PidA, UserSid: SidB, AutostartEnabled: false),
            caller, 0, null, OneRegistered()));

        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("update", Pid: PidA, UserSid: SidA, AutostartEnabled: false),
            caller, 0, null, OneRegistered()).Ok);
    }

    // EDGE 5: self-register allowed for own sid; foreign sid denied.
    [Fact]
    public void Update_SelfRegister_OwnSidAllowed_ForeignDenied()
    {
        var caller = new BootServiceCaller(SidA, PidA);

        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("update", Pid: PidA, UserSid: SidA, AppPath: AppPath,
                RotationDegrees: 0, Brightness: 100, Language: "en", Use12Hour: false, AutostartEnabled: true),
            caller, 0, null, null).Ok);

        AssertDenied(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("update", Pid: PidA, UserSid: SidB, AppPath: AppPath, AutostartEnabled: true),
            caller, 0, null, null));
    }

    // EDGE 7: a denied release leaves the state machine untouched (pure method performs no state change).
    [Fact]
    public void DeniedRelease_DoesNotChangeState()
    {
        var sm = new BootOwnershipStateMachine();
        sm.Claim(PidA);
        Assert.Equal(BootDisplayMode.Claimed, sm.Mode);
        Assert.Equal(PidA, sm.OwnerPid);

        var caller = new BootServiceCaller(SidB, PidA); // foreign user, own pid
        AssertDenied(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("release", Pid: PidA, Mode: "standby"), caller, PidB, null, null));

        Assert.Equal(BootDisplayMode.Claimed, sm.Mode);
        Assert.Equal(PidA, sm.OwnerPid);
    }

    // EDGE 8: request type is matched case-insensitively (HandleClient lowercases, so does AuthorizeRequest).
    [Fact]
    public void TypeIsCaseInsensitive()
    {
        var caller = new BootServiceCaller(SidA, PidA);

        AssertDenied(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("RELEASE", Pid: PidB, Mode: "standby"), caller, 0, null, OneRegistered()));
        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("Update", Pid: PidA, RotationDegrees: 90), caller, 0, null, null).Ok);
        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("STATUS"), caller, 0, null, null).Ok);
    }

    // EDGE 9: registeredApps null or empty is handled without NRE; sid compare is case-insensitive.
    [Fact]
    public void RegisteredApps_NullOrEmpty_NoNRE_SidCompareCaseInsensitive()
    {
        var caller = new BootServiceCaller(SidA, PidA);

        // null list, no owner: display-only sync still allowed by pid.
        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("update", Pid: PidA, RotationDegrees: 90), caller, 0, null, null).Ok);
        // empty list, no owner: release denied.
        AssertDenied(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("release", Pid: PidA, Mode: "standby"), caller, 0, null, Array.Empty<BootRegisteredApp>()));
        // case-insensitive sid match.
        var mixed = new BootServiceCaller("s-1-5-21-user-a", PidA);
        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("release", Pid: PidA, Mode: "standby"), mixed, 0, null, OneRegistered()).Ok);
    }

    // EDGE 10: every request BootServiceClient sends today passes for its own registered user.
    [Fact]
    public void CurrentClientRequests_AllAllowedForOwnUser()
    {
        var caller = new BootServiceCaller(SidA, PidA);
        var registered = OneRegistered();

        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("status"), caller, 0, null, registered).Ok);

        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("claim", Pid: PidA, UserSid: SidA, AppPath: AppPath), caller, 0, null, registered).Ok);

        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("release", Pid: PidA, Mode: "standby"), caller, 0, null, registered).Ok);

        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("update", Pid: PidA, RotationDegrees: 90, Brightness: 80, Language: "cs", Use12Hour: false),
            caller, 0, null, registered).Ok);

        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("update", Pid: PidA, UserSid: SidA, AppPath: AppPath,
                RotationDegrees: 90, Brightness: 80, Language: "cs", Use12Hour: false, AutostartEnabled: true),
            caller, 0, null, registered).Ok);

        Assert.True(BootServiceAuthorization.AuthorizeRequest(
            new BootServiceRequest("update", Pid: PidA, UserSid: SidA, AutostartEnabled: false),
            caller, 0, null, registered).Ok);
    }
}
