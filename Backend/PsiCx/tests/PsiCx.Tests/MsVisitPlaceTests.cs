using System.Text.Json;
using PsiCx.Application;
using PsiCx.Domain;
using PsiCx.Infrastructure;
using PsiCx.Infrastructure.Postgres;
using static PsiCx.Domain.RoleId;

namespace PsiCx.Tests;

/// <summary>30 Nov: where a mystery shopper visit happens (Mystery-Shopper-Visit-Place-Backend-Spec.md), and who proposes a case's actions.</summary>
public class MsVisitPlaceTests
{
    private static readonly Actor Mgr = new("u-mgr", "mgr@psi.sample", Cxmgr);
    private static readonly Actor Team = new("u-team", "team@psi.sample", Cxteam);
    private static readonly Actor Shop = new("u-shop", "shop@psi.sample", Shopper);
    private static readonly Actor EnvDubai = new("u-envd", "env.dub@psi.sample", Envmgmt, EnvId.Dub);
    private static readonly Actor LeadAuh = new("u-lead", "lead@psi.sample", Teamlead);

    private sealed record Rig(MsChecklistService Checklists, MsAssignmentService Tasks, ShopperCaseService Cases, SettingsService Settings, InMemoryAuditStore Audit, FakeClock Clock);

    private static PortalUser U(string id, RoleId role, bool? ms = null) =>
        new(id, $"{id}@psi.sample", id, role, null, null, UserStatus.Active, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, null, false, ms);

    private static async Task<Rig> Make()
    {
        var clock = new FakeClock(DateTimeOffset.Parse("2026-11-30T06:00:00Z"));
        var auditStore = new InMemoryAuditStore();
        var audit = new AuditService(auditStore, clock);
        var users = new InMemoryUserStore();
        foreach (var u in new[] { U("u-mgr", Cxmgr), U("u-team", Cxteam), U("u-shop", Shopper), U("u-envd", Envmgmt, ms: true), U("u-lead", Teamlead) }) await users.AddAsync(u);
        var gate = new MsAccessGate(users);
        var cks = new InMemoryMsChecklistStore();
        var scs = new InMemoryMsScenarioStore();
        var settingsStore = new InMemorySettingsStore();
        var settings = new SettingsService(settingsStore, audit, clock, [new MsBranchesValidator(), new ScreenSettingsValidator()]);
        var cases = new ShopperCaseService(new PgShopperCaseStore(new InMemoryDocs()), new InMemoryCollectionStore(), audit, clock, settingsStore);
        var tasks = new MsAssignmentService(new InMemoryMsAssignmentStore(), cks, scs, users, gate, audit, clock, settingsStore, cases);
        return new Rig(new MsChecklistService(cks, new NoBuiltinChecklists(), gate, audit, clock), tasks, cases, settings, auditStore, clock);
    }

    private static MsQuestion Q(string id, MsQuestionType t, int weight = 0, bool critical = false, bool required = false) =>
        new(id, 0, id, id, t, null, weight, critical, required, null, null, null);

    private static async Task<MsChecklist> Published(Rig r, MsChannel channel)
    {
        var c = (await r.Checklists.CreateAsync(Team, new MsChecklistInput("Visit " + channel, null, ProductId.Re, channel,
            [Q("greet", MsQuestionType.Yesno, 50, critical: true, required: true), Q("tone", MsQuestionType.Rating, 50, required: true), Q("note", MsQuestionType.Text)]))).Value!;
        await r.Checklists.SubmitAsync(Team, c.Id);
        return (await r.Checklists.PublishAsync(Mgr, c.Id)).Value!;
    }

    private static MsDistribute Send(Rig r, MsChecklist c, string? env, string? branch, string? product = null) =>
        new(c.Id, null, "u-shop", r.Clock.Now.AddDays(3), MsDelivery.Portal, env, product, branch);

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string Branches(params (string Id, string Env, string Name, bool Active)[] rows) =>
        "[" + string.Join(",", rows.Select(b => $$"""{"id":"{{b.Id}}","envId":"{{b.Env}}","name":{"en":"{{b.Name}}","ar":"{{b.Name}}"},"kind":"gallery","active":{{(b.Active ? "true" : "false")}}}""")) + "]";

