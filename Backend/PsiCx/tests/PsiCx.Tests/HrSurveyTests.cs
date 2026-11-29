using System.Text.Json;
using PsiCx.Application;
using PsiCx.Domain;
using PsiCx.Infrastructure;
using PsiCx.Infrastructure.Postgres;
using static PsiCx.Domain.RoleId;

namespace PsiCx.Tests;

/// <summary>Employee surveys, the acceptance list of Survey-Contact-Policy-Backend-Spec.md part B (B9).</summary>
public class HrSurveyTests
{
    // 29 Nov 2026, 10:00 Gulf time
    private static readonly DateTimeOffset Start = new(2026, 11, 29, 6, 0, 0, TimeSpan.Zero);
    private static readonly Actor Hr = new("u-hrmgr", "hr.director@psi.sample", Hrmgr);
    private static readonly Actor Super = new("u-admin", "admin@psi.sample", Admin);
    private static readonly Actor Cx = new("u-cxmgr", "cx.manager@psi.sample", Cxmgr);

    private sealed class CountingSender : IHrSurveySender
    {
        public int Sent;
        public Task<SendOutcome> SendAsync(HrSurvey survey, HrEmployee employee, HrSurveyChannel channel, string? link, bool reminder, CancellationToken ct = default)
        { Sent++; return Task.FromResult(SendOutcome.Sent); }
    }

    private sealed record Rig(HrSurveyService Svc, IHrSurveyStore Store, InMemoryHrStore HrStore, FakeClock Clock, CountingSender Sender, InMemoryUserStore Users);

    private static HrEmployee E(string r, EnvId env, int dep, bool cf = true, bool active = true) =>
        new(r, env, dep, 10, null, cf, new DateOnly(2025, 1, 1), active, null, new Bi(r, r), $"{r}@psi.sample");

    private static async Task<Rig> Make()
    {
        var clock = new FakeClock(Start);
        var hr = new InMemoryHrStore();
        var people = Enumerable.Range(1, 8).Select(i => E($"e{i}", EnvId.Dub, 1)).Concat(Enumerable.Range(9, 2).Select(i => E($"e{i}", EnvId.Auh, 2))).Append(E("gone", EnvId.Dub, 1, active: false));
        await hr.UpsertEmployeesAsync(people);
        var users = new InMemoryUserStore();
        await users.AddAsync(new PortalUser("u-hrmgr", "hr.director@psi.sample", "HR", Hrmgr, null, null, UserStatus.Active, Start, Start, null, null, true));
        var store = new PgHrSurveyStore(new InMemoryDocs());
        var sender = new CountingSender();
        var svc = new HrSurveyService(store, hr, new InMemorySettingsStore(), sender, users, new AuditService(new InMemoryAuditStore(), clock), clock, new HrSurveyOptions("test-secret"));
        return new Rig(svc, store, hr, clock, sender, users);
    }

    private static HrSurveyInput Input(bool anonymous = false, HrAudience? audience = null) => new(
        new Bi("Pulse", "نبض"), new Bi("Two minutes", "دقيقتان"), anonymous, 5,
        [
            new HrSurveyQuestion("q1", new Bi("Tools ok?", "الأدوات؟"), HrSurveyQuestionType.Yesno, null, true, null),
            new HrSurveyQuestion("q2", new Bi("Which missing?", "ما الناقص؟"), HrSurveyQuestionType.Multi,
                [new HrSurveyOption("crm", new Bi("CRM", "CRM")), new HrSurveyOption("laptop", new Bi("Laptop", "حاسوب"))], true, new MsShowIf("q1", ["no"])),
            new HrSurveyQuestion("q3", new Bi("Rate", "قيّم"), HrSurveyQuestionType.Rating, null, true, null),
        ],
        audience ?? new HrAudience([], [], [], HrCustomerFacing.All, 0), [HrSurveyChannel.OdooLinks, HrSurveyChannel.Email],
        new DateOnly(2026, 11, 29), new DateOnly(2026, 12, 6), [3]);

