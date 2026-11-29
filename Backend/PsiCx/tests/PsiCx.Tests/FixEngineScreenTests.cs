using System.Text.Json;
using PsiCx.Application;
using PsiCx.Domain;
using PsiCx.Infrastructure;
using PsiCx.Infrastructure.Postgres;
using static PsiCx.Domain.RoleId;

namespace PsiCx.Tests;

/// <summary>29 Nov: what the Problems and fixes screens do, now on the engine: investigations requested and returned, investigate first, insights, import.</summary>
public class FixEngineScreenTests
{
    private static readonly Actor Cx = new("u-cx", "cx@psi.sample", Cxmgr);
    private static readonly Actor Env = new("u-env", "env@psi.sample", Envmgmt);

    private static (FixService Svc, IFixStore Fixes, IInvestigationStore Inv) Make(IFixStore? f = null, IInvestigationStore? i = null)
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 11, 26, 8, 0, 0, TimeSpan.Zero));
        var settings = new InMemorySettingsStore();
        var audit = new AuditService(new InMemoryAuditStore(), clock);
        f ??= new InMemoryFixStore();
        i ??= new InMemoryInvestigationStore();
        return (new FixService(f, i, new SettingsFixClockInputs(settings, new NoVipPatterns()), audit, clock), f, i);
    }

    private static CorrectiveAction Sample(string id, FixStatus st, string? pattern = "pt-9") => new()
    {
        Id = id, Kind = FixKind.TrainingGap, PatternId = pattern, Title = new Bi("t", "ت"), Owner = "L&D manager", Product = ProductId.Re,
        Status = st, ProposedAt = DateTimeOffset.UnixEpoch, DueAt = DateTimeOffset.UnixEpoch, VerificationDueAt = DateTimeOffset.UnixEpoch,
    };

    [Fact]
    public async Task An_investigation_is_requested_then_returned_and_Agent_5_proposes_a_fix_when_the_pattern_has_none()
    {
        var (svc, fixes, _) = Make();
        Assert.Equal(Failure.Forbidden, (await svc.RequestInvestigationAsync(Env, new RequestInvestigation("pt-1", InvestigationKind.CustomerInterviews, 5, "Dubai team", null, null))).Error);
        Assert.Equal(Failure.Invalid, (await svc.RequestInvestigationAsync(Cx, new RequestInvestigation("pt-1", InvestigationKind.CustomerInterviews, 0, null, null, null))).Error);
        var inv = (await svc.RequestInvestigationAsync(Cx, new RequestInvestigation("pt-1", InvestigationKind.CustomerInterviews, 5, "Dubai team", null, null))).Value!;
        Assert.Equal(InvestigationStatus.Requested, inv.Status);

        Assert.Equal(Failure.Invalid, (await svc.ReturnInvestigationAsync(Cx, inv.Id, " ")).Error);
        var back = (await svc.ReturnInvestigationAsync(Cx, inv.Id, "Customers wait for the second reply")).Value!;
        Assert.Equal(InvestigationStatus.Returned, back.Status);
        Assert.Equal(5, back.DoneCount);
        Assert.Equal("Customers wait for the second reply", back.ResultSummary!.En);
        var fix = Assert.Single(await fixes.ListAsync());
        Assert.Equal(back.ProposedFixId, fix.Id);
        Assert.Equal(FixKind.TrainingGap, fix.Kind);
        Assert.Equal(inv.Id, fix.Source!.InvestigationId);
        Assert.Equal(Failure.Conflict, (await svc.ReturnInvestigationAsync(Cx, inv.Id, "again")).Error);

        // a second investigation on the same pattern adds evidence only
        var inv2 = (await svc.RequestInvestigationAsync(Cx, new RequestInvestigation("pt-1", InvestigationKind.MysteryShopperCheck, null, null, "Ask for a callback", "Is it logged?"))).Value!;
        Assert.Equal("Ask for a callback", inv2.Scenario!.En);
        Assert.Null((await svc.ReturnInvestigationAsync(Cx, inv2.Id, "Not logged")).Value!.ProposedFixId);
        Assert.Single(await fixes.ListAsync());
    }

    [Fact]
    public async Task Investigate_first_flags_the_fix_opens_five_interviews_and_keeps_the_reason()
    {
        var (svc, _, invs) = Make();
        var f = (await svc.ProposeAsync(Cx, new ProposeFix(FixKind.ServiceBehaviour, "Sales team lead", ProductId.Re, new Bi("Slow reply", "بطء"), null))).Value!;
        var (fix, inv) = await svc.SendToInvestigationAsync(Cx, f.Id, "Dubai team", "Need to hear customers first");
        Assert.True(fix.Value!.SentToInvestigation);
        Assert.Equal("Need to hear customers first", fix.Value.DecisionReason!.En);
        Assert.Null(inv); // no pattern, no interviews to hang on it
        var withPattern = Sample("ca-50", FixStatus.Proposed);
        var (svc2, fixes2, invs2) = Make();
        await fixes2.ImportAsync([withPattern]);
        var (fix2, inv2) = await svc2.SendToInvestigationAsync(Cx, "ca-50", "Dubai team", null);
        Assert.Equal(5, inv2!.RequestedCount);
        Assert.Equal(inv2.Id, fix2.Value!.InvestigationId);
        Assert.Single(await invs2.ListAsync());
    }

    [Fact]
    public async Task One_fix_per_insight_suggestion()
    {
        var (svc, fixes, _) = Make();
        var from = new FixFromInsight("ins-1", "s-2", new Bi("Recover", "استرداد"));
        var a = (await svc.ProposeAsync(Cx, new ProposeFix(FixKind.Process, "Operations manager", ProductId.Re, new Bi("x", "س"), null, EnvId.Dub, from, new Bi("From an AI Insights suggestion", "من اقتراح")))).Value!;
        var b = (await svc.ProposeAsync(Cx, new ProposeFix(FixKind.Process, "Operations manager", ProductId.Re, new Bi("x", "س"), null, EnvId.Dub, from))).Value!;
        Assert.Equal(a.Id, b.Id);
        Assert.Single(await fixes.ListAsync());
        Assert.Equal("From an AI Insights suggestion", a.ProposedBy!.En);
    }

    private static async Task ImportCheck(IFixStore f, IInvestigationStore i)
    {
        var (svc, fixes, invs) = Make(f, i);
        Assert.Equal(Failure.Forbidden, (await svc.ImportAsync(Env, [Sample("ca-1", FixStatus.Approved)], [])).Error);
        var inv = new Investigation { Id = "inv-3", PatternId = "pt-9", Kind = InvestigationKind.CustomerInterviews, Status = InvestigationStatus.InProgress };
        Assert.Equal(3, (await svc.ImportAsync(Cx, [Sample("ca-1", FixStatus.Approved), Sample("ca-auh-16", FixStatus.Proposed)], [inv])).Value);
        Assert.Equal(Failure.Conflict, (await svc.ImportAsync(Cx, [Sample("ca-2", FixStatus.Approved)], [])).Error); // once
        // the imported fixes are worked by the engine, and new ids follow the highest imported number
        Assert.True((await svc.DecideAsync(Cx, "ca-auh-16", FixDecision.Approved, null, null)).IsOk);
        var next = (await svc.ProposeAsync(Cx, new ProposeFix(FixKind.Process, "Operations manager", ProductId.Re, new Bi("y", "ص"), null))).Value!;
        Assert.Equal("ca-17", next.Id);
        Assert.Equal("inv-4", (await svc.RequestInvestigationAsync(Cx, new RequestInvestigation(null, InvestigationKind.CustomerInterviews, 3, null, null, null))).Value!.Id);
    }

    [Fact] public Task Import_in_memory() => ImportCheck(new InMemoryFixStore(), new InMemoryInvestigationStore());
    [Fact] public Task Import_in_database() { var d = new MemoryDocs(); return ImportCheck(new PgFixStore(d), new PgInvestigationStore(d)); }

    [Fact]
    public async Task Learning_and_development_reads_only_training_gaps()
    {
        var (svc, fixes, _) = Make();
        await fixes.ImportAsync([Sample("ca-1", FixStatus.Approved), Sample("ca-2", FixStatus.Approved) with { Kind = FixKind.Employee }]);
        var ld = (await svc.ListAsync(new Actor("u-ld", "ld@psi.sample", Ld))).Value!;
        Assert.Equal(new[] { "ca-1" }, ld.Select(f => f.Id).ToArray());
        Assert.Equal(2, (await svc.ListAsync(Cx)).Value!.Count);
    }

    [Fact]
    public void The_due_date_is_named_dueDate_on_the_wire()
    {
        var json = JsonSerializer.Serialize(Sample("ca-1", FixStatus.Proposed), PsiJson.Create());
        Assert.Contains("\"dueDate\"", json);
        Assert.DoesNotContain("\"dueAt\"", json);
        Assert.Contains("\"mystery_shopper_check\"", JsonSerializer.Serialize(InvestigationKind.MysteryShopperCheck, PsiJson.Create()));
    }
}