    private static async Task Workflow(Rig r, string proposedBy, bool review = true, string auhOwner = "teamlead") =>
        Assert.True((await r.Settings.PutAsync(Mgr, SettingKeys.ShopperWorkflow,
            J("{\"config\":{\"cxReviewRequired\":" + (review ? "true" : "false") + ",\"ownerByEnv\":{\"auh\":\"" + auhOwner + "\"},\"commentOnApprove\":true,\"actionsProposedBy\":\"" + proposedBy
              + "\",\"clocks\":{\"critical\":{\"respondDays\":2,\"resolveDays\":7}}},\"log\":[]}"),
            0, null)).IsOk);

    /// <summary>Answers the visit as a critical failure (the critical yes/no question answered "no") and submits it as the shopper.</summary>
    private static async Task<MsSubmitResult> FailCritically(Rig r, string id)
    {
        Assert.True((await r.Tasks.SaveMineAsync(Shop, id, new Dictionary<string, JsonElement> { ["greet"] = J("\"no\""), ["tone"] = J("4"), ["note"] = J("\"Nobody greeted me\"") })).IsOk);
        return (await r.Tasks.SubmitMineAsync(Shop, id)).Value!;
    }

    [Fact]
    public async Task A_visit_in_person_needs_its_branch_in_the_same_environment()
    {
        var r = await Make();
        var branch = await Published(r, MsChannel.Branch);
        var phone = await Published(r, MsChannel.Phone);
        // acceptance 1 and 2
        var noBranch = await r.Tasks.DistributeAsync(Team, Send(r, branch, "auh", null));
        Assert.Equal((Failure.Invalid, "A visit in person needs its branch or gallery."), (noBranch.Error!.Value, noBranch.Message));
        Assert.Equal("The branch is in another environment.", (await r.Tasks.DistributeAsync(Team, Send(r, branch, "auh", "br-dub-marina"))).Message);
        Assert.Equal("Choose the environment of the visit.", (await r.Tasks.DistributeAsync(Team, Send(r, phone, null, null))).Message);
        Assert.Equal("Choose the environment of the visit.", (await r.Tasks.DistributeAsync(Team, Send(r, phone, "riyadh", null))).Message);
        Assert.Equal("Choose the product being tested.", (await r.Tasks.DistributeAsync(Team, Send(r, phone, "auh", null, product: "wl"))).Message);
        Assert.Equal("No such branch.", (await r.Tasks.DistributeAsync(Team, Send(r, phone, "auh", "br-nowhere"))).Message);
        // acceptance 3: a phone visit needs no branch; the product defaults to the checklist's
        var sent = (await r.Tasks.DistributeAsync(Team, Send(r, phone, "auh", null))).Value!.Assignment;
        Assert.Equal(("auh", "re", (string?)null), (sent.EnvId, sent.Product, sent.BranchId));
        var listed = (await r.Tasks.ListAsync(Team, null)).Value!.Single();
        Assert.Equal(("auh", "re"), (listed.EnvId, listed.Product));
        // the branch name is resolved when read, and the audit line names the place
        var atReem = (await r.Tasks.DistributeAsync(Team, Send(r, branch, "auh", "br-auh-reem"))).Value!.Assignment;
        Assert.Equal("Al Reem Island gallery", (await r.Tasks.DetailAsync(Team, atReem.Id)).Value!.Assignment.BranchName!.En);
        Assert.Contains((await r.Audit.QueryAsync(new AuditQuery(Take: 200))).Items, e => e.Detail.En.EndsWith("· Abu Dhabi · Al Reem Island gallery"));
    }

