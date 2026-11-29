using System.IO.Compression;
using System.Text;
using System.Text.Json;
using PsiCx.Application;
using PsiCx.Domain;
using PsiCx.Infrastructure;
using PsiCx.Rules;
using PsiCx.Rules.Access;
using static PsiCx.Domain.RoleId;

namespace PsiCx.Tests;

public class HrTests
{
    private static readonly Actor Hr = new("u-hr", "hr@psi.sample", Hrmgr);
    private static readonly Actor SuperAdmin = new("u-sa", "sa@psi.sample", Admin);
    private static readonly Actor AdminU = new("u-ad", "ad@psi.sample", Useradmin);
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-29T08:00:00Z"); // Sunday 12:00 Gulf

    private sealed record Rig(HrDirectoryService Dir, HrSlaService Sla, HrSyncService Sync, HrKpiUploadService Up, InMemoryHrStore Store, InMemoryAuditStore Audit, ISettingsStore Settings, FakeClock Clock);

    private static Rig Make()
    {
        var clock = new FakeClock(Now);
        var store = new InMemoryHrStore();
        var settings = new InMemorySettingsStore();
        var audit = new InMemoryAuditStore();
        var cfg = new SettingsHrConfigSource(settings);
        var engine = new HrEngine(store, cfg, new DefaultRules(), clock);
        var auditSvc = new AuditService(audit, clock);
        return new Rig(new HrDirectoryService(store, cfg, clock), new HrSlaService(store, engine, auditSvc, clock), new HrSyncService(store, cfg, engine, clock),
            new HrKpiUploadService(store, engine, auditSvc, clock), store, audit, settings, clock);
    }

    private static DateTimeOffset At(string gulf) => new DateTimeOffset(DateTime.Parse(gulf), TimeSpan.FromHours(4)).ToUniversalTime();
    private static HrEvent Ev(string rec, string id, string gulf, SlaArea area = SlaArea.Requests, EnvId env = EnvId.Dub, string? type = null) => new(rec, area, env, type, id, At(gulf), "test");
    private static HrSlaRuleInput Input(string name = "Requests 2 days", decimal target = 2, SlaUnit unit = SlaUnit.WorkingDays, int warn = 80, IReadOnlyList<EnvId>? envs = null, IReadOnlyList<string>? types = null, SlaArea area = SlaArea.Requests, string start = "submitted", string end = "closed")
        => new(name, "قاعدة", area, start, end, target, unit, warn, envs, types);

    private static HrSlaRule Rule(decimal target = 2, SlaUnit unit = SlaUnit.WorkingDays, int warn = 80) =>
        new("r1", "Rule", "قاعدة", SlaArea.Requests, "submitted", "closed", target, unit, warn, [], [], true, "u", Now, 1);

    // ------- pure rules

    [Fact]
    public void Weekend_days_do_not_count_in_working_time()
    {
        var fri = new DateTime(2026, 11, 27, 12, 0, 0); // Friday 12:00 to Monday 12:00: 12h Friday + 12h Monday
        var mon = new DateTime(2026, 11, 30, 12, 0, 0);
        Assert.Equal(24m, HrSla.WorkingHoursBetween(fri, mon));
        Assert.Equal(1m, HrSla.Elapsed(fri, mon, SlaUnit.WorkingDays));
        Assert.Equal(24m, HrSla.Elapsed(fri, mon, SlaUnit.Hours));
        Assert.Equal(0m, HrSla.WorkingHoursBetween(new DateTime(2026, 11, 28, 1, 0, 0), new DateTime(2026, 11, 29, 23, 0, 0)));
    }

    [Fact]
    public void A_closed_record_is_met_or_breached_and_an_open_one_is_on_track_at_risk_or_overdue()
    {
        var r = Rule(target: 2, warn: 80); // 2 working days = 48 working hours; warning at 38.4
        var events = new[]
        {
            Ev("met", "submitted", "2026-11-23 09:00"), Ev("met", "closed", "2026-11-24 09:00"),
            Ev("late", "submitted", "2026-11-23 09:00"), Ev("late", "closed", "2026-11-26 09:00"),
            Ev("ok", "submitted", "2026-11-27 09:00"),
            Ev("risk", "submitted", "2026-11-25 20:00"),
            Ev("over", "submitted", "2026-11-23 09:00"),
        };
        var res = HrSla.Evaluate(r, events, At("2026-11-27 17:00")).ToDictionary(x => x.RecordId, x => x.Status);
        Assert.Equal(SlaStatus.Met, res["met"]);
        Assert.Equal(SlaStatus.Breached, res["late"]);
        Assert.Equal(SlaStatus.OnTrack, res["ok"]);
        Assert.Equal(SlaStatus.AtRisk, res["risk"]);
        Assert.Equal(SlaStatus.Overdue, res["over"]);
    }

    [Fact]
    public void No_start_is_skipped_and_a_cancelled_record_with_no_end_is_not_measured()
    {
        var r = Rule();
        var events = new[] { Ev("nostart", "closed", "2026-11-24 09:00"), Ev("c1", "submitted", "2026-11-23 09:00"), Ev("c1", "cancelled", "2026-11-23 12:00"),
            Ev("c2", "submitted", "2026-11-23 09:00"), Ev("c2", "cancelled", "2026-11-24 12:00"), Ev("c2", "closed", "2026-11-24 13:00") };
        var res = HrSla.Evaluate(r, events, Now).Select(x => x.RecordId).OrderBy(x => x).ToList();
        Assert.Equal("c2", string.Join(",", res));
    }

