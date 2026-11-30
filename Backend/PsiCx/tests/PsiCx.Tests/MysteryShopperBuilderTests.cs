using System.Text.Json;
using PsiCx.Application;
using PsiCx.Domain;
using PsiCx.Infrastructure;
using PsiCx.Rules;
using static PsiCx.Domain.RoleId;

namespace PsiCx.Tests;

public class MsDynamicTests
{
    private static JsonElement J(object o) => JsonSerializer.SerializeToElement(o);
    private static MsOption Opt(string id, int score = 100, bool fails = false) => new(id, id, id, score, fails);
    private static MsQuestion Q(string id, MsQuestionType t, int weight = 0, bool critical = false, bool required = false, MsShowIf? showIf = null, MsOption[]? opts = null, MsAccept[]? accept = null) =>
        new(id, 0, id, id, t, opts, weight, critical, required, showIf, accept, null);
    private static Dictionary<string, JsonElement> A(params (string, object)[] a) => a.ToDictionary(x => x.Item1, x => J(x.Item2));

    private static readonly MsQuestion Parent = Q("p", MsQuestionType.Yesno, 40);
    private static readonly MsQuestion Child = Q("c", MsQuestionType.Rating, 60, required: true, showIf: new("p", ["yes"]));

    [Fact]
    public void A_question_shows_only_after_the_answer_it_depends_on_and_hidden_ones_are_never_required_or_scored()
    {
        var qs = new[] { Parent, Child };
        Assert.Equal("p", string.Join(",", MsDynamic.Visible(qs, A()).Select(q => q.Id)));
        Assert.Equal("p", string.Join(",", MsDynamic.Visible(qs, A(("p", "no"))).Select(q => q.Id)));
        Assert.Equal("p,c", string.Join(",", MsDynamic.Visible(qs, A(("p", "yes"))).Select(q => q.Id)));
        Assert.Empty(MsDynamic.Missing(qs, A(("p", "no"))));
        // a required question that becomes visible and has no answer is reported as missing
        Assert.Equal("c", string.Join(",", MsDynamic.Missing(qs, A(("p", "yes")))));
        // an answer given before a change hid it is dropped, and does not count
        var eff = MsDynamic.Effective(qs, A(("p", "no"), ("c", 5)));
        Assert.Equal("p", string.Join(",", eff.Keys));
        Assert.Equal(0, MsDynamic.Score(qs, A(("p", "no"), ("c", 5))).Score);
    }

    [Fact]
    public void Visibility_is_recursive_a_grandchild_needs_its_parent_shown_too()
    {
        var qs = new[] { Q("a", MsQuestionType.Yesno, 100), Q("b", MsQuestionType.Yesno, 0, showIf: new("a", ["yes"])), Q("c", MsQuestionType.Text, 0, showIf: new("b", ["yes"])) };
        Assert.Equal("a", string.Join(",", MsDynamic.Visible(qs, A(("a", "no"), ("b", "yes"))).Select(q => q.Id)));
        Assert.Equal("a,b,c", string.Join(",", MsDynamic.Visible(qs, A(("a", "yes"), ("b", "yes"))).Select(q => q.Id)));
    }

    [Fact]
    public void Score_is_by_weight_and_share_and_a_critical_no_is_a_critical_failure()
    {
        var qs = new[] { Q("y", MsQuestionType.Yesno, 50, critical: true), Q("r", MsQuestionType.Rating, 25), Q("s", MsQuestionType.Single, 25, opts: [Opt("good"), Opt("bad", 0)]) };
        var ok = MsDynamic.Score(qs, A(("y", "yes"), ("r", 5), ("s", "good")));
        Assert.Equal(100, ok.Score);
        Assert.False(ok.CriticalFailure);
        var mixed = MsDynamic.Score(qs, A(("y", "yes"), ("r", 3), ("s", "bad")));   // 50 + 25*0.5 + 0 = 62.5 -> 63
        Assert.Equal(63, mixed.Score);
        var crit = MsDynamic.Score(qs, A(("y", "no"), ("r", 5), ("s", "good")));
        Assert.Equal(50, crit.Score);
        Assert.True(crit.CriticalFailure);
        Assert.Equal("y", string.Join(",", crit.CriticalQuestionIds));
        Assert.Equal("critical", MsDynamic.Severity(crit.Score, crit.CriticalFailure));
        Assert.Equal("medium", MsDynamic.Severity(59, false));
        Assert.Equal("low", MsDynamic.Severity(60, false));
    }

    [Fact]
    public void A_rating_of_one_or_two_and_a_failing_option_are_critical_failures_and_a_checklist_is_capped_at_100()
    {
        var rating = Q("r", MsQuestionType.Rating, 100, critical: true);
        Assert.True(MsDynamic.Score([rating], A(("r", 2))).CriticalFailure);
        Assert.False(MsDynamic.Score([rating], A(("r", 3))).CriticalFailure);
        var single = Q("s", MsQuestionType.Dropdown, 100, critical: true, opts: [Opt("ok"), Opt("fail", 0, true)]);
        Assert.True(MsDynamic.Score([single], A(("s", "fail"))).CriticalFailure);
        var notCritical = Q("n", MsQuestionType.Yesno, 100);
        Assert.False(MsDynamic.Score([notCritical], A(("n", "no"))).CriticalFailure);
        var multi = Q("m", MsQuestionType.Multi, 100, opts: [Opt("a", 70), Opt("b", 70), Opt("c", 0)]);
        Assert.Equal(100, MsDynamic.Score([multi], A(("m", new[] { "a", "b" }))).Score);   // 140 capped to 100
        Assert.Equal(70, MsDynamic.Score([multi], A(("m", new[] { "a" }))).Score);
    }

