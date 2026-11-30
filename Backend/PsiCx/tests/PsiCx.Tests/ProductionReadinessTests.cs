using Microsoft.Extensions.Configuration;
using PsiCx.Api;
using PsiCx.Application;
using PsiCx.Domain;
using PsiCx.Infrastructure;
using static PsiCx.Domain.RoleId;

namespace PsiCx.Tests;

/// <summary>30 Nov: what must be set before the API runs outside Development, and the export check on every export.</summary>
public class ProductionReadinessTests
{
    private static IConfiguration Config(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static readonly Dictionary<string, string?> Good = new()
    {
        ["Auth:SessionKey"] = new string('k', 48),
        ["ConnectionStrings:PsiCx"] = "Host=db;Database=psicx",
        ["Integrations:HrSurveys:Secret"] = new string('s', 40),
        ["Integrations:HrSurveys:LinkBase"] = "https://cx.psi-group.ae/s/",
        ["Cors:Origins:0"] = "https://cx.psi-group.ae",
        ["Integrations:PropX:Secret"] = "propx-secret",
        ["Integrations:ProductApps:re:Key"] = "app-key",
    };

    [Fact]
    public void Development_needs_nothing_and_a_complete_setup_passes()
    {
        Assert.Empty(StartupChecks.Check(Config([]), isDevelopment: true).Errors);
        var r = StartupChecks.Check(Config(Good), isDevelopment: false);
        Assert.Empty(r.Errors);
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public void Outside_development_every_missing_secret_is_listed_at_once()
    {
        var r = StartupChecks.Check(Config(new() { ["Cors:Origins:0"] = "http://localhost:5173" }), isDevelopment: false);
        Assert.Contains(r.Errors, e => e.StartsWith("Auth:SessionKey"));
        Assert.Contains(r.Errors, e => e.StartsWith("ConnectionStrings:PsiCx"));
        Assert.Contains(r.Errors, e => e.StartsWith("Integrations:HrSurveys:Secret"));
        Assert.Contains(r.Errors, e => e.StartsWith("Integrations:HrSurveys:LinkBase"));
        Assert.Contains(r.Errors, e => e.Contains("localhost"));
        Assert.Contains(r.Warnings, w => w.StartsWith("Integrations:PropX:Secret"));

        var shortKey = new Dictionary<string, string?>(Good) { ["Auth:SessionKey"] = "short", ["ConnectionStrings:PsiCx"] = null, ["Storage:AllowInMemory"] = "true" };
        var s = StartupChecks.Check(Config(shortKey), isDevelopment: false);
        Assert.Equal(["Auth:SessionKey is shorter than 32 characters."], s.Errors);   // a throwaway demo may run in memory when it says so
    }

    [Fact]
    public async Task The_browser_builds_an_export_only_after_the_server_checked_the_person_and_logged_it()
    {
        var now = new DateTimeOffset(2026, 11, 30, 6, 0, 0, TimeSpan.Zero);
        var users = new InMemoryUserStore();
        await users.AddAsync(new PortalUser("u-cxmgr", "cx.manager@psi.sample", "CX manager", Cxmgr, null, null, UserStatus.Active, now, now, null, null, true));
        await users.AddAsync(new PortalUser("u-cxteam", "cx.team@psi.sample", "Abeer", Cxteam, null, null, UserStatus.Active, now, now, null, null, false));
        var store = new InMemoryAuditStore();
        var gate = new ExportGate(users, new AuditService(store, new FakeClock(now)));
        var what = new Bi("Exported the gifts list", "صدّر قائمة الهدايا");

        Assert.Equal(Failure.Forbidden, (await gate.RecordAsync(new Actor("u-cxteam", "cx.team@psi.sample", Cxteam), what, "/gifts")).Error);
        Assert.Equal(Failure.Invalid, (await gate.RecordAsync(new Actor("u-cxmgr", "cx.manager@psi.sample", Cxmgr), what, "")).Error);
        Assert.Equal(0, (await store.QueryAsync(new AuditQuery(Kind: AuditKind.DataExported))).Total);   // a refusal is not an export
        Assert.True((await gate.RecordAsync(new Actor("u-cxmgr", "cx.manager@psi.sample", Cxmgr), what, "/gifts")).IsOk);
        Assert.Equal(1, (await store.QueryAsync(new AuditQuery(Kind: AuditKind.DataExported))).Total);
    }
}
