using System.Text.Json;
using PsiCx.Application;
using PsiCx.Domain;
using PsiCx.Infrastructure;
using PsiCx.Infrastructure.Postgres;
using static PsiCx.Domain.RoleId;

namespace PsiCx.Tests;

/// <summary>29 Nov: mystery shopper cases in My inbox on the server, and the notifications job over My inbox.</summary>
public class NotificationTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero); // 13:00 Gulf time
    private static readonly Actor Cx = new("u-cxmgr", "cx.manager@psi.sample", Cxmgr);

    private const string Case = """
    {"id":"sc-1","severity":"critical","assignmentId":"a","product":"re","environment":"Dubai","envId":"dub",
     "openedAt":"2026-11-20T08:00:00Z","respondDueAt":"2026-11-21T08:00:00Z","resolveDueAt":"2026-11-25T08:00:00Z",
     "status":"open","category":"greeting","visitScorePct":58,"ownerTitle":"Environment manager","isConductIssue":false,
     "proposedActions":[{"n":1,"text":{"en":"Coach","ar":"توجيه"},"decision":"pending","kind":"coaching"}]}
    """;

    private static PortalUser U(string id, string email, RoleId role, EnvId? env = null) =>
        new(id, email, id, role, null, env, UserStatus.Active, Start, Start, null, null, false);

    [Fact]
    public async Task Each_inbox_row_is_notified_once_late_rows_escalate_to_the_CX_manager_and_the_brief_comes_daily()
    {
        var clock = new FakeClock(Start);
        var users = new InMemoryUserStore();
        await users.AddAsync(U("u-cxmgr", "cx.manager@psi.sample", Cxmgr));
        await users.AddAsync(U("u-env-dub", "env.dub@psi.sample", Envmgmt, EnvId.Dub));
        var audit = new AuditService(new InMemoryAuditStore(), clock);
        var cases = new PgShopperCaseStore(new InMemoryDocs());
        var svc = new ShopperCaseService(cases, new InMemoryCollectionStore(), audit, clock);
        await svc.ImportAsync(Cx, [JsonSerializer.Deserialize<ShopperCase>(Case, PsiJson.Create())!]);
        var inbox = new InboxService([new ShopperCaseInboxSource(cases, svc)], clock);
        var store = new PgNotificationStore(new InMemoryDocs());
        var n = new NotificationService(store, users, inbox, new NoNotificationSender(), clock);

        var cxItems = (await inbox.MineAsync(Cx)).Value!;
        Assert.Equal("shopper:review:sc-1", cxItems.Single().Id);
        Assert.True(cxItems.Single().Critical);

        Assert.Equal(3, await n.RunAsync());            // the CX manager's row, and both people's daily brief
        Assert.Equal(0, await n.RunAsync());            // nothing twice
        await svc.ReviewAsync(Cx, "sc-1", true, "ok", null);
        Assert.Equal(1, await n.RunAsync());            // the environment manager: decide
        var env = (await n.MineAsync(new Actor("u-env-dub", "env.dub@psi.sample", Envmgmt, EnvId.Dub))).Value!;
        Assert.Contains(env.Items, x => x.Key == "new|shopper:decide:sc-1");

        clock.Advance(TimeSpan.FromDays(9));            // 29 Nov: 4 days past the case's resolve date
        await n.RunAsync();
        env = (await n.MineAsync(new Actor("u-env-dub", "env.dub@psi.sample", Envmgmt, EnvId.Dub))).Value!;
        Assert.Contains(env.Items, x => x.Kind == NotificationKind.Overdue);
        var cx = (await n.MineAsync(Cx)).Value!;
        Assert.Contains(cx.Items, x => x.Kind == NotificationKind.Escalation && x.Text.En.Contains("Coach") == false && x.Text.En.StartsWith("Late with u-env-dub"));
        Assert.Equal(2, cx.Items.Count(x => x.Kind == NotificationKind.DailyBrief));

        Assert.True(cx.Unread > 0);
        await n.MarkReadAsync(Cx, null);
        Assert.Equal(0, (await n.MineAsync(Cx)).Value!.Unread);
        Assert.Equal(Failure.NotFound, (await n.MarkReadAsync(Cx, "nope")).Error);
    }
}