    [Fact]
    public void The_score_is_rescaled_over_the_answered_questions_and_no_answer_means_no_score()
    {
        var qs = new[] { Q("a", MsQuestionType.Yesno, 50), Q("b", MsQuestionType.Yesno, 50) };
        Assert.Equal(100, MsDynamic.Score(qs, A(("a", "yes"))).Score);
        Assert.Equal(0, MsDynamic.Score(qs, A(("a", "no"))).Score);
        Assert.Null(MsDynamic.Score(qs, A()).Score);
        // text and file answers never score
        Assert.Null(MsDynamic.Score([Q("t", MsQuestionType.Text, 0)], A(("t", "hello"))).Score);
    }

    [Fact]
    public void Validation_catches_weights_not_adding_to_100_and_a_condition_on_a_later_question()
    {
        var weights = MsDynamic.Validate("x", null, [Q("a", MsQuestionType.Yesno, 60), Q("b", MsQuestionType.Yesno, 30)]);
        Assert.Contains(weights, p => p.Contains("add up to 90"));
        var later = MsDynamic.Validate("x", null, [Q("a", MsQuestionType.Yesno, 50, showIf: new("b", ["yes"])), Q("b", MsQuestionType.Yesno, 50)]);
        Assert.Contains(later, p => p.Contains("earlier question"));
        Assert.Empty(MsDynamic.Validate("x", null, [Q("a", MsQuestionType.Yesno, 50), Q("b", MsQuestionType.Yesno, 50, showIf: new("a", ["no"]))]));
    }

    [Fact]
    public void Validation_covers_name_text_options_scores_conditions_and_attachments()
    {
        Assert.Contains(MsDynamic.Validate(null, " ", [Q("a", MsQuestionType.Yesno, 100)]), p => p.Contains("needs a name"));
        Assert.Contains(MsDynamic.Validate("x", null, []), p => p.Contains("at least one question"));
        var noText = Q("a", MsQuestionType.Yesno, 100) with { TextEn = "", TextAr = "" };
        Assert.Contains(MsDynamic.Validate("x", null, [noText]), p => p.Contains("needs its text"));
        Assert.Contains(MsDynamic.Validate("x", null, [Q("a", MsQuestionType.Single, 100, opts: [Opt("one")])]), p => p.Contains("at least 2 answers"));
        Assert.Contains(MsDynamic.Validate("x", null, [Q("a", MsQuestionType.Single, 100, opts: [Opt("one", 120), Opt("two")])]), p => p.Contains("0 to 100"));
        Assert.Contains(MsDynamic.Validate("x", null, [Q("a", MsQuestionType.Yesno, 50), Q("b", MsQuestionType.Yesno, 50, showIf: new("a", []))]), p => p.Contains("at least one answer"));
        Assert.Contains(MsDynamic.Validate("x", null, [Q("a", MsQuestionType.Rating, 50), Q("b", MsQuestionType.Yesno, 50, showIf: new("a", ["x"]))]), p => p.Contains("yes/no or a choice"));
        Assert.Contains(MsDynamic.Validate("x", null, [Q("a", MsQuestionType.Yesno, 100), Q("f", MsQuestionType.File)]), p => p.Contains("what the shopper may attach"));
        Assert.Contains(MsDynamic.Validate("x", null, [Q("a", MsQuestionType.Yesno, 100), Q("t", MsQuestionType.Text, critical: true)]), p => p.Contains("cannot be critical"));
        Assert.Empty(MsDynamic.Validate("x", null, [Q("a", MsQuestionType.Yesno, 100), Q("f", MsQuestionType.File, accept: [MsAccept.Photo])]));
    }

    [Fact]
    public void The_access_rule_is_the_manager_always_a_shopper_and_otherwise_the_persons_own_switch_defaulting_on_for_the_cx_team()
    {
        Assert.True(MsDynamic.HasAccess(Cxmgr, false));
        Assert.True(MsDynamic.HasAccess(Shopper, null));
        Assert.True(MsDynamic.HasAccess(Cxteam, null));
        Assert.False(MsDynamic.HasAccess(Cxteam, false));
        Assert.False(MsDynamic.HasAccess(Auditmkt, null));
        Assert.True(MsDynamic.HasAccess(Auditmkt, true));
        Assert.False(MsDynamic.HasAccess(Cxteam, true, disabled: true));
    }

    [Fact]
    public void Answer_shapes_are_checked_against_their_question()
    {
        Assert.Null(MsDynamic.CheckValue(Q("a", MsQuestionType.Yesno), J("yes")));
        Assert.NotNull(MsDynamic.CheckValue(Q("a", MsQuestionType.Yesno), J("maybe")));
        Assert.NotNull(MsDynamic.CheckValue(Q("a", MsQuestionType.Rating), J(6)));
        Assert.Null(MsDynamic.CheckValue(Q("a", MsQuestionType.Rating), J(5)));
        Assert.NotNull(MsDynamic.CheckValue(Q("a", MsQuestionType.Single, opts: [Opt("a"), Opt("b")]), J("zzz")));
        Assert.NotNull(MsDynamic.CheckValue(Q("a", MsQuestionType.Multi, opts: [Opt("a"), Opt("b")]), J(new[] { "a", "a" })));
        Assert.NotNull(MsDynamic.CheckValue(Q("a", MsQuestionType.File), J(Enumerable.Range(0, 11).Select(i => $"f{i}").ToArray())));
        Assert.Null(MsDynamic.CheckValue(Q("a", MsQuestionType.File), J(new[] { "f1", "f2" })));
    }
}