    [Fact]
    public void A_rule_applies_to_its_environments_and_request_types_only()
    {
        var r = Rule() with { Envs = [EnvId.Auh], RequestTypes = ["leave"] };
        var events = new[] { Ev("a", "submitted", "2026-11-23 09:00", env: EnvId.Auh, type: "leave"), Ev("b", "submitted", "2026-11-23 09:00", env: EnvId.Dub, type: "leave"), Ev("c", "submitted", "2026-11-23 09:00", env: EnvId.Auh, type: "letter") };
        Assert.Equal("a", string.Join(",", HrSla.Evaluate(r, events, Now).Select(x => x.RecordId)));
    }

    [Fact]
    public void The_summary_gives_compliance_and_the_median_and_counts_a_closed_record_in_the_period_it_closed()
    {
        HrSlaResult R(string id, SlaStatus s, decimal v, string? closed) => new("r1", 1, id, EnvId.Dub, SlaArea.Requests, null, s, v, closed is null ? null : At(closed), Now);
        var results = new[] { R("1", SlaStatus.Met, 1m, "2026-11-20 10:00"), R("2", SlaStatus.Met, 3m, "2026-11-25 10:00"), R("3", SlaStatus.Breached, 5m, "2026-11-26 10:00"), R("4", SlaStatus.Overdue, 9m, null), R("5", SlaStatus.AtRisk, 2m, null) };
        var all = HrSla.Summarize("r1", results, null);
        Assert.Equal(66.7, all.CompliancePct);
        Assert.Equal(3m, all.MedianClosed);
        Assert.Equal(1, all.Overdue);
        var recent = HrSla.Summarize("r1", results, At("2026-11-24 00:00"));
        Assert.Equal(1, recent.Met);
        Assert.Equal(1, recent.Breached);
        Assert.Equal(1, recent.Overdue); // open records always count
        Assert.Equal(4, recent.Total);
        Assert.Null(HrSla.Summarize("r1", [R("4", SlaStatus.Overdue, 9m, null)], null).CompliancePct);
    }

    [Fact]
    public void Attention_lists_breached_and_overdue_before_at_risk_and_the_worst_first()
    {
        var r = Rule(target: 2);
        HrSlaResult R(string id, SlaStatus s, decimal v) => new("r1", 1, id, EnvId.Dub, SlaArea.Requests, null, s, v, s == SlaStatus.Breached ? Now : null, Now);
        var list = HrSla.Attention(r, [R("risk", SlaStatus.AtRisk, 1.9m), R("b", SlaStatus.Breached, 3m), R("o", SlaStatus.Overdue, 7m), R("met", SlaStatus.Met, 1m)], null);
        Assert.Equal("o,b,risk", string.Join(",", list.Select(x => x.RecordId)));
    }

    [Fact]
    public void A_rule_is_validated_like_the_frontend_does()
    {
        Assert.Empty(HrSla.Validate(Input()));
        Assert.NotEmpty(HrSla.Validate(Input(start: "closed")));
        Assert.NotEmpty(HrSla.Validate(Input(target: 0)));
        Assert.NotEmpty(HrSla.Validate(Input(warn: 0)));
        Assert.NotEmpty(HrSla.Validate(Input(warn: 101)));
        Assert.NotEmpty(HrSla.Validate(Input(start: "hired")));
        Assert.NotEmpty(HrSla.Validate(Input(end: "cancelled")));
        Assert.NotEmpty(HrSla.Validate(Input(area: SlaArea.Ivr, start: "received", end: "closed", types: ["leave"])));
        Assert.NotEmpty(HrSla.Validate(Input() with { NameAr = " " }));
    }

    [Fact]
    public void A_kpi_score_is_actual_against_target_capped_at_120_and_the_weights_must_add_up_to_100()
    {
        Assert.Equal(80m, HrKpiScoring.Score(40, 50, true));
        Assert.Equal(120m, HrKpiScoring.Score(90, 50, true));
        Assert.Equal(50m, HrKpiScoring.Score(20, 10, false));
        Assert.Equal(120m, HrKpiScoring.Score(0, 10, false));
        Assert.Null(HrKpiScoring.Score(5, null, true));
        HrKpi K(int id, decimal w) => new(id, 10, "k", "ك", HrKpiType.Quantitative, w, null, 100, "%", true, HrKpiCycle.Monthly, HrKpiSource.Odoo);
        Assert.Null(HrKpiScoring.WeightProblem(10, [K(1, 60), K(2, 40)]));
        Assert.NotNull(HrKpiScoring.WeightProblem(10, [K(1, 60), K(2, 30)]));
    }