    [Fact]
    public async Task The_branch_list_is_the_CX_managers_and_a_branch_is_switched_off_never_removed()
    {
        var r = await Make();
        var first = Branches(("br-auh-reem", "auh", "Al Reem Island gallery", true), ("br-dub-marina", "dub", "Dubai Marina gallery", true));
        // acceptance 5: only the CX manager saves; a shopper does not read the list
        Assert.Equal(Failure.Forbidden, (await r.Settings.PutAsync(Team, SettingKeys.MsBranches, J(first), 0, null)).Error);
        Assert.Equal(Failure.Forbidden, (await r.Settings.GetAsync(Shop, SettingKeys.MsBranches)).Error);
        // the first save replaces the sample list
        Assert.Equal(1, (await r.Settings.PutAsync(Mgr, SettingKeys.MsBranches, J(first), 0, null)).Value!.Version);
        // acceptance 4: a removed row is refused, a switched-off row is saved and logged
        var removed = await r.Settings.PutAsync(Mgr, SettingKeys.MsBranches, J(Branches(("br-auh-reem", "auh", "Al Reem Island gallery", true))), 1, null);
        Assert.Equal(Failure.Invalid, removed.Error);
        Assert.Contains("never deleted", removed.Message);
        var off = await r.Settings.PutAsync(Mgr, SettingKeys.MsBranches,
            J(Branches(("br-auh-reem", "auh", "Al Reem Island gallery", true), ("br-dub-marina", "dub", "Dubai Marina gallery", false))), 1, null);
        Assert.Equal(2, off.Value!.Version);
        Assert.Contains((await r.Audit.QueryAsync(new AuditQuery(Take: 200))).Items, e => e.Detail.En == "Mystery shopper: branch switched off (Dubai Marina gallery)");
        // the other save rules
        Assert.Contains("appears twice", (await r.Settings.PutAsync(Mgr, SettingKeys.MsBranches,
            J(Branches(("br-auh-reem", "auh", "A", true), ("br-auh-reem", "auh", "B", true), ("br-dub-marina", "dub", "C", false))), 2, null)).Message);
        Assert.Contains("same name", (await r.Settings.PutAsync(Mgr, SettingKeys.MsBranches,
            J(Branches(("br-auh-reem", "auh", "Al Reem Island gallery", true), ("br-dub-marina", "dub", "Dubai Marina gallery", false), ("br-auh-new", "auh", " al reem island GALLERY ", true))), 2, null)).Message);
        Assert.Contains("environment", (await r.Settings.PutAsync(Mgr, SettingKeys.MsBranches,
            J(Branches(("br-auh-reem", "auh", "Al Reem Island gallery", true), ("br-dub-marina", "dub", "Dubai Marina gallery", false), ("br-x-1", "riyadh", "X", true))), 2, null)).Message);
        // a visit cannot go to a switched-off branch
        var c = await Published(r, MsChannel.Branch);
        Assert.Equal("This branch is switched off.", (await r.Tasks.DistributeAsync(Team, Send(r, c, "dub", "br-dub-marina"))).Message);
    }

    [Fact]
    public async Task A_critical_visit_opens_one_case_for_the_owner_of_its_environment_with_actions_drafted_by_the_agent()
    {
        var r = await Make();
        await Workflow(r, "agent");
        var c = await Published(r, MsChannel.Branch);
        var a = (await r.Tasks.DistributeAsync(Team, Send(r, c, "auh", "br-auh-yas"))).Value!.Assignment;
        Assert.Equal("critical", (await FailCritically(r, a.Id)).Severity);
        // acceptance 6
        var all = (await r.Cases.ListAsync(Mgr)).Value!;
        var sc = Assert.Single(all);
        Assert.Equal((a.Id, EnvId.Auh, "Abu Dhabi", "Team leader", ProductId.Re), (sc.AssignmentId, sc.EnvId, sc.Environment, sc.OwnerTitle, sc.Product));
        Assert.Equal("Yas Island gallery", sc.Visit!.Where.En);
        Assert.Equal(r.Clock.Now.AddDays(2), sc.RespondDueAt);
        Assert.Equal(r.Clock.Now.AddDays(7), sc.ResolveDueAt);
        Assert.Equal("Nobody greeted me", sc.Visit.ShopperNote.En);
        Assert.Contains(sc.Visit.Items, i => i.Label.En == "greet" && !i.Pass);
        // a replay opens no second case
        var again = await r.Cases.OpenFromVisitAsync(new ShopperVisitInput(a with { Severity = "critical", CriticalFailure = true }, c, null, new Dictionary<string, JsonElement>(), new PsiCx.Rules.MsScoreResult(50, true, ["greet"]), null));
        Assert.Null(again);
        Assert.Single((await r.Cases.ListAsync(Mgr)).Value!);
        // acceptance 7: drafted by the agent, edited by the CX team (marked and logged), and not with the owner before the review
        var action = Assert.Single(sc.ProposedActions);
        Assert.Equal(("agent", ShopperActionKind.Training), (action.ProposedBy, action.Kind));
        Assert.Empty((await r.Cases.ListAsync(LeadAuh)).Value!);
        var edited = (await r.Cases.EditActionAsync(Team, sc.Id, 1, new ShopperActionInput(null, new Bi("Greeting refresher for the gallery team", ""), null))).Value!;
        Assert.Equal(("CX team", "Greeting refresher for the gallery team", "Greeting refresher for the gallery team"), (edited.ProposedActions[0].EditedBy, edited.ProposedActions[0].Text.En, edited.ProposedActions[0].Text.Ar));
        Assert.Contains((await r.Audit.QueryAsync(new AuditQuery(Take: 200))).Items, e => e.Detail.En.Contains("CX team edited action 1"));
        // the CX manager's review sends it to the owner; then the actions are fixed
        Assert.True((await r.Cases.ReviewAsync(Mgr, sc.Id, true, "Evidence is clear", null)).IsOk);
        Assert.Single((await r.Cases.ListAsync(LeadAuh)).Value!);
        Assert.Equal(Failure.Conflict, (await r.Cases.EditActionAsync(Team, sc.Id, 1, new ShopperActionInput(null, new Bi("x", "x"), null))).Error);
        Assert.Equal(Failure.Conflict, (await r.Cases.AddActionAsync(Mgr, sc.Id, new ShopperActionInput(ShopperActionKind.Process, new Bi("x", "x"), null))).Error);
        Assert.Equal(Failure.Conflict, (await r.Cases.RemoveActionAsync(Mgr, sc.Id, 1)).Error);
    }