public class MsBuilderServiceTests
{
    private static readonly Actor Mgr = new("u-mgr", "mgr@psi.sample", Cxmgr);
    private static readonly Actor Team = new("u-team", "team@psi.sample", Cxteam);
    private static readonly Actor Mkt = new("u-mkt", "mkt@psi.sample", Auditmkt);
    private static readonly Actor Super = new("u-super", "super@psi.sample", Admin);
    private static readonly Actor Shop = new("u-shop", "shop@psi.sample", Shopper);
    private static readonly Actor Shop2 = new("u-shop2", "shop2@psi.sample", Shopper);
    private static readonly Actor Env1 = new("u-env", "env@psi.sample", Envmgmt, EnvId.Dub);

    private sealed record Rig(MsChecklistService Checklists, MsScenarioService Scenarios, MsAssignmentService Tasks, UserService Users, IUserStore Store, MsInboxSource Inbox, AuditService Audit, FakeClock Clock);

    private static PortalUser U(string id, RoleId role, bool? ms = null, UserStatus st = UserStatus.Active) =>
        new(id, $"{id}@psi.sample", id, role, null, null, st, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, null, false, ms);

    private static async Task<Rig> Make()
    {
        var clock = new FakeClock(DateTimeOffset.Parse("2026-11-29T06:00:00Z"));
        var audit = new AuditService(new InMemoryAuditStore(), clock);
        var users = new InMemoryUserStore();
        foreach (var u in new[] { U("u-mgr", Cxmgr), U("u-team", Cxteam), U("u-mkt", Auditmkt), U("u-super", Admin), U("u-shop", Shopper), U("u-shop2", Shopper), U("u-env", Envmgmt), U("u-ex", Exec) }) await users.AddAsync(u);
        var gate = new MsAccessGate(users);
        var cks = new InMemoryMsChecklistStore();
        var scs = new InMemoryMsScenarioStore();
        var asg = new InMemoryMsAssignmentStore();
        return new Rig(new MsChecklistService(cks, new NoBuiltinChecklists(), gate, audit, clock), new MsScenarioService(scs, gate, audit, clock),
            new MsAssignmentService(asg, cks, scs, users, gate, audit, clock), new UserService(users, new InMemoryCustomRoleStore(), audit, clock), users, new MsInboxSource(cks, scs), audit, clock);
    }

    private static MsOption Opt(string id, int score = 100, bool fails = false) => new(id, id, id, score, fails);
    private static MsQuestion Q(string id, MsQuestionType t, int weight = 0, bool critical = false, bool required = false, MsShowIf? showIf = null, MsOption[]? opts = null, MsAccept[]? accept = null) =>
        new(id, 0, id, id, t, opts, weight, critical, required, showIf, accept, null);

    private static MsChecklistInput Valid(string name = "Branch visit") => new(name, null, ProductId.Re, MsChannel.Branch,
        [Q("greet", MsQuestionType.Yesno, 50, critical: true, required: true), Q("why", MsQuestionType.Text, 0, showIf: new("greet", ["no"])), Q("tone", MsQuestionType.Rating, 50, required: true)]);

    private static JsonElement J(object o) => JsonSerializer.SerializeToElement(o);
    private static void Is403(IEnumerable<Failure?> all) { var l = all.ToList(); Assert.True(l.Count > 10 && l.All(f => f == Failure.Forbidden)); }

    private static async Task<MsChecklist> Published(Rig r, string name = "Branch visit")
    {
        var c = (await r.Checklists.CreateAsync(Team, Valid(name))).Value!;
        await r.Checklists.SubmitAsync(Team, c.Id);
        return (await r.Checklists.PublishAsync(Mgr, c.Id)).Value!;
    }

    [Fact]
    public async Task The_screen_keeps_its_own_ids_and_deletes_only_drafts()
    {
        var r = await Make();
        var c = (await r.Checklists.CreateAsync(Team, Valid(), withId: "clx-abc123")).Value!;
        Assert.Equal("clx-abc123", c.Id);
        Assert.Equal("clx-abc123", c.FamilyId);
        Assert.Equal(Failure.Conflict, (await r.Checklists.CreateAsync(Team, Valid(), withId: "clx-abc123")).Error);
        Assert.Equal(Failure.Invalid, (await r.Checklists.CreateAsync(Team, Valid(), withId: "bad id!")).Error);
        await r.Checklists.SubmitAsync(Team, c.Id);
        Assert.Equal(Failure.Conflict, (await r.Checklists.DeleteDraftAsync(Team, c.Id)).Error); // waiting for approval
        await r.Checklists.PublishAsync(Mgr, c.Id);
        var v2 = (await r.Checklists.NewVersionAsync(Team, c.Id, withId: "clx-abc123-v2")).Value!;
        Assert.Equal(("clx-abc123-v2", 2, "clx-abc123"), (v2.Id, v2.Version, v2.FamilyId));
        Assert.True((await r.Checklists.DeleteDraftAsync(Team, v2.Id)).IsOk);
        Assert.Equal(Failure.NotFound, (await r.Checklists.GetAsync(Team, v2.Id)).Error);
        Assert.Equal(Failure.Forbidden, (await r.Checklists.DeleteDraftAsync(Shop, c.Id)).Error);
        var s = (await r.Scenarios.CreateAsync(Team, new MsScenarioInput("Ask for price", null, "Disclosure", null, MsChannel.Phone), withId: "scx-1")).Value!;
        Assert.Equal("scx-1", s.Id);
    }