    [Fact]
    public void Personas_follow_the_rules_in_order_and_the_first_match_wins()
    {
        string P(decimal? results, decimal? skills, decimal? trend) => HrPersonas.Classify(results, skills, trend).PersonaId;
        Assert.Equal("not_enough_data", P(null, 120, 20));
        Assert.Equal("star_performer", P(95, 100, null));
        Assert.Equal("star_performer", P(95, null, -20)); // no skills counts for the star rule, and the star rule comes before slipping
        Assert.Equal("needs_support", P(60, 80, 20));
        Assert.Equal("rising", P(85, 90, 8));
        Assert.Equal("slipping", P(85, 90, -8));
        Assert.Equal("results_driven", P(92, 80, 0));
        Assert.Equal("relationship_builder", P(75, 110, 0));
        Assert.Equal("steady", P(85, 100, 2));
        Assert.Equal("recognise", HrPersonas.Classify(95, 100, null).ActionId);
        Assert.Equal("development_plan", HrPersonas.Classify(60, 80, null).ActionId);
    }

    [Fact]
    public void Persona_signals_use_the_last_three_periods_of_quantitative_kpis_only()
    {
        var s = new[]
        {
            ("2026-05", HrKpiType.Quantitative, 50m), ("2026-08", HrKpiType.Quantitative, 80m), ("2026-09", HrKpiType.Quantitative, 100m), ("2026-10", HrKpiType.Quantitative, 120m),
            ("2026-10", HrKpiType.SoftSkill, 10m),
        };
        var (results, trend) = HrPersonas.Signals(s);
        Assert.Equal(93.3m, results); // periods 08, 09 and 10: 80, 100 and 100 (capped at 100)
        Assert.Equal(20m, trend);
        var one = HrPersonas.Signals([("2026-10", HrKpiType.Quantitative, 70m)]);
        Assert.Equal(70m, one.Results);
        Assert.Null(one.Trend);
        Assert.Null(HrPersonas.Signals([("2026-10", HrKpiType.SoftSkill, 70m)]).Results);
        Assert.Equal(75m, HrPersonas.SkillsSignal([(3, 4), (4, 4), (2, 4)]));
        Assert.Null(HrPersonas.SkillsSignal([]));
    }

    [Fact]
    public void A_case_past_its_key_date_with_a_customer_impact_step_open_is_late()
    {
        var c = new HrLifecycleCase("c1", LifecycleKind.Exit, "E1", EnvId.Dub, 10, new DateOnly(2026, 11, 20));
        var today = new DateOnly(2026, 11, 29);
        Assert.True(HrLifecycle.Late(c, [new("c1", "access_removed", LifecycleOwner.It, true, null)], today));
        Assert.False(HrLifecycle.Late(c, [new("c1", "access_removed", LifecycleOwner.It, true, new DateOnly(2026, 11, 19))], today));
        Assert.False(HrLifecycle.Late(c, [new("c1", "clearance", LifecycleOwner.Finance, false, null)], today));
        Assert.False(HrLifecycle.Late(c with { KeyDate = today }, [new("c1", "access_removed", LifecycleOwner.It, true, null)], today));
    }

    // ------- access

    [Fact]
    public void Only_the_hr_director_the_super_admin_and_the_admin_open_hr_performance()
    {
        foreach (var r in new[] { Hrmgr, Admin, Useradmin }) Assert.True(PageAccess.CanOpenPage(r, "/settings/hr-team"));
        foreach (var r in new[] { Cxmgr, Cxteam, Hrspec, Envmgmt, Teamlead, Aslead, Ld, Marketing, Auditmkt, Exec, Shopper })
            Assert.False(PageAccess.CanAccessPath(r, "/settings/hr-team"));
        Assert.False(PageAccess.CanAccessPath(Custom, "/settings/hr-team", ["/settings/hr-team"]));
    }

    [Fact]
    public async Task Every_endpoint_refuses_the_other_roles_with_forbidden_and_no_one_with_unauthenticated()
    {
        var r = Make();
        foreach (var role in new[] { Cxmgr, Cxteam, Hrspec, Envmgmt, Exec, Custom })
        {
            var a = new Actor("u", "u@x", role, EnvId.Dub);
            Assert.Equal(Failure.Forbidden, (await r.Dir.EmployeesAsync(a, null, null, null, null, 1, 10)).Error);
            Assert.Equal(Failure.Forbidden, (await r.Dir.KpisAsync(a, null, null, null, null)).Error);
            Assert.Equal(Failure.Forbidden, (await r.Dir.ProfileAsync(a, "E1", null)).Error);
            Assert.Equal(Failure.Forbidden, (await r.Dir.PersonasAsync(a, null, null, null)).Error);
            Assert.Equal(Failure.Forbidden, (await r.Dir.AppraisalsAsync(a, null, null)).Error);
            Assert.Equal(Failure.Forbidden, (await r.Dir.LifecycleAsync(a, null, null)).Error);
            Assert.Equal(Failure.Forbidden, (await r.Dir.SyncStatusAsync(a)).Error);
            Assert.Equal(Failure.Forbidden, (await r.Sla.RulesAsync(a)).Error);
            Assert.Equal(Failure.Forbidden, (await r.Sla.CreateAsync(a, Input())).Error);
            Assert.Equal(Failure.Forbidden, (await r.Sla.SummaryAsync(a, null, null, null)).Error);
            Assert.Equal(Failure.Forbidden, r.Sla.Events(a).Error);
            Assert.Equal(Failure.Forbidden, (await r.Sync.IngestAsync(a, new HrSyncBatch())).Error);
            Assert.Equal(Failure.Forbidden, (await r.Up.UploadAsync(a, "a.csv", [1])).Error);
        }
        Assert.Equal(Failure.Unauthenticated, (await r.Dir.EmployeesAsync(null, null, null, null, null, 1, 10)).Error);
        Assert.Equal(Failure.Unauthenticated, (await r.Sla.RulesAsync(null)).Error);
        foreach (var ok in new[] { Hr, SuperAdmin, AdminU }) Assert.True((await r.Dir.EmployeesAsync(ok, null, null, null, null, 1, 10)).IsOk);
    }