    private static Dictionary<string, JsonElement> A(params (string, object)[] a) => a.ToDictionary(x => x.Item1, x => JsonSerializer.SerializeToElement(x.Item2));

    [Fact]
    public async Task Only_the_HR_director_builds_launches_and_closes_the_admins_view()
    {
        var r = await Make();
        Assert.Equal(Failure.Forbidden, (await r.Svc.CreateAsync(Super, Input())).Error);
        Assert.Equal(Failure.Forbidden, (await r.Svc.ListAsync(Cx, null)).Error);
        var s = (await r.Svc.CreateAsync(Hr, Input())).Value!;
        Assert.True((await r.Svc.ListAsync(Super, null)).IsOk);
        Assert.Equal(Failure.Forbidden, (await r.Svc.LaunchAsync(Super, s.Id, false)).Error);
        var launched = (await r.Svc.LaunchAsync(Hr, s.Id, false)).Value!;
        Assert.Equal(10, launched.Recipients);                       // the inactive employee is left out
        Assert.Equal(HrSurveyStatus.Live, launched.Survey.Status);   // opens today
        Assert.Equal(Failure.Conflict, (await r.Svc.UpdateAsync(Hr, s.Id, Input())).Error);  // launched: copy instead
        Assert.Equal(HrSurveyStatus.Draft, (await r.Svc.CopyAsync(Hr, s.Id)).Value!.Status);
        Assert.Equal(Failure.Forbidden, (await r.Svc.CloseAsync(Super, s.Id)).Error);
        Assert.Equal(HrSurveyStatus.Closed, (await r.Svc.CloseAsync(Hr, s.Id)).Value!.Status);
    }

    [Fact]
    public async Task A_launch_is_validated()
    {
        var r = await Make();
        var bad = Input() with { Channels = [], Questions = [new HrSurveyQuestion("x", new Bi("", ""), HrSurveyQuestionType.Single, [], true, null)] };
        var s = (await r.Svc.CreateAsync(Hr, bad)).Value!;
        var res = await r.Svc.LaunchAsync(Hr, s.Id, false);
        Assert.Equal(Failure.Invalid, res.Error);
        Assert.Contains(res.Details!, d => d.Contains("way to send"));
        Assert.Contains(res.Details!, d => d.Contains("two options"));
        var nobody = (await r.Svc.CreateAsync(Hr, Input(audience: new HrAudience([EnvId.Ai], [], [], HrCustomerFacing.All, 0)))).Value!;
        Assert.Contains((await r.Svc.LaunchAsync(Hr, nobody.Id, false)).Details!, d => d.Contains("Nobody"));
    }

    [Fact]
    public async Task One_answer_per_employee_across_channels_a_stranger_is_refused_and_a_closed_survey_is_gone()
    {
        var r = await Make();
        var s = (await r.Svc.CreateAsync(Hr, Input())).Value!;
        var t = (await r.Svc.LaunchAsync(Hr, s.Id, false)).Value!.Tokens;
        Assert.Equal(Failure.Invalid, (await r.Svc.RespondAsync(t[0], A(("q1", "no"), ("q3", 4)), HrSurveyChannel.Email)).Error);  // q2 shows and is required
        Assert.True((await r.Svc.RespondAsync(t[0], A(("q1", "no"), ("q2", new[] { "crm" }), ("q3", 4)), HrSurveyChannel.Email)).IsOk);
        Assert.Equal(Failure.Conflict, (await r.Svc.RespondAsync(t[0], A(("q1", "yes"), ("q3", 5)), HrSurveyChannel.OdooLinks)).Error);
        Assert.Equal(Failure.Conflict, (await r.Svc.DefinitionAsync(t[0])).Error);
        Assert.Equal(Failure.Forbidden, (await r.Svc.RespondAsync("not-a-token", A(("q1", "yes"), ("q3", 5)), HrSurveyChannel.Email)).Error);
        await r.Svc.CloseAsync(Hr, s.Id);
        Assert.Equal(Failure.Gone, (await r.Svc.RespondAsync(t[1], A(("q1", "yes"), ("q3", 5)), HrSurveyChannel.Email)).Error);
    }