    [Fact]
    public async Task The_team_drafts_and_submits_the_manager_publishes_and_the_team_cannot()
    {
        var r = await Make();
        var c = (await r.Checklists.CreateAsync(Team, Valid())).Value!;
        Assert.Equal(MsStatus.Draft, c.Status);
        Assert.Equal(1, c.Version);
        Assert.Equal("1,2,3", string.Join(",", c.Questions.Select(q => q.Position)));
        Assert.Equal(Failure.Forbidden, (await r.Checklists.PublishAsync(Team, c.Id)).Error);          // a CX team member cannot publish
        Assert.Equal(Failure.Forbidden, (await r.Checklists.SendBackAsync(Team, c.Id, "x")).Error);
        Assert.Equal(Failure.Forbidden, (await r.Checklists.SubmitAsync(Mgr, c.Id)).Error);              // the manager publishes directly
        var pending = (await r.Checklists.SubmitAsync(Team, c.Id)).Value!;
        Assert.Equal(MsStatus.Pending, pending.Status);
        Assert.Equal("u-team", pending.SubmittedBy);
        var pub = (await r.Checklists.PublishAsync(Mgr, c.Id)).Value!;
        Assert.Equal(MsStatus.Published, pub.Status);
        Assert.Equal("u-mgr", pub.DecidedBy);
        // the manager can also publish a draft directly
        var direct = (await r.Checklists.CreateAsync(Mgr, Valid("Direct"))).Value!;
        Assert.Equal(MsStatus.Published, (await r.Checklists.PublishAsync(Mgr, direct.Id)).Value!.Status);
    }

    [Fact]
    public async Task Submit_and_publish_validate_with_the_list_of_problems_but_a_draft_is_saved_as_it_is()
    {
        var r = await Make();
        var bad = new MsChecklistInput("", null, ProductId.Re, MsChannel.Phone, [Q("a", MsQuestionType.Yesno, 60)]);
        var c = (await r.Checklists.CreateAsync(Team, bad)).Value!;
        var s = await r.Checklists.SubmitAsync(Team, c.Id);
        Assert.Equal(Failure.Invalid, s.Error);
        Assert.Contains(s.Details!, p => p.Contains("needs a name"));
        Assert.Contains(s.Details!, p => p.Contains("add up to 60"));
        var p2 = await r.Checklists.PublishAsync(Mgr, c.Id);
        Assert.Equal(Failure.Invalid, p2.Error);
        Assert.NotEmpty(p2.Details!);
        Assert.Equal(MsStatus.Draft, (await r.Checklists.GetAsync(Mgr, c.Id)).Value!.Status);
    }

    [Fact]
    public async Task Send_back_needs_a_note_and_the_writer_fixes_and_resubmits()
    {
        var r = await Make();
        var c = (await r.Checklists.CreateAsync(Team, Valid())).Value!;
        await r.Checklists.SubmitAsync(Team, c.Id);
        Assert.Equal(Failure.Invalid, (await r.Checklists.SendBackAsync(Mgr, c.Id, " ")).Error);
        var back = (await r.Checklists.SendBackAsync(Mgr, c.Id, "Weights are off")).Value!;
        Assert.Equal(MsStatus.SentBack, back.Status);
        Assert.Equal("Weights are off", back.Note);
        Assert.Equal(Failure.Conflict, (await r.Checklists.SendBackAsync(Mgr, c.Id, "again")).Error);   // only a waiting one goes back
        Assert.Equal(MsStatus.SentBack, (await r.Checklists.UpdateAsync(Team, c.Id, Valid("Renamed"))).Value!.Status);
        Assert.Equal(MsStatus.Pending, (await r.Checklists.SubmitAsync(Team, c.Id)).Value!.Status);
    }

    [Fact]
    public async Task Publishing_a_new_version_retires_the_previous_one_and_one_published_per_family_remains()
    {
        var r = await Make();
        var v1 = await Published(r);
        Assert.Equal(Failure.Conflict, (await r.Checklists.UpdateAsync(Team, v1.Id, Valid())).Error);      // a published version is never edited
        var v2 = (await r.Checklists.NewVersionAsync(Team, v1.Id)).Value!;
        Assert.Equal(2, v2.Version);
        Assert.Equal(v1.FamilyId, v2.FamilyId);
        Assert.Equal(MsStatus.Draft, v2.Status);
        Assert.Equal(Failure.Conflict, (await r.Checklists.NewVersionAsync(Team, v1.Id)).Error);          // one open edit at a time
        Assert.Equal(MsStatus.Published, (await r.Checklists.PublishAsync(Mgr, v2.Id)).Value!.Status);
        var all = (await r.Checklists.ListAsync(Mgr, null, v1.FamilyId)).Value!;
        Assert.Equal("2:published,1:retired", string.Join(",", all.Select(c => $"{c.Version}:{c.Status.ToString().ToLowerInvariant()}")));
        Assert.Single(all, c => c.Status == MsStatus.Published);
        Assert.Equal(Failure.Conflict, (await r.Checklists.NewVersionAsync(Team, v1.Id)).Error);          // the retired one cannot start a version
    }