    // ------- data

    private static HrSyncBatch Data() => new(
        Departments: [new(1, EnvId.Dub, "Sales", "المبيعات", null, true), new(2, EnvId.Auh, "Sales", "المبيعات", null, true), new(3, EnvId.Dub, "Sales team", "فريق المبيعات", 1, true)],
        Jobs: [new(10, EnvId.Dub, "Sales agent", "وكيل", 3), new(20, EnvId.Auh, "Sales agent", "وكيل", 2)],
        Employees:
        [
            new("E1", EnvId.Dub, 3, 10, "M1", true, new DateOnly(2025, 1, 1), true, null),
            new("E2", EnvId.Dub, 3, 10, "M1", true, new DateOnly(2025, 1, 1), true, null),
            new("E3", EnvId.Auh, 2, 20, "M2", true, new DateOnly(2025, 1, 1), true, null),
            new("E4", EnvId.Dub, 3, 10, "M1", true, new DateOnly(2024, 1, 1), false, new DateOnly(2026, 6, 30)),
        ],
        Kpis:
        [
            new(100, 10, "Conversion", "التحويل", HrKpiType.Quantitative, 60, null, 50, "%", true, HrKpiCycle.Monthly, HrKpiSource.Odoo),
            new(101, 10, "Quality", "الجودة", HrKpiType.Quantitative, 40, null, 90, "%", true, HrKpiCycle.Monthly, HrKpiSource.Excel),
            new(102, 10, "Teamwork", "العمل الجماعي", HrKpiType.SoftSkill, 0, null, null, null, true, HrKpiCycle.Yearly, HrKpiSource.NotRecorded),
            new(200, 20, "Conversion", "التحويل", HrKpiType.Quantitative, 100, null, 50, "%", true, HrKpiCycle.Monthly, HrKpiSource.Odoo),
        ],
        Scores:
        [
            new("E1", 100, EnvId.Dub, "2026-08", 25, 0, HrKpiSource.Odoo), new("E1", 100, EnvId.Dub, "2026-09", 40, 0, HrKpiSource.Odoo), new("E1", 100, EnvId.Dub, "2026-10", 60, 0, HrKpiSource.Odoo),
            new("E2", 100, EnvId.Dub, "2026-10", 30, 0, HrKpiSource.Odoo), new("E3", 200, EnvId.Auh, "2026-10", 50, 0, HrKpiSource.Odoo),
        ],
        SkillTargets: [new(10, 1, "Negotiation", 4)],
        EmployeeSkills: [new("E1", 1, 4), new("E2", 1, 2)]);

    private static async Task<Rig> Loaded()
    {
        var r = Make();
        Assert.True((await r.Sync.IngestAsync(Hr, Data())).IsOk);
        return r;
    }

    [Fact]
    public async Task The_environment_filter_narrows_every_list_and_a_profile_outside_it_is_not_found()
    {
        var r = await Loaded();
        Assert.Equal(4, (await r.Dir.EmployeesAsync(Hr, null, null, null, null, 1, 50)).Value!.Total);
        Assert.Equal(3, (await r.Dir.EmployeesAsync(Hr, null, null, null, "active", 1, 50)).Value!.Total);
        Assert.Equal(3, (await r.Dir.EmployeesAsync(Hr, EnvId.Dub, null, null, null, 1, 50)).Value!.Total); // E1, E2 and the leaver E4
        Assert.Equal(2, (await r.Dir.EmployeesAsync(Hr, EnvId.Dub, null, null, "active", 1, 50)).Value!.Total);
        Assert.Equal(1, (await r.Dir.EmployeesAsync(Hr, EnvId.Auh, null, null, null, 1, 50)).Value!.Total);
        Assert.Equal(Failure.NotFound, (await r.Dir.ProfileAsync(Hr, "E3", EnvId.Dub)).Error);
        Assert.Equal(Failure.Invalid, (await r.Dir.EmployeesAsync(Hr, null, null, null, "gone", 1, 50)).Error);
        Assert.Equal("100,101,102", string.Join(",", (await r.Dir.KpisAsync(Hr, null, null, EnvId.Dub, null)).Value!.Select(k => k.Kpi.Id)));
        Assert.Equal("200", string.Join(",", (await r.Dir.KpisAsync(Hr, null, null, EnvId.Auh, null)).Value!.Select(k => k.Kpi.Id)));
    }

