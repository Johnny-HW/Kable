namespace Kable.Eda.Tests.E134;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Kable.Eda.E132;
using Kable.Eda.E134;
using Microsoft.Extensions.Time.Testing;
using Xunit;

public sealed class E134DataCollectionManagerTests
{
    [Theory]
    [InlineData("missing-session", E134StatusCode.Unauthorized)]
    [InlineData("readonly-session", E134StatusCode.Unauthorized)]
    [InlineData("expired-session", E134StatusCode.SessionExpired)]
    public async Task ControlOperations_UnauthorizedOrExpiredSession_RejectsCleanly(
        string sessionKind,
        E134StatusCode expectedStatus)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        (E132SessionManager sessions, E134DataCollectionManager dcp) = CreateManagers(time);
        await using (dcp)
        {
            string roId = sessions.EstablishSession(new E132EstablishRequest("ro", "p-ro", E132Role.ReadOnly)).Session!.SessionId;
            string expId = sessions.EstablishSession(
                new E132EstablishRequest("dc", "p-dc", E132Role.DataCollection, TimeSpan.FromMinutes(1)))
                .Session!.SessionId;
            time.Advance(TimeSpan.FromMinutes(2));

            string sessionId = sessionKind switch
            {
                "readonly-session" => roId,
                "expired-session" => expId,
                _ => "non-existent"
            };

            var plan = new E134DataCollectionPlan("DCP-1", "PlanOne", EventRequests: [new E134EventRequest("5101")]);
            E134PlanResult def = dcp.DefinePlan(sessionId, plan);
            E134PlanResult act = await dcp.ActivatePlanAsync(sessionId, "DCP-1");
            E134PlanResult deact = await dcp.DeactivatePlanAsync(sessionId, "DCP-1");
            E134PlanResult del = await dcp.DeletePlanAsync(sessionId, "DCP-1");

            Assert.False(def.Succeeded);
            Assert.Equal(expectedStatus, def.StatusCode);
            Assert.Equal(expectedStatus, act.StatusCode);
            Assert.Equal(expectedStatus, deact.StatusCode);
            Assert.Equal(expectedStatus, del.StatusCode);

            if (sessionKind != "readonly-session")
            {
                _ = Assert.Throws<E134UnauthorizedException>(() => dcp.GetPlans(sessionId));
                _ = Assert.Throws<E134UnauthorizedException>(() => dcp.SubscribeReportsAsync(sessionId));
            }
        }
    }

    [Theory]
    [InlineData(1, 3, 3, 3)]
    [InlineData(2, 5, 5, 3)]
    [InlineData(2, 0, 4, 2)]
    public async Task TraceRequest_PeriodicSampling_HonorsGroupSizeAndTotalSamples(
        int reportGroupSize,
        int totalSamples,
        int ticksToAdvance,
        int expectedReports)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        int counter = 0;
        (E132SessionManager sessions, E134DataCollectionManager dcp) = CreateManagers(
            time,
            id => new E134ParameterSample(id, (++counter).ToString(CultureInfo.InvariantCulture), "U4"));

        await using (dcp)
        {
            string dcId = sessions.EstablishSession(new E132EstablishRequest("dc", "p-dc", E132Role.DataCollection)).Session!.SessionId;
            string roId = sessions.EstablishSession(new E132EstablishRequest("ro", "p-ro", E132Role.ReadOnly)).Session!.SessionId;

            var plan = new E134DataCollectionPlan(
                "TRACE-1",
                "ChamberTrace",
                TraceRequests: [new E134TraceRequest("TR-1", ["3101"], TimeSpan.FromSeconds(1), reportGroupSize, totalSamples)]);

            Assert.True(dcp.DefinePlan(dcId, plan).Succeeded);
            Assert.True((await dcp.ActivatePlanAsync(dcId, "TRACE-1")).Succeeded);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            List<E134DataCollectionReport> received = [];
            IAsyncEnumerator<E134DataCollectionReport> reader = dcp.SubscribeReportsAsync(roId, "TRACE-1", cts.Token).GetAsyncEnumerator(cts.Token);
            try
            {
                for (int t = 0; t < ticksToAdvance; t++)
                {
                    time.Advance(TimeSpan.FromSeconds(1));
                }

                // Extra advance when totalSamples > 0 should not emit extra samples beyond totalSamples
                if (totalSamples > 0)
                {
                    time.Advance(TimeSpan.FromSeconds(3));
                }

                for (int r = 0; r < expectedReports; r++)
                {
                    Assert.True(await reader.MoveNextAsync());
                    received.Add(reader.Current);
                }

                // Deactivate and ensure no stray timer fires afterwards
                Assert.True((await dcp.DeactivatePlanAsync(dcId, "TRACE-1")).Succeeded);
                int countBefore = counter;
                time.Advance(TimeSpan.FromSeconds(5));
                Assert.Equal(countBefore, counter);
            }
            finally
            {
                await reader.DisposeAsync();
            }

            Assert.Equal(expectedReports, received.Count);
            Assert.All(received, r => Assert.Equal(E134ReportKind.Trace, r.Kind));
            int totalCollected = 0;
            for (int i = 0; i < received.Count; i++)
            {
                totalCollected += received[i].TraceSamples!.Count;
            }

            Assert.Equal(ticksToAdvance, totalCollected);
        }
    }

    [Fact]
    public async Task EventAndExceptionRequests_LifecycleAndStreaming_DeliversFilteredReports()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        (E132SessionManager sessions, E134DataCollectionManager dcp) = CreateManagers(
            time,
            id => new E134ParameterSample(id, $"val-{id}", "Ascii"));

        await using (dcp)
        {
            string dcId = sessions.EstablishSession(new E132EstablishRequest("dc", "p-dc", E132Role.DataCollection)).Session!.SessionId;
            var plan = new E134DataCollectionPlan(
                "EV-EX-1",
                "EventsAndAlarms",
                EventRequests: [new E134EventRequest("5101", ["3101"])],
                ExceptionRequests: [new E134ExceptionRequest("9001", IncludeCleared: false)]);

            Assert.True(dcp.DefinePlan(dcId, plan).Succeeded);
            Assert.True((await dcp.ActivatePlanAsync(dcId, "EV-EX-1")).Succeeded);
            Assert.NotNull(dcp.GetPlan(dcId, "EV-EX-1"));

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await using IAsyncEnumerator<E134DataCollectionReport> reader = dcp.SubscribeReportsAsync(dcId, ct: cts.Token).GetAsyncEnumerator(cts.Token);

            await dcp.PublishEventAsync("5101", ct: cts.Token);
            await dcp.PublishEventAsync("9999", ct: cts.Token); // unmatched event
            await dcp.PublishExceptionAsync("9001", "VacuumFault", 2, isActive: true, cts.Token);
            await dcp.PublishExceptionAsync("9001", "VacuumFault", 2, isActive: false, cts.Token); // IncludeCleared=false

            Assert.True(await reader.MoveNextAsync());
            Assert.Equal(E134ReportKind.Event, reader.Current.Kind);
            Assert.Equal("5101", reader.Current.SourceId);
            Assert.Equal("val-3101", reader.Current.EventParameters![0].Value);

            Assert.True(await reader.MoveNextAsync());
            Assert.Equal(E134ReportKind.Exception, reader.Current.Kind);
            Assert.Equal("9001", reader.Current.SourceId);
            Assert.True(reader.Current.IsExceptionActive);

            Assert.True((await dcp.DeletePlanAsync(dcId, "EV-EX-1")).Succeeded);
            Assert.Empty(dcp.GetPlans(dcId));
        }
    }

    private static (E132SessionManager Sessions, E134DataCollectionManager Dcp) CreateManagers(
        FakeTimeProvider time,
        Func<string, E134ParameterSample?>? sampler = null)
    {
        var e132 = new E132Options { TimeProvider = time };
        e132.AllowedClients.Add(new E132ClientEntry("ro", "p-ro", E132Role.ReadOnly));
        e132.AllowedClients.Add(new E132ClientEntry("dc", "p-dc", E132Role.DataCollection));
        var sessions = new E132SessionManager(e132, time);
        var dcp = new E134DataCollectionManager(sessions, sampler, new E134Options { TimeProvider = time });
        return (sessions, dcp);
    }
}