    [Fact]
    public async Task A_visit_keeps_the_version_it_was_sent_with()
    {
        var r = await Make();
        var v1 = await Published(r);
        var sent = (await r.Tasks.DistributeAsync(Team, new MsDistribute(v1.Id, null, "u-shop", r.Clock.Now.AddDays(3), MsDelivery.Portal, "auh", null, "br-auh-reem"))).Value!.Assignment;
        var v2 = (await r.Checklists.NewVersionAsync(Team, v1.Id)).Value!;
        await r.Checklists.UpdateAsync(Team, v2.Id, Valid("Branch visit v2") with { Questions = [Q("only", MsQuestionType.Yesno, 100)] });
        await r.Checklists.SubmitAsync(Team, v2.Id);
        await r.Checklists.PublishAsync(Mgr, v2.Id);
        var detail = (await r.Tasks.DetailAsync(Team, sent.Id)).Value!;
        Assert.Equal(v1.Id, detail.Assignment.ChecklistId);
        Assert.Equal(1, detail.Checklist.Version);
        Assert.Equal(MsStatus.Retired, detail.Checklist.Status);
        Assert.Equal("greet,why,tone", string.Join(",", detail.Checklist.Questions.Select(q => q.Id)));
        // and the shopper still sees the old questions
        Assert.Equal("greet,why,tone", string.Join(",", (await r.Tasks.OpenMineAsync(Shop, sent.Id)).Value!.Questions.Select(q => q.Id)));
        // a retired version is no longer sent to anyone
        Assert.Equal(Failure.Conflict, (await r.Tasks.DistributeAsync(Team, new MsDistribute(v1.Id, null, "u-shop", r.Clock.Now.AddDays(3), MsDelivery.Portal, "auh", null, "br-auh-reem"))).Error);
    }

    [Fact]
    public async Task A_person_without_access_gets_403_on_every_cx_side_endpoint_and_the_switch_decides()
    {
        var r = await Make();
        var c = await Published(r);
        var s = (await r.Scenarios.CreateAsync(Team, new MsScenarioInput("Ask for a discount", null, "Pricing", null, MsChannel.Branch))).Value!;
        async Task<IEnumerable<Failure?>> Probe(Actor a) => new Failure?[]
        {
            (await r.Checklists.ListAsync(a, null, null)).Error, (await r.Checklists.GetAsync(a, c.Id)).Error, (await r.Checklists.CreateAsync(a, Valid())).Error,
            (await r.Checklists.UpdateAsync(a, c.Id, Valid())).Error, (await r.Checklists.SubmitAsync(a, c.Id)).Error, (await r.Checklists.PublishAsync(a, c.Id)).Error,
            (await r.Checklists.SendBackAsync(a, c.Id, "n")).Error, (await r.Checklists.NewVersionAsync(a, c.Id)).Error, (await r.Checklists.CopyFromAsync(a, c.Id)).Error,
            (await r.Scenarios.ListAsync(a, null, null)).Error, (await r.Scenarios.GetAsync(a, s.Id)).Error, (await r.Scenarios.CreateAsync(a, new MsScenarioInput("x", null, "y", null, MsChannel.App))).Error,
            (await r.Scenarios.PublishAsync(a, s.Id)).Error, (await r.Tasks.ListAsync(a, null)).Error,
            (await r.Tasks.DistributeAsync(a, new MsDistribute(c.Id, null, "u-shop", r.Clock.Now.AddDays(1), MsDelivery.Portal, "auh", null, "br-auh-reem"))).Error, (await r.Tasks.DetailAsync(a, "x")).Error,
        };
        Is403(await Probe(Mkt));                    // Internal Audit and Marketing: off by default
        Is403(await Probe(Env1));
        Is403(await Probe(Shop));                   // a shopper has only My tasks
        Assert.Equal(Failure.Unauthenticated, (await r.Checklists.ListAsync(null, null, null)).Error);
        // the CX manager gives it to the Internal Audit and Marketing Lead: "others with access" create and submit, but cannot publish
        Assert.True((await r.Users.SetMsAccessAsync(Mgr, "u-mkt", true)).IsOk);
        var mine = (await r.Checklists.CreateAsync(Mkt, Valid("From audit"))).Value!;
        Assert.Equal(MsStatus.Pending, (await r.Checklists.SubmitAsync(Mkt, mine.Id)).Value!.Status);
        Assert.Equal(Failure.Forbidden, (await r.Checklists.PublishAsync(Mkt, mine.Id)).Error);
        // and takes it from a CX team member
        Assert.True((await r.Checklists.ListAsync(Team, null, null)).IsOk);
        await r.Users.SetMsAccessAsync(Mgr, "u-team", false);
        Assert.Equal(Failure.Forbidden, (await r.Checklists.ListAsync(Team, null, null)).Error);
        Assert.Equal(Failure.Forbidden, (await r.Tasks.DistributeAsync(Team, new MsDistribute(c.Id, null, "u-shop", r.Clock.Now.AddDays(1), MsDelivery.Portal, "auh", null, "br-auh-reem"))).Error);
        // back to the default
        await r.Users.SetMsAccessAsync(Mgr, "u-team", null);
        Assert.True((await r.Checklists.ListAsync(Team, null, null)).IsOk);
        // the CX manager keeps access whatever the switch says
        Assert.True((await r.Checklists.ListAsync(Mgr, null, null)).IsOk);
    }