    [Fact]
    public async Task The_sync_computes_scores_reports_weight_problems_and_a_not_recorded_kpi_is_a_gap_not_zero()
    {
        var r = await Loaded();
        var k = (await r.Dir.KpisAsync(Hr, 10, null, EnvId.Dub, "2026-10")).Value!;
        var conv = k.Single(x => x.Kpi.Id == 100);
        Assert.Equal(2, conv.Scored);
        Assert.Equal(45m, conv.AverageActual);
        Assert.Equal(90m, conv.AverageScore); // 60/50 = 120 (the cap) and 30/50 = 60: 90
        Assert.Equal(1, conv.BelowTarget);
        var gap = k.Single(x => x.Kpi.Id == 102);
        Assert.True(gap.Gap);
        Assert.Null(gap.AverageScore);
        var bad = await r.Sync.IngestAsync(Hr, new HrSyncBatch(Kpis: [new(103, 20, "Extra", "إضافي", HrKpiType.Quantitative, 30, null, 10, null, true, HrKpiCycle.Monthly, HrKpiSource.Odoo)]));
        Assert.Contains("job 20", bad.Value!.Problems.Single());
        Assert.Equal(Failure.Invalid, (await r.Sync.IngestAsync(Hr, new HrSyncBatch(Events: [Ev("x", "hired", "2026-11-23 09:00")]))).Error);
    }

    [Fact]
    public async Task The_profile_shows_the_scorecard_skills_persona_and_environment_history_by_reference()
    {
        var r = await Loaded();
        await r.Sync.IngestAsync(Hr, new HrSyncBatch(EnvMoves: [new("E1", EnvId.Auh, EnvId.Dub, new DateOnly(2026, 7, 1))]));
        var p = (await r.Dir.ProfileAsync(Hr, "E1", EnvId.Dub)).Value!;
        Assert.Equal("E1", p.Header.Ref);
        Assert.Equal("Sales", p.Division!.En);
        Assert.Equal("Sales agent", p.Header.Job.En);
        Assert.Equal(3, p.Scorecard.Single(x => x.Kpi.Id == 100).Periods.Count);
        Assert.True(p.Scorecard.Single(x => x.Kpi.Id == 102).NotRecorded);
        Assert.True(p.Scorecard.Single(x => x.Kpi.Id == 100).Periods[0].Below); // 25/50 = 50%
        Assert.Equal(100m, p.Skills);
        Assert.Equal(76.7m, p.Results); // 50, 80 and 100 (the 120 is capped for results)
        Assert.Equal(50m, p.Trend);
        Assert.Equal("rising", p.PersonaId);
        Assert.Equal(1, p.EnvironmentHistory.Count);
        Assert.Equal(EnvId.Auh, p.EnvironmentHistory[0].From);
    }

    [Fact]
    public async Task Personas_are_stored_after_a_sync_and_counted_per_persona()
    {
        var r = await Loaded();
        var o = (await r.Dir.PersonasAsync(Hr, EnvId.Dub, null, null)).Value!;
        Assert.Equal(2, o.Total); // E1 and E2; the leaver is not active
        Assert.Equal(8, o.Personas.Count);
        Assert.Equal(1, o.Personas.Single(x => x.PersonaId == "needs_support").Count); // E2: 60% results, skills 50%
        Assert.Equal("E2", o.Personas.Single(x => x.PersonaId == "needs_support").Employees.Single());
        Assert.Equal(1, o.Personas.Single(x => x.PersonaId == "rising").Count); // E1: 50, 80, 100: trend up
        Assert.Equal(1, (await r.Dir.PersonasAsync(Hr, EnvId.Auh, null, null)).Value!.Total);
        Assert.Equal(0, (await r.Dir.PersonasAsync(Hr, EnvId.Dub, false, null)).Value!.Total);
    }

    [Fact]
    public async Task Persona_thresholds_are_a_setting_and_a_change_moves_the_persona()
    {
        var r = await Loaded();
        var el = JsonSerializer.Deserialize<JsonElement>("{\"star\":99,\"needs\":70,\"relationship\":80,\"trend\":60,\"skills\":100}");
        Assert.Null(new HrPersonaThresholdsValidator().Validate(el, null));
        await r.Settings.TryAppendAsync(new SettingVersion(SettingKeys.HrPersonaThresholds, 1, el, Now, "u-hr", Hrmgr, null));
        await r.Sync.IngestAsync(Hr, new HrSyncBatch());
        var o = (await r.Dir.PersonasAsync(Hr, EnvId.Dub, null, null)).Value!;
        Assert.Equal(0, o.Personas.Single(x => x.PersonaId == "rising").Count); // E1's trend is 50 and the limit is now 60
        Assert.Equal(1, o.Personas.Single(x => x.PersonaId == "relationship_builder").Count);
        Assert.NotNull(new HrPersonaThresholdsValidator().Validate(JsonSerializer.Deserialize<JsonElement>("{\"star\":60,\"needs\":70}"), null));
        Assert.True(SettingKeys.CanEdit(SettingKeys.HrPersonaThresholds, Hrmgr));
        Assert.False(SettingKeys.CanEdit(SettingKeys.HrStageMap, Cxmgr));
    }

    // ------- SLAs

