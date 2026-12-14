namespace Kable.Eda.Tests.E132;

using System;
using Common.Testing.Time;
using Common.Testing.Traits;
using Kable.Eda.E132;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class E132SessionManagerTests
{
    [Theory]
    [InlineData("client-ro", "secret-ro", E132Role.ReadOnly, 5, true, E132RejectReason.None)]
    [InlineData("client-dc", "secret-dc", E132Role.DataCollection, 10, true, E132RejectReason.None)]
    [InlineData("client-admin", "secret-admin", E132Role.Admin, 15, true, E132RejectReason.None)]
    [InlineData("unknown", "any", E132Role.ReadOnly, 5, false, E132RejectReason.UnknownClient)]
    [InlineData("client-disabled", "secret-dis", E132Role.ReadOnly, 5, false, E132RejectReason.ClientDisabled)]
    [InlineData("client-dc", "wrong-secret", E132Role.ReadOnly, 5, false, E132RejectReason.InvalidCredential)]
    [InlineData("client-ro", "secret-ro", E132Role.DataCollection, 5, false, E132RejectReason.InsufficientRole)]
    [InlineData("client-dc", "secret-dc", E132Role.Admin, 5, false, E132RejectReason.InsufficientRole)]
    [InlineData("client-admin", "secret-admin", E132Role.Admin, 0, false, E132RejectReason.InvalidLeaseDuration)]
    [InlineData("client-admin", "secret-admin", E132Role.Admin, 120, false, E132RejectReason.InvalidLeaseDuration)]
    public void EstablishSession_WhitelistAndRoleMatrix_ReturnsExpectedResult(
        string clientId,
        string credential,
        E132Role requestedRole,
        int leaseMinutes,
        bool expectedSuccess,
        E132RejectReason expectedReason)
    {
        var time = TestClock.Create();
        E132SessionManager mgr = CreateManager(time);

        E132SessionResult result = mgr.EstablishSession(new E132EstablishRequest(
            clientId,
            credential,
            requestedRole,
            TimeSpan.FromMinutes(leaseMinutes)));

        result.Succeeded.ShouldBe(expectedSuccess);
        result.RejectReason.ShouldBe(expectedReason);
        if (expectedSuccess)
        {
            result.Session.ShouldNotBeNull();
            result.Session.Role.ShouldBe(requestedRole);
        }
        else
        {
            result.Session.ShouldBeNull();
        }
    }

    [Theory]
    [InlineData(E132Role.ReadOnly, E132Role.ReadOnly, true, E132RejectReason.None)]
    [InlineData(E132Role.ReadOnly, E132Role.DataCollection, false, E132RejectReason.InsufficientRole)]
    [InlineData(E132Role.ReadOnly, E132Role.Admin, false, E132RejectReason.InsufficientRole)]
    [InlineData(E132Role.DataCollection, E132Role.ReadOnly, true, E132RejectReason.None)]
    [InlineData(E132Role.DataCollection, E132Role.DataCollection, true, E132RejectReason.None)]
    [InlineData(E132Role.DataCollection, E132Role.Admin, false, E132RejectReason.InsufficientRole)]
    [InlineData(E132Role.Admin, E132Role.ReadOnly, true, E132RejectReason.None)]
    [InlineData(E132Role.Admin, E132Role.DataCollection, true, E132RejectReason.None)]
    [InlineData(E132Role.Admin, E132Role.Admin, true, E132RejectReason.None)]
    public void TryAuthorize_RoleHierarchyMatrix_EnforcesAcl(
        E132Role sessionRole,
        E132Role requiredRole,
        bool expectedAuthorized,
        E132RejectReason expectedReason)
    {
        var time = TestClock.Create();
        E132SessionManager mgr = CreateManager(time);
        E132SessionResult est = mgr.EstablishSession(new E132EstablishRequest("client-admin", "secret-admin", sessionRole));
        est.Succeeded.ShouldBeTrue();

        bool authorized = mgr.TryAuthorize(est.Session!.SessionId, requiredRole, out E132Session? session, out E132RejectReason reason);

        authorized.ShouldBe(expectedAuthorized);
        reason.ShouldBe(expectedReason);
        (session is not null).ShouldBe(expectedAuthorized);
    }

    [Theory]
    [InlineData(9, true)]
    [InlineData(10, false)]
    [InlineData(15, false)]
    public void LeaseExpiry_DrivenByTimeProvider_ExpiresAtDeadline(int advanceMinutes, bool expectedActive)
    {
        var time = TestClock.Create();
        E132SessionManager mgr = CreateManager(time);
        E132SessionResult est = mgr.EstablishSession(new E132EstablishRequest(
            "client-dc",
            "secret-dc",
            E132Role.DataCollection,
            TimeSpan.FromMinutes(10)));
        string sessionId = est.Session!.SessionId;

        time.Advance(TimeSpan.FromMinutes(advanceMinutes));

        bool ok = mgr.TryAuthorize(sessionId, E132Role.ReadOnly, out _, out E132RejectReason reason);
        ok.ShouldBe(expectedActive);
        reason.ShouldBe(expectedActive ? E132RejectReason.None : E132RejectReason.SessionExpired);
    }

    [Fact]
    public void RenewLease_And_MaxConcurrentSessions_EnforcesQuotasAndCleanup()
    {
        var time = TestClock.Create();
        E132SessionManager mgr = CreateManager(time, maxSessions: 2);

        E132SessionResult s1 = mgr.EstablishSession(new E132EstablishRequest("client-dc", "secret-dc", E132Role.DataCollection, TimeSpan.FromMinutes(5)));
        E132SessionResult s2 = mgr.EstablishSession(new E132EstablishRequest("client-ro", "secret-ro", E132Role.ReadOnly, TimeSpan.FromMinutes(10)));
        (s1.Succeeded && s2.Succeeded).ShouldBeTrue();

        E132SessionResult s3 = mgr.EstablishSession(new E132EstablishRequest("client-admin", "secret-admin", E132Role.Admin));
        s3.Succeeded.ShouldBeFalse();
        s3.RejectReason.ShouldBe(E132RejectReason.MaxSessionsReached);

        time.Advance(TimeSpan.FromMinutes(3));
        E132SessionResult renewed = mgr.RenewLease(s1.Session!.SessionId, TimeSpan.FromMinutes(10));
        renewed.Succeeded.ShouldBeTrue();

        time.Advance(TimeSpan.FromMinutes(8)); // t=11: s2 expired at t=10, s1 still valid until t=13
        E132SessionResult s3AfterExpiry = mgr.EstablishSession(new E132EstablishRequest("client-admin", "secret-admin", E132Role.Admin));
        s3AfterExpiry.Succeeded.ShouldBeTrue();

        mgr.TerminateSession(s1.Session.SessionId).ShouldBeTrue();
        mgr.TerminateSession(s1.Session.SessionId).ShouldBeFalse();
    }

    private static E132SessionManager CreateManager(FakeTimeProvider time, int maxSessions = 8)
    {
        var options = new E132Options
        {
            MaxConcurrentSessions = maxSessions,
            DefaultLeaseDuration = TimeSpan.FromMinutes(15),
            MaxLeaseDuration = TimeSpan.FromMinutes(60),
            TimeProvider = time
        };
        options.AllowedClients.Add(new E132ClientEntry("client-ro", "secret-ro", E132Role.ReadOnly));
        options.AllowedClients.Add(new E132ClientEntry("client-dc", "secret-dc", E132Role.DataCollection));
        options.AllowedClients.Add(new E132ClientEntry("client-admin", "secret-admin", E132Role.Admin));
        options.AllowedClients.Add(new E132ClientEntry("client-disabled", "secret-dis", E132Role.Admin, Enabled: false));
        return new E132SessionManager(options, time);
    }
}