    [Fact]
    public async Task Only_the_cx_manager_or_the_super_admin_sets_access_it_is_fixed_for_some_roles_locked_when_disabled_and_audited()
    {
        var r = await Make();
        Assert.Equal(Failure.Forbidden, (await r.Users.SetMsAccessAsync(Team, "u-mkt", true)).Error);
        Assert.Equal(Failure.Forbidden, (await r.Users.SetMsAccessAsync(Mkt, "u-mkt", true)).Error);
        Assert.Equal(Failure.Unauthenticated, (await r.Users.SetMsAccessAsync(null, "u-mkt", true)).Error);
        Assert.Equal(Failure.NotFound, (await r.Users.SetMsAccessAsync(Mgr, "nobody", true)).Error);
        Assert.True((await r.Users.SetMsAccessAsync(Super, "u-mkt", true)).IsOk);
        Assert.Equal(true, (await r.Store.GetAsync("u-mkt"))!.MsAccess);
        foreach (var fixedId in new[] { "u-mgr", "u-shop", "u-super" }) Assert.Equal(Failure.Conflict, (await r.Users.SetMsAccessAsync(Mgr, fixedId, false)).Error);
        await r.Store.UpdateAsync(U("u-ex", Exec, null, UserStatus.Disabled));
        Assert.Equal(Failure.Conflict, (await r.Users.SetMsAccessAsync(Mgr, "u-ex", true)).Error);
        await r.Users.SetMsAccessAsync(Mgr, "u-team", false);
        var log = (await r.Audit.QueryAsync(Super, new AuditQuery())).Value!.Items;
        Assert.Contains(log, e => e.Kind == AuditKind.MsAccessGranted && e.Detail.En.Contains("u-mkt@psi.sample") && e.UserId == "u-super");
        Assert.Contains(log, e => e.Kind == AuditKind.MsAccessRevoked && e.Detail.En.Contains("u-team@psi.sample") && e.UserId == "u-mgr");
    }

    [Fact]
    public async Task Create_submit_publish_and_send_back_are_audited_and_the_inbox_tells_the_manager_and_the_writer()
    {
        var r = await Make();
        var c = (await r.Checklists.CreateAsync(Team, Valid())).Value!;
        await r.Checklists.SubmitAsync(Team, c.Id);
        var s = (await r.Scenarios.CreateAsync(Team, new MsScenarioInput("Walk-in", null, "Greeting", null, MsChannel.Branch))).Value!;
        await r.Scenarios.SubmitAsync(Team, s.Id);
        var mgrRows = await r.Inbox.ItemsAsync(Mgr, r.Clock.Now);
        Assert.Equal(2, mgrRows.Count(i => i.Kind == InboxKind.Approve));
        Assert.Empty(await r.Inbox.ItemsAsync(Mkt, r.Clock.Now));
        await r.Checklists.SendBackAsync(Mgr, c.Id, "Add a rating");
        await r.Scenarios.PublishAsync(Mgr, s.Id);
        var writer = await r.Inbox.ItemsAsync(Team, r.Clock.Now);
        Assert.Contains(writer, i => i.Id == $"msck-back:{c.Id}" && i.Text.En.Contains("Add a rating"));
        Assert.Contains(writer, i => i.Id == $"mssc-pub:{s.Id}");
        Assert.DoesNotContain(await r.Inbox.ItemsAsync(Mgr, r.Clock.Now), i => i.Kind == InboxKind.Approve);
        Assert.DoesNotContain(await r.Inbox.ItemsAsync(Team, r.Clock.Now.AddDays(8)), i => i.Id.StartsWith("mssc-pub"));
        var log = (await r.Audit.QueryAsync(Super, new AuditQuery())).Value!.Items.Select(e => e.Detail.En).ToList();
        Assert.Contains(log, d => d.StartsWith("Created Mystery shopper checklist draft"));
        Assert.Contains(log, d => d.Contains("for approval"));
        Assert.Contains(log, d => d.Contains("back with a note"));
        Assert.Contains(log, d => d.StartsWith("Published Mystery shopper scenario"));
    }

    [Fact]
    public async Task Scenarios_follow_the_same_approval_and_a_published_one_is_changed_by_copying()
    {
        var r = await Make();
        var s = (await r.Scenarios.CreateAsync(Team, new MsScenarioInput("Walk-in", null, "", null, MsChannel.Branch))).Value!;
        Assert.Equal(Failure.Invalid, (await r.Scenarios.SubmitAsync(Team, s.Id)).Error);               // says what it tests
        await r.Scenarios.UpdateAsync(Team, s.Id, new MsScenarioInput("Walk-in", null, "Greeting", null, MsChannel.Branch));
        await r.Scenarios.SubmitAsync(Team, s.Id);
        Assert.Equal(Failure.Forbidden, (await r.Scenarios.PublishAsync(Team, s.Id)).Error);
        Assert.Equal(Failure.Invalid, (await r.Scenarios.SendBackAsync(Mgr, s.Id, "")).Error);
        await r.Scenarios.PublishAsync(Mgr, s.Id);
        Assert.Equal(Failure.Conflict, (await r.Scenarios.UpdateAsync(Team, s.Id, new MsScenarioInput("x", null, "y", null, MsChannel.Branch))).Error);
        var copy = (await r.Scenarios.CopyFromAsync(Team, s.Id)).Value!;
        Assert.Equal(MsStatus.Draft, copy.Status);
        Assert.NotEqual(s.Id, copy.Id);
        Assert.Equal("s", string.Join("", (await r.Scenarios.ListAsync(Mgr, MsStatus.Published, MsChannel.Branch)).Value!.Select(x => "s")));
        Assert.Empty((await r.Scenarios.ListAsync(Mgr, MsStatus.Published, MsChannel.Phone)).Value!);
    }

