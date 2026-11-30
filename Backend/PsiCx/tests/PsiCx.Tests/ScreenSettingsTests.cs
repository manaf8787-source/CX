using System.Text.Json;
using PsiCx.Application;
using PsiCx.Domain;
using PsiCx.Infrastructure;
using PsiCx.Infrastructure.Postgres;
using static PsiCx.Domain.RoleId;

namespace PsiCx.Tests;

/// <summary>30 Nov: the shopper workflow, notice recipients, product routing and integrations become versioned settings.</summary>
public class ScreenSettingsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 6, 0, 0, TimeSpan.Zero);
    private static readonly Actor Cx = new("u-cxmgr", "cx.manager@psi.sample", Cxmgr);
    private static readonly Actor Team = new("u-cxteam", "cx.team@psi.sample", Cxteam);
    private static readonly Actor Admin = new("u-admin", "admin@psi.sample", RoleId.Admin);
    private static JsonElement J(string s) => JsonDocument.Parse(s).RootElement;

    private static SettingsService Make(InMemorySettingsStore store) =>
        new(store, new AuditService(new InMemoryAuditStore(), new FakeClock(Now)), new FakeClock(Now), [new ScreenSettingsValidator()]);

    [Fact]
    public async Task Each_has_its_editor_and_an_integration_never_carries_a_secret()
    {
        var sets = Make(new InMemorySettingsStore());
        Assert.Equal(Failure.Forbidden, (await sets.PutAsync(Team, SettingKeys.NoticeRecipients, J("""{"re":[]}"""), 0, null)).Error);
        Assert.Equal(Failure.Invalid, (await sets.PutAsync(Cx, SettingKeys.NoticeRecipients, J("""{"re":[{"title":"Head of Sales"}]}"""), 0, null)).Error);
        Assert.True((await sets.PutAsync(Cx, SettingKeys.NoticeRecipients, J("""{"re":[{"userId":"u-sales","title":"Head of Sales"}]}"""), 0, null)).IsOk);
        Assert.Equal(Failure.Forbidden, (await sets.PutAsync(Cx, SettingKeys.Integrations, J("[]"), 0, null)).Error);
        Assert.Equal(Failure.Invalid, (await sets.PutAsync(Admin, SettingKeys.Integrations, J("""[{"id":"crm-auh","apiKey":"sk-live-123456"}]"""), 0, null)).Error);
        Assert.Equal(Failure.Invalid, (await sets.PutAsync(Admin, SettingKeys.Integrations, J("""[{"id":"crm-auh","secretHint":"sk-live-123456"}]"""), 0, null)).Error);
        Assert.True((await sets.PutAsync(Admin, SettingKeys.Integrations, J("""[{"id":"crm-auh","secretHint":"3456","status":"connected"}]"""), 0, null)).IsOk);
        Assert.True(SettingKeys.CanEdit(SettingKeys.ShopperWorkflow, Cxmgr));
        Assert.False(SettingKeys.CanEdit(SettingKeys.ShopperWorkflow, Cxteam));
        Assert.Equal(SettingKeys.CanEdit(SettingKeys.EscalationMatrix, Cxmgr), SettingKeys.CanEdit(SettingKeys.ProductRouting, Cxmgr));
    }

    [Fact]
    public async Task The_case_service_reads_the_workflow_setting_before_the_old_collection()
    {
        var settings = new InMemorySettingsStore();
        var cols = new InMemoryCollectionStore();
        var clock = new FakeClock(Now);
        var svc = new ShopperCaseService(new PgShopperCaseStore(new InMemoryDocs()), cols, new AuditService(new InMemoryAuditStore(), clock), clock, settings);
        Assert.True((await svc.WorkflowAsync()).CxReviewRequired);                                           // the default
        await cols.TrySaveAsync(new CollectionDoc("store-shopperworkflow", J("""{"config":{"cxReviewRequired":false,"escalateAfterDays":5}}"""), 1, Now, "u-cxmgr"), 0);
        Assert.Equal((false, 5), ((await svc.WorkflowAsync()).CxReviewRequired, (await svc.WorkflowAsync()).EscalateAfterDays)); // the old collection
        Assert.True((await Make(settings).PutAsync(Cx, SettingKeys.ShopperWorkflow, J("""{"config":{"cxReviewRequired":true,"escalateAfterDays":2},"log":[]}"""), 0, null)).IsOk);
        Assert.Equal((true, 2), ((await svc.WorkflowAsync()).CxReviewRequired, (await svc.WorkflowAsync()).EscalateAfterDays)); // the setting wins
    }
}