    [Fact]
    public async Task A_new_rule_shows_its_compliance_at_once_and_switching_it_off_takes_it_out_of_the_totals_and_is_audited()
    {
        var r = Make();
        await r.Sync.IngestAsync(Hr, new HrSyncBatch(Events:
        [
            Ev("a", "submitted", "2026-11-23 09:00"), Ev("a", "closed", "2026-11-24 09:00"),
            Ev("b", "submitted", "2026-11-23 09:00"), Ev("b", "closed", "2026-11-27 09:00"),
            Ev("c", "submitted", "2026-11-23 09:00", env: EnvId.Auh), Ev("c", "closed", "2026-11-23 15:00", env: EnvId.Auh),
        ]));
        var rule = (await r.Sla.CreateAsync(Hr, Input("Requests 2 days"))).Value!;
        var s = (await r.Sla.SummaryAsync(Hr, null, null, null)).Value!;
        Assert.Equal(66.7, s.Rows.Single().Summary.CompliancePct);
        Assert.Equal(66.7, s.Totals.CompliancePct);
        Assert.Equal(1, (await r.Sla.SummaryAsync(Hr, EnvId.Dub, null, null)).Value!.Rows.Single().Summary.Breached);
        Assert.Equal(100.0, (await r.Sla.SummaryAsync(Hr, EnvId.Auh, null, null)).Value!.Rows.Single().Summary.CompliancePct);
        var off = (await r.Sla.SetActiveAsync(SuperAdmin, rule.Id, false)).Value!;
        Assert.False(off.Active);
        var after = (await r.Sla.SummaryAsync(Hr, null, null, null)).Value!;
        Assert.Equal(0, after.Totals.Total);
        Assert.Equal(3, after.Rows.Single().Summary.Total); // history kept
        var kinds = (await r.Audit.QueryAsync(new AuditQuery())).Items.Select(x => x.Kind).ToList();
        Assert.Contains(AuditKind.HrSlaRuleAdded, kinds);
        Assert.Contains(AuditKind.HrSlaRuleSwitched, kinds);
    }

    [Fact]
    public async Task Editing_a_rule_re_evaluates_every_record_and_raises_its_version()
    {
        var r = Make();
        await r.Sync.IngestAsync(Hr, new HrSyncBatch(Events: [Ev("b", "submitted", "2026-11-23 09:00"), Ev("b", "closed", "2026-11-27 09:00")]));
        var rule = (await r.Sla.CreateAsync(Hr, Input(target: 2))).Value!;
        Assert.Equal(1, (await r.Sla.SummaryAsync(Hr, null, null, null)).Value!.Rows.Single().Summary.Breached);
        var edited = (await r.Sla.UpdateAsync(Hr, rule.Id, Input(target: 10))).Value!;
        Assert.Equal(2, edited.Version);
        Assert.Equal(1, (await r.Sla.SummaryAsync(Hr, null, null, null)).Value!.Rows.Single().Summary.Met);
        Assert.Contains(AuditKind.HrSlaRuleEdited, (await r.Audit.QueryAsync(new AuditQuery())).Items.Select(x => x.Kind));
        Assert.Equal(Failure.NotFound, (await r.Sla.UpdateAsync(Hr, "nope", Input())).Error);
        var bad = await r.Sla.CreateAsync(Hr, Input(target: 0, warn: 500));
        Assert.Equal(Failure.Invalid, bad.Error);
        Assert.Equal(2, bad.Details!.Count);
    }

    [Fact]
    public async Task Attention_lists_the_records_of_a_rule_and_the_event_catalog_is_served_by_area()
    {
        var r = Make();
        await r.Sync.IngestAsync(Hr, new HrSyncBatch(Events: [Ev("late", "submitted", "2026-11-10 09:00"), Ev("fine", "submitted", "2026-11-27 09:00")]));
        var rule = (await r.Sla.CreateAsync(Hr, Input(target: 2))).Value!;
        var a = (await r.Sla.AttentionAsync(Hr, rule.Id, null, null)).Value!;
        Assert.Equal("late", a.Records.Single().RecordId);
        Assert.Equal(SlaStatus.Overdue, a.Records.Single().Status);
        Assert.Equal(Failure.NotFound, (await r.Sla.AttentionAsync(Hr, "nope", null, null)).Error);
        var groups = r.Sla.Events(Hr).Value!;
        Assert.Equal(6, groups.Count); // five areas and "any"
        Assert.Contains("cancelled", groups.Single(g => g.Area is null).Events.Select(e => e.Id));
    }

