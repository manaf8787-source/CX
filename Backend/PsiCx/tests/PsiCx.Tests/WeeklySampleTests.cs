using System.Text.Json;
using PsiCx.Application;
using PsiCx.Domain;
using PsiCx.Infrastructure;
using PsiCx.Infrastructure.Postgres;
using static PsiCx.Domain.RoleId;

namespace PsiCx.Tests;

/// <summary>29 Nov: the weekly sample on the server: split by reader, a wrong verdict becomes a supervisor test and lowers the pass rate.</summary>
public class WeeklySampleTests
{
    private static readonly Actor Cx = new("u-cxmgr", "cx.manager@psi.sample", Cxmgr);
    private static readonly Actor Team = new("u-cxteam", "cx.team@psi.sample", Cxteam);
    private static readonly Actor Audit = new("u-audit", "audit@psi.sample", Auditmkt);

    private static JsonElement Row(string id, int agent, string check) => JsonSerializer.SerializeToElement(new
    {
        id, agent, check, reader = check is "routing" or "access" or "targeting" ? "audit" : "cx",
        text = new { en = $"Output {id}", ar = $"مخرج {id}" }, card = new { given = "x" }, verdict = (bool?)null,
    });

    [Fact]
    public async Task Readers_judge_their_part_and_a_wrong_becomes_a_test_until_it_is_changed_back()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 11, 26, 8, 0, 0, TimeSpan.Zero)); // a Thursday
        var svc = new WeeklySampleService(new PgWeeklySampleStore(new InMemoryDocs()), new AuditService(new InMemoryAuditStore(), clock), clock);
        Assert.Equal(Failure.Forbidden, (await svc.ImportAsync(Team, [Row("w1", 3, "fix")])).Error);
        Assert.Equal(3, (await svc.ImportAsync(Cx, [Row("w1", 3, "fix"), Row("w2", 3, "brief"), Row("w3", 5, "routing")])).Value);
        var view = (await svc.CurrentAsync(Team)).Value!;
        Assert.Equal(("2026-W48", "2026-11-26", 3), (view.Week, view.Due, view.Items.Count));
        Assert.Equal(Failure.Forbidden, (await svc.JudgeAsync(Audit, "w1", true)).Error);   // a CX row
        Assert.Equal(Failure.Forbidden, (await svc.JudgeAsync(Team, "w3", true)).Error);    // an audit row
        var judged = (await svc.JudgeAsync(Team, "w1", false)).Value!;
        Assert.False(judged.Items.Single().GetProperty("verdict").GetBoolean());
        Assert.Equal("st-w1", judged.Tests.Single().Id);
        var rates = (await svc.PassRatesAsync(Team, new Dictionary<int, int?> { [3] = 90, [5] = 80 })).Value!;
        Assert.Equal((2, 1, 45), (rates.Single(r => r.Agent == 3).Sampled, rates.Single(r => r.Agent == 3).Wrong, rates.Single(r => r.Agent == 3).Current ?? 0));
        Assert.True((await svc.JudgeAsync(Audit, "w3", true)).IsOk);
        Assert.Empty((await svc.JudgeAsync(Team, "w1", true)).Value!.Tests);                 // changed back: the test goes
        Assert.Equal(Failure.Conflict, (await svc.ImportAsync(Cx, [Row("w9", 1, "fix")])).Error);  // being judged
        clock.Advance(TimeSpan.FromDays(7));
        Assert.Equal(Failure.Conflict, (await svc.JudgeAsync(Team, "w2", true)).Error);       // an earlier week
        Assert.Empty((await svc.CurrentAsync(Cx)).Value!.Items);
    }
}