    [Fact]
    public async Task When_the_CX_team_writes_the_actions_the_review_waits_for_one()
    {
        var r = await Make();
        await Workflow(r, "cx_team");
        var c = await Published(r, MsChannel.Phone);
        var a = (await r.Tasks.DistributeAsync(Team, Send(r, c, "auh", null))).Value!.Assignment;
        await FailCritically(r, a.Id);
        // acceptance 8
        var sc = Assert.Single((await r.Cases.ListAsync(Mgr)).Value!);
        Assert.Empty(sc.ProposedActions);
        Assert.Equal("cx_team", sc.ActionsProposedBy);
        Assert.Equal("Phone call", sc.Visit!.Where.En); // no branch: the channel line
        Assert.Equal(Failure.Invalid, (await r.Cases.ReviewAsync(Mgr, sc.Id, true, null, null)).Error);
        Assert.Equal(Failure.Forbidden, (await r.Cases.AddActionAsync(LeadAuh, sc.Id, new ShopperActionInput(ShopperActionKind.Coaching, new Bi("Call script refresher", ""), null))).Error);
        Assert.Equal(Failure.Invalid, (await r.Cases.AddActionAsync(Team, sc.Id, new ShopperActionInput(null, new Bi("No kind", ""), null))).Error);
        var added = (await r.Cases.AddActionAsync(Team, sc.Id, new ShopperActionInput(ShopperActionKind.Coaching, new Bi("Call script refresher", ""), null))).Value!;
        Assert.Equal(("cx_team", 1), (added.ProposedActions[0].ProposedBy, added.ProposedActions[0].N));
        Assert.True((await r.Cases.ReviewAsync(Mgr, sc.Id, true, null, null)).IsOk);
    }

    [Fact]
    public async Task Without_the_review_a_CX_team_member_still_confirms_the_drafted_actions()
    {
        var r = await Make();
        await Workflow(r, "agent", review: false);
        var c = await Published(r, MsChannel.Phone);
        var a = (await r.Tasks.DistributeAsync(Team, Send(r, c, "auh", null))).Value!.Assignment;
        await FailCritically(r, a.Id);
        var sc = Assert.Single((await r.Cases.ListAsync(Mgr)).Value!);
        Assert.Empty((await r.Cases.ListAsync(LeadAuh)).Value!);
        Assert.Equal(Failure.Conflict, (await r.Cases.DecideAsync(LeadAuh, sc.Id, 1, new ShopperDecide(ShopperDecision.Confirmed, "ok", "2026-12-05", null, false, null))).Error);
        Assert.True((await r.Cases.ConfirmActionsAsync(Team, sc.Id)).IsOk);
        Assert.Single((await r.Cases.ListAsync(LeadAuh)).Value!);
        Assert.Equal(Failure.Conflict, (await r.Cases.ConfirmActionsAsync(Team, sc.Id)).Error);
    }

    [Fact]
    public async Task Medium_and_low_visits_open_no_case()
    {
        var r = await Make();
        var c = await Published(r, MsChannel.Phone);
        var a = (await r.Tasks.DistributeAsync(Team, Send(r, c, "auh", null))).Value!.Assignment;
        await r.Tasks.SaveMineAsync(Shop, a.Id, new Dictionary<string, JsonElement> { ["greet"] = J("\"yes\""), ["tone"] = J("1") });
        Assert.NotEqual("critical", (await r.Tasks.SubmitMineAsync(Shop, a.Id)).Value!.Severity);
        Assert.Empty((await r.Cases.ListAsync(Mgr)).Value!);
    }