    [Fact]
    public async Task Copy_from_a_built_checklist_makes_a_new_family_and_an_unknown_built_in_is_not_found()
    {
        var r = await Make();
        var v1 = await Published(r);
        var copy = (await r.Checklists.CopyFromAsync(Team, v1.Id)).Value!;
        Assert.Equal(MsStatus.Draft, copy.Status);
        Assert.Equal(1, copy.Version);
        Assert.NotEqual(v1.FamilyId, copy.FamilyId);
        Assert.Equal(v1.Questions.Count, copy.Questions.Count);
        Assert.Equal(Failure.NotFound, (await r.Checklists.CopyFromAsync(Team, "builtin-1")).Error);
    }

    [Fact]
    public async Task Distribution_checks_the_checklist_the_scenario_the_shopper_and_the_delivery_mode()
    {
        var r = await Make();
        var c = await Published(r);
        var audio = (await r.Checklists.CreateAsync(Mgr, Valid("With audio") with { Questions = [Q("a", MsQuestionType.Yesno, 100), Q("f", MsQuestionType.File, accept: [MsAccept.Audio, MsAccept.Photo])] })).Value!;
        await r.Checklists.PublishAsync(Mgr, audio.Id);
        var due = r.Clock.Now.AddDays(3);
        Assert.Contains(MsDelivery.WaFlow, MsAssignmentService.Available(c));
        Assert.DoesNotContain(MsDelivery.WaFlow, MsAssignmentService.Available(audio));
        Assert.Equal(Failure.Invalid, (await r.Tasks.DistributeAsync(Team, new MsDistribute(audio.Id, null, "u-shop", due, MsDelivery.WaFlow, "auh", null, "br-auh-reem"))).Error);
        Assert.True((await r.Tasks.DistributeAsync(Team, new MsDistribute(audio.Id, null, "u-shop", due, MsDelivery.WaLink, "auh", null, "br-auh-reem"))).IsOk);
        Assert.Equal(Failure.Invalid, (await r.Tasks.DistributeAsync(Team, new MsDistribute(c.Id, null, "u-team", due, MsDelivery.Portal, "auh", null, "br-auh-reem"))).Error);          // not a shopper
        Assert.Equal(Failure.Invalid, (await r.Tasks.DistributeAsync(Team, new MsDistribute(c.Id, null, "u-shop", r.Clock.Now.AddHours(-1), MsDelivery.Portal, "auh", null, "br-auh-reem"))).Error);
        Assert.Equal(Failure.NotFound, (await r.Tasks.DistributeAsync(Team, new MsDistribute("nope", null, "u-shop", due, MsDelivery.Portal, "auh", null, "br-auh-reem"))).Error);
        var draftScenario = (await r.Scenarios.CreateAsync(Team, new MsScenarioInput("x", null, "y", null, MsChannel.Branch))).Value!;
        Assert.Equal(Failure.Invalid, (await r.Tasks.DistributeAsync(Team, new MsDistribute(c.Id, draftScenario.Id, "u-shop", due, MsDelivery.Portal, "auh", null, "br-auh-reem"))).Error);
        // link modes get a token (shown once, stored as a hash); portal and in-chat modes get none
        var link = (await r.Tasks.DistributeAsync(Team, new MsDistribute(c.Id, null, "u-shop", due, MsDelivery.SmsLink, "auh", null, "br-auh-reem"))).Value!;
        Assert.NotNull(link.Token);
        Assert.NotEqual(link.Token, link.Assignment.TokenHash);
        Assert.Equal(due + TimeSpan.FromDays(2), link.Assignment.TokenExpiresAt);
        Assert.Null((await r.Tasks.DistributeAsync(Team, new MsDistribute(c.Id, null, "u-shop", due, MsDelivery.Portal, "auh", null, "br-auh-reem"))).Value!.Token);
        Assert.Null((await r.Tasks.DistributeAsync(Team, new MsDistribute(c.Id, null, "u-shop", due, MsDelivery.WaFlow, "auh", null, "br-auh-reem"))).Value!.Token);
    }

