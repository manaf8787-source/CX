using System.Text.Json;
using PsiCx.Application;
using PsiCx.Domain;
using PsiCx.Infrastructure;
using PsiCx.Infrastructure.Postgres;
using PsiCx.Rules.Access;
using static PsiCx.Domain.RoleId;

namespace PsiCx.Tests;

/// <summary>Collections (29 Nov): the screens' data with no engine yet, saved whole with a version, empty until something is saved.</summary>
public class CollectionTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 29, 8, 0, 0, TimeSpan.FromHours(4));
    private static JsonElement J(string s) => JsonDocument.Parse(s).RootElement.Clone();
    private static readonly Actor Mgr = new("u-cxmgr", "cx.manager@psi.sample", Cxmgr);

    private static (CollectionService Svc, InMemoryAuditStore Audit) Make(ICollectionStore store)
    {
        var audit = new InMemoryAuditStore();
        var clock = new FakeClock(T0);
        return (new CollectionService(store, new AuditService(audit, clock), clock), audit);
    }

    private static async Task Check(ICollectionStore store)
    {
        var (svc, audit) = Make(store);
        // empty database: nothing comes back, nothing is invented
        Assert.Empty((await svc.AllAsync(Mgr)).Value!);
        Assert.Equal(Failure.NotFound, (await svc.GetAsync(Mgr, "persons")).Error);

        var first = await svc.SaveAsync(Mgr, "persons", J("""[{"id":"p-1"}]"""), 0);
        Assert.True(first.IsOk);
        Assert.Equal(1L, first.Value!.Version);
        Assert.Equal("u-cxmgr", first.Value.SavedBy);

        // a stale save is refused, the right version goes through
        Assert.Equal(Failure.Conflict, (await svc.SaveAsync(Mgr, "persons", J("[]"), 0)).Error);
        var second = await svc.SaveAsync(Mgr, "persons", J("""[{"id":"p-1"},{"id":"p-2"}]"""), 1);
        Assert.Equal(2L, second.Value!.Version);
        Assert.Equal(2, (await svc.GetAsync(Mgr, "persons")).Value!.Value.GetArrayLength());

        // unknown names never reach the database
        Assert.Equal(Failure.NotFound, (await svc.SaveAsync(Mgr, "psi_users", J("[]"), 0)).Error);

        // the list holds only what this person may read
        await svc.SaveAsync(new Actor("u-hr", "hr@psi.sample", Hrmgr), "hr-pool", J("[1]"), 0);
        Assert.DoesNotContain((await svc.AllAsync(Mgr)).Value!, d => d.Name == "hr-pool");
        Assert.Contains((await svc.AllAsync(new Actor("u-hr", "hr@psi.sample", Hrmgr))).Value!, d => d.Name == "hr-pool");

        // every save is in the audit trail
        Assert.Equal(3, (await audit.QueryAsync(new AuditQuery(Take: 50))).Total);
    }

    [Fact] public Task Collections_in_memory() => Check(new InMemoryCollectionStore());
    [Fact] public Task Collections_in_database() => Check(new PgCollectionStore(new MemoryDocs()));

    [Fact]
    public async Task Signed_out_external_and_informed_only_people_are_refused()
    {
        var (svc, _) = Make(new InMemoryCollectionStore());
        Assert.Equal(Failure.Unauthenticated, (await svc.AllAsync(null)).Error);
        Assert.Equal(Failure.Forbidden, (await svc.SaveAsync(new Actor("u-x", "x@psi.sample", Exec), "persons", J("[]"), 0)).Error);
        Assert.Equal(Failure.Forbidden, (await svc.GetAsync(new Actor("u-s", "s@psi.sample", Shopper), "persons")).Error);
        Assert.Equal(Failure.Forbidden, (await svc.SaveAsync(Mgr, "hr-pool", J("[]"), 0)).Error);
    }

    [Fact]
    public void The_HR_officer_gets_the_shopper_cases_and_nothing_of_the_rest()
    {
        Assert.True(CollectionAccess.CanRead("shopper-cases", Hrofficer));
        Assert.True(CollectionAccess.CanWrite("shopper-cases", Hrofficer));
        Assert.True(CollectionAccess.CanRead("store-shopperworkflow", Hrofficer));
        Assert.False(CollectionAccess.CanWrite("store-shopperworkflow", Hrofficer));
        foreach (var n in new[] { "persons", "interactions", "hr-pool", "corrective-actions", "voc-detail", "store-gifts" })
            Assert.False(CollectionAccess.CanRead(n, Hrofficer), n);
        Assert.True(PsiCx.Rules.Access.PageAccess.CanOpenPage(Hrofficer, "/inbox"));
        Assert.True(PsiCx.Rules.Access.PageAccess.CanOpenPage(Hrofficer, "/actions/shopper-cases"));
        Assert.False(PsiCx.Rules.Access.PageAccess.CanOpenPage(Hrofficer, "/actions/corrective"));
        Assert.False(PsiCx.Rules.Access.PageAccess.CanOpenPage(Hrofficer, "/settings/hr-team"));
    }

    [Fact]
    public void Every_collection_name_is_lower_case_with_dashes()
    {
        foreach (var n in CollectionAccess.Data.Concat(CollectionAccess.Stores))
            Assert.True(System.Text.RegularExpressions.Regex.IsMatch(n, "^[a-z0-9-]{1,60}$"), n);
        Assert.Empty(CollectionAccess.Data.Intersect(CollectionAccess.Stores));
    }
}