    [Fact]
    public async Task The_environment_manager_sees_only_their_visits_and_the_shopper_sees_where_to_go_but_never_the_score()
    {
        var r = await Make();
        var c = await Published(r, MsChannel.Branch);
        var dub = (await r.Tasks.DistributeAsync(Team, Send(r, c, "dub", "br-dub-marina"))).Value!.Assignment;
        var auh = (await r.Tasks.DistributeAsync(Team, Send(r, c, "auh", "br-auh-reem"))).Value!.Assignment;
        // acceptance 9
        Assert.Equal([dub.Id], (await r.Tasks.ListAsync(EnvDubai, null)).Value!.Select(x => x.Id));
        Assert.Equal(Failure.NotFound, (await r.Tasks.DetailAsync(EnvDubai, auh.Id)).Error);
        Assert.Equal("You send visits in your own environment only.", (await r.Tasks.DistributeAsync(EnvDubai, Send(r, c, "auh", "br-auh-reem"))).Message);
        Assert.Equal([auh.Id], (await r.Tasks.ListAsync(Team, null, envId: "auh")).Value!.Select(x => x.Id));
        // acceptance 10
        await FailCritically(r, auh.Id);
        var view = (await r.Tasks.OpenMineAsync(Shop, dub.Id)).Value!;
        Assert.Equal(("Dubai", "Dubai Marina gallery"), (view.EnvName!.En, view.BranchName!.En));
        var mine = (await r.Tasks.MineAsync(Shop)).Value!.Single(x => x.Id == auh.Id);
        Assert.Equal(((int?)null, false, (string?)null, "Al Reem Island gallery"), (mine.Score, mine.CriticalFailure, mine.Severity, mine.BranchName!.En));
        Assert.DoesNotContain("score", JsonSerializer.Serialize(view, PsiJson.Create()).ToLowerInvariant());
    }

    [Fact]
    public async Task Old_rows_move_with_their_ids_and_the_ones_without_an_environment_are_reported()
    {
        var r = await Make();
        var c = await Published(r, MsChannel.Phone);
        var due = r.Clock.Now.AddDays(2);
        var rows = new List<MsAssignmentImportRow>
        {
            new("asg-1", c.Id, null, "u-shop", due, MsDelivery.WaLink, r.Clock.Now, "sent", null, "dub", null, "br-dub-marina"),
            new("asg-2", c.Id, null, "u-shop", due, null, r.Clock.Now, "submitted", 72, null, null, null),
            new("asg-3", "no-such-checklist", null, "u-shop", due, null, null, "sent", null, "auh", null, null),
        };
        Assert.Equal(Failure.Forbidden, (await r.Tasks.ImportAsync(Team, rows)).Error);
        var report = (await r.Tasks.ImportAsync(Mgr, rows)).Value!;
        Assert.Equal((2, 1, "asg-2"), (report.Imported, report.Skipped, string.Join(",", report.MissingEnvironment)));
        var moved = (await r.Tasks.ListAsync(Mgr, null)).Value!.ToDictionary(x => x.Id);
        Assert.Equal(("dub", "re", "br-dub-marina"), (moved["asg-1"].EnvId, moved["asg-1"].Product, moved["asg-1"].BranchId));
        Assert.Equal(("", "re", MsAssignmentStatus.Submitted), (moved["asg-2"].EnvId, moved["asg-2"].Product, moved["asg-2"].Status));
        Assert.Equal(0, (await r.Tasks.ImportAsync(Mgr, rows)).Value!.Imported); // ids kept, never twice
    }

    [Fact]
    public async Task The_workflow_setting_takes_only_agent_or_cx_team()
    {
        var r = await Make();
        var bad = await r.Settings.PutAsync(Mgr, SettingKeys.ShopperWorkflow, J("""{"config":{"actionsProposedBy":"robot"},"log":[]}"""), 0, null);
        Assert.Equal(Failure.Invalid, bad.Error);
        Assert.True((await r.Settings.PutAsync(Mgr, SettingKeys.ShopperWorkflow, J("""{"config":{"cxReviewRequired":true},"log":[]}"""), 0, null)).IsOk);
        Assert.Equal("agent", (await r.Cases.WorkflowAsync()).ActionsProposedBy);
    }

