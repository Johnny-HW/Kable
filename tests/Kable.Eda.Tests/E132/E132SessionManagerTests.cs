namespace Kable.Eda.Tests.E132;

using System;
using Kable.Eda.E132;
using Microsoft.Extensions.Time.Testing;
using Xunit;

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
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        E132SessionManager mgr = CreateManager(time);

        E132SessionResult result = mgr.EstablishSession(new E132EstablishRequest(
            clientId,
            credential,
            requestedRole,
            TimeSpan.FromMinutes(leaseMinutes)));

        Assert.Equal(expectedSuccess, result.Succeeded);
        Assert.Equal(expectedReason, result.RejectReason);
        if (expectedSuccess)
        {
            Assert.NotNull(result.Session);
            Assert.Equal(requestedRole, result.Session.Role);
        }
        else
        {
            Assert.Null(result.Session);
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
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        E132SessionManager mgr = CreateManager(time);
        E132SessionResult est = mgr.EstablishSession(new E132EstablishRequest("client-admin", "secret-admin", sessionRole));
        Assert.True(est.Succeeded);

        bool authorized = mgr.TryAuthorize(est.Session!.SessionId, requiredRole, out E132Session? session, out E132RejectReason reason);

        Assert.Equal(expectedAuthorized, authorized);
        Assert.Equal(expectedReason, reason);
        Assert.Equal(expectedAuthorized, session is not null);
    }

    [Theory]
    [InlineData(9, true)]
    [InlineData(10, false)]
    [InlineData(15, false)]
    public void LeaseExpiry_DrivenByTimeProvider_ExpiresAtDeadline(int advanceMinutes, bool expectedActive)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        E132SessionManager mgr = CreateManager(time);
        E132SessionResult est = mgr.EstablishSession(new E132EstablishRequest(
            "client-dc",
            "secret-dc",
            E132Role.DataCollection,
            TimeSpan.FromMinutes(10)));
        string sessionId = est.Session!.SessionId;

        time.Advance(TimeSpan.FromMinutes(advanceMinutes));

        bool ok = mgr.TryAuthorize(sessionId, E132Role.ReadOnly, out _, out E132RejectReason reason);
        Assert.Equal(expectedActive, ok);
        Assert.Equal(expectedActive ? E132RejectReason.None : E132RejectReason.SessionExpired, reason);
    }

    [Fact]
    public void RenewLease_And_MaxConcurrentSessions_EnforcesQuotasAndCleanup()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        E132SessionManager mgr = CreateManager(time, maxSessions: 2);

        E132SessionResult s1 = mgr.EstablishSession(new E132EstablishRequest("client-dc", "secret-dc", E132Role.DataCollection, TimeSpan.FromMinutes(5)));
        E132SessionResult s2 = mgr.EstablishSession(new E132EstablishRequest("client-ro", "secret-ro", E132Role.ReadOnly, TimeSpan.FromMinutes(10)));
        Assert.True(s1.Succeeded && s2.Succeeded);

        E132SessionResult s3 = mgr.EstablishSession(new E132EstablishRequest("client-admin", "secret-admin", E132Role.Admin));
        Assert.False(s3.Succeeded);
        Assert.Equal(E132RejectReason.MaxSessionsReached, s3.RejectReason);

        time.Advance(TimeSpan.FromMinutes(3));
        E132SessionResult renewed = mgr.RenewLease(s1.Session!.SessionId, TimeSpan.FromMinutes(10));
        Assert.True(renewed.Succeeded);

        time.Advance(TimeSpan.FromMinutes(8)); // t=11: s2 expired at t=10, s1 still valid until t=13
        E132SessionResult s3AfterExpiry = mgr.EstablishSession(new E132EstablishRequest("client-admin", "secret-admin", E132Role.Admin));
        Assert.True(s3AfterExpiry.Succeeded);

        Assert.True(mgr.TerminateSession(s1.Session.SessionId));
        Assert.False(mgr.TerminateSession(s1.Session.SessionId));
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