    [Fact]
    public async Task Stage_changes_become_events_through_the_stage_map_and_unmapped_stages_are_reported()
    {
        var r = Make();
        var map = JsonSerializer.Deserialize<JsonElement>("{\"First Interview\":\"interview\",\"Contract Signed\":\"hired\"}");
        Assert.Null(new HrStageMapValidator().Validate(map, null));
        Assert.NotNull(new HrStageMapValidator().Validate(JsonSerializer.Deserialize<JsonElement>("{\"X\":\"not_an_event\"}"), null));
        await r.Settings.TryAppendAsync(new SettingVersion(SettingKeys.HrStageMap, 1, map, Now, "u-hr", Hrmgr, null));
        var res = (await r.Sync.IngestAsync(Hr, new HrSyncBatch(
            Events: [new("app1", SlaArea.Recruitment, EnvId.Dub, null, "applied", At("2026-11-02 09:00"), "hr.applicant")],
            StageChanges: [new("app1", SlaArea.Recruitment, EnvId.Dub, null, "First Interview", At("2026-11-05 09:00")), new("app1", SlaArea.Recruitment, EnvId.Dub, null, "Technical Round", At("2026-11-06 09:00"))]))).Value!;
        Assert.Equal("Technical Round", string.Join(",", res.UnmappedStages));
        var rule = (await r.Sla.CreateAsync(Hr, Input("Time to interview", 5, area: SlaArea.Recruitment, start: "applied", end: "interview"))).Value!;
        Assert.Equal(1, (await r.Sla.SummaryAsync(Hr, null, SlaArea.Recruitment, null)).Value!.Rows.Single().Summary.Met);
        Assert.Equal(rule.Id, (await r.Sla.SummaryAsync(Hr, null, SlaArea.Recruitment, null)).Value!.Rows.Single().Rule.Id);
        Assert.Empty((await r.Sla.SummaryAsync(Hr, null, SlaArea.Exit, null)).Value!.Rows);
    }

    // ------- appraisals, lifecycle, sync status

    [Fact]
    public async Task Appraisals_count_not_started_as_late_after_the_deadline_and_show_progress_and_ratings()
    {
        var r = await Loaded();
        await r.Sync.IngestAsync(Hr, new HrSyncBatch(
            Cycles: [new("c25", "2025", null, new DateOnly(2026, 1, 31)), new("c26", "2026", null, new DateOnly(2026, 12, 15))],
            Appraisals:
            [
                new("E1", "c26", EnvId.Dub, "M1", AppraisalStatus.Done, 4), new("E2", "c26", EnvId.Dub, "M1", AppraisalStatus.NotStarted, null), new("E3", "c26", EnvId.Auh, "M2", AppraisalStatus.SelfReview, null),
                new("E1", "c25", EnvId.Dub, "M1", AppraisalStatus.Done, 5), new("E2", "c25", EnvId.Dub, "M1", AppraisalStatus.NotStarted, null),
            ]));
        var cur = (await r.Dir.AppraisalsAsync(Hr, null, null)).Value!;
        Assert.Equal("c26", cur.Cycle.Id);
        Assert.Equal(16, cur.DaysLeft);
        Assert.Equal(1, cur.NotStarted);
        Assert.Equal(0, cur.Late);
        Assert.Equal(1, cur.RatingDistribution[3]);
        Assert.Equal(1, (await r.Dir.AppraisalsAsync(Hr, "c26", EnvId.Auh)).Value!.SelfReview);
        var old = (await r.Dir.AppraisalsAsync(Hr, "c25", null)).Value!;
        Assert.Equal(1, old.Late);
        Assert.Equal(0, old.NotStarted);
        Assert.True(old.Open.Single().Late);
        Assert.Equal(Failure.NotFound, (await r.Dir.AppraisalsAsync(Hr, "zzz", null)).Error);
        Assert.Equal(2, (await r.Dir.CyclesAsync(Hr)).Value!.Count);
        var dept = cur.ByDepartment.Single(d => d.DepartmentId == 3);
        Assert.Equal(2, dept.Total);
        Assert.Equal(1, dept.Done);
    }

    [Fact]
    public async Task An_exit_past_the_last_day_with_access_not_removed_is_late()
    {
        var r = await Loaded();
        await r.Sync.IngestAsync(Hr, new HrSyncBatch(
            Cases: [new("x1", LifecycleKind.Exit, "E4", EnvId.Dub, 10, new DateOnly(2026, 11, 20)), new("o1", LifecycleKind.Onboarding, "E2", EnvId.Dub, 10, new DateOnly(2026, 12, 20))],
            Steps: [new("x1", "access_removed", LifecycleOwner.It, true, null), new("x1", "clearance", LifecycleOwner.Finance, false, null), new("o1", "accounts", LifecycleOwner.It, true, null)]));
        var all = (await r.Dir.LifecycleAsync(Hr, null, null)).Value!;
        Assert.Equal(1, all.Late);
        Assert.True(all.Cases.Single(c => c.Case.Id == "x1").Late);
        Assert.Equal(1, (await r.Dir.LifecycleAsync(Hr, LifecycleKind.Onboarding, null)).Value!.Cases.Count);
        Assert.Equal(0, (await r.Dir.LifecycleAsync(Hr, LifecycleKind.Exit, EnvId.Auh)).Value!.Cases.Count);
    }

    [Fact]
    public async Task Sync_status_is_ok_late_after_an_hour_or_not_connected()
    {
        var r = Make();
        Assert.True((await r.Dir.SyncStatusAsync(Hr)).Value!.All(x => x.State == "not_connected"));
        await r.Sync.IngestAsync(Hr, new HrSyncBatch(Employees: [new("E1", EnvId.Dub, 1, 10, null, true, new DateOnly(2025, 1, 1), true, null)]));
        var line = (await r.Dir.SyncStatusAsync(Hr)).Value!.Single(x => x.Model == "hr.employee");
        Assert.Equal("ok", line.State);
        Assert.Equal(1, line.Count);
        r.Clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal("late", (await r.Dir.SyncStatusAsync(Hr)).Value!.Single(x => x.Model == "hr.employee").State);
    }

