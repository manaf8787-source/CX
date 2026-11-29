using System.Text.Json;
using PsiCx.Application;
using PsiCx.Domain;
using PsiCx.Infrastructure;
using PsiCx.Infrastructure.Postgres;
using static PsiCx.Domain.RoleId;

namespace PsiCx.Tests;

/// <summary>29 Nov: the mystery shopper case workflow on the server, as the screen walked it (CX manager → owner → HR officer / L&amp;D → CX manager).</summary>
public class ShopperCaseTests
{
    private static readonly Actor Cx = new("u-cxmgr", "cx.manager@psi.sample", Cxmgr);
    private static readonly Actor Dubai = new("u-env-dub", "env.dub@psi.sample", Envmgmt, EnvId.Dub);
    private static readonly Actor AbuDhabi = new("u-env-auh", "env.auh@psi.sample", Envmgmt, EnvId.Auh);
    private static readonly Actor HrOfficer = new("u-hrofficer", "hr.officer@psi.sample", Hrofficer);
    private static readonly Actor Ld = new("u-ld", "ld@psi.sample", RoleId.Ld);
    private static readonly JsonSerializerOptions Json = PsiJson.Create();

    /// <summary>A case as the screens keep it (same JSON as src/data/shopperSample.ts).</summary>
    private const string SampleJson = """
    {"id":"sc-405","severity":"critical","assignmentId":"msa-12","product":"re","environment":"Dubai","envId":"dub",
     "openedAt":"2026-11-20T08:00:00.000Z","respondDueAt":"2026-11-21T08:00:00.000Z","resolveDueAt":"2026-11-25T08:00:00.000Z",
     "status":"open","category":"greeting","visitScorePct":58,"ownerTitle":"Environment manager","isConductIssue":false,
     "proposedActions":[
       {"n":1,"text":{"en":"Refer to HR for a conduct review","ar":"إحالة"},"decision":"pending","kind":"hr","why":{"en":"Rude","ar":"فظ"}},
       {"n":2,"text":{"en":"Greeting refresher","ar":"تدريب"},"decision":"pending","kind":"training"},
       {"n":3,"text":{"en":"Fix the queue screen","ar":"إصلاح"},"decision":"pending","kind":"facility"}],
     "visit":{"date":"2026-11-19","where":{"en":"Marina","ar":"مارينا"},"channel":{"en":"Walk-in","ar":"زيارة"},"staff":{"en":"Agent A-12","ar":"A-12"},
       "scenario":{"en":"Buyer","ar":"مشتر"},"shopperNote":{"en":"Ignored","ar":"تجاهل"},
       "items":[{"label":{"en":"Greets","ar":"يرحب"},"pass":false,"note":{"en":"No","ar":"لا"}}],
       "evidence":[{"kind":"recording","label":{"en":"Call","ar":"مكالمة"}},{"kind":"form","label":{"en":"Form","ar":"نموذج"}}]}}
    """;

    private sealed record Rig(ShopperCaseService Svc, IShopperCaseStore Store, InMemoryAuditStore Audit, ICollectionStore Collections);

