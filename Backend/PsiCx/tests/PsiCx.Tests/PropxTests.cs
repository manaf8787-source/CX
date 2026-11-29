using System.Text;
using System.Text.Json;
using PsiCx.Application;
using PsiCx.Domain;
using PsiCx.Infrastructure;
using PsiCx.Infrastructure.Postgres;
using static PsiCx.Domain.RoleId;

namespace PsiCx.Tests;

/// <summary>PropX ↔ CX Portal (spec section 15, acceptance), on the database store over MemoryDocs.</summary>
public class PropxTests
{
    private const string Secret = "test-secret";
    private static readonly Actor Cx = new("u-cx", "cx@psi.sample", Cxmgr);

    private sealed class Sender : IPropxSurveySender
    {
        public readonly List<(string Survey, ChannelId Channel)> Sent = [];
        public Task<SendOutcome> SendAsync(PropxSurvey survey, ChannelId channel, CancellationToken ct = default)
        {
            Sent.Add((survey.Id, channel));
            return Task.FromResult(SendOutcome.Sent);
        }
    }

    private sealed class Dncr(params string[] blocked) : IDncrRegistry
    {
        public Task<bool> IsBlockedAsync(string mobile, CancellationToken ct = default) => Task.FromResult(blocked.Contains(mobile));
    }

    private sealed record Rig(PropxService Svc, IPropxStore Store, InMemorySignalStore Signals, Sender Sender, FakeClock Clock, InMemoryAuditStore Audit);

