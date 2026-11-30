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
        Assert.Equal(Failure.Forbidden, (await svc.NoAnswerAsync(Team, "dc-2")).Error);      // 30 Nov: take it first
        await svc.AssignAsync(Team, "dc-1", Team.UserId, null);
        await svc.AssignAsync(Team, "dc-2", Team.UserId, null);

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

    private static readonly DateTimeOffset Thu = new(2026, 11, 26, 8, 0, 0, TimeSpan.Zero);

    private static async Task<(CloseLoopService Svc, InMemorySettingsStore Settings, PgCloseLoopStore Store, InMemoryAuditStore Audit)> Setup(FakeClock clock)
    {
        var users = new InMemoryUserStore();
        await users.AddAsync(new PortalUser("u-cxmgr", "cx.manager@psi.sample", "CX manager", Cxmgr, null, null, UserStatus.Active, Thu, Thu, null, null, false));
        await users.AddAsync(new PortalUser("u-cxteam", "cx.team@psi.sample", "Muhannad", Cxteam, null, null, UserStatus.Active, Thu, Thu, null, null, false));
        await users.AddAsync(new PortalUser("u-cxteam2", "cx.team2@psi.sample", "Rana", Cxteam, null, null, UserStatus.Active, Thu, Thu, null, null, false));
        await users.AddAsync(new PortalUser("u-gone", "gone@psi.sample", "Left", Cxteam, null, null, UserStatus.Disabled, Thu, Thu, null, null, false));
        var settings = new InMemorySettingsStore();
        var store = new PgCloseLoopStore(new InMemoryDocs());
        var auditStore = new InMemoryAuditStore();
        var svc = new CloseLoopService(store, new DefaultRules(), new NoCloseLoopDncr(), new AuditService(auditStore, clock), clock, users, settings);
        await svc.ImportAsync(Cx, JsonSerializer.Deserialize<List<CloseLoopItem>>(Rows, PsiJson.Create())!);
        return (svc, settings, store, auditStore);
    }

    [Fact]
    public async Task Only_the_person_given_the_row_makes_the_call()
    {
        var clock = new FakeClock(Thu);
        var (svc, _, _, _) = await Setup(clock);
        var rana = new Actor("u-cxteam2", "cx.team2@psi.sample", Cxteam);

        Assert.Equal(Failure.Forbidden, (await svc.AssignAsync(Team, "dc-1", "u-cxteam2", null)).Error);   // a team member takes for themselves only
        var given = (await svc.AssignAsync(Cx, "dc-1", "u-cxteam", "Prefers Arabic")).Value!;
        Assert.Equal(("u-cxteam", "u-cxmgr", "Prefers Arabic"), (given.Assignment!.UserId, given.Assignment.ByUserId, given.Assignment.Note));
        Assert.Equal(Failure.Conflict, (await svc.AssignAsync(rana, "dc-1", "u-cxteam2", null)).Error);   // someone else has it
        Assert.Equal(Failure.Forbidden, (await svc.NoAnswerAsync(rana, "dc-1")).Error);
        Assert.Equal(Failure.Forbidden, (await svc.InterviewAsync(Cx, "dc-1", "slow_or_no_reply", "reached", null, null)).Error); // the manager does not call
        Assert.Equal(Failure.Invalid, (await svc.AskAgainAsync(Cx, "dc-1", null)).Error);                  // not after an answer-less call yet

        var na = (await svc.NoAnswerAsync(Team, "dc-1")).Value!;
        var asked = (await svc.AskAgainAsync(Cx, "dc-1", "Try after 4pm")).Value!;
        Assert.True(asked.Assignment!.AskedAgain);
        var inbox = await new CloseLoopInboxSource(new FakeStoreOf(asked)).ItemsAsync(Team, clock.UtcNow);
        Assert.Contains("asked you to call again", inbox.Single().Text.En);
        Assert.Empty(await new CloseLoopInboxSource(new FakeStoreOf(asked)).ItemsAsync(rana, clock.UtcNow)); // not hers
        var again = (await svc.NoAnswerAsync(Team, "dc-1")).Value!;
        Assert.False(again.Assignment!.AskedAgain);                                                          // cleared by the next attempt

        Assert.Equal(Failure.Invalid, (await svc.AssignAsync(Cx, "dc-2", "u-gone", null)).Error);           // left
        Assert.Equal(Failure.Invalid, (await svc.AssignAsync(Cx, "dc-2", "u-cxmgr", null)).Error);          // not a CX team member
        var back = (await svc.UnassignAsync(Cx, "dc-1")).Value!;
        Assert.Null(back.Assignment);
        Assert.Equal(Failure.Forbidden, (await svc.UnassignAsync(Team, "dc-1")).Error);
        _ = na;
    }

    [Fact]
    public async Task Nobody_on_leave_gets_rows_and_the_manager_moves_theirs()
    {
        var clock = new FakeClock(Thu);
        var (svc, settings, _, audit) = await Setup(clock);
        await svc.AssignAsync(Cx, "dc-1", "u-cxteam", null);
        await svc.AssignAsync(Cx, "dc-2", "u-cxteam", null);
        var sets = new SettingsService(settings, new AuditService(audit, clock), clock, [new CxAwayValidator()]);
        Assert.Equal(Failure.Invalid, (await sets.PutAsync(Cx, SettingKeys.CxAway, JsonDocument.Parse("""{"u-cxteam":{"from":"2026-11-26","to":"2026-11-20"}}""").RootElement, 0, null)).Error);
        Assert.Equal(Failure.Forbidden, (await sets.PutAsync(Team, SettingKeys.CxAway, JsonDocument.Parse("""{}""").RootElement, 0, null)).Error);
        Assert.True((await sets.PutAsync(Cx, SettingKeys.CxAway, JsonDocument.Parse("""{"u-cxteam":{"from":"2026-11-25","to":"2026-11-30","byUserId":"u-cxmgr"}}""").RootElement, 0, null)).IsOk);

        var refused = await svc.AssignAsync(Cx, "dc-1", "u-cxteam", null);
        Assert.True(refused.IsOk);                                                                           // already theirs: nothing changes
        Assert.Equal(Failure.Invalid, (await svc.MoveAsync(Cx, ["dc-1", "dc-2"], ["u-cxteam"], "leave")).Error); // on leave today
        Assert.Equal(Failure.Forbidden, (await svc.MoveAsync(Team, ["dc-1"], ["u-cxteam2"], "leave")).Error);
        var moved = (await svc.MoveAsync(Cx, ["dc-1", "dc-2"], ["u-cxteam2"], "leave")).Value!;
        Assert.Equal(2, moved.Moved);
        Assert.All(moved.Rows, r => Assert.Equal(("u-cxteam2", "u-cxteam", "leave"), (r.Assignment!.UserId, r.Assignment.MovedFrom, r.Assignment.MovedReason)));
        var lines = (await audit.QueryAsync(new AuditQuery(Take: 100))).Items;
        Assert.Contains(lines, l => l.Detail.En.Contains("moved 2 rows to Rana (leave)"));

        clock.Advance(TimeSpan.FromDays(5));                                                                 // back from leave on 1 Dec
        Assert.True((await svc.AssignAsync(Cx, "dc-1", "u-cxteam", null)).IsOk);
    }

    private sealed class FakeStoreOf(params CloseLoopItem[] rows) : ICloseLoopStore
    {
        public Task<IReadOnlyList<CloseLoopItem>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CloseLoopItem>>(rows);
        public Task<CloseLoopItem?> GetAsync(string id, CancellationToken ct = default) => Task.FromResult(rows.FirstOrDefault(r => r.Id == id));
        public Task<bool> TryReplaceAsync(CloseLoopItem next, int expectedRev, CancellationToken ct = default) => Task.FromResult(false);
        public Task<int> ImportAsync(IReadOnlyList<CloseLoopItem> items, CancellationToken ct = default) => Task.FromResult(0);
    }

    [Fact]
    public async Task The_interview_and_the_re_survey_are_written_on_the_person_timeline_by_the_server()
    {
        var clock = new FakeClock(Thu);
        var cols = new InMemoryCollectionStore();
        await cols.TrySaveAsync(new CollectionDoc("persons", JsonDocument.Parse("""[{"id":"p-1","language":"ar"}]""").RootElement, 1, Thu, "seed"), 0);
        await cols.TrySaveAsync(new CollectionDoc("interactions", JsonDocument.Parse("""[{"id":"i-1","personKey":"p-1"}]""").RootElement, 1, Thu, "seed"), 0);
        var store = new PgCloseLoopStore(new InMemoryDocs());
        var svc = new CloseLoopService(store, new DefaultRules(), new NoCloseLoopDncr(), new AuditService(new InMemoryAuditStore(), clock), clock,
            timeline: new CollectionCloseLoopTimeline(cols, clock));
        await svc.ImportAsync(Cx, JsonSerializer.Deserialize<List<CloseLoopItem>>(Rows, PsiJson.Create())!);
        await svc.AssignAsync(Team, "dc-1", Team.UserId, null);
        await svc.InterviewAsync(Team, "dc-1", "promise_not_kept", "reached", null, "2026-12-08");
        clock.Advance(TimeSpan.FromDays(10));
        await svc.ResurveyAsync(Team, "dc-1", 9);

        var doc = (await cols.GetAsync("interactions"))!;
        Assert.Equal(3, doc.Version);
        var rows = doc.Value.EnumerateArray().ToList();
        Assert.Equal(3, rows.Count);                                                        // the line already there is kept
        var call = rows[1];
        Assert.Equal(("p-1", "call", "outbound", "ar", "dub"), (call.GetProperty("personKey").GetString(), call.GetProperty("channel").GetString(),
            call.GetProperty("direction").GetString(), call.GetProperty("language").GetString(), call.GetProperty("envId").GetString()));
        Assert.Equal("Promise not kept · Reached", call.GetProperty("outcome").GetString());
        Assert.Equal(("survey", 9, "3 → 9"), (rows[2].GetProperty("channel").GetString(), rows[2].GetProperty("score").GetInt32(), rows[2].GetProperty("outcome").GetString()));
    }

    [Fact]
    public async Task My_inbox_a_team_member_sees_their_rows_and_the_manager_the_unassigned_ones_with_an_alert()
    {
        var clock = new FakeClock(Thu);
        var (svc, _, store, _) = await Setup(clock);
        var source = new CloseLoopInboxSource(store);
        Assert.Empty(await source.ItemsAsync(Team, clock.UtcNow));                              // nothing is given to Abeer yet
        var mgr = await source.ItemsAsync(Cx, clock.UtcNow);
        Assert.Equal(["call:dc-1", "call:dc-2", "calls-unassigned:2026-11-26"], mgr.Select(i => i.Id).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        Assert.Equal("You have 2 close-the-loop calls not given to anyone", mgr[0].Text.En);
        Assert.True(mgr[0].Critical);                                                           // one of them is critical

        await svc.AssignAsync(Cx, "dc-2", "u-cxteam", null);
        Assert.Equal("call:dc-2", (await source.ItemsAsync(Team, clock.UtcNow)).Single().Id);
        mgr = await source.ItemsAsync(Cx, clock.UtcNow);
        Assert.Equal(["calls-unassigned:2026-11-26", "call:dc-1"], mgr.Select(i => i.Id).ToArray());
        Assert.Equal("You have 1 close-the-loop call not given to anyone", mgr[0].Text.En);

        await svc.AssignAsync(Cx, "dc-1", "u-cxteam2", null);
        Assert.Empty(await source.ItemsAsync(Cx, clock.UtcNow));                                // all given: no alert
    }
}