    [Fact]
    public async Task The_token_page_saves_as_the_shopper_goes_hides_scores_and_is_closed_after_submit_or_expiry()
    {
        var r = await Make();
        var c = await Published(r);
        var sent = (await r.Tasks.DistributeAsync(Team, new MsDistribute(c.Id, null, "u-shop", r.Clock.Now.AddDays(1), MsDelivery.EmailLink, "auh", null, "br-auh-reem"))).Value!;
        var t = sent.Token!;
        var open = (await r.Tasks.OpenByTokenAsync(t)).Value!;
        Assert.Equal(MsAssignmentStatus.Sent, open.Status);
        Assert.Contains("greet", open.Questions.Select(q => q.Id));
        Assert.DoesNotContain("score", JsonSerializer.Serialize(open, PsiJson.Create()).ToLowerInvariant());   // the shopper never sees scoring
        Assert.Equal(Failure.NotFound, (await r.Tasks.OpenByTokenAsync("wrong-token")).Error);
        // save as they go, come back later
        Assert.Equal(MsAssignmentStatus.InProgress, (await r.Tasks.SaveByTokenAsync(t, new Dictionary<string, JsonElement> { ["greet"] = J("no") })).Value!.Status);
        var back = (await r.Tasks.OpenByTokenAsync(t)).Value!;
        Assert.Equal("no", back.Answers["greet"].GetString());
        // the follow-up shows after "no"; changing the answer hides it again and drops what was typed
        await r.Tasks.SaveByTokenAsync(t, new Dictionary<string, JsonElement> { ["why"] = J("rude") });
        Assert.Equal("rude", (await r.Tasks.OpenByTokenAsync(t)).Value!.Answers["why"].GetString());
        await r.Tasks.SaveByTokenAsync(t, new Dictionary<string, JsonElement> { ["greet"] = J("yes") });
        Assert.False((await r.Tasks.OpenByTokenAsync(t)).Value!.Answers.ContainsKey("why"));
        // bad shapes and unknown questions are refused with the list
        var bad = await r.Tasks.SaveByTokenAsync(t, new Dictionary<string, JsonElement> { ["tone"] = J(9), ["zzz"] = J("x") });
        Assert.Equal(Failure.Invalid, bad.Error);
        Assert.Equal(2, bad.Details!.Count);
        // a required question is missing
        var miss = await r.Tasks.SubmitByTokenAsync(t);
        Assert.Equal(Failure.Invalid, miss.Error);
        Assert.Contains(miss.Details!, d => d.Contains("tone"));
        await r.Tasks.SaveByTokenAsync(t, new Dictionary<string, JsonElement> { ["tone"] = J(5) });
        var done = (await r.Tasks.SubmitByTokenAsync(t)).Value!;
        Assert.Equal(100, done.Score);
        Assert.Equal("low", done.Severity);
        // the link is closed once submitted
        Assert.Equal(Failure.NotFound, (await r.Tasks.OpenByTokenAsync(t)).Error);
        Assert.Equal(Failure.NotFound, (await r.Tasks.SaveByTokenAsync(t, new Dictionary<string, JsonElement> { ["tone"] = J(1) })).Error);
        // a link past due + 2 days is closed
        var late = (await r.Tasks.DistributeAsync(Team, new MsDistribute(c.Id, null, "u-shop", r.Clock.Now.AddDays(1), MsDelivery.SmsLink, "auh", null, "br-auh-reem"))).Value!;
        r.Clock.Advance(TimeSpan.FromDays(3.1));
        Assert.Equal(Failure.NotFound, (await r.Tasks.OpenByTokenAsync(late.Token!)).Error);
    }

    [Fact]
    public async Task Submit_recomputes_the_score_and_critical_failure_on_the_server_and_the_cx_side_reads_the_stored_result()
    {
        var r = await Make();
        var c = await Published(r);
        var a = (await r.Tasks.DistributeAsync(Team, new MsDistribute(c.Id, null, "u-shop", r.Clock.Now.AddDays(2), MsDelivery.Portal, "auh", null, "br-auh-reem"))).Value!.Assignment;
        await r.Tasks.SaveMineAsync(Shop, a.Id, new Dictionary<string, JsonElement> { ["greet"] = J("no"), ["why"] = J("did not greet"), ["tone"] = J(4) });
        var res = (await r.Tasks.SubmitMineAsync(Shop, a.Id)).Value!;
        Assert.Equal(38, res.Score);               // 50*0 + 50*0.75 = 37.5 -> 38
        Assert.True(res.CriticalFailure);
        Assert.Equal("critical", res.Severity);
        var stored = (await r.Tasks.DetailAsync(Team, a.Id)).Value!;
        Assert.Equal(MsAssignmentStatus.Submitted, stored.Assignment.Status);
        Assert.Equal(38, stored.Assignment.Score);
        Assert.Equal("greet", string.Join(",", stored.Assignment.CriticalQuestionIds!));
        Assert.Equal(Failure.Conflict, (await r.Tasks.SubmitMineAsync(Shop, a.Id)).Error);
        Assert.Equal(Failure.Conflict, (await r.Tasks.SaveMineAsync(Shop, a.Id, new Dictionary<string, JsonElement> { ["tone"] = J(5) })).Error);
    }

    [Fact]
    public async Task A_shopper_sees_only_their_own_tasks_and_a_task_of_someone_else_looks_missing()
    {
        var r = await Make();
        var c = await Published(r);
        var mine = (await r.Tasks.DistributeAsync(Team, new MsDistribute(c.Id, null, "u-shop", r.Clock.Now.AddDays(2), MsDelivery.Portal, "auh", null, "br-auh-reem"))).Value!.Assignment;
        await r.Tasks.DistributeAsync(Team, new MsDistribute(c.Id, null, "u-shop2", r.Clock.Now.AddDays(2), MsDelivery.Portal, "auh", null, "br-auh-reem"));
        Assert.Equal(mine.Id, string.Join(",", (await r.Tasks.MineAsync(Shop)).Value!.Select(a => a.Id)));
        Assert.Equal(Failure.NotFound, (await r.Tasks.OpenMineAsync(Shop2, mine.Id)).Error);
        Assert.Equal(Failure.NotFound, (await r.Tasks.SaveMineAsync(Shop2, mine.Id, new Dictionary<string, JsonElement>())).Error);
        Assert.Equal(Failure.NotFound, (await r.Tasks.SubmitMineAsync(Shop2, mine.Id)).Error);
        Assert.Equal(Failure.Forbidden, (await r.Tasks.MineAsync(Team)).Error);
        Assert.Equal(Failure.Forbidden, (await r.Tasks.OpenMineAsync(Team, mine.Id)).Error);
        Assert.Equal(Failure.Unauthenticated, (await r.Tasks.MineAsync(null)).Error);
    }
}