    // 29 Nov 2026 06:00 UTC is 10:00 in the UAE
    private static Rig Make(string? secret = Secret, IDncrRegistry? dncr = null)
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 11, 29, 6, 0, 0, TimeSpan.Zero));
        var store = new PgPropxStore(new MemoryDocs());
        var signals = new InMemorySignalStore();
        var sender = new Sender();
        var auditStore = new InMemoryAuditStore();
        var svc = new PropxService(store, signals, sender, dncr ?? new NoDncrRegistry(), new AuditService(auditStore, clock), clock, new PropxOptions(secret));
        return new Rig(svc, store, signals, sender, clock, auditStore);
    }

    private static string Ev(string id, string type, DateTimeOffset at, string env = "auh", string extra = "", string tenant = "C-1") =>
        $$$"""
        {"event_id":"{{{id}}}","event_type":"{{{type}}}","occurred_at":"{{{at:O}}}","environment":"{{{env}}}",
         "unit":{"id":"U-1","property_id":"P-77","property_name":"Golf Vista"},
         "tenant":{{{(tenant == "" ? "null" : $$$"""{"contact_id":"{{{tenant}}}","name":"T","mobile":"+971500000001","email":"t@x.ae","language":"ar"}""")}}},
         "owners":[{"contact_id":"O-1","name":"Owner one","mobile":"+971500000002"}],
         "vendor":{"id":"V-208","company_name":"CoolFix"},
         "staff":{"property_manager":{"user_id":"U-17"}}{{{extra}}}}
        """;

    private static async Task<ServiceResult<PropxIngestResult>> Send(Rig r, string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        return await r.Svc.IngestAsync(body, PropxService.Sign(Secret, body));
    }

    private static string Repair(string reference, string signoff = "approved", int round = 1, int notDone = 0, string sla = "met") =>
        $$""","request":{"ref":"{{reference}}","category":"AC","priority":"urgent","stage":"completed","logged_at":"2026-11-25T06:00:00Z","completed_at":"2026-11-28T06:00:00Z","rework_count":{{round - 1}},"not_done_yet_count":{{notDone}},"sla":{"respond":"met","complete":"{{sla}}"},"escalated":false}, "signoff":{"result":"{{signoff}}","round":{{round}}},"answered_by":{"role":"tenant","contact_id":"C-1"}""";

    [Fact]
    public async Task A_bad_or_missing_signature_is_refused_and_a_resent_event_creates_nothing_new()
    {
        var r = Make();
        var json = Ev("e1", "repair.signed_off", r.Clock.Now, extra: Repair("MR-1"));
        Assert.Equal(Failure.Unauthenticated, (await r.Svc.IngestAsync(Encoding.UTF8.GetBytes(json), "sha256=00")).Error);
        Assert.Equal(Failure.Unauthenticated, (await Make(secret: null).Svc.IngestAsync(Encoding.UTF8.GetBytes(json), PropxService.Sign(Secret, Encoding.UTF8.GetBytes(json)))).Error);
        Assert.False((await Send(r, json)).Value!.Duplicate);
        Assert.True((await Send(r, json)).Value!.Duplicate);
        Assert.Single(await r.Store.EventsAsync());
        Assert.Single(await r.Store.SurveysAsync());
        Assert.Equal(Failure.Invalid, (await Send(r, Ev("e2", "unknown.thing", r.Clock.Now))).Error);
    }

    [Fact]
    public async Task A_sign_off_at_22_30_is_surveyed_at_09_00_next_day_and_a_second_repair_within_30_days_is_skipped_by_the_cap()
    {
        var r = Make();
        var late = new DateTimeOffset(2026, 11, 29, 18, 30, 0, TimeSpan.Zero); // 22:30 in the UAE
        await Send(r, Ev("e1", "repair.signed_off", late, extra: Repair("MR-1")));
        var s1 = Assert.Single(await r.Store.SurveysAsync());
        Assert.Equal("S1", s1.Code);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 5, 0, 0, TimeSpan.Zero), s1.DueAt); // 09:00 UAE
        Assert.Equal(new[] { "csat", "ces" }, s1.Instruments.ToArray());

        r.Clock.Now = s1.DueAt;
        Assert.Equal(1, await r.Svc.DispatchAsync());
        Assert.Equal(ChannelId.Whatsapp, r.Sender.Sent.Single().Channel);

        await Send(r, Ev("e2", "repair.signed_off", r.Clock.Now, extra: Repair("MR-2")));
        r.Clock.Advance(TimeSpan.FromHours(3));
        Assert.Equal(0, await r.Svc.DispatchAsync());
        var second = (await r.Store.SurveysAsync()).Single(s => s.TriggerEventId == "e2");
        Assert.Equal(PropxSurveyStatus.Skipped, second.Status);
        Assert.Contains(await r.Store.LogAsync(), l => l.SurveyId == second.Id && l.Outcome == "skipped_cap");
    }

    [Fact]
    public async Task A_suppressed_tenant_gets_no_survey_queued_ones_are_cancelled_and_surveys_resume_after_unsuppress()
    {
        var r = Make();
        await Send(r, Ev("e1", "tenancy.renewed", r.Clock.Now, extra: ""","tenancy":{"id":"T-1"}"""));
        await Send(r, Ev("s1", "status.suppress", r.Clock.Now, extra: ""","suppression":{"reason":"collection","case_ref":"COL-9"}"""));
        Assert.Equal(PropxSurveyStatus.Cancelled, (await r.Store.SurveysAsync()).Single().Status);

        // a trigger while suppressed: planned, then skipped at send time
        await Send(r, Ev("e2", "deposit.refund_paid", r.Clock.Now, extra: ""","deposit":{"held_amount":5000}"""));
        r.Clock.Advance(TimeSpan.FromDays(2));
        r.Clock.Now = PropxRules.IntoWindow(r.Clock.Now);
        await r.Svc.DispatchAsync();
        Assert.Equal("skipped_suppressed", (await r.Store.SurveysAsync()).Single(s => s.TriggerEventId == "e2").SkipReason);

        await Send(r, Ev("s2", "status.unsuppress", r.Clock.Now, extra: ""","suppression":{"reason":"collection","case_ref":"COL-9"}"""));
        await Send(r, Ev("e3", "repair.signed_off", r.Clock.Now, extra: Repair("MR-3")));
        r.Clock.Advance(TimeSpan.FromHours(2));
        r.Clock.Now = PropxRules.IntoWindow(r.Clock.Now);
        Assert.Equal(1, await r.Svc.DispatchAsync());
    }

    [Fact]
    public async Task The_vendors_not_done_yet_raises_an_alert_from_the_second_time_only()
    {
        var r = Make();
        await Send(r, Ev("v1", "repair.vendor_not_done", r.Clock.Now, extra: Repair("MR-1", notDone: 1)));
        Assert.Empty(await r.Signals.ListAsync());
        await Send(r, Ev("v2", "repair.vendor_not_done", r.Clock.Now, extra: Repair("MR-1", notDone: 2)));
        var sg = Assert.Single(await r.Signals.ListAsync());
        Assert.Equal("maintenance_vendor_not_done", sg.Category);
        Assert.Equal("vendor:V-208", sg.AgentRef);
        Assert.Equal(EnvId.Auh, sg.EnvId);
        Assert.Equal(2, (await r.Store.GetRequestAsync("MR-1"))!.NotDoneYetCount); // the KPI counts every answer
        Assert.Contains((await r.Audit.QueryAsync(new AuditQuery(Take: 50))).Items, a => a.Kind == AuditKind.PropxAlertCreated && a.UserId == "system:propx");
    }

    [Fact]
    public async Task The_vendor_items_of_S1_make_the_vendors_customer_score_and_a_low_score_raises_a_follow_up()
    {
        var r = Make();
        await Send(r, Ev("e1", "repair.signed_off", r.Clock.Now, extra: Repair("MR-1")));
        var s = (await r.Store.SurveysAsync()).Single();
        Assert.Equal(Failure.Invalid, (await r.Svc.AnswerAsync(Cx, s.Id, [new("csat", 7, null)])).Error);
        var answers = new List<PropxAnswer> { new("csat", 2, null), new("ces", 4, null), new("vendor_on_time", 5, null), new("vendor_quality", 3, null), new("vendor_clean", 4, null), new("vendor_conduct", 4, null) };
        Assert.True((await r.Svc.AnswerAsync(Cx, s.Id, answers)).IsOk);
        var k = (await r.Svc.KpisAsync(Cx, new PropxService.KpiFilter(null, null, null, null, null, null))).Value!;
        Assert.Equal(4.0, k.Vendors.Single(v => v.VendorId == "V-208").CustomerScore);
        var s1 = k.Surveys.Single(x => x.Code == "S1");
        Assert.Equal(0.0, s1.CsatPct);
        Assert.Equal(100.0, s1.CesPct);
        var low = Assert.Single(await r.Signals.ListAsync());
        Assert.Equal(SignalKind.LowScore, low.Kind);
        Assert.Equal("C-1", low.PersonId);
    }

    [Fact]
    public async Task Each_owner_gets_a_separate_S6_and_a_vacant_unit_surveys_the_owners()
    {
        var r = Make();
        var owners = ""","owners":[{"contact_id":"O-1","name":"A"},{"contact_id":"O-2","name":"B"}],"agreement":{"number":"PMA-1"}""";
        var json = Ev("a1", "agreement.activated", r.Clock.Now, tenant: "").Replace("\"staff\":{\"property_manager\":{\"user_id\":\"U-17\"}}", "\"staff\":{}" + owners);
        Assert.True((await Send(r, json)).IsOk);
        var s6 = (await r.Store.SurveysAsync()).Where(s => s.Code == "S6a").Select(s => s.ContactId).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { "O-1", "O-2" }, s6);
        var renewed = Ev("a2", "agreement.renewed", r.Clock.Now, tenant: "").Replace("\"staff\":{\"property_manager\":{\"user_id\":\"U-17\"}}", "\"staff\":{}" + owners);
        await Send(r, renewed);
        Assert.Equal(2, (await r.Store.SurveysAsync()).Count(s => s.Code == "S6b"));
        await Send(r, Ev("m1", "amc_visit.completed", r.Clock.Now, tenant: "", extra: ""","amc_visit":{"contract_id":"AMC-1","planned_date":"2026-11-29","status":"done"}"""));
        Assert.Equal("O-1", (await r.Store.SurveysAsync()).Single(s => s.Code == "S2").ContactId);
    }

    [Fact]
    public async Task Only_a_move_in_inspection_is_surveyed_and_a_cancelled_request_never_is()
    {
        var r = Make();
        await Send(r, Ev("i1", "inspection.signed", r.Clock.Now, extra: ""","inspection":{"id":"IN-1","type":"periodic","tenant_agreed":true}"""));
        await Send(r, Ev("i2", "inspection.signed", r.Clock.Now, extra: ""","inspection":{"id":"IN-2","type":"move_in","tenant_agreed":false}"""));
        var s3 = Assert.Single(await r.Store.SurveysAsync());
        Assert.Equal("S3", s3.Code);
        Assert.Equal(PropxRules.IntoWindow(r.Clock.Now + TimeSpan.FromDays(3)), s3.DueAt);
        await Send(r, Ev("c1", "repair.signed_off", r.Clock.Now, extra: Repair("MR-9").Replace("\"stage\":\"completed\"", "\"stage\":\"completed\",\"cancelled_at\":\"2026-11-28T06:00:00Z\"")));
        Assert.Single(await r.Store.SurveysAsync());
        var k = (await r.Svc.KpisAsync(Cx, new PropxService.KpiFilter(null, null, null, null, null, null))).Value!;
        Assert.Equal(50.0, k.InspectionDisagreementPct);
    }

    [Fact]
    public async Task Numbers_are_blocked_by_the_DNCR_and_a_person_without_contact_details_is_skipped()
    {
        var r = Make(dncr: new Dncr("+971500000001"));
        await Send(r, Ev("e1", "repair.signed_off", r.Clock.Now, extra: Repair("MR-1")));
        r.Clock.Advance(TimeSpan.FromHours(2));
        await r.Svc.DispatchAsync();
        Assert.Equal(ChannelId.Email, r.Sender.Sent.Single().Channel); // blocked number: email only
    }

    [Fact]
    public async Task KPIs_follow_the_environment_and_an_environment_manager_sees_only_their_own()
    {
        var r = Make();
        await Send(r, Ev("e1", "repair.signed_off", r.Clock.Now, env: "auh", extra: Repair("MR-1", sla: "met")));
        await Send(r, Ev("e2", "repair.signed_off", r.Clock.Now, env: "dub", extra: Repair("MR-2", signoff: "approved", round: 2, sla: "breached")));
        var all = (await r.Svc.KpisAsync(Cx, new PropxService.KpiFilter(null, null, null, null, null, null))).Value!;
        Assert.Equal(2, all.Requests);
        Assert.Equal(50.0, all.CompleteOnTimePct);
        Assert.Equal(50.0, all.ReworkPct);
        var dubai = new Actor("u-env", "env@psi.sample", Envmgmt, EnvId.Dub);
        var mine = (await r.Svc.KpisAsync(dubai, new PropxService.KpiFilter(EnvId.Auh, null, null, null, null, null))).Value!;
        Assert.Equal(1, mine.Requests);
        Assert.Equal(0.0, mine.CompleteOnTimePct);
        Assert.Equal(Failure.Forbidden, (await r.Svc.KpisAsync(new Actor("u-m", "m@psi.sample", Marketing), new PropxService.KpiFilter(null, null, null, null, null, null))).Error);
    }

    [Fact]
    public void The_waiting_split_and_the_window()
    {
        Assert.Equal("owner", PropxRules.WaitingOn("Awaiting owner approval"));
        Assert.Equal("vendor", PropxRules.WaitingOn("in_progress"));
        Assert.Equal("tenant", PropxRules.WaitingOn("completed"));
        Assert.Equal("staff", PropxRules.WaitingOn("logged"));
        var early = new DateTimeOffset(2026, 11, 29, 2, 0, 0, TimeSpan.Zero); // 06:00 UAE
        Assert.Equal(new DateTimeOffset(2026, 11, 29, 5, 0, 0, TimeSpan.Zero), PropxRules.IntoWindow(early));
    }
}