    private static async Task<Rig> Make()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 11, 29, 9, 0, 0, TimeSpan.Zero));
        var store = new PgShopperCaseStore(new InMemoryDocs());
        var auditStore = new InMemoryAuditStore();
        var cols = new InMemoryCollectionStore();
        var svc = new ShopperCaseService(store, cols, new AuditService(auditStore, clock), clock);
        var c = JsonSerializer.Deserialize<ShopperCase>(SampleJson, Json)!;
        Assert.True((await svc.ImportAsync(Cx, [c])).IsOk);
        return new Rig(svc, store, auditStore, cols);
    }

    private static Task<ServiceResult<ShopperCase>> Decide(Rig r, Actor a, int n, ShopperDecision d, string? note = "ok", bool toHr = false, ShopperDelivery? by = null) =>
        r.Svc.DecideAsync(a, "sc-405", n, new ShopperDecide(d, note, "2026-12-05", by, toHr, "Dubai environment manager"));

    [Fact]
    public async Task The_screen_JSON_round_trips_unchanged()
    {
        var c = JsonSerializer.Deserialize<ShopperCase>(SampleJson, Json)!;
        Assert.Equal(ShopperCaseStatus.Open, c.Status);
        Assert.Equal(ShopperActionKind.Hr, c.ProposedActions[0].Kind);
        Assert.Equal(ShopperEvidenceKind.Recording, c.Visit!.Evidence[0].Kind);
        var back = JsonSerializer.Serialize(c with { Status = ShopperCaseStatus.OwnerDecision }, Json);
        Assert.Contains("\"status\":\"owner_decision\"", back);
        Assert.Contains("\"envId\":\"dub\"", back);
    }

    [Fact]
    public async Task The_owner_sees_the_case_only_after_the_CX_manager_checked_the_evidence()
    {
        var r = await Make();
        Assert.Empty((await r.Svc.ListAsync(Dubai)).Value!);
        Assert.Single((await r.Svc.ListAsync(Cx)).Value!);
        Assert.Equal(Failure.Forbidden, (await r.Svc.ReviewAsync(Dubai, "sc-405", true, "fine", null)).Error);
        Assert.Equal(Failure.Invalid, (await r.Svc.ReviewAsync(Cx, "sc-405", false, " ", null)).Error); // sent back: say what is missing
        var ok = await r.Svc.ReviewAsync(Cx, "sc-405", true, "Evidence is clear", "CX manager");
        Assert.Equal(ShopperCaseStatus.OwnerDecision, ok.Value!.Status);
        Assert.Equal(1, ok.Value.Rev);
        Assert.Single((await r.Svc.ListAsync(Dubai)).Value!);
        Assert.Empty((await r.Svc.ListAsync(AbuDhabi)).Value!); // another environment's manager
        Assert.Equal(Failure.Conflict, (await r.Svc.ReviewAsync(Cx, "sc-405", true, "again", null)).Error);
    }

    [Fact]
    public async Task An_approved_HR_referral_goes_to_the_HR_officer_who_closes_it_only_with_a_comment()
    {
        var r = await Make();
        await r.Svc.ReviewAsync(Cx, "sc-405", true, "Evidence is clear", null);
        Assert.Equal(Failure.Forbidden, (await Decide(r, AbuDhabi, 1, ShopperDecision.Confirmed)).Error);
        Assert.Equal(Failure.Invalid, (await Decide(r, Dubai, 1, ShopperDecision.Confirmed, note: "")).Error); // a comment on every decision
        var d = await Decide(r, Dubai, 1, ShopperDecision.Confirmed, "Repeated rudeness");
        var line = d.Value!.ProposedActions[0];
        Assert.Equal(ShopperHrStatus.Referred, line.Hr!.Status);
        Assert.Null(line.Hr.Escalated);
        Assert.True(d.Value.IsConductIssue);
        Assert.Equal(Failure.Conflict, (await Decide(r, Dubai, 1, ShopperDecision.Rejected, "no")).Error);

        Assert.Single((await r.Svc.ListAsync(HrOfficer)).Value!);
        Assert.Equal(Failure.Forbidden, (await r.Svc.MarkDoneAsync(Dubai, "sc-405", 1, "done", null)).Error);
        Assert.Equal(Failure.Invalid, (await r.Svc.MarkDoneAsync(HrOfficer, "sc-405", 1, "  ", null)).Error);
        var done = await r.Svc.MarkDoneAsync(HrOfficer, "sc-405", 1, "Written warning issued", "HR officer");
        Assert.Equal(ShopperHrStatus.Done, done.Value!.ProposedActions[0].Hr!.Status);
        Assert.Equal("Written warning issued", done.Value.ProposedActions[0].DoneNote);
    }

    [Fact]
    public async Task The_owner_can_escalate_any_action_to_HR_and_it_leaves_the_owner_and_LD()
    {
        var r = await Make();
        await r.Svc.ReviewAsync(Cx, "sc-405", true, "ok", null);
        var d = await Decide(r, Dubai, 2, ShopperDecision.Confirmed, "Attitude, not skills", toHr: true, by: ShopperDelivery.Ld);
        var line = d.Value!.ProposedActions[1];
        Assert.True(line.Hr!.Escalated == true);
        Assert.Null(line.DeliveredBy);
        Assert.Null(line.Ld);
        Assert.Empty((await r.Svc.ListAsync(Ld)).Value!);
    }

    [Fact]
    public async Task A_training_sent_to_LD_is_planned_then_closed_by_LD()
    {
        var r = await Make();
        await r.Svc.ReviewAsync(Cx, "sc-405", true, "ok", null);
        await Decide(r, Dubai, 2, ShopperDecision.Modified, "Two sessions", by: ShopperDelivery.Ld);
        Assert.Single((await r.Svc.ListAsync(Ld)).Value!);
        Assert.Equal(Failure.Conflict, (await r.Svc.MarkDoneAsync(Ld, "sc-405", 2, "done", null)).Error); // plan it first
        Assert.Equal(Failure.Invalid, (await r.Svc.ScheduleLdAsync(Ld, "sc-405", 2, "soon", "x", null)).Error);
        var planned = await r.Svc.ScheduleLdAsync(Ld, "sc-405", 2, "2026-12-03", "Classroom, two hours", "L&D");
        Assert.Equal(ShopperLdStatus.Scheduled, planned.Value!.ProposedActions[1].Ld!.Status);
        Assert.Equal(Failure.Forbidden, (await r.Svc.MarkDoneAsync(Dubai, "sc-405", 2, "done", null)).Error);
        var done = await r.Svc.MarkDoneAsync(Ld, "sc-405", 2, "Attended by all", null);
        Assert.Equal(ShopperLdStatus.Done, done.Value!.ProposedActions[1].Ld!.Status);
    }

    [Fact]
    public async Task The_CX_manager_closes_only_when_every_action_is_decided_and_done_and_every_step_is_audited()
    {
        var r = await Make();
        await r.Svc.ReviewAsync(Cx, "sc-405", true, "ok", null);
        await Decide(r, Dubai, 1, ShopperDecision.Confirmed, "refer");
        await Decide(r, Dubai, 2, ShopperDecision.Rejected, "not needed");
        await Decide(r, Dubai, 3, ShopperDecision.Confirmed, "screen", by: null);
        Assert.Equal(Failure.Conflict, (await r.Svc.SetStatusAsync(Cx, "sc-405", ShopperCaseStatus.Closed)).Error);
        await r.Svc.MarkDoneAsync(Dubai, "sc-405", 3, "Screen replaced", null);
        await r.Svc.MarkDoneAsync(HrOfficer, "sc-405", 1, "Warning", null);
        Assert.Equal(Failure.Forbidden, (await r.Svc.SetStatusAsync(Dubai, "sc-405", ShopperCaseStatus.Closed)).Error);
        var closed = await r.Svc.SetStatusAsync(Cx, "sc-405", ShopperCaseStatus.Closed);
        Assert.NotNull(closed.Value!.ClosedAt);

        var lines = (await r.Audit.QueryAsync(new AuditQuery(Take: 50))).Items.Where(e => e.Kind == AuditKind.Action).Select(e => e.Detail.En).ToList();
        Assert.Contains(lines, l => l.Contains("SC-405: evidence checked"));
        Assert.Contains(lines, l => l.Contains("approved action 1 and referred it to HR"));
        Assert.Contains(lines, l => l.Contains("rejected action 2"));
        Assert.Contains(lines, l => l.Contains("HR closed action 1"));
        Assert.Contains(lines, l => l.Contains("case closed"));
    }

    [Fact]
    public async Task The_workflow_page_decides_the_owner_and_whether_the_CX_manager_checks_first()
    {
        var r = await Make();
        var cfg = JsonDocument.Parse("""{"config":{"cxReviewRequired":false,"ownerByEnv":{"dub":"teamlead"},"commentOnApprove":true},"log":[]}""").RootElement;
        await r.Collections.TrySaveAsync(new CollectionDoc("store-shopperworkflow", cfg, 1, DateTimeOffset.UtcNow, "u-cxmgr"), 0);
        var lead = new Actor("u-tl", "tl@psi.sample", Teamlead);
        Assert.Single((await r.Svc.ListAsync(lead)).Value!); // no check first: straight to the owner
        Assert.Equal(Failure.Forbidden, (await Decide(r, Dubai, 3, ShopperDecision.Confirmed)).Error);
        Assert.True((await Decide(r, lead, 3, ShopperDecision.Confirmed)).IsOk);
    }

    [Fact]
    public async Task The_move_runs_once_and_only_for_the_CX_manager_or_the_super_admin()
    {
        var r = await Make();
        var c = JsonSerializer.Deserialize<ShopperCase>(SampleJson, Json)!;
        Assert.Equal(Failure.Conflict, (await r.Svc.ImportAsync(Cx, [c with { Id = "sc-999" }])).Error);
        Assert.Equal(Failure.Forbidden, (await r.Svc.ImportAsync(Dubai, [c])).Error);
    }
}