    // ------- Excel upload

    private static byte[] Csv(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public async Task A_csv_upload_stores_the_valid_rows_returns_the_rejected_ones_and_recomputes_the_personas()
    {
        var r = await Loaded();
        var file = Csv("employee_ref,kpi_id,period,actual\nE1,101,2026-10,90\nE2,101,2026-10,45\nZZ,101,2026-10,10\nE1,100,2026-10,10\nE1,999,2026-10,10\nE1,101,2026-10,abc\nE4,101,2026-10,50\nE1,101,2026-13,50\nE3,101,2026-10,5\n");
        var res = (await r.Up.UploadAsync(Hr, "quality.csv", file)).Value!;
        Assert.Equal(9, res.Rows);
        Assert.Equal(2, res.Accepted);
        Assert.Equal(7, res.Rejected.Count);
        Assert.Contains("No employee", res.Rejected.Single(x => x.Row == 4).Reason);
        Assert.Contains("Odoo", res.Rejected.Single(x => x.Row == 5).Reason);
        Assert.Contains("No KPI", res.Rejected.Single(x => x.Row == 6).Reason);
        Assert.Contains("not a number", res.Rejected.Single(x => x.Row == 7).Reason);
        Assert.Contains("not active", res.Rejected.Single(x => x.Row == 8).Reason);
        Assert.Contains("period", res.Rejected.Single(x => x.Row == 9).Reason);
        Assert.Contains("job", res.Rejected.Single(x => x.Row == 10).Reason);
        var q = (await r.Dir.KpisAsync(Hr, 10, null, EnvId.Dub, "2026-10")).Value!.Single(x => x.Kpi.Id == 101);
        Assert.Equal(2, q.Scored);
        Assert.Equal(75m, q.AverageScore); // 90/90 = 100 and 45/90 = 50
        Assert.Equal(1, (await r.Up.ListAsync(Hr)).Value!.Count);
        Assert.Equal(1, r.Store.Files.Count);
        Assert.Contains(AuditKind.HrKpiUploaded, (await r.Audit.QueryAsync(new AuditQuery())).Items.Select(x => x.Kind));
    }

    [Fact]
    public async Task An_upload_takes_the_environment_the_employee_had_in_that_period()
    {
        var r = await Loaded();
        await r.Sync.IngestAsync(Hr, new HrSyncBatch(EnvMoves: [new("E1", EnvId.Auh, EnvId.Dub, new DateOnly(2026, 9, 15))]));
        await r.Up.UploadAsync(Hr, "q.csv", Csv("employee_ref,kpi_id,period,actual\nE1,101,2026-08,90\nE1,101,2026-10,90\n"));
        var all = await r.Store.ScoresAsync();
        Assert.Equal(EnvId.Auh, all.Single(s => s.KpiId == 101 && s.Period == "2026-08").EnvId);
        Assert.Equal(EnvId.Dub, all.Single(s => s.KpiId == 101 && s.Period == "2026-10").EnvId);
    }

    [Fact]
    public async Task An_xlsx_file_is_read_and_a_bad_file_or_header_is_refused()
    {
        var r = await Loaded();
        var xlsx = Xlsx([["employee_ref", "kpi_id", "period", "actual"], ["E1", "101", "2026-10", "81"], ["E2", "101", "2026-10", "90"]]);
        var res = (await r.Up.UploadAsync(Hr, "q.xlsx", xlsx)).Value!;
        Assert.Equal(2, res.Accepted);
        Assert.Equal(Failure.Invalid, (await r.Up.UploadAsync(Hr, "q.txt", Csv("x"))).Error);
        Assert.Equal(Failure.Invalid, (await r.Up.UploadAsync(Hr, "q.csv", Csv("employee,kpi\nE1,101"))).Error);
        Assert.Equal(Failure.Invalid, (await r.Up.UploadAsync(Hr, "q.xlsx", Csv("not a zip"))).Error);
        Assert.Equal(Failure.Invalid, (await r.Up.UploadAsync(Hr, "q.csv", [])).Error);
    }

    private static byte[] Xlsx(string[][] rows)
    {
        var shared = new List<string>();
        int Ix(string s) { var i = shared.IndexOf(s); if (i < 0) { shared.Add(s); i = shared.Count - 1; } return i; }
        var sheet = new StringBuilder("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
        for (var r = 0; r < rows.Length; r++)
        {
            sheet.Append($"<row r=\"{r + 1}\">");
            for (var c = 0; c < rows[r].Length; c++) sheet.Append($"<c r=\"{(char)('A' + c)}{r + 1}\" t=\"s\"><v>{Ix(rows[r][c])}</v></c>");
            sheet.Append("</row>");
        }
        sheet.Append("</sheetData></worksheet>");
        var ss = "<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" + string.Concat(shared.Select(s => $"<si><t>{s}</t></si>")) + "</sst>";
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            foreach (var (name, text) in new[] { ("xl/sharedStrings.xml", ss), ("xl/worksheets/sheet1.xml", sheet.ToString()) })
                using (var w = new StreamWriter(zip.CreateEntry(name).Open())) w.Write(text);
        }
        return ms.ToArray();
    }
}
