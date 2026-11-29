using System.Text.Json;
using PsiCx.Application;
using PsiCx.Domain;
using PsiCx.Infrastructure;
using PsiCx.Infrastructure.Postgres;
using static PsiCx.Domain.RoleId;

namespace PsiCx.Tests;

/// <summary>29 Nov: the close-the-loop call list on the server.</summary>
public class CloseLoopTests
{
    private static readonly Actor Cx = new("u-cxmgr", "cx.manager@psi.sample", Cxmgr);
    private static readonly Actor Team = new("u-cxteam", "cx.team@psi.sample", Cxteam);
    private static readonly Actor Dubai = new("u-env", "env@psi.sample", Envmgmt, EnvId.Dub);

    private const string Rows = """
    [{"id":"dc-1","personId":"p-1","product":"re","environment":"Dubai","envId":"dub","severity":"medium","firstScore":3,"channel":"human","attempts":0,"status":"to_do","dueOn":"2026-12-01","incidentAt":"2026-11-20T08:00:00Z","instrument":"nps"},
     {"id":"dc-2","personId":"p-2","product":"re","environment":"Abu Dhabi","envId":"auh","severity":"critical","firstScore":1,"channel":"human","attempts":0,"status":"to_do","dueOn":"2026-12-01"}]
    """;

    [Fact]
    public async Task Interview_no_answer_and_resurvey_on_the_server()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 11, 26, 8, 0, 0, TimeSpan.Zero)); // Thursday, 12:00 Gulf
        var store = new PgCloseLoopStore(new InMemoryDocs());
        var svc = new CloseLoopService(store, new DefaultRules(), new NoCloseLoopDncr(), new AuditService(new InMemoryAuditStore(), clock), clock);
        var items = JsonSerializer.Deserialize<List<CloseLoopItem>>(Rows, PsiJson.Create())!;
        Assert.Equal(Failure.Forbidden, (await svc.ImportAsync(Team, items)).Error);
        Assert.Equal(2, (await svc.ImportAsync(Cx, items)).Value);
        Assert.Single((await svc.ListAsync(Dubai, null)).Value!);              // own environment only
        Assert.Equal(Failure.Forbidden, (await svc.NoAnswerAsync(Dubai, "dc-1")).Error);

        var na = (await svc.NoAnswerAsync(Team, "dc-2")).Value!;
        Assert.Equal((1, CallStatus.NoAnswer, "2026-11-27"), (na.Attempts, na.Status, na.NextAttemptOn));
        await svc.NoAnswerAsync(Team, "dc-2");
        var third = (await svc.NoAnswerAsync(Team, "dc-2")).Value!;
        Assert.Equal((3, CallStatus.NeedsHuman), (third.Attempts, third.Status));

        Assert.Equal(Failure.Invalid, (await svc.InterviewAsync(Team, "dc-1", "slow_or_no_reply", "maybe", null, null)).Error);
        var done = (await svc.InterviewAsync(Team, "dc-1", "slow_or_no_reply", "reached", "Waited 3 weeks", "2026-12-08")).Value!;
        Assert.Equal((CallStatus.Done, 1), (done.Status, done.Attempts));
        Assert.Equal(Failure.Conflict, (await svc.NoAnswerAsync(Team, "dc-1")).Error);

        Assert.Equal(Failure.Invalid, (await svc.ResurveyAsync(Team, "dc-1", 11)).Error);
        clock.Advance(TimeSpan.FromDays(12));
        var rs = (await svc.ResurveyAsync(Team, "dc-1", 8)).Value!;
        Assert.NotNull(rs.RecoveredAt);                                         // a passive inside the window: provisional recovery
        Assert.Equal("too_early", Recovery.Status(rs, clock.UtcNow).Status);
        Assert.Equal("recovered", Recovery.Status(rs, clock.UtcNow.AddDays(60)).Status);

        var inbox = await new CloseLoopInboxSource(store).ItemsAsync(Team, clock.UtcNow);
        Assert.Equal("call:dc-2", inbox.Single().Id);                            // the done row is gone; the open one needs a human
        Assert.Equal(2, inbox.Single().Priority);
    }
}