    [Fact]
    public async Task Anonymous_results_hide_small_groups_and_never_carry_employee_refs()
    {
        var r = await Make();
        var s = (await r.Svc.CreateAsync(Hr, Input(anonymous: true))).Value!;
        var t = (await r.Svc.LaunchAsync(Hr, s.Id, false)).Value!.Tokens;
        for (var i = 0; i < 4; i++) await r.Svc.RespondAsync(t[i], A(("q1", "yes"), ("q3", 4)), HrSurveyChannel.Email);
        var few = (await r.Svc.ResultsAsync(Hr, s.Id, null, null)).Value!;
        Assert.True(few.Suppressed);
        Assert.Empty(few.Questions);
        for (var i = 4; i < 8; i++) await r.Svc.RespondAsync(t[i], A(("q1", "yes"), ("q3", 5)), HrSurveyChannel.Email);
        var res = (await r.Svc.ResultsAsync(Hr, s.Id, null, null)).Value!;
        Assert.False(res.Suppressed);
        Assert.Equal(8, res.Answered);
        Assert.Equal(4.5, res.Questions.Single(q => q.QuestionId == "q3").Average);
        Assert.Empty(res.NotAnswered);
        Assert.Null(res.ByEnv.Single(g => g.Group == "auh").RatePct);            // Abu Dhabi: 2 recipients, under the group size
        Assert.All(await r.Store.ResponsesAsync(s.Id), x => Assert.Null(x.EmployeeRef));
        var csv = (await r.Svc.ExportAsync(Hr, s.Id)).Value!;
        Assert.DoesNotContain("e1", csv.Split('\n')[1]);
        Assert.Equal(Failure.Forbidden, (await r.Svc.ExportAsync(Super, s.Id)).Error);  // no export permission
    }

    [Fact]
    public async Task Invitations_go_from_09_00_reminders_only_to_who_has_not_answered_and_departed_employees_are_dropped()
    {
        var r = await Make();
        var s = (await r.Svc.CreateAsync(Hr, Input() with { Channels = [HrSurveyChannel.Email] })).Value!;
        var t = (await r.Svc.LaunchAsync(Hr, s.Id, false)).Value!.Tokens;
        Assert.Equal(10, await r.Svc.RunDueAsync());
        Assert.Equal(0, await r.Svc.RunDueAsync());                   // nothing twice
        await r.Svc.RespondAsync(t[0], A(("q1", "yes"), ("q3", 5)), HrSurveyChannel.Email);
        await r.HrStore.UpsertEmployeesAsync([E("e10", EnvId.Auh, 2, active: false)]);
        r.Clock.Advance(TimeSpan.FromDays(4));                        // 3 Dec = 3 days before closing: the reminder day
        Assert.Equal(8, await r.Svc.RunDueAsync());                   // 10 minus the one who answered minus the one who left
        r.Clock.Advance(TimeSpan.FromDays(4));                        // after the closing day
        await r.Svc.RunDueAsync();
        Assert.Equal(HrSurveyStatus.Closed, (await r.Store.GetAsync(s.Id))!.Status);
    }

    [Fact]
    public async Task Over_the_monthly_cap_the_launch_asks_to_confirm()
    {
        var r = await Make();
        for (var i = 0; i < 2; i++)
        {
            var s = (await r.Svc.CreateAsync(Hr, Input() with { Channels = [HrSurveyChannel.Email] })).Value!;
            await r.Svc.LaunchAsync(Hr, s.Id, true);
        }
        await r.Svc.RunDueAsync();
        var third = (await r.Svc.CreateAsync(Hr, Input())).Value!;
        var refused = await r.Svc.LaunchAsync(Hr, third.Id, false);
        Assert.Equal(Failure.Conflict, refused.Error);
        Assert.Contains("10 employees", refused.Message);
        Assert.Equal(10, (await r.Svc.LaunchAsync(Hr, third.Id, true)).Value!.OverCap);
    }
}