    [Fact]
    public async Task The_CX_side_approves_or_returns_a_submitted_visit_and_a_returned_link_gets_a_new_code()
    {
        var r = await Make();
        var c = await Published(r, MsChannel.Phone);
        var portal = (await r.Tasks.DistributeAsync(Team, Send(r, c, "auh", null))).Value!.Assignment;
        var link = (await r.Tasks.DistributeAsync(Team, Send(r, c, "auh", null) with { Delivery = MsDelivery.WaLink })).Value!;
        // only a submitted visit is reviewed; returning needs a note
        Assert.Equal(Failure.Conflict, (await r.Tasks.ReviewAsync(Team, portal.Id, true, null)).Error);
        var answers = new Dictionary<string, JsonElement> { ["greet"] = J("\"yes\""), ["tone"] = J("4") };
        await r.Tasks.SaveMineAsync(Shop, portal.Id, answers);
        await r.Tasks.SubmitMineAsync(Shop, portal.Id);
        Assert.Equal(Failure.Invalid, (await r.Tasks.ReviewAsync(Team, portal.Id, false, " ")).Error);
        var back = (await r.Tasks.ReviewAsync(Team, portal.Id, false, "Add the branch you visited")).Value!;
        Assert.Equal((MsAssignmentStatus.Returned, (string?)null), (back.Assignment.Status, back.Token));
        // the shopper sees the note, completes it again and submits; then it is approved and closed for the shopper
        Assert.Equal("Add the branch you visited", (await r.Tasks.OpenMineAsync(Shop, portal.Id)).Value!.ReturnNote);
        Assert.True((await r.Tasks.SubmitMineAsync(Shop, portal.Id)).IsOk);
        Assert.Equal(MsAssignmentStatus.Approved, (await r.Tasks.ReviewAsync(Mgr, portal.Id, true, null)).Value!.Assignment.Status);
        Assert.Equal(Failure.Conflict, (await r.Tasks.SaveMineAsync(Shop, portal.Id, answers)).Error);
        // a link visit returned gets a new link; the old one stops working
        await r.Tasks.SaveByTokenAsync(link.Token!, answers);
        await r.Tasks.SubmitByTokenAsync(link.Token!);
        var relink = (await r.Tasks.ReviewAsync(Team, link.Assignment.Id, false, "Answer the tone again")).Value!;
        Assert.NotNull(relink.Token);
        Assert.Equal(Failure.NotFound, (await r.Tasks.OpenByTokenAsync(link.Token!)).Error);
        Assert.Equal("Answer the tone again", (await r.Tasks.OpenByTokenAsync(relink.Token!)).Value!.ReturnNote);
    }

    [Fact]
    public async Task The_shopper_list_is_the_active_portal_shoppers_with_their_record()
    {
        var r = await Make();
        var c = await Published(r, MsChannel.Phone);
        var a = (await r.Tasks.DistributeAsync(Team, Send(r, c, "auh", null))).Value!.Assignment;
        await r.Tasks.SaveMineAsync(Shop, a.Id, new Dictionary<string, JsonElement> { ["greet"] = J("\"yes\""), ["tone"] = J("4") });
        await r.Tasks.SubmitMineAsync(Shop, a.Id);
        var row = Assert.Single((await r.Tasks.ShoppersAsync(Team)).Value!);
        Assert.Equal(("u-shop", 1, 1, 1), (row.Id, row.Sent, row.Completed, row.OnTime));
        Assert.Equal(Failure.Forbidden, (await r.Tasks.ShoppersAsync(Shop)).Error);
    }

    [Fact]
    public async Task Without_the_review_the_CX_team_inbox_asks_to_check_the_drafted_actions()
    {
        var r = await Make();
        await Workflow(r, "agent", review: false);
        var c = await Published(r, MsChannel.Phone);
        var a = (await r.Tasks.DistributeAsync(Team, Send(r, c, "auh", null))).Value!.Assignment;
        await FailCritically(r, a.Id);
        // the inbox reads the cases through the case service (the store argument is not what it lists)
        var inbox = new ShopperCaseInboxSource(new PgShopperCaseStore(new InMemoryDocs()), r.Cases);
        Assert.Contains(await inbox.ItemsAsync(Team, r.Clock.Now), i => i.Id.StartsWith("shopper:actions:"));
        Assert.Empty(await inbox.ItemsAsync(LeadAuh, r.Clock.Now));
    }
}
